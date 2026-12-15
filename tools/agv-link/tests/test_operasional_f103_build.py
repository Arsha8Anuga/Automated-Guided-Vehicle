"""Acceptance build F103 tanpa mengubah output build R1."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import unittest
from uuid import uuid4
import zlib


FQBN = "STMicroelectronics:stm32:GenF1:pnum=GENERIC_F103C6TX"
FLASH_BASE = 0x08000000
FLASH_END = 0x08008000
SRAM_TOP = 0x20002800
SKETCH = Path(__file__).resolve().parents[1] / "firmware" / "AGV_STM32F103"
NAME = "AGV_STM32F103.ino"


def find_cli():
    configured = os.environ.get("AGV_MCP_ARDUINO_CLI", "").strip()
    if configured:
        return configured
    found = shutil.which("arduino-cli")
    if found or os.name != "nt":
        return found
    ide_cli = Path("Arduino IDE/resources/app/lib/backend/resources/arduino-cli.exe")
    return next((str(path) for path in (
        Path(os.getenv("LOCALAPPDATA", "")) / "Programs" / ide_cli,
        Path(os.getenv("ProgramFiles", r"C:\Program Files")) / ide_cli,
    ) if path.is_file()), None)


def check_hex(hex_path, binary):
    """Cocokkan data Intel HEX ke BIN dan periksa cakupan serta checksum."""
    upper = 0
    length = 0
    ended = False
    for line in hex_path.read_text(encoding="ascii").splitlines():
        if not line.startswith(":") or ended:
            raise ValueError("Awal atau akhir record Intel HEX tidak valid")
        record = bytes.fromhex(line[1:])
        count, addr, kind = struct.unpack_from(">BHB", record)
        data = record[4:-1]
        if count != len(data) or sum(record) & 0xFF:
            raise ValueError("Ukuran atau checksum record Intel HEX tidak valid")
        if kind == 0:
            offset = upper + addr - FLASH_BASE
            end = offset + count
            if offset < length or end > len(binary):
                raise ValueError("Alamat Intel HEX berada di luar urutan image")
            if any(binary[length:offset]) or binary[offset:end] != data:
                raise ValueError("Isi Intel HEX berbeda dengan BIN")
            length = end
        elif kind == 4 and count == 2:
            upper = int.from_bytes(data, "big") << 16
        elif kind == 1 and count == 0:
            ended = True
        elif not (kind == 5 and count == 4):
            raise ValueError(f"Tipe record Intel HEX tidak dikenali: {kind}")
    if not ended or length != len(binary):
        raise ValueError("Cakupan Intel HEX tidak sama dengan BIN")


class F103BuildAcceptance(unittest.TestCase):
    def test_candidate_image_fits_f103c6_and_matches_hex(self):
        cli = find_cli()
        if not cli:
            self.skipTest("Arduino CLI belum tersedia")
        output = SKETCH / "build" / "operasional"
        output.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".f103-", dir=output, ignore_cleanup_errors=True) as folder:
            staging = Path(folder)
            artifacts = staging / "artifacts"
            artifacts.mkdir()
            result = subprocess.run(
                [cli, "compile", "--fqbn", FQBN, "--output-dir", str(artifacts), str(SKETCH)],
                capture_output=True, text=True, errors="replace", timeout=48,
            )
            self.assertEqual(result.returncode, 0, (result.stdout + result.stderr)[-6000:])
            binary = (artifacts / (NAME + ".bin")).read_bytes()
            self.assertTrue(8 < len(binary) <= FLASH_END - FLASH_BASE)
            stack, reset = struct.unpack_from("<II", binary)
            self.assertEqual(stack, SRAM_TOP)
            self.assertTrue(reset & 1 and FLASH_BASE + 8 <= (reset & ~1) < FLASH_BASE + len(binary))
            self.assertEqual((artifacts / (NAME + ".elf")).read_bytes()[:7], b"\x7fELF\x01\x01\x01")
            check_hex(artifacts / (NAME + ".hex"), binary)
            destination = artifacts.rename(output / uuid4().hex)
        print("F103_BUILD " + json.dumps({
            "path": destination.relative_to(SKETCH.parent).as_posix(),
            "fqbn": FQBN,
            "bytes": len(binary),
            "app_address": f"0x{FLASH_BASE:08X}",
            "flash_end_exclusive": f"0x{FLASH_END:08X}",
            "stack_pointer": f"0x{stack:08X}",
            "reset_vector": f"0x{reset:08X}",
            "sha256": hashlib.sha256(binary).hexdigest(),
            "crc32": f"{zlib.crc32(binary):08X}",
        }))


if __name__ == "__main__":
    unittest.main(verbosity=2)
