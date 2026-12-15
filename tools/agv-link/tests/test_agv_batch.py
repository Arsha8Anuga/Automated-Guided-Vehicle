import json
import struct
import tempfile
import unittest
import zipfile
import zlib
from contextlib import nullcontext
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

from agv_batch import load_release, prepare, run_batch
from agv_flash import OTADATA_SIZE, STM32_ID_VARIANTS, esp_flash_arguments, parse_otadata, validate_stm32_image


class AgvBatchTests(unittest.TestCase):
    def fixture(self, directory):
        directory = Path(directory)
        (directory / "gateway.bin").write_bytes(b"esp-firmware")
        for target in ("stm32f103", "stm32f401"):
            (directory / f"{target}.bin").write_bytes(
                struct.pack("<II", 0x20004000, 0x08000009) + b"app!"
            )
        spec = directory / "release-spec.json"
        spec.write_text(json.dumps({"stages": [
            {"target": "stm32f401", "files": [{"path": "stm32f401.bin"}]},
            {"target": "esp32s3", "files": [{"path": "gateway.bin", "offset": "0x10000"}]},
            {"target": "stm32f103", "files": [{"path": "stm32f103.bin"}]},
        ]}), encoding="utf-8")
        package = directory / "release.zip"
        port = directory / "ttyACM0"
        port.touch()
        return spec, SimpleNamespace(package=package, check=False, log_dir=directory / "logs",
                                     port=str(port), boot_timeout=5)

    def test_prepare_can_upload_and_canonicalizes_target_order(self):
        with tempfile.TemporaryDirectory() as directory, patch("agv_batch.subprocess.run") as scp:
            spec, args = self.fixture(directory)
            prepare(spec, args.package, "user@192.0.2.10:")
            self.assertEqual([target for target, _ in load_release(args.package)],
                             ["esp32s3", "stm32f103", "stm32f401"])
            command = scp.call_args.args[0]
            self.assertIn("BatchMode=yes", command)
            self.assertEqual(command[-2:], ["./release.zip", "user@192.0.2.10:"])

    def test_corrupt_later_image_fails_before_touching_hardware(self):
        with tempfile.TemporaryDirectory() as directory, patch("agv_flash.serial_update_lock") as lock:
            spec, args = self.fixture(directory)
            prepare(spec, args.package)
            corrupt = args.package.with_name("corrupt.zip")
            with zipfile.ZipFile(args.package) as source, zipfile.ZipFile(corrupt, "w") as target:
                for member in source.namelist():
                    data = b"corrupted" if member == "images/stm32f401/0.bin" else source.read(member)
                    target.writestr(member, data)
            args.package = corrupt
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                run_batch(args)
            lock.assert_not_called()

    def test_telemetry_failure_is_logged_and_stops_next_target(self):
        with tempfile.TemporaryDirectory() as directory:
            spec, args = self.fixture(directory)
            prepare(spec, args.package)
            ops = []
            with (
                patch("agv_flash.serial_update_lock", side_effect=nullcontext),
                patch("agv_flash.run_esp32", side_effect=lambda stage, _: ops.append(stage.target)),
                patch("agv_flash.run_stm32", side_effect=lambda stage, _: ops.append(stage.target)),
                patch("agv_batch.wait_gateway"),
                patch("agv_batch.runtime_counter", return_value=0),
                patch("agv_batch.wait_telemetry", side_effect=TimeoutError("no new frame")),
            ):
                with self.assertRaisesRegex(TimeoutError, "no new frame"):
                    run_batch(args)
            self.assertEqual(ops, ["esp32s3", "stm32f103"])
            rows = [json.loads(row) for row in next(args.log_dir.glob("*.jsonl")).read_text().splitlines()]
            self.assertEqual([x["target"] for x in rows if x["event"] == "target_ready"], ["esp32s3"])
            self.assertEqual(rows[-2]["event"], "flash_verified")
            self.assertEqual((rows[-1]["event"], rows[-1]["target"]), ("target_failed", "stm32f103"))

    def test_skip_target_logs_skipped_and_completes_batch(self):
        with tempfile.TemporaryDirectory() as directory:
            spec, args = self.fixture(directory)
            args.skip = ["stm32f401"]
            prepare(spec, args.package)
            ops = []
            with (
                patch("agv_flash.serial_update_lock", side_effect=nullcontext),
                patch("agv_flash.run_esp32", side_effect=lambda stage, _: ops.append(stage.target)),
                patch("agv_flash.run_stm32", side_effect=lambda stage, _: ops.append(stage.target)),
                patch("agv_batch.wait_gateway"),
                patch("agv_batch.runtime_counter", return_value=1),
                patch("agv_batch.wait_telemetry"),
            ):
                run_batch(args)
            self.assertEqual(ops, ["esp32s3", "stm32f103"])
            rows = [json.loads(row) for row in next(args.log_dir.glob("*.jsonl")).read_text().splitlines()]
            self.assertIn(("target_skipped", "stm32f401"), [(r["event"], r.get("target")) for r in rows])
            self.assertEqual(rows[-1]["event"], "batch_ready")

    def test_esp32_app_only_guard_blocks_nvs_and_bootloader_by_default(self):
        for unsafe_offset in (0x0, 0x8000, 0x9000, 0xE000):
            with self.subTest(offset=hex(unsafe_offset)):
                with self.assertRaisesRegex(ValueError, "app-only"):
                    esp_flash_arguments([(unsafe_offset, Path("a.bin"), b"data")])
        self.assertEqual(
            esp_flash_arguments([(0x10000, Path("app.bin"), b"ok")]),
            ["0x10000", "app.bin"],
        )
        self.assertEqual(
            esp_flash_arguments([(0x150000, Path("app1.bin"), b"ok")]),
            ["0x150000", "app1.bin"],
        )
        self.assertEqual(
            esp_flash_arguments(
                [(0x0, Path("boot.bin"), b"b"), (0x10000, Path("app.bin"), b"a")],
                allow_boot_region=True,
            ),
            ["0x0", "boot.bin", "0x10000", "app.bin"],
        )

    def test_parse_otadata_selects_active_slot(self):
        def make_sector(seq, state=0xFFFFFFFF, bad_crc=False):
            raw = bytearray(b"\xff" * 4096)
            if seq is not None:
                crc = zlib.crc32(struct.pack("<I", seq), 0xFFFFFFFF) & 0xFFFFFFFF
                if bad_crc:
                    crc ^= 1
                struct.pack_into("<I", raw, 0, seq)
                struct.pack_into("<I", raw, 24, state)
                struct.pack_into("<I", raw, 28, crc)
            return bytes(raw)

        empty = parse_otadata(b"\xff" * OTADATA_SIZE)
        self.assertEqual((empty["active_slot"], empty["offset"]), ("ota_0", "0x10000"))

        seq1 = parse_otadata(make_sector(1) + make_sector(None))
        self.assertEqual((seq1["active_slot"], seq1["offset"], seq1["ota_seq"]), ("ota_0", "0x10000", 1))

        seq2 = parse_otadata(make_sector(1) + make_sector(2))
        self.assertEqual((seq2["active_slot"], seq2["offset"], seq2["ota_seq"]), ("ota_1", "0x150000", 2))

        seq3 = parse_otadata(make_sector(3) + make_sector(2))
        self.assertEqual((seq3["active_slot"], seq3["offset"], seq3["ota_seq"]), ("ota_0", "0x10000", 3))

        aborted = parse_otadata(make_sector(1) + make_sector(2, state=4))
        self.assertEqual((aborted["active_slot"], aborted["ota_seq"]), ("ota_0", 1))

        corrupt = parse_otadata(make_sector(1) + make_sector(2, bad_crc=True))
        self.assertEqual((corrupt["active_slot"], corrupt["ota_seq"]), ("ota_0", 1))

    def test_f103_low_density_0x412_bounds_check(self):
        sectors, ram = STM32_ID_VARIANTS[("stm32f103", 0x412)]
        ok_img = struct.pack("<II", 0x20002800, 0x08000009) + b"\x00" * 16
        self.assertEqual(len(validate_stm32_image("stm32f103", ok_img, sectors, ram)), 24)
        bad_stack = struct.pack("<II", 0x20005000, 0x08000009) + b"\x00" * 16
        with self.assertRaisesRegex(ValueError, "Vektor stack/reset"):
            validate_stm32_image("stm32f103", bad_stack, sectors, ram)
        too_big = struct.pack("<II", 0x20002800, 0x08000009) + b"\x00" * (32 * 1024)
        with self.assertRaisesRegex(ValueError, "kapasitas"):
            validate_stm32_image("stm32f103", too_big, sectors, ram)
