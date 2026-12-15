#!/usr/bin/env python3
"""Agen HP Galaxy A33 dan emulator perangkat untuk server uji AGV."""
import argparse
import json
import os
import shutil
import subprocess
import threading
import time
import uuid
from urllib.request import Request, urlopen
from urllib.error import HTTPError, URLError

from manual_drive import KEY_FORMAT, run_relay


class Phone:
    def __init__(self, use_api, sound):
        self.data = {}
        self.sound = sound
        if use_api:
            if not shutil.which("termux-battery-status"):
                print("Paket termux-api belum tersedia. Heartbeat HP tetap aktif.", flush=True)
            threading.Thread(target=self.sample_android, daemon=True).start()

    @staticmethod
    def termux_json(args):
        if not shutil.which(args[0]):
            return None
        try:
            proc = subprocess.run(args, capture_output=True, text=True, timeout=2.5, check=True)
            value = json.loads(proc.stdout)
        except (OSError, ValueError, subprocess.SubprocessError):
            return None
        return value if isinstance(value, dict) and "error" not in value else None

    def sample_android(self):
        while True:
            battery = self.termux_json(["termux-battery-status"])
            sensors = self.termux_json(
                ["termux-sensor", "-n", "1", "-s", "accelerometer,magnetometer,gyroscope"]
            )
            readings = {}
            for name, sample in (sensors or {}).items():
                if isinstance(sample, dict) and isinstance(sample.get("values"), list):
                    readings[name] = sample["values"]
            self.data = {
                "battery_pct": (battery or {}).get("percentage"),
                "battery_c": (battery or {}).get("temperature"),
                "android_sensors": readings or None,
            }
            time.sleep(3)

    def telemetry(self):
        return {"uptime_s": round(time.monotonic() - STARTED, 1), **self.data}

    def play_sound(self):
        if not self.sound or not shutil.which("termux-tts-speak"):
            return "error", "Aktifkan --sound dan pasang Termux:API serta paket termux-api."
        try:
            subprocess.run(
                ["termux-tts-speak", "Uji komunikasi A G V"],
                capture_output=True, timeout=4, check=True,
            )
        except (OSError, subprocess.SubprocessError):
            return "error", "Termux TTS gagal atau melewati batas waktu."
        return "ok", "Permintaan TTS diterima Android. Konfirmasi suara secara fisik."


def simulated_esp(phone_online):
    tick = int(time.monotonic() - STARTED)
    return {
        "uptime_s": tick, "rssi_dbm": -48, "ssid": "Wi-Fi Lab (simulasi)",
        "rgb_status": "ready" if phone_online else "phone", "rgb_task_ok": True,
        "f401": {
            "age_ms": 75, "valid_frames": 2 * (tick + 1), "bad_frames": 0,
            "data": {"seq": 2 * tick, "ir_raw": [500, 620, 780, 2800 + tick % 25, 2720, 710, 630, 560],
                     "bumper_ok": True, "bumper_tap1_raw": False, "bumper_tap2_raw": False,
                     "estop_active": True, "charger_present": False, "dip8_on": False,
                     "tof_mm": [352, 410 + tick % 12, 389], "rfid_uid": None,
                     "imu_accel_raw": [20, -35, 16400], "imu_gyro_raw": [8, 3, -2],
                     "battery_v": 13.16, "battery_ma": 290.5,
                     "ina3221_0x41_v": [5.0, 3.3, 6.1], "ina3221_0x42_v": [5.1, 3.3, 4.0],
                     "enc_l_a_edges": 0, "enc_r_a_edges": 0},
        },
        "f103": {
            "age_ms": 130, "valid_frames": 2 * (tick + 1), "bad_frames": 0,
            "data": {"seq": 2 * tick, "ntc_raw": [2048, 1820],
                     "mux_raw": [2400, 0, 1820, 1550, 300, 2890, 1634, 1802, 982, 1962, 2921, 3850, 0, 0, 0, 1220],
                     "ultrasonic_mm": 322, "load_raw": 26300 + tick % 5},
        },
    }


def simulated_phone():
    return {"uptime_s": round(time.monotonic() - STARTED, 1), "battery_pct": 78,
            "battery_c": 33.4, "android_sensors": {"Magnetometer": [12.1, 31.5, -7.4]}}


def sync(base_url, token, device, boot, telemetry, ack):
    payload = json.dumps({"boot": boot, "telemetry": telemetry, "ack": ack}, allow_nan=False)
    request = Request(
        base_url.rstrip("/") + f"/api/device/{device}/sync",
        data=payload.encode(),
        headers={"Authorization": "Bearer " + token, "Content-Type": "application/json"},
    )
    with urlopen(request, timeout=3) as response:
        line = response.read(128).decode("ascii").strip()
        phone_online = response.headers.get("X-AGV-Phone-Online") == "1"
    return (line.split() if line else None), phone_online


def run(args, token):
    phone = Phone(args.android_sensors, args.sound) if args.device == "hp" else None
    phone_online = False
    sources = {"hp": phone.telemetry if phone else None,
               "sim-esp32": lambda: simulated_esp(phone_online), "sim-hp": simulated_phone}
    boot = uuid.uuid4().hex
    ack = None
    last_result = None
    connected = False
    print(f"Agen {args.device} memakai {args.url}", flush=True)
    while True:
        phase_started = time.monotonic()
        try:
            incoming, phone_online = sync(
                args.url, token, args.device, boot, sources[args.device](), ack
            )
            if not connected:
                print("Terhubung ke server.", flush=True)
                connected = True
            ack = None
            if incoming and len(incoming) == 2:
                command_id, action = incoming
                if last_result and last_result["id"] == command_id:
                    ack = last_result
                else:
                    if action == "PING":
                        status, detail = "ok", "PONG"
                    elif action == "SNAPSHOT":
                        status, detail = "ok", "Telemetri saat ACK tersimpan di log."
                    elif action == "RGB_TEST" and args.device == "sim-esp32":
                        status, detail = "ok", "SIMULASI urutan merah–hijau–biru."
                    elif action == "SOUND_TEST" and phone:
                        status, detail = phone.play_sound()
                    elif action == "SOUND_TEST" and args.device == "sim-hp":
                        status, detail = "ok", "SIMULASI perintah suara."
                    else:
                        status, detail = "error", "Perintah tidak didukung."
                    ack = last_result = {"id": command_id, "status": status, "detail": detail}
                    print(f"{action} [{command_id}] {status} - {detail}", flush=True)
        except HTTPError as error:
            print(f"Server merespons HTTP {error.code}.", flush=True)
            connected = False
            if error.code == 401:
                raise SystemExit("Periksa token perangkat.") from error
        except (URLError, OSError, UnicodeError, ValueError) as error:
            print(f"Sinkronisasi tertunda: {error}", flush=True)
            connected = False
        time.sleep(max(0.1, args.interval - (time.monotonic() - phase_started)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("device", choices=("hp", "sim-hp", "sim-esp32"))
    parser.add_argument("--url", default="http://127.0.0.1:8080")
    parser.add_argument("--interval", type=float, default=1.0)
    parser.add_argument("--android-sensors", action="store_true")
    parser.add_argument("--sound", action="store_true")
    parser.add_argument("--drive-esp", help="Alamat IPv4 ESP32 fisik untuk meneruskan kendali WASD.")
    args = parser.parse_args()
    if not 0.25 <= args.interval <= 3:
        parser.error("--interval harus antara 0,25 dan 3 detik.")
    variable = "AGV_ESP_TOKEN" if args.device == "sim-esp32" else "AGV_HP_TOKEN"
    token = os.environ.get(variable)
    if not token:
        parser.error(f"Isi {variable} sesuai pengaturan server.")
    if args.drive_esp:
        key = os.environ.get("AGV_DRIVE_KEY", "")
        if args.device != "hp" or not KEY_FORMAT.fullmatch(key):
            parser.error("--drive-esp memerlukan mode hp dan AGV_DRIVE_KEY 64 digit hex kecil.")
        threading.Thread(target=run_relay, args=(args.url, token, args.drive_esp, key.encode("ascii")),
                         daemon=True).start()
    try:
        run(args, token)
    except KeyboardInterrupt:
        pass


STARTED = time.monotonic()

if __name__ == "__main__":
    main()
