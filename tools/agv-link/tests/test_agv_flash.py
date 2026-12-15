import hashlib
import json
import os
import pty
import struct
import tempfile
import threading
import unittest
from concurrent.futures import Future
from contextlib import redirect_stdout
from functools import reduce
from io import StringIO
from operator import xor
from pathlib import Path
from types import SimpleNamespace

from agv_flash import FLASH_BASE, STM32_PROFILES, erase_sectors, load_bundle, run_stm32


def io_step(payload=b"", reply=b"\x79"):
    return ("fw_io", {"data": payload.hex(), "length": len(reply)}, "data" + reply.hex())


def verified_block(address, data, result):
    raw_address = address.to_bytes(4, "big")
    wire_address = raw_address + bytes([reduce(xor, raw_address)])
    payload = bytes([len(data) - 1]) + data
    return [
        io_step(b"\x31\xce"), io_step(wire_address),
        io_step(payload + bytes([reduce(xor, payload)])),
        io_step(b"\x11\xee"), io_step(wire_address),
        io_step(bytes([len(data) - 1, (len(data) - 1) ^ 0xFF])),
        io_step(reply=result),
    ]


class AgvFlashTests(unittest.TestCase):
    def simulate_f103(self, read_back_matches):
        first = struct.pack("<II", 0x20005000, FLASH_BASE + 9) + b"\x55" * 248
        tail = b"\x00\x01\x02\x03"
        steps = [
            ("fw_status", {}, "agv-flash-1"),
            ("fw_open", {"target": "stm32f103", "manual": False}, "0123456789abcdef"),
            io_step(b"\x7f"), io_step(b"\x02\xfd"),
            io_step(reply=b"\x01"), io_step(reply=b"\x04\x10"), io_step(),
            io_step(b"\x00\xff"), io_step(reply=b"\x03"),
            io_step(reply=b"\x22\x11\x31\x43"), io_step(),
            io_step(b"\x43\xbc"), io_step(b"\x00\x00\x00"),
            *verified_block(FLASH_BASE + 256, tail, tail if read_back_matches else b"\xff" * 4),
        ]
        if read_back_matches:
            steps.extend(verified_block(FLASH_BASE, first, first))
        steps.append(("fw_close", {"run": read_back_matches}, "ok"))
        master, slave = pty.openpty()
        self.addCleanup(os.close, master)
        self.addCleanup(os.close, slave)
        completed = Future()

        def fake_gateway():
            try:
                with os.fdopen(os.dup(master), "rb", buffering=0) as serial:
                    for command, fields, reply in steps:
                        line = serial.readline()
                        while not line.strip():
                            line = serial.readline()
                        request = json.loads(line)
                        self.assertEqual(request.pop("command"), command)
                        request_id = request.pop("id")
                        if command in ("fw_io", "fw_close"):
                            self.assertEqual(request.pop("session"), "0123456789abcdef")
                        self.assertEqual(request, fields)
                        frame = f"AGV_FLASH {request_id} {reply}\n".encode()
                        os.write(master, frame[:300])
                        os.write(master, frame[300:])
                completed.set_result(None)
            except BaseException as error:
                completed.set_exception(error)

        threading.Thread(target=fake_gateway, daemon=True).start()
        args = SimpleNamespace(target="stm32f103", manual_boot=False, port=os.ttyname(slave))
        artifacts = [(FLASH_BASE, Path("image.bin"), first + tail)]
        with redirect_stdout(StringIO()):
            if read_back_matches:
                run_stm32(args, artifacts)
            else:
                with self.assertRaisesRegex(ValueError, "Verifikasi STM32 gagal"):
                    run_stm32(args, artifacts)
        completed.result(timeout=1)

    def test_f103_flash_and_verify_through_framed_usb(self):
        self.simulate_f103(read_back_matches=True)

    def test_failed_read_back_does_not_commit_vector_or_reset(self):
        self.simulate_f103(read_back_matches=False)

    def test_f401_sector_layout_and_manifest_hash(self):
        sizes = STM32_PROFILES["stm32f401"][1]
        self.assertEqual(erase_sectors(sizes, 64 * 1024), [0, 1, 2, 3])
        self.assertEqual(erase_sectors(sizes, 64 * 1024 + 1), [0, 1, 2, 3, 4])
        with tempfile.TemporaryDirectory() as temp:
            manifest = Path(temp) / "files.json"
            image = Path(temp) / "image.bin"
            image.write_bytes(b"test")
            manifest.write_text(json.dumps({
                "target": "esp32s3", "files": [
                    {"path": image.name, "offset": "0x10000", "sha256": hashlib.sha256(b"test").hexdigest()},
                ],
            }), encoding="utf-8")
            self.assertEqual(load_bundle(manifest, "esp32s3"), [(0x10000, image, b"test")])
            image.write_bytes(b"corrupted")
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                load_bundle(manifest, "esp32s3")
