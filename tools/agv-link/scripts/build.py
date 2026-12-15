#!/usr/bin/env python3
import argparse
import hashlib
import shutil
import struct
import subprocess
from pathlib import Path
import zlib


ROOT = Path(__file__).resolve().parent
SRC = ROOT / "src"
OUT = ROOT / "bin"
LOADER = 0x08000000
METADATA = 0x08004000
APP = 0x08008000
APP_END = 0x08060000
MAGIC = 0x31475641


def image(prefix, name, origin, capacity, source, definitions=()):
    elf = OUT / f"{name}.elf"
    binary = OUT / f"{name}.bin"
    subprocess.run(
        [prefix + "gcc", "-mcpu=cortex-m4", "-mthumb", "-Os", "-ffreestanding",
         "-Wall", "-Wextra", "-Werror", "-ffunction-sections", "-fdata-sections",
         "-nostdlib", *definitions, str(SRC / "startup.S"), str(SRC / "board.c"),
         str(SRC / source), f"-Wl,-T,{SRC / 'image.ld'}",
         f"-Wl,--defsym,image_origin={origin:#x},--defsym,image_capacity={capacity:#x}",
         "-Wl,--gc-sections", "-lgcc", "-o", str(elf)], check=True,
    )
    subprocess.run([prefix + "objcopy", "-O", "binary", str(elf), str(binary)], check=True)
    data = binary.read_bytes()
    stack, entry = struct.unpack_from("<II", data)
    if not (8 <= len(data) <= capacity and stack == 0x20018000 and entry & 1
            and origin + 8 <= entry - 1 < origin + len(data)):
        raise ValueError(f"Ukuran atau vektor tidak valid: {binary.name}")
    elf.unlink()
    print(f"{binary.name}: {len(data)} byte, reset {entry:#010x}")
    return data


def hex_record(address, kind, payload):
    body = bytes((len(payload), address >> 8, address & 255, kind)) + payload
    return ":" + (body + bytes((-sum(body) & 255,))).hex().upper()


def install_hex(segments):
    lines = []
    high = None
    for address, data in segments:
        for offset in range(0, len(data), 16):
            cursor = address + offset
            if cursor >> 16 != high:
                high = cursor >> 16
                lines.append(hex_record(0, 4, high.to_bytes(2, "big")))
            lines.append(hex_record(cursor & 65535, 0, data[offset:offset + 16]))
    lines.append(hex_record(0, 1, b""))
    return "\n".join(lines) + "\n"


def main():
    parser = argparse.ArgumentParser(description="Build bootloader dan aplikasi uji STM32F401.")
    parser.add_argument("--prefix", default="arm-none-eabi-",
                        help="Awalan GCC dan objcopy, boleh berupa path absolut.")
    args = parser.parse_args()
    if not shutil.which(args.prefix + "gcc") or not shutil.which(args.prefix + "objcopy"):
        parser.error("arm-none-eabi-gcc/objcopy tidak ditemukan. Isi --prefix.")
    OUT.mkdir(exist_ok=True)
    loader = image(args.prefix, "PA11-Bootloader-F401", LOADER, METADATA - LOADER, "loader.c")
    v1 = image(args.prefix, "PA11-App-V1", APP, APP_END - APP, "app.c", ('-DDEMO_VERSION="V1"',))
    image(args.prefix, "PA11-App-V2", APP, APP_END - APP, "app.c", ('-DDEMO_VERSION="V2"',))
    metadata = struct.pack("<III", MAGIC, len(v1), zlib.crc32(v1))
    installed = OUT / "PA11-Bootloader-dan-App-V1.hex"
    installed.write_text(install_hex(((LOADER, loader), (METADATA, metadata), (APP, v1))), encoding="ascii")
    names = ["PA11-Bootloader-F401.bin", "PA11-App-V1.bin", "PA11-App-V2.bin", installed.name]
    (OUT / "SHA256SUMS.txt").write_text(
        "".join(f"{hashlib.sha256((OUT / n).read_bytes()).hexdigest()}  {n}\n" for n in names),
        encoding="ascii",
    )


if __name__ == "__main__":
    main()
