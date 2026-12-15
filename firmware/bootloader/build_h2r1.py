#!/usr/bin/env python3
"""Build Stage1 dan probe SRAM beserta manifest. Hanya operasi file."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import struct
import subprocess
import zlib

HERE = Path(__file__).resolve().parent
BASELINE_FILES = [
    "Stage1BoardH2.c", "Stage0Policy.c", "Stage0Policy.h", "Stage1Transaction.h",
    "Stage1Update.h", "Stage1Protocol.h", "layout.h",
    "board.h", "startup.S", "image_h2.ld",
]
REVISION_FILES = [
    "Stage1LoaderH2R1.cpp", "H2R1Hardware.h", "H2R1Session.h",
    "H2R1Probe.cpp", "h2r1_probe.ld",
]


def sha(data):
    return hashlib.sha256(data).hexdigest()


def crc(data):
    return f"{zlib.crc32(data):08X}"


def execute(args, capture=False):
    return subprocess.run([str(x) for x in args], check=True, text=True,
                          capture_output=capture).stdout


def validate(elf, binary, base, limit, probe):
    data = elf.read_bytes()
    assert data[:6] == b"\x7fELF\x01\x01"
    _, machine, _, entry, phoff, _, _, _, phsize, phcount, *_ = struct.unpack_from("<HHIIIIIHHHHHH", data, 16)
    stack, reset = struct.unpack_from("<II", binary)
    assert machine == 40 and entry == reset and reset & 1
    assert base + 512 <= (reset & ~1) < base + len(binary) <= limit
    assert stack == (0x20010000 if probe else 0x20018000)
    segments = []
    for index in range(phcount):
        kind, offset, vaddr, paddr, n, memory, _, _ = struct.unpack_from("<8I", data, phoff + index * phsize)
        if kind != 1:
            continue
        if n:
            assert base <= paddr and paddr + n <= base + len(binary)
            assert data[offset:offset + n] == binary[paddr - base:paddr - base + n]
        if probe:
            assert base <= vaddr <= paddr < limit and vaddr + memory <= limit
        segments.append(dict(vaddr=hex(vaddr), paddr=hex(paddr), file_bytes=n, memory_bytes=memory))
    assert segments
    return dict(bytes=len(binary), sha256=sha(binary), crc32=crc(binary), elf_sha256=sha(data),
                base=f"0x{base:08X}", reset_vector=f"0x{reset:08X}", stack=f"0x{stack:08X}",
                load_segments=segments)


def build(src, baseline, out, args):
    flags = ["--target=arm-none-eabi", "-mcpu=cortex-m4", "-mthumb", "-mfloat-abi=soft",
             "-Os", "-ffreestanding", "-fno-builtin", "-ffunction-sections", "-fdata-sections",
             "-Wall", "-Wextra", "-Werror"]
    cpp = ["-std=c++17", "-nostdinc++", "-fno-exceptions", "-fno-rtti", "-fno-threadsafe-statics",
           "-fno-unwind-tables", "-fno-asynchronous-unwind-tables"]
    manifest = {"status": "OFFLINE_NOT_DEPLOYED", "revision": "H2-R1",
                "toolchain": execute([args.clang, "--version"], True).splitlines()[0],
                "source_sha256": {name: sha((root / name).read_bytes())
                                  for root, names in ((src, REVISION_FILES), (baseline, BASELINE_FILES))
                                  for name in names}}
    for probe, label in ((False, "Stage1-RAM2-H2-R1"), (True, "H2-R1-SRAM-Probe")):
        folder = out / ("probe" if probe else "stage1")
        folder.mkdir()
        if probe:
            sources = [baseline / "startup.S", src / "H2R1Probe.cpp"]
            base, limit = 0x20000000, 0x20010000
            layout = [f"-Wl,-T,{src/'h2r1_probe.ld'}"]
        else:
            sources = [baseline / name for name in ("startup.S", "Stage1BoardH2.c", "Stage0Policy.c")]
            sources.append(src / "Stage1LoaderH2R1.cpp")
            base, limit = 0x08060000, 0x0807ffe0
            layout = [f"-Wl,-T,{baseline/'image_h2.ld'}",
                      f"-Wl,--defsym,image_origin={base:#x},--defsym,image_capacity={limit-base:#x}"]
        objects = []
        for source in sources:
            obj = folder / (source.name + ".o")
            compiler, extra = (args.clangxx, cpp) if source.suffix == ".cpp" else (args.clang, [])
            execute([compiler, *flags, *extra, "-I", src, "-I", baseline, "-c", source, "-o", obj])
            objects.append(obj)
        elf = folder / (label + ".elf")
        target = folder / (label + (".ram.bin" if probe else ".bin"))
        execute([args.clangxx, *flags, "-nostdlib", "-fuse-ld=lld", *objects, *layout,
                 "-Wl,--gc-sections,-z,max-page-size=0x1000", f"-Wl,-Map,{folder/(label+'.map')}",
                 "-o", elf])
        execute([args.objcopy, "-O", "binary", elf, target])
        data = target.read_bytes()
        item = validate(elf, data, base, limit, probe)
        sym = execute([args.nm, "--defined-only", "-C", elf], True)
        (folder / (label + ".symbols.txt")).write_text(sym)
        if probe:
            assert not re.search(r"\b(flash_erase|flash_write|erase_ram|write_ram|flash_begin|hard_flash_ok)\b", sym)
            mailbox = re.search(r"^([0-9a-f]+)\s+[Bb]\s+h2r1_mailbox$", sym, re.M)
            assert mailbox and base <= int(mailbox[1], 16) < limit - 176
            item["mailbox"] = f"0x{int(mailbox[1],16):08X}"
            item["mailbox_words"] = 44
        else:
            for name in ("erase_ram", "write_ram", "flash_wait", "flash_end"):
                address = re.search(rf"^([0-9a-f]+)\s+[tT]\s+{name}$", sym, re.M)
                assert address and 0x20000000 <= int(address[1], 16) < 0x20018000
            stack, entry = struct.unpack_from("<II", data)
            body = struct.pack("<6I", 1, base, len(data), zlib.crc32(data), stack, entry)
            descriptor = struct.pack("<I", 0x31475453) + body + struct.pack("<I", zlib.crc32(body))
            reference = data.ljust(limit - base, b"\xff") + descriptor
            assert len(reference) == 131072
            (folder / "Stage1-Descriptor-H2-R1.bin").write_bytes(descriptor)
            (folder / "Stage1-Sector7-Reference-H2-R1.bin").write_bytes(reference)
            item.update(descriptor_sha256=sha(descriptor), descriptor_body_crc32=crc(body),
                        sector7_sha256=sha(reference), sector7_crc32=crc(reference))
        manifest["probe" if probe else "stage1"] = item
    (out / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    print(json.dumps(manifest, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--clang", default="clang")
    parser.add_argument("--clangxx", default="clang++")
    parser.add_argument("--objcopy", default="llvm-objcopy")
    parser.add_argument("--nm", default="llvm-nm")
    args = parser.parse_args()
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=False)
    build(HERE, args.baseline.resolve(), out, args)


if __name__ == "__main__":
    main()
