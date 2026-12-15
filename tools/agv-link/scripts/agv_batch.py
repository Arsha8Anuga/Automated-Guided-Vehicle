#!/usr/bin/env python3
"""Prepare an AGV release on the laptop and run it from the phone."""

import argparse
import hashlib
import json
import subprocess
import sys
import tempfile
import time
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from types import SimpleNamespace


TARGET_ORDER = ("esp32s3", "stm32f103", "stm32f401")
INDEX = "release.json"
LIMIT = 40 * 1024 * 1024


def stages(document):
    entries = document.get("stages") if isinstance(document, dict) else None
    if not isinstance(entries, list) or not 1 <= len(entries) <= len(TARGET_ORDER):
        raise ValueError("Rilis harus berisi satu sampai tiga target.")

    by_target = {}
    for entry in entries:
        target = entry.get("target") if isinstance(entry, dict) else None
        if target not in TARGET_ORDER or target in by_target:
            raise ValueError(f"Target tidak dikenal atau berulang ({target}).")
        files = entry.get("files")
        if not isinstance(files, list) or not 1 <= len(files) <= 16:
            raise ValueError(f"Daftar file {target} harus berisi satu sampai 16 file.")
        by_target[target] = files
    return [(target, by_target[target]) for target in TARGET_ORDER if target in by_target]


def offset(item, target):
    value = item.get("offset", "0x08000000" if target != "esp32s3" else None)
    value = int(value, 0) if isinstance(value, str) else value
    if type(value) is not int or not 0 <= value <= 0xFFFFFFFF:
        raise ValueError(f"Offset tidak valid untuk {target}.")
    return value


def prepare(spec, output, upload=None, identity=None):
    parent = spec.resolve().parent
    entries = stages(json.loads(spec.read_text(encoding="utf-8")))
    output = output.resolve()
    if output.suffix.lower() != ".zip":
        raise ValueError("Tentukan nama paket dengan ekstensi .zip.")
    with tempfile.TemporaryDirectory(prefix="agv-pack-", dir=output.parent) as temporary:
        staging = Path(temporary) / "release.zip"
        manifest = {"version": 1, "stages": []}
        total = 0
        with zipfile.ZipFile(staging, "w", compression=zipfile.ZIP_DEFLATED) as archive:
            for target, files in entries:
                bundle = {"target": target, "files": []}
                for index, item in enumerate(files):
                    if not isinstance(item, dict) or not isinstance(item.get("path"), str):
                        raise ValueError(f"Isi path .bin untuk {target}.")
                    relative = Path(item["path"])
                    source = (parent / relative).resolve()
                    if relative.is_absolute() or not source.is_relative_to(parent) or source.suffix.lower() != ".bin":
                        raise ValueError("File .bin harus berada di dalam folder spesifikasi.")
                    if not 0 < source.stat().st_size <= LIMIT - total:
                        raise ValueError("File kosong atau ukuran paket melebihi 40 MiB.")
                    data = source.read_bytes()
                    total += len(data)
                    if not data or total > LIMIT:
                        raise ValueError("File kosong atau ukuran paket melebihi 40 MiB.")
                    member = f"images/{target}/{index}.bin"
                    archive.writestr(member, data)
                    bundle["files"].append({
                        "path": member, "offset": offset(item, target),
                        "sha256": hashlib.sha256(data).hexdigest(),
                    })
                manifest["stages"].append(bundle)
            archive.writestr(INDEX, json.dumps(manifest, indent=2) + "\n")
        staging.replace(output)
    print(f"Paket siap di {output}", flush=True)
    if upload:
        command = ["scp", "-P", "8022", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes"]
        if identity:
            command.extend(["-i", str(identity.resolve())])
        subprocess.run([*command, "--", f"./{output.name}", upload], cwd=output.parent, check=True)
        print(f"Paket terkirim ke {upload}.", flush=True)


def load_release(package, *, allow_boot_region=False):
    from agv_flash import esp_flash_arguments, stm32_image

    ready = []
    with zipfile.ZipFile(package) as archive:
        members = archive.infolist()
        if len(members) > 49 or len({item.filename for item in members}) != len(members):
            raise ValueError("Daftar file ZIP berulang atau melebihi batas.")
        if sum(item.file_size for item in members) > LIMIT + 65536:
            raise ValueError("Isi ZIP melebihi batas ukuran paket.")
        if archive.getinfo(INDEX).file_size > 65536:
            raise ValueError("Manifest terlalu besar.")
        manifest = json.loads(archive.read(INDEX))
        entries = stages(manifest)
        if manifest.get("version") != 1:
            raise ValueError("Versi manifest tidak didukung.")

        used = {INDEX}
        for target, files in entries:
            artifacts = []
            for index, item in enumerate(files):
                member = f"images/{target}/{index}.bin"
                if not isinstance(item, dict) or item.get("path") != member:
                    raise ValueError(f"Path tidak sesuai dengan target {target}.")
                data = archive.read(member)
                if not data or hashlib.sha256(data).hexdigest() != item.get("sha256"):
                    raise ValueError(f"SHA-256 gagal untuk {member}.")
                artifacts.append((offset(item, target), Path(member), data))
                used.add(member)
            if target == "esp32s3":
                esp_flash_arguments(artifacts, allow_boot_region=allow_boot_region)
            else:
                stm32_image(target, artifacts)
            ready.append((target, artifacts))

        if used != {info.filename for info in members}:
            raise ValueError("ZIP berisi file yang tidak tercantum dalam manifest.")
    return ready


def runtime_counter(port, target):
    from agv_flash import gateway, usb_serial

    with usb_serial(port) as serial:
        reply = gateway(serial, "fw_runtime", target=target)
    label, _, count = reply.partition(":")
    if label != "count" or not count.isdecimal():
        raise ValueError(f"Bridge belum mendukung pemeriksaan telemetri {target} ({reply}).")
    return int(count)


def wait_gateway(port, timeout):
    from agv_flash import require_gateway, usb_serial

    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            with usb_serial(port) as serial:
                require_gateway(serial)
            return
        except (OSError, ValueError):
            time.sleep(0.25)
    raise TimeoutError(f"Bridge ESP32 tidak kembali merespons lewat {port}.")


def wait_telemetry(port, target, timeout):
    initial = runtime_counter(port, target)
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        time.sleep(0.25)
        if runtime_counter(port, target) != initial:
            return
    raise TimeoutError(f"Firmware {target} telah ditulis, tetapi telemetri baru belum terlihat.")


def run_batch(args):
    from agv_flash import run_esp32, run_stm32, serial_update_lock

    allow_boot = getattr(args, "allow_boot_region", False)
    skipped = set(getattr(args, "skip", None) or ())
    release = load_release(args.package, allow_boot_region=allow_boot)
    summary = " -> ".join(
        f"{target}(skip)" if target in skipped else target for target, _ in release
    )
    print("Manifest dan semua SHA-256 valid. Urutan " + summary, flush=True)
    if args.check:
        return
    if not 2 <= args.boot_timeout <= 180:
        raise ValueError("--boot-timeout harus antara 2 sampai 180 detik.")
    with serial_update_lock():
        if not Path(args.port).exists():
            raise FileNotFoundError(f"Port {args.port} belum tersedia.")
        args.log_dir.mkdir(parents=True, exist_ok=True)
        stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S-%fZ")
        path = args.log_dir / f"agv-flash-{stamp}.jsonl"
        with path.open("x", encoding="utf-8") as log:
            def record(event, **fields):
                entry = {"time": datetime.now(timezone.utc).isoformat(), "event": event, **fields}
                print(json.dumps(entry, ensure_ascii=False), file=log, flush=True)

            print(f"Log batch di {path}", flush=True)
            record("batch_started", package=args.package.name, targets=[target for target, _ in release],
                   skipped=sorted(skipped))
            for target, artifacts in release:
                if target in skipped:
                    record("target_skipped", target=target, reason="skipped_by_flag")
                    print(f"Melewati target {target} (--skip).", flush=True)
                    continue
                stage = SimpleNamespace(
                    target=target, manual_boot=False, port=args.port, allow_boot_region=allow_boot,
                )
                record("target_started", target=target)
                try:
                    if target == "esp32s3":
                        run_esp32(stage, artifacts)
                        record("flash_verified", target=target)
                        wait_gateway(stage.port, args.boot_timeout)
                    else:
                        runtime_counter(stage.port, target)
                        run_stm32(stage, artifacts)
                        record("flash_verified", target=target)
                        wait_telemetry(stage.port, target, args.boot_timeout)
                except (OSError, ValueError, subprocess.CalledProcessError, KeyboardInterrupt) as error:
                    record("target_failed", target=target, detail=str(error) or type(error).__name__)
                    print(f"Batch berhenti pada {target}.", file=sys.stderr, flush=True)
                    raise
                record("target_ready", target=target)
            record("batch_ready")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    pack = commands.add_parser("prepare", help="Buat paket ZIP dan SHA-256 di laptop.")
    pack.add_argument("spec", type=Path)
    pack.add_argument("output", type=Path)
    pack.add_argument("--upload", metavar="USER@IP:PATH", help="Kirim paket lewat SCP port 8022.")
    pack.add_argument("--identity", type=Path, help="Private key SSH lokal untuk upload.")
    batch = commands.add_parser("run", help="Validasi atau jalankan paket dari Termux.")
    batch.add_argument("package", type=Path)
    batch.add_argument("--port", default="/dev/ttyACM0")
    batch.add_argument("--boot-timeout", type=float, default=25)
    batch.add_argument("--log-dir", type=Path, default=Path("agv-flash-logs"))
    batch.add_argument("--check", "--dry-run", dest="check", action="store_true",
                       help="Validasi paket tanpa membuka USB.")
    batch.add_argument("--skip", action="append", choices=TARGET_ORDER, default=[],
                       help="Lewati target tertentu (misal --skip stm32f401 saat TX belum terisolasi).")
    batch.add_argument("--allow-boot-region", action="store_true",
                       help="Izinkan offset ESP32 di luar ota_0/ota_1.")
    args = parser.parse_args()
    try:
        if args.action == "prepare":
            prepare(args.spec, args.output, args.upload, args.identity)
        else:
            run_batch(args)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        print(f"Paket AGV gagal. {error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
