#!/usr/bin/env python3
"""Kirim profil Wi-Fi dari Termux ke ESP32-S3 lewat USB serial."""

import argparse
import getpass
import json
import os
import secrets
import select
import sys
import tempfile
import time
from contextlib import contextmanager
from pathlib import Path

try:
    import fcntl
    import termios
    import tty
except ImportError:
    fcntl = None
    termios = None
    tty = None


RESULTS = {
    "ready": "ESP32 siap menerima konfigurasi Wi-Fi.",
    "locked": "Profil Wi-Fi sudah ada. Tahan BOOT tiga detik saat ESP32 menyala, lalu lepaskan.",
    "busy": "ESP32 sedang mencoba Wi-Fi. Tunggu percobaan saat ini selesai.",
    "connected": "ESP32 mendapat IP dari router dan telah menyimpan profil Wi-Fi.",
    "invalid": "ESP32 menolak format SSID atau sandi.",
    "connect_error": "ESP32 gagal memulai koneksi Wi-Fi.",
    "wifi_timeout": "ESP32 belum mendapat IP. Cek SSID, sandi, dan ketersediaan Wi-Fi 2,4 GHz.",
    "storage_error": "ESP32 gagal menyiapkan atau menyimpan profil Wi-Fi.",
}


@contextmanager
def serial_device_lock():
    if fcntl is None:
        yield
        return
    termux = sys.platform == "android" or "com.termux" in sys.base_prefix
    directory = Path(sys.base_prefix) / "tmp" if termux else Path(tempfile.gettempdir())
    fd = os.open(directory / "agv-firmware-update.lock", os.O_CREAT | os.O_RDONLY, 0o644)
    with os.fdopen(fd) as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise ValueError("Operasi serial AGV lain sedang menggunakan port USB.") from error
        yield


@contextmanager
def usb_serial(path):
    if termios is None or tty is None:
        raise OSError("Akses USB serial POSIX hanya didukung di Linux/Termux.")
    fd = os.open(path, os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK)
    try:
        old = termios.tcgetattr(fd)
        try:
            tty.setraw(fd)
            settings = termios.tcgetattr(fd)
            settings[2] |= termios.CLOCAL | termios.CREAD
            settings[2] &= ~termios.HUPCL
            settings[4] = settings[5] = termios.B115200
            termios.tcsetattr(fd, termios.TCSANOW, settings)
            yield fd
        finally:
            try:
                termios.tcsetattr(fd, termios.TCSANOW, old)
            except (OSError, termios.error):
                pass  # Port bisa hilang ketika ESP32 atau kabel terputus.
    finally:
        os.close(fd)


def exchange(fd, command, timeout, *, reply_tag="AGV_WIFI", allowed_results=RESULTS, **fields):
    request_id = secrets.token_hex(8)
    packet = json.dumps({"command": command, "id": request_id, **fields},
                        ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    # Awali dengan newline agar sisa frame dari sesi sebelumnya selesai diproses.
    pending = memoryview(b"\n" + packet + b"\n")
    deadline = time.monotonic() + timeout
    while pending:
        remaining = deadline - time.monotonic()
        if remaining <= 0 or not select.select([], [fd], [], remaining)[1]:
            raise TimeoutError("Port USB tidak siap ditulis.")
        try:
            pending = pending[os.write(fd, pending):]
        except BlockingIOError:
            continue

    reply_head = f"{reply_tag} {request_id} ".encode("ascii")
    buffer = b""
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0 or not select.select([fd], [], [], remaining)[0]:
            raise TimeoutError("Tidak ada balasan firmware lewat USB.")
        try:
            chunk = os.read(fd, 1024)
        except BlockingIOError:
            continue
        if not chunk:
            raise OSError("Koneksi USB terputus.")
        lines = (buffer + chunk).split(b"\n")
        buffer = lines.pop()[-768:]
        for line in lines:
            if line.startswith(reply_head):
                result = line[len(reply_head):].strip().decode("ascii")
                if allowed_results is not None and result not in allowed_results:
                    raise ValueError("Balasan firmware USB tidak dikenal.")
                return result


def probe(fd):
    for attempt in range(3):
        try:
            return exchange(fd, "status", timeout=2)
        except TimeoutError:
            if attempt == 2:
                raise


def validate(ssid, password):
    ssid_length = len(ssid.encode("utf-8"))
    password_length = len(password.encode("utf-8"))
    if not 1 <= ssid_length <= 32 or "\0" in ssid:
        raise ValueError("SSID harus 1–32 byte.")
    if (password_length and not 8 <= password_length <= 63) or "\0" in password:
        raise ValueError("Sandi WPA harus 8–63 byte. Untuk Wi-Fi terbuka, tekan Enter.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", default="/dev/ttyACM0", help="Port USB serial ESP32.")
    parser.add_argument("--probe", action="store_true", help="Cek status tanpa mengirim profil.")
    args = parser.parse_args()

    try:
        with serial_device_lock(), usb_serial(args.port) as fd:
            result = probe(fd)
            print(RESULTS[result], flush=True)
            if args.probe:
                return 0
            if result != "ready":
                return 1
            ssid = input("SSID Wi-Fi router: ")
            password = getpass.getpass("Sandi Wi-Fi: ")
            validate(ssid, password)
            print("Menunggu ESP32 mendapat IP dari router ...", flush=True)
            result = exchange(fd, "wifi", timeout=35, ssid=ssid, password=password)
            print(RESULTS[result])
            return 0 if result == "connected" else 1
    except PermissionError:
        print(f"Akses {args.port} ditolak. Jalankan dengan sudo di Termux.", file=sys.stderr)
    except (OSError, ValueError, EOFError, *((termios.error,) if termios is not None else ())) as error:
        print(f"Setup USB gagal: {error}", file=sys.stderr)
    except KeyboardInterrupt:
        return 130
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
