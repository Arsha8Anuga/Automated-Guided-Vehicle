#!/usr/bin/env python3
"""Siapkan irisan sektor dan periksa snapshot offline. Tidak mengakses debugger."""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import zlib

SIZE = 0x80000
SECTORS = (0, 0x4000, 0x8000, 0xC000, 0x10000, 0x20000, 0x40000, 0x60000, SIZE)
S7 = SECTORS[7]
DESCRIPTOR = SIZE - 32
BASE = 0x08000000


def read(path, size):
    data = Path(path).read_bytes()
    if len(data) != size:
        raise ValueError(f"{path}: panjang {len(data)} seharusnya {size}")
    return data


def hashes(data):
    return dict(bytes=len(data), sha256=hashlib.sha256(data).hexdigest(), crc32=f"{zlib.crc32(data):08X}")


def matched_pair(first, second):
    if Path(first).samefile(second):
        raise ValueError("Gunakan dua file hasil pembacaan SWD yang terpisah")
    data = read(first, SIZE)
    if data != read(second, SIZE):
        raise ValueError("Dua pembacaan berbeda")
    return data


def sector_report(data):
    return {str(s): hashes(data[SECTORS[s]:SECTORS[s+1]]) for s in range(8)}


def load_ref(path, expected_hash):
    ref = read(path, SIZE-S7)
    if hashes(ref)["sha256"] != expected_hash.lower():
        raise ValueError("SHA-256 referensi sektor 7 berbeda")
    capacity = len(ref)-32
    magic, version, base, n, image_crc, msp, pc, body_crc = struct.unpack_from("<8I", ref, capacity)
    if (magic, version, base) != (0x31475453, 1, BASE+S7) or not 514 <= n <= capacity:
        raise ValueError("Descriptor referensi tidak valid")
    if zlib.crc32(ref[-28:-4]) != body_crc or zlib.crc32(ref[:n]) != image_crc:
        raise ValueError("CRC referensi tidak valid")
    if (msp, pc) != struct.unpack_from("<II", ref) or not (
        0x20000000 < msp <= 0x20018000 and msp % 8 == 0 and pc & 1 and base+512 <= pc-1 <= base+n-2
    ):
        raise ValueError("Vektor referensi tidak valid")
    if any(x != 0xff for x in ref[n:capacity]):
        raise ValueError("Padding sektor 7 tidak valid")
    return ref, n


def expected_states(before, ref, length):
    erased = b"\xff" * (SIZE-S7)
    image = ref[:length] + erased[length:]
    body = image[:-28] + ref[-28:]
    return dict(blank=before[:S7]+erased, image=before[:S7]+image,
                body=before[:S7]+body, complete=before[:S7]+ref)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--baseline", required=True, type=Path)
    p.add_argument("--baseline-second", required=True, type=Path)
    p.add_argument("--baseline-sha", required=True)
    modes = p.add_subparsers(dest="mode", required=True)
    split = modes.add_parser("split")
    split.add_argument("--sector", required=True, choices=range(8), nargs="+", type=int)
    split.add_argument("--out", required=True, type=Path)
    for name in ("g1", "g2", "g3", "predict"):
        m = modes.add_parser(name)
        if name != "predict":
            m.add_argument("--after", required=True, type=Path)
            m.add_argument("--after-second", required=True, type=Path)
        if name == "g1":
            m.add_argument("--trial", required=True, type=Path)
            m.add_argument("--trial-second", required=True, type=Path)
            m.add_argument("--trial-sector-sha", required=True)
            m.add_argument("--sector", required=True, choices=range(8), type=int)
        if name in ("g3", "predict"):
            m.add_argument("--reference", required=True, type=Path)
            m.add_argument("--reference-sha", required=True)
        if name == "g3":
            m.add_argument("--phase", required=True, choices=("blank", "image", "body", "complete"))
    v = p.parse_args()
    before = matched_pair(v.baseline, v.baseline_second)
    prior = hashes(before)
    if prior["sha256"] != v.baseline_sha.lower() or before in (b"\xff"*SIZE, bytes(SIZE)):
        raise ValueError("Baseline berbeda dari SHA yang disetujui atau seragam")
    report = dict(byte_check="PASS", gate=v.mode, baseline=prior, sectors=sector_report(before))
    if v.mode == "split":
        v.out.mkdir(parents=True, exist_ok=False)
        for s in sorted(set(v.sector)):
            start, end = SECTORS[s:s+2]
            (v.out / f"sector-{s}-0x{BASE+start:08X}.bin").write_bytes(before[start:end])
    elif v.mode == "predict":
        ref, size = load_ref(v.reference, v.reference_sha)
        report["states"] = {phase: hashes(image) for phase, image in expected_states(before, ref, size).items()}
    else:
        after = matched_pair(v.after, v.after_second)
        expected = before
        if v.mode == "g1":
            trial = matched_pair(v.trial, v.trial_second)
            lo, hi = SECTORS[v.sector:v.sector+2]
            changed = trial[lo:hi]
            if (trial[:lo] != before[:lo] or trial[hi:] != before[hi:] or changed == before[lo:hi] or
                    changed in (b"\xff"*(hi-lo), bytes(hi-lo)) or
                    hashes(changed)["sha256"] != v.trial_sector_sha.lower()):
                raise ValueError("Sektor uji berbeda dari image yang disetujui atau perubahan keluar lingkup")
            report["trial_sector"] = v.sector
            report["trial"] = hashes(trial)
        if v.mode == "g3":
            ref, size = load_ref(v.reference, v.reference_sha)
            expected = expected_states(before, ref, size)[v.phase]
            report["phase"] = v.phase
        if after != expected:
            report.update(byte_check="FAIL", expected=hashes(expected), after=hashes(after),
                          mismatch_sectors=[s for s in range(8)
                                            if after[SECTORS[s]:SECTORS[s+1]] != expected[SECTORS[s]:SECTORS[s+1]]])
            print(json.dumps(report, indent=2))
            return 1
        report["after"] = hashes(after)
    print(json.dumps(report, indent=2))
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError) as error:
        raise SystemExit(str(error))
