"""Sesi kendali manual dasbor dan relay Galaxy A33 untuk uji meja."""

import hashlib
import hmac
import json
import re
import secrets
import socket
import threading
import time
from urllib.request import Request, urlopen

HOLD_S = 0.24
ARM_S = 45
RELAY_STALE_S = 0.65
DRIVE_PORT = 4017
POLL_S = 0.07
TICKET_S = 0.15
KEY_FORMAT = re.compile(r"[0-9a-f]{64}")
DIRECTIONS = ("W", "A", "S", "D", "0")
ESP_STATES = ("READY", "MOVING", "INTERLOCK", "LINE", "RELEASE", "WAIT_UART", "WAIT_F103", "WAIT_ESP")
ESP_REPLY = re.compile(rb"R ([0-9a-f]{16}) ([0-9a-f]{16}) ([A-Z_0-9]+)")


class DriveError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


class ManualDrive:
    def __init__(self, clock=time.monotonic):
        self.clock = clock
        self.lock = threading.Lock()
        self.session = None
        self.sequence = 0
        self.deadline = 0.0
        self.arm_until = 0.0
        self.neutral_until = 0.0
        self.direction = "0"
        self.relay_at = None
        self.relay_boot = None
        self.relay_status = "WAIT_HP"

    def status(self, now):
        if self.relay_at is None or now - self.relay_at >= RELAY_STALE_S:
            return "WAIT_HP"
        return self.relay_status

    def stop(self, now, disarm=False):
        if self.direction != "0":
            self.neutral_until = now + 0.14
        self.direction = "0"
        if disarm:
            self.session = None

    def expire(self, now):
        if self.session and (now >= self.arm_until
                             or self.status(now) not in ("READY", "MOVING", "RELEASE")
                             or (self.direction != "0" and now >= self.deadline)):
            self.stop(now, disarm=True)

    def state(self):
        with self.lock:
            now = self.clock()
            self.expire(now)
            return {"status": self.status(now), "armed": self.session is not None}

    def arm(self):
        with self.lock:
            now = self.clock()
            self.expire(now)
            if self.session:
                raise DriveError(409, "Kendali masih dipegang sesi dashboard lain.")
            if self.status(now) != "READY":
                raise DriveError(409, "Jalur kendali atau interlock F401 belum siap.")
            self.session = secrets.token_hex(16)
            self.sequence = 0
            self.arm_until = now + ARM_S
            return {"session": self.session}

    def control(self, body):
        session, sequence, direction = body.get("session"), body.get("sequence"), body.get("direction")
        disarm = body.get("disarm", False)
        if (not isinstance(session, str) or type(sequence) is not int
                or not 0 < sequence <= 2**31 - 1 or direction not in DIRECTIONS
                or type(disarm) is not bool or (disarm and direction != "0")):
            raise DriveError(400, "Format perintah kendali tidak valid.")
        with self.lock:
            now = self.clock()
            self.expire(now)
            if self.session is None or session != self.session:
                raise DriveError(409, "Sesi kendali berakhir. Aktifkan kembali.")
            if sequence <= self.sequence:
                raise DriveError(409, "Perintah kendali sudah kedaluwarsa.")
            self.sequence = sequence
            if direction == "0":
                self.stop(now, disarm)
            elif (self.direction in ("0", direction)
                  and (self.status(now) in ("READY", "MOVING") or self.direction == direction)):
                self.direction = direction
                self.deadline = now + HOLD_S
            else:
                self.stop(now, disarm=True)
                raise DriveError(409, "Lepaskan tombol sebelum mengubah arah.")
            self.arm_until = now + ARM_S
            return {"ok": True}

    def relay(self, body):
        boot, status = body.get("boot"), body.get("status")
        if not isinstance(boot, str) or not re.fullmatch(r"[0-9a-f]{32}", boot) or status not in ESP_STATES:
            raise DriveError(400, "Status relay Galaxy A33 tidak valid.")
        with self.lock:
            now = self.clock()
            self.expire(now)
            if self.relay_boot != boot:
                self.stop(now, disarm=True)
                self.relay_boot = boot
            self.relay_at, self.relay_status = now, status
            self.expire(now)
            return self.direction if now >= self.neutral_until else "0"


def sign(payload, key):
    return payload + b" " + hmac.digest(key, payload, hashlib.sha256).hex().encode("ascii")


def verify(packet, key):
    payload, sep, signature = packet.rpartition(b" ")
    expected = hmac.digest(key, payload, hashlib.sha256).hex().encode("ascii")
    return payload if sep and hmac.compare_digest(expected, signature) else b""


def relay_direction(base_url, token, boot, status):
    request = Request(
        base_url.rstrip("/") + "/api/device/hp/drive",
        data=json.dumps({"boot": boot, "status": status}).encode(),
        headers={"Authorization": "Bearer " + token, "Content-Type": "application/json"},
    )
    with urlopen(request, timeout=0.11) as response:
        result = response.read(4).strip().decode("ascii")
    return result if result in DIRECTIONS else "0"


def relay_step(client, key, decide, clock=time.monotonic):
    started = clock()
    nonce = secrets.token_hex(8).encode("ascii")
    match = None
    status = "WAIT_ESP"
    try:
        client.send(sign(b"Q " + nonce, key))
        while (remaining := started + 0.08 - clock()) > 0:
            client.settimeout(remaining)
            received = ESP_REPLY.fullmatch(verify(client.recv(160), key))
            if received and received[1] == nonce and received[3].decode("ascii") in ESP_STATES:
                match = received
                status = received[3].decode("ascii")
                break
    except OSError:
        pass
    try:
        direction = decide(status)
    except (OSError, ValueError):
        direction = "X"
    if match and clock() - started < TICKET_S:
        if status not in ("READY", "MOVING"):
            direction = direction if direction in ("0", "X") else None
        if direction is not None:
            client.send(sign(b"M " + match[2] + b" " + direction.encode("ascii"), key))


def run_relay(base_url, token, esp_host, key):
    boot = secrets.token_hex(16)

    def decide(status):
        return relay_direction(base_url, token, boot, status)

    while True:
        try:
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as client:
                client.connect((esp_host, DRIVE_PORT))
                while True:
                    started = time.monotonic()
                    relay_step(client, key, decide)
                    time.sleep(max(0.0, POLL_S - (time.monotonic() - started)))
        except OSError:
            time.sleep(0.5)
