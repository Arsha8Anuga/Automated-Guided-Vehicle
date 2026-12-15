#!/usr/bin/env python3
"""Server LAN untuk uji komunikasi AGV. Python 3.10+ standard library."""
import argparse
import hmac
import json
import os
import re
import sys
import threading
import time
import uuid
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from manual_drive import DriveError, ManualDrive

MAX_BODY = 8192
OFFLINE_S = 5
COMMAND_TTL_S = 15
MAX_PENDING = 8
BOOT_ID = re.compile(r"[0-9a-f]{16,32}")
DEVICE_ACTIONS = {
    "esp32": ("PING", "SNAPSHOT", "RGB_TEST"),
    "hp": ("PING", "SNAPSHOT", "SOUND_TEST"),
    "sim-esp32": ("PING", "SNAPSHOT", "RGB_TEST"),
    "sim-hp": ("PING", "SNAPSHOT", "SOUND_TEST"),
}
GATEWAY_PHONES = {"esp32": "hp", "sim-esp32": "sim-hp"}
PHONE_ONLINE_HEADER = "X-AGV-Phone-Online"
DASHBOARD = Path(__file__).with_name("dashboard.html")


class ApiError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


class Bench:
    def __init__(self, clock=time.monotonic):
        self.clock = clock
        self.lock = threading.Lock()
        self.devices = {}
        self.commands = deque()

    def expire(self, now):
        for command in self.commands:
            if command["state"] in ("queued", "sent") and now >= command["deadline"]:
                command["state"] = "expired"
        while len(self.commands) > 80:
            if self.commands[0]["state"] in ("queued", "sent"):
                break
            self.commands.popleft()

    def sync(self, device_id, body):
        boot = body.get("boot")
        telemetry = body.get("telemetry")
        ack = body.get("ack")
        if not isinstance(boot, str) or not BOOT_ID.fullmatch(boot):
            raise ApiError(400, "boot harus 16–32 digit heksadesimal kecil.")
        if not isinstance(telemetry, dict):
            raise ApiError(400, "telemetry harus berupa objek JSON.")
        if ack is not None and (
            not isinstance(ack, dict)
            or not isinstance(ack.get("id"), str)
            or ack.get("status") not in ("ok", "error")
            or not isinstance(ack.get("detail"), str)
            or len(ack["detail"]) > 160
        ):
            raise ApiError(400, "Format ACK salah.")

        with self.lock:
            now = self.clock()
            self.expire(now)
            previous = self.devices.get(device_id)
            if previous and previous["boot"] != boot:
                for command in self.commands:
                    if command["device"] == device_id and command["state"] in ("queued", "sent"):
                        command["state"] = "cancelled"
                        command["detail"] = "Perangkat memulai sesi baru."
            self.devices[device_id] = {
                "boot": boot,
                "last_seen": now,
                "samples": 1 if not previous or previous["boot"] != boot else previous["samples"] + 1,
                "telemetry": telemetry,
                "peer": body.get("_peer"),
            }

            if ack:
                for command in self.commands:
                    if (
                        command["id"] == ack["id"]
                        and command["device"] == device_id
                        and command["boot"] == boot
                        and command["state"] == "sent"
                    ):
                        command["state"] = "ack_ok" if ack["status"] == "ok" else "ack_error"
                        command["detail"] = ack["detail"]
                        command["rtt_ms"] = round((now - command["created"]) * 1000)
                        if command["name"] == "SNAPSHOT" and ack["status"] == "ok":
                            command["snapshot"] = telemetry
                        break

            for command in self.commands:
                if command["device"] == device_id and command["state"] in ("queued", "sent"):
                    command["state"] = "sent"
                    return command["id"] + " " + command["name"] + "\n"
            return "\n"

    def enqueue(self, body):
        device_id, action = body.get("device"), body.get("name")
        if not isinstance(device_id, str) or device_id not in DEVICE_ACTIONS:
            raise ApiError(400, "Target tidak dikenal.")
        if action not in DEVICE_ACTIONS[device_id]:
            raise ApiError(400, "Perintah tidak tersedia untuk target ini.")
        with self.lock:
            now = self.clock()
            self.expire(now)
            device = self.devices.get(device_id)
            if not self.device_is_online(device, now):
                raise ApiError(409, "Perangkat offline.")
            pending = sum(
                c["device"] == device_id and c["state"] in ("queued", "sent")
                for c in self.commands
            )
            if pending >= MAX_PENDING:
                raise ApiError(429, "Antrean perangkat penuh.")
            cmd_id = uuid.uuid4().hex[:16]
            self.commands.append({
                "id": cmd_id, "device": device_id, "name": action,
                "boot": device["boot"], "state": "queued", "detail": "",
                "created": now, "deadline": now + COMMAND_TTL_S,
            })
            return {"id": cmd_id, "state": "queued"}

    @staticmethod
    def device_is_online(device, now):
        return device is not None and now - device["last_seen"] < OFFLINE_S

    def phone_online(self, gateway_id):
        phone_id = GATEWAY_PHONES.get(gateway_id)
        if phone_id is None:
            return None
        with self.lock:
            return self.device_is_online(self.devices.get(phone_id), self.clock())

    def state(self):
        with self.lock:
            now = self.clock()
            self.expire(now)
            devices = {}
            for device_id, actions in DEVICE_ACTIONS.items():
                device = self.devices.get(device_id)
                age = None if device is None else now - device["last_seen"]
                devices[device_id] = {
                    "online": self.device_is_online(device, now),
                    "age_s": None if age is None else round(age, 2),
                    "samples": device["samples"] if device else 0,
                    "telemetry": device["telemetry"] if device else {},
                    "peer": device["peer"] if device else None,
                    "actions": actions,
                    "sim": device_id.startswith("sim-"),
                }
            commands = []
            for cmd in list(self.commands)[-60:][::-1]:
                entry = {
                    key: cmd[key]
                    for key in ("id", "device", "name", "state", "detail", "rtt_ms", "snapshot")
                    if key in cmd
                }
                entry["age_s"] = round(now - cmd["created"], 1)
                commands.append(entry)
            return {"devices": devices, "commands": commands}


def reject_constant(value):
    raise ValueError(f"Konstanta JSON tidak valid: {value}")


class Handler(BaseHTTPRequestHandler):
    server_version = "AGVBench/1"

    def setup(self):
        super().setup()
        self.connection.settimeout(5)

    def log_message(self, fmt, *args):
        if self.server.verbose:
            super().log_message(fmt, *args)

    def reply(self, status, body, content_type, phone_online=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        if phone_online is not None:
            self.send_header(PHONE_ONLINE_HEADER, "1" if phone_online else "0")
        self.send_header("Content-Security-Policy",
                         "default-src 'self'; script-src 'self' 'unsafe-inline'; "
                         "style-src 'self' 'unsafe-inline'; frame-ancestors 'none'")
        self.end_headers()
        self.wfile.write(body)

    def json_reply(self, status, body):
        encoded = json.dumps(body, ensure_ascii=True, separators=(",", ":"), allow_nan=False)
        self.reply(status, encoded.encode("utf-8"), "application/json; charset=utf-8")

    def authorize(self, expected_token):
        supplied = self.headers.get("Authorization", "")
        if not hmac.compare_digest(supplied.encode("utf-8"), expected_token):
            raise ApiError(401, "Token akses salah atau belum diisi.")

    def read_body(self):
        if self.headers.get_content_type() != "application/json":
            raise ApiError(415, "Gunakan Content-Type application/json.")
        try:
            size = int(self.headers.get("Content-Length", ""))
        except ValueError as error:
            raise ApiError(411, "Content-Length diperlukan.") from error
        if not 1 <= size <= MAX_BODY:
            raise ApiError(413, "Payload di luar batas 1–8192 byte.")
        try:
            body = json.loads(self.rfile.read(size), parse_constant=reject_constant)
            # Tangkap angka yang overflow menjadi infinity, misalnya 1e999.
            json.dumps(body, allow_nan=False)
        except (ValueError, RecursionError) as error:
            raise ApiError(400, "JSON tidak valid.") from error
        if not isinstance(body, dict):
            raise ApiError(400, "Payload harus berupa objek JSON.")
        return body

    def do_GET(self):
        try:
            if self.path == "/":
                self.reply(200, self.server.dashboard, "text/html; charset=utf-8")
            elif self.path == "/api/health":
                self.json_reply(200, {"ok": True})
            elif self.path == "/api/state":
                self.authorize(self.server.admin_auth)
                self.json_reply(200, {**self.server.bench.state(), "drive": self.server.drive.state()})
            else:
                raise ApiError(404, "Rute tidak ditemukan.")
        except ApiError as error:
            self.json_reply(error.code, {"error": str(error)})

    def do_POST(self):
        try:
            if self.path == "/api/command":
                self.authorize(self.server.admin_auth)
                self.json_reply(202, self.server.bench.enqueue(self.read_body()))
                return
            if self.path in ("/api/drive/arm", "/api/drive"):
                self.authorize(self.server.admin_auth)
                body = self.read_body()
                if self.path == "/api/drive/arm":
                    result = self.server.drive.arm()
                else:
                    result = self.server.drive.control(body)
                self.json_reply(200, result)
                return
            if self.path == "/api/device/hp/drive":
                self.authorize(self.server.device_auth["hp"])
                direction = self.server.drive.relay(self.read_body()) + "\n"
                self.reply(200, direction.encode("ascii"), "text/plain; charset=utf-8")
                return
            device = re.fullmatch(r"/api/device/([a-z0-9-]+)/sync", self.path)
            if device and device[1] in DEVICE_ACTIONS:
                self.authorize(self.server.device_auth[device[1]])
                body = self.read_body()
                body["_peer"] = self.client_address[0]
                command = self.server.bench.sync(device[1], body)
                self.reply(200, command.encode("ascii"), "text/plain; charset=utf-8",
                           phone_online=self.server.bench.phone_online(device[1]))
                return
            raise ApiError(404, "Rute tidak ditemukan.")
        except (ApiError, DriveError) as error:
            if error.code == 401:
                # Winsock bisa menutup koneksi sebelum balasan dibaca jika body masih tertinggal.
                size = self.headers.get("Content-Length", "")
                if re.fullmatch(r"[0-9]{1,4}", size) and 0 < int(size) <= MAX_BODY:
                    self.rfile.read(int(size))
            self.json_reply(error.code, {"error": str(error)})


def create_server(host, port, admin_token, esp_token, phone_token, verbose=False):
    server = ThreadingHTTPServer((host, port), Handler)
    server.dashboard = DASHBOARD.read_bytes()
    server.bench = Bench()
    server.drive = ManualDrive()
    server.admin_auth = ("Bearer " + admin_token).encode("utf-8")
    server.device_auth = {
        device_id: ("Bearer " + token).encode("utf-8")
        for device_id, token in {
            "esp32": esp_token, "hp": phone_token,
            "sim-esp32": esp_token, "sim-hp": phone_token,
        }.items()
    }
    server.verbose = verbose
    return server


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", default=8080, type=int)
    parser.add_argument("--verbose", action="store_true")
    args = parser.parse_args()
    variables = ("AGV_ADMIN_TOKEN", "AGV_ESP_TOKEN", "AGV_HP_TOKEN")
    tokens = [os.environ.get(name, "") for name in variables]
    if any(not re.fullmatch(r"[!-~]{16,96}", token) for token in tokens) or len(set(tokens)) != 3:
        sys.exit("Isi AGV_ADMIN_TOKEN, AGV_ESP_TOKEN dan AGV_HP_TOKEN dengan tiga token ASCII unik "
                 "sepanjang 16–96 karakter, tanpa spasi.")
    with create_server(args.host, args.port, *tokens, verbose=args.verbose) as server:
        address = "<IP-LAN-LAPTOP>" if args.host == "0.0.0.0" else args.host
        print(f"Dashboard http://{address}:{server.server_port}/", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
