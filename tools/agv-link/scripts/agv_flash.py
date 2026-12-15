#!/usr/bin/env python3
"""Probe and flash the AGV controllers from the Galaxy A33."""

import argparse
import hashlib
import json
import os
import struct
import subprocess
import sys
import tempfile
import time
import zlib
from contextlib import contextmanager
from pathlib import Path

from provision_usb import exchange, usb_serial


FLASH_BASE = 0x08000000
BLOCK_SIZE = 256
OTADATA_OFFSET = 0xE000
OTADATA_SIZE = 0x2000
ESP32_APP_SLOTS = {
    "ota_0": (0x10000, 0x140000),
    "ota_1": (0x150000, 0x140000),
}
ESP32_SLOT_BY_OFFSET = {offset: (name, size) for name, (offset, size) in ESP32_APP_SLOTS.items()}
# Writable profiles. A medium-density F103 is limited to the C8 capacity.
STM32_PROFILES = {
    "stm32f103": (0x410, (1024,) * 64, 20 * 1024),
    "stm32f401": (0x433, (16 * 1024,) * 4 + (64 * 1024,) + (128 * 1024,) * 3, 96 * 1024),
}
# Varian density lain yang valid secara fisik (dicek ulang ukuran & stack sebelum erase).
STM32_ID_VARIANTS = {
    ("stm32f103", 0x412): ((1024,) * 32, 10 * 1024),
}
TARGETS = ("esp32s3", *STM32_PROFILES)


def gateway(fd, command, **fields):
    return exchange(fd, command, timeout=4, reply_tag="AGV_FLASH", allowed_results=None, **fields)


def require_gateway(fd):
    if gateway(fd, "fw_status") != "agv-flash-1":
        raise ValueError("Versi bridge firmware ESP32 tidak dikenal.")


@contextmanager
def serial_update_lock():
    """Serialize firmware operations even when multiple CLI processes are started."""
    import fcntl

    termux = sys.platform == "android" or "com.termux" in sys.base_prefix
    directory = Path(sys.base_prefix) / "tmp" if termux else Path(tempfile.gettempdir())
    fd = os.open(directory / "agv-firmware-update.lock", os.O_CREAT | os.O_RDONLY, 0o644)
    with os.fdopen(fd) as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise ValueError("Update firmware lain sedang menggunakan USB AGV.") from error
        yield


def checksum(payload):
    value = 0
    for byte in payload:
        value ^= byte
    return payload + bytes([value])


class Stm32Rom:
    def __init__(self, fd, session):
        self.fd = fd
        self.session = session

    def receive(self, size, payload=b"", timeout=1.5):
        result = bytearray()
        deadline = time.monotonic() + timeout
        while len(result) < size:
            reply = gateway(self.fd, "fw_io", session=self.session, data=payload.hex(),
                            length=size - len(result))
            if not reply.startswith("data"):
                raise ValueError(f"Bridge UART gagal ({reply}).")
            chunk = bytes.fromhex(reply[4:])
            if len(chunk) > size - len(result):
                raise ValueError("Bridge UART mengirim balasan terlalu panjang.")
            result.extend(chunk)
            payload = b""
            if len(result) < size and time.monotonic() >= deadline:
                raise TimeoutError("STM32 tidak memberi balasan lengkap.")
        return bytes(result)

    def ack(self, payload=b"", timeout=1.5):
        reply = self.receive(1, payload, timeout)
        if reply != b"\x79":
            raise ValueError(f"Bootloader STM32 mengirim 0x{reply.hex()}, diharapkan ACK 0x79.")

    def command(self, code):
        self.ack(bytes([code, code ^ 0xFF]))

    def read_command_list(self):
        self.command(0x00)
        length = self.receive(1)[0] + 1
        content = self.receive(length)
        self.ack()
        return frozenset(content[1:])  # Byte pertama adalah versi protokol.

    def chip_id(self):
        self.command(0x02)
        count = self.receive(1)[0] + 1
        identity = self.receive(count)
        self.ack()
        if count != 2:
            raise ValueError(f"Panjang ID STM32 tidak dikenal ({count} byte).")
        return int.from_bytes(identity, "big")

    def erase(self, commands, sectors):
        if 0x44 in commands:
            self.command(0x44)
            payload = struct.pack(">H", len(sectors) - 1) + bytes(
                byte for sector in sectors for byte in (sector >> 8, sector & 255)
            )
        elif 0x43 in commands:
            self.command(0x43)
            payload = bytes([len(sectors) - 1, *sectors])
        else:
            raise ValueError("ROM tidak menawarkan perintah erase.")
        self.ack(checksum(payload), timeout=60)

    def write_block(self, address, data):
        self.command(0x31)
        self.ack(checksum(address.to_bytes(4, "big")))
        self.ack(checksum(bytes([len(data) - 1]) + data), timeout=5)

    def read_block(self, address, length):
        self.command(0x11)
        self.ack(checksum(address.to_bytes(4, "big")))
        self.ack(bytes([length - 1, (length - 1) ^ 0xFF]))
        return self.receive(length)


@contextmanager
def stm32_session(port, target, manual):
    with usb_serial(port) as fd:
        require_gateway(fd)
        token = gateway(fd, "fw_open", target=target, manual=manual)
        if len(token) != 16 or any(char not in "0123456789abcdef" for char in token):
            raise ValueError(f"Bridge menolak {target} ({token}). Cek wiring dan Config.h.")
        try:
            yield Stm32Rom(fd, token)
        except BaseException:
            try:
                gateway(fd, "fw_close", session=token, run=False)
            except (OSError, ValueError):
                pass  # Firmware melepas UART setelah batas waktu sesi.
            raise
        else:
            if gateway(fd, "fw_close", session=token, run=True) != "ok":
                raise ValueError("Bootloader merespons, tetapi bridge gagal mengembalikan UART.")


def load_bundle(path, target):
    path = path.resolve()
    manifest = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(manifest, dict) or manifest.get("target") != target:
        raise ValueError(f"Target manifest harus {target}.")
    entries = manifest.get("files")
    if not isinstance(entries, list) or not entries:
        raise ValueError("Daftar files pada manifest kosong.")
    artifacts = []
    for entry in entries:
        if not isinstance(entry, dict) or not isinstance(entry.get("path"), str):
            raise ValueError("Setiap file harus memiliki path relatif.")
        source = (path.parent / entry["path"]).resolve()
        if (Path(entry["path"]).is_absolute() or not source.is_relative_to(path.parent)
                or source.suffix.lower() != ".bin"):
            raise ValueError("Gunakan file .bin di dalam direktori manifest.")
        offset = entry.get("offset", "0x08000000" if target in STM32_PROFILES else "")
        address = int(offset, 0) if isinstance(offset, str) else offset
        if type(address) is not int or address < 0:
            raise ValueError("Offset file tidak valid.")
        data = source.read_bytes()
        if not data or hashlib.sha256(data).hexdigest() != str(entry.get("sha256", "")).lower():
            raise ValueError(f"File kosong atau SHA-256 tidak cocok ({source.name}).")
        artifacts.append((address, source, data))
    return artifacts


def validate_stm32_image(target, image, sectors, ram_size):
    if not 8 <= len(image) <= sum(sectors):
        raise ValueError(f"Ukuran firmware di luar kapasitas profil {target}.")
    stack, reset = struct.unpack_from("<II", image)
    if not (0x20000000 < stack <= 0x20000000 + ram_size and stack % 4 == 0
            and reset & 1 and FLASH_BASE <= (reset & ~1) < FLASH_BASE + len(image)):
        raise ValueError("Vektor stack/reset tidak sesuai dengan profil STM32.")
    # Write Memory on these targets requires a multiple of four bytes.
    return image + b"\xff" * (-len(image) % 4)


def stm32_image(target, artifacts):
    _, sectors, ram_size = STM32_PROFILES[target]
    if len(artifacts) != 1 or artifacts[0][0] != FLASH_BASE:
        raise ValueError("STM32 membutuhkan satu .bin yang ditautkan di 0x08000000.")
    _, _, image = artifacts[0]
    return validate_stm32_image(target, image, sectors, ram_size)


def erase_sectors(sector_sizes, image_size):
    sectors = []
    remaining = image_size
    for index, size in enumerate(sector_sizes):
        if remaining <= 0:
            break
        sectors.append(index)
        remaining -= size
    return sectors


def program_stm32(rom, target, image, sectors=None):
    if sectors is None:
        _, sectors, _ = STM32_PROFILES[target]
    commands = rom.read_command_list()
    if not {0x11, 0x31}.issubset(commands):
        raise ValueError("Bootloader harus mendukung write dan read-back sebelum erase.")
    selected = erase_sectors(sectors, len(image))
    print(f"Erase {len(selected)} halaman/sektor {target}.", flush=True)
    rom.erase(commands, selected)

    # Commit the reset vector after the following blocks have been verified.
    for offset in (*range(BLOCK_SIZE, len(image), BLOCK_SIZE), 0):
        block = image[offset:offset + BLOCK_SIZE]
        address = FLASH_BASE + offset
        rom.write_block(address, block)
        if rom.read_block(address, len(block)) != block:
            raise ValueError(f"Verifikasi STM32 gagal di 0x{address:08X}.")
    print(f"Read-back cocok untuk {len(image)} byte.", flush=True)


def run_stm32(args, artifacts):
    image = stm32_image(args.target, artifacts) if artifacts is not None else None
    expected_id, default_sectors, _ = STM32_PROFILES[args.target]
    with stm32_session(args.port, args.target, args.manual_boot) as rom:
        rom.ack(b"\x7f")
        device_id = rom.chip_id()
        print(f"Bootloader {args.target} mengirim chip ID 0x{device_id:03X}.", flush=True)
        if image is not None:
            if device_id == expected_id:
                sectors = default_sectors
            elif (args.target, device_id) in STM32_ID_VARIANTS:
                sectors, ram_size = STM32_ID_VARIANTS[(args.target, device_id)]
                image = validate_stm32_image(args.target, artifacts[0][2], sectors, ram_size)
            else:
                raise ValueError(f"Profil {args.target} mengharapkan ID 0x{expected_id:03X}.")
            program_stm32(rom, args.target, image, sectors=sectors)
    if args.manual_boot:
        print("Kembalikan BOOT0 ke LOW lalu reset STM32.")
    else:
        print("STM32 sudah di-reset ke mode aplikasi.")


def parse_otadata(raw):
    """Decode an 8 KiB ESP-IDF otadata partition dump into active slot metadata."""
    if len(raw) != OTADATA_SIZE:
        raise ValueError(f"Ukuran dump otadata harus {OTADATA_SIZE} byte.")
    valid = []
    for index in range(2):
        sector = raw[index * 4096:(index + 1) * 4096]
        seq, = struct.unpack_from("<I", sector, 0)
        state, = struct.unpack_from("<I", sector, 24)
        crc, = struct.unpack_from("<I", sector, 28)
        expected = zlib.crc32(sector[:4], 0xFFFFFFFF) & 0xFFFFFFFF
        if seq != 0xFFFFFFFF and crc == expected and state not in (3, 4):
            valid.append((seq, index, state))
    if not valid:
        offset, _ = ESP32_APP_SLOTS["ota_0"]
        return {
            "active_slot": "ota_0", "offset": hex(offset), "ota_seq": None,
            "sector": None, "state": None, "reason": "otadata_empty_default_ota_0",
        }
    seq, sector_index, state = max(valid, key=lambda item: item[0])
    slot_name = "ota_0" if (seq - 1) % 2 == 0 else "ota_1"
    offset, _ = ESP32_APP_SLOTS[slot_name]
    return {
        "active_slot": slot_name, "offset": hex(offset), "ota_seq": seq,
        "sector": sector_index, "state": state, "reason": "otadata_valid",
    }


def esp_flash_arguments(artifacts, *, allow_boot_region=False):
    end = 0
    arguments = []
    ordered = sorted(artifacts, key=lambda artifact: artifact[0])
    if not allow_boot_region:
        if len(ordered) != 1:
            raise ValueError(
                "Mode aman ESP32-S3 hanya mengizinkan satu image app (ota_0/ota_1). "
                "Gunakan --allow-boot-region hanya jika update bootloader/partisi disetujui."
            )
        offset, _, data = ordered[0]
        slot = ESP32_SLOT_BY_OFFSET.get(offset)
        if slot is None:
            raise ValueError(
                f"Offset {hex(offset)} ditolak pada mode app-only (lindungi bootloader/NVS/otadata). "
                "Gunakan 0x10000 (ota_0) atau 0x150000 (ota_1), atau --allow-boot-region."
            )
        slot_name, slot_size = slot
        if len(data) > slot_size:
            raise ValueError(f"Ukuran image ESP32 ({len(data)} B) melebihi slot {slot_name} ({slot_size} B).")
    for offset, source, data in ordered:
        if offset < end or offset % 4096:
            raise ValueError("Offset ESP32-S3 bertumpuk atau tidak sejajar 4 KiB.")
        end = offset + len(data)
        arguments.extend([hex(offset), str(source)])
    return arguments


def esptool_base_command(port, manual_boot):
    if sys.platform == "android":
        # Python 3.14 on Termux sets sys.platform="android", which breaks pyserial 3.5 list_ports.
        runner = [
            sys.executable, "-c",
            "import runpy, sys; sys.platform = 'linux'; sys.argv = ['esptool', *sys.argv[1:]]; "
            "runpy.run_module('esptool', run_name='__main__')",
        ]
    else:
        runner = [sys.executable, "-m", "esptool"]
    return [
        *runner, "--chip", "esp32s3", "--port", port, "--baud", "115200",
        "--before", "no-reset" if manual_boot else "usb-reset",
        "--after", "watchdog-reset" if manual_boot else "hard-reset",
    ]


def run_esp32(args, artifacts):
    esptool = esptool_base_command(args.port, args.manual_boot)
    action = getattr(args, "action", "flash" if artifacts is not None else "probe")
    if action == "probe-slot":
        with tempfile.TemporaryDirectory(prefix="agv-otadata-") as temp:
            dump = Path(temp) / "otadata.bin"
            subprocess.run(
                [*esptool, "read-flash", hex(OTADATA_OFFSET), hex(OTADATA_SIZE), str(dump)],
                check=True,
            )
            info = parse_otadata(dump.read_bytes())
            print(json.dumps(info, ensure_ascii=False), flush=True)
        return
    if artifacts is None:
        subprocess.run([*esptool, "flash-id"], check=True)
    else:
        allow_boot = getattr(args, "allow_boot_region", False)
        # Hand esptool the checked bytes even if another SCP updates the source directory.
        with tempfile.TemporaryDirectory(prefix="agv-flash-") as temp:
            staged = []
            for index, (offset, _, data) in enumerate(artifacts):
                copy = Path(temp) / f"{index}.bin"
                copy.write_bytes(data)
                staged.append((offset, copy, data))
            flash_args = esp_flash_arguments(staged, allow_boot_region=allow_boot)
            subprocess.run([*esptool, "write-flash", *flash_args], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", default="/dev/ttyACM0")
    parser.add_argument("--manual-boot", action="store_true", help="Gunakan tombol/jumper boot.")
    parser.add_argument("--allow-boot-region", action="store_true",
                        help="Izinkan tulis offset ESP32 di luar ota_0/ota_1 (berisiko menimpa bootloader/NVS).")
    commands = parser.add_subparsers(dest="action", required=True)
    for name in ("probe", "probe-slot", "flash"):
        command = commands.add_parser(name)
        command.add_argument("target", choices=("esp32s3",) if name == "probe-slot" else TARGETS)
        if name == "flash":
            command.add_argument("manifest", type=Path)
    args = parser.parse_args()
    try:
        artifacts = load_bundle(args.manifest, args.target) if args.action == "flash" else None
        if artifacts is not None and args.target == "esp32s3":
            esp_flash_arguments(artifacts, allow_boot_region=args.allow_boot_region)
        with serial_update_lock():
            if args.target == "esp32s3":
                run_esp32(args, artifacts)
            else:
                run_stm32(args, artifacts)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        print(f"Update AGV gagal. {error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
