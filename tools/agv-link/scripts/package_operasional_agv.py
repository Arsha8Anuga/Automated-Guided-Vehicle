#!/usr/bin/env python3
"""Kemas kandidat operasional dari hasil build yang identitasnya sudah diverifikasi."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import struct
import zipfile


def package(root: Path, manifest_path: Path, output: Path) -> None:
    root = root.resolve()
    manifest_data = manifest_path.read_bytes()
    manifest = json.loads(manifest_data)
    buffer = io.BytesIO()
    checksums = []
    with zipfile.ZipFile(buffer, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("manifest.json", manifest_data)
        checksums.append(f"{hashlib.sha256(manifest_data).hexdigest()}  manifest.json")
        for item in manifest["files"]:
            path = (root / item["path"]).resolve()
            path.relative_to(root)
            data = path.read_bytes()
            digest = hashlib.sha256(data).hexdigest()
            if digest != item["sha256"] or len(data) != item["bytes"]:
                raise ValueError(f"Ukuran atau SHA-256 berbeda: {item['path']}")
            target = item.get("image_for")
            if target:
                build = manifest["targets"][target]
                stack, reset = struct.unpack_from("<II", data)
                origin = int(build["app_address"], 0)
                end = int(build["flash_end_exclusive"], 0)
                if (origin + len(data) > end or int(build["stack_pointer"], 0) != stack
                        or int(build["reset_vector"], 0) != reset
                        or not reset & 1 or not origin + 8 <= (reset & ~1) < origin + len(data)):
                    raise ValueError(f"Vektor atau batas slot tidak cocok: {item['path']}")
            archive.writestr(item["archive"], data)
            checksums.append(f"{digest}  {item['archive']}")
        archive.writestr("SHA256SUMS.txt", "\n".join(checksums) + "\n")
    with output.open("xb") as file:
        file.write(buffer.getbuffer())


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--manifest", type=Path, default=Path(__file__).with_name("AGV-Operasional-Diag-R1-manifest.json"))
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        package(args.root, args.manifest, args.output)
    except (ValueError, OSError, KeyError, struct.error) as exc:
        parser.exit(1, f"Gagal mengemas: {exc}\n")
    print(args.output)


if __name__ == "__main__":
    main()
