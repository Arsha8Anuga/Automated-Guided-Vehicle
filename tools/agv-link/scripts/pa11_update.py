#!/usr/bin/env python3
import argparse
from pathlib import Path
import struct
import termios
import time
import zlib

from uji_pa11_ram import command, expect, usb_serial
from provision_usb import serial_device_lock

APP_BASE = 0x08008000
APP_END = 0x08060000
BLOCK_SIZE = 16


def load_image(path):
    with path.open("rb") as source:
        data = source.read(APP_END - APP_BASE + 1)
    if not 8 <= len(data) <= APP_END - APP_BASE:
        raise ValueError("Ukuran image di luar alokasi aplikasi.")
    stack, entry = struct.unpack_from("<II", data)
    if not (0x20000000 < stack <= 0x20018000 and stack % 8 == 0 and entry & 1
            and APP_BASE + 8 <= entry - 1 < APP_BASE + len(data)):
        raise ValueError("Vektor image tidak valid untuk aplikasi di 0x08008000.")
    return data


def reset_f401(fd):
    expect(fd, "RAM1 RESET F401", "RAM1 RESET PULSED")


def app_version(fd):
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        response = command(fd, "RAM1 VERSION")
        if response.startswith("RAM1 APP "):
            return response
        time.sleep(0.4)
    raise TimeoutError("Firmware demo belum membalas versi.")


def start_update(fd, data):
    reset_f401(fd)
    expect(fd, "RAM1 HELLO", "RAM1 BOOT PA11")
    expect(fd, f"RAM1 BEGIN {len(data)} {zlib.crc32(data):08X}", "RAM1 ACK BEGIN")
    print("F401 sedang menyiapkan sektor aplikasi.", flush=True)
    time.sleep(1)
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        response = command(fd, "RAM1 STATUS")
        if response == "RAM1 READY":
            return
        if response == "RAM1 ERR FLASH":
            raise ValueError("F401 gagal menyiapkan sektor.")
        time.sleep(0.5)
    raise TimeoutError("F401 belum siap menerima data.")


def install(fd, data, interrupt_after, expected_version):
    start_update(fd, data)
    for offset in range(0, len(data), BLOCK_SIZE):
        block = data[offset:offset + BLOCK_SIZE]
        written = offset + len(block)
        expect(fd, f"RAM1 DATA {offset} {block.hex()}", f"RAM1 ACK {written}")
        if written % 256 == 0 or written == len(data):
            print(f"{written}/{len(data)} byte diterima.", flush=True)
        if interrupt_after is not None and written >= interrupt_after:
            reset_f401(fd)
            expect(fd, "RAM1 HELLO", "RAM1 BOOT PA11")
            expect(fd, "RAM1 STATUS", "RAM1 IDLE")
            print(f"LULUS: dihentikan pada {written} byte, bootloader kembali siap.", flush=True)
            return
    expect(fd, "RAM1 END", "RAM1 COMMITTED")
    print("LULUS: F401 memverifikasi dan mengesahkan image.", flush=True)
    reset_f401(fd)
    if expected_version is not None:
        version = app_version(fd)
        if version != f"RAM1 APP {expected_version}":
            raise ValueError(f"Versi sesudah boot: {version}.")
        print(version)


def main():
    parser = argparse.ArgumentParser(description="Update uji F401 lewat ESP32 dan PA11/PA9.")
    parser.add_argument("--port", default="/dev/ttyACM0")
    actions = parser.add_subparsers(dest="action", required=True)
    actions.add_parser("version")
    actions.add_parser("reset")
    update = actions.add_parser("update")
    update.add_argument("image", type=Path)
    update.add_argument("--expect", choices=("V1", "V2"))
    update.add_argument("--interrupt-after", type=int, help="Reset F401 di tengah transfer uji.")
    args = parser.parse_args()

    try:
        if args.action == "update":
            data = load_image(args.image)
            limit = args.interrupt_after
            if limit is not None and not 1 <= limit <= len(data) - BLOCK_SIZE:
                raise ValueError("Pilih ambang yang menyisakan paling sedikit satu blok.")
        # Interlock yang sama dengan agv_flash, updater H2 dan diagnostik CDC.
        with serial_device_lock(), usb_serial(args.port) as fd:
            termios.tcflush(fd, termios.TCIOFLUSH)
            if args.action == "version":
                print(app_version(fd))
            elif args.action == "reset":
                reset_f401(fd)
                print("RAM1 RESET PULSED")
            else:
                install(fd, data, args.interrupt_after, args.expect)
    except (OSError, ValueError) as error:
        parser.exit(1, f"GAGAL: {error}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
