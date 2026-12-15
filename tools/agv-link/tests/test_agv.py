import json
import os
from pathlib import Path
import subprocess
import sys
import threading
import time
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen

from agent import sync
from manual_drive import DriveError, ManualDrive, relay_step, sign, verify
from server import ApiError, Bench, create_server

ADMIN, ESP, HP = "admin-test-token-1", "esp-test-token-22", "phone-test-token-3"
BOOT = "1122334455667788"


class BenchTests(unittest.TestCase):
    def setUp(self):
        self.now = 100.0
        self.bench = Bench(lambda: self.now)

    def sync(self, device="esp32", boot=BOOT, ack=None, telemetry=None):
        return self.bench.sync(device, {
            "boot": boot, "telemetry": telemetry or {}, "ack": ack,
        })

    def command(self, device="esp32", action="PING"):
        return self.bench.enqueue({"device": device, "name": action})["id"]

    def test_ack_and_retransmission(self):
        self.sync()
        cmd = self.command()
        expected = f"{cmd} PING\n"
        self.assertEqual(self.sync(), expected)
        self.assertEqual(self.sync(), expected)
        self.now += 0.25
        self.assertEqual(self.sync(ack={"id": cmd, "status": "ok", "detail": "PONG"}), "\n")
        self.assertEqual(self.bench.state()["commands"][0]["rtt_ms"], 250)

    def test_ack_only_applies_to_matching_device_and_sent_command(self):
        self.sync()
        self.sync("hp")
        command_id = self.command()
        ack = {"id": command_id, "status": "ok", "detail": "PONG"}
        self.assertEqual(self.sync(ack=ack), f"{command_id} PING\n")
        self.sync("hp", ack=ack)
        self.assertEqual(self.bench.state()["commands"][0]["state"], "sent")
        self.sync(ack=ack)
        self.assertEqual(self.bench.state()["commands"][0]["state"], "ack_ok")

    def test_snapshot_is_stored_from_ack_report(self):
        self.sync(telemetry={"rssi_dbm": -50})
        command_id = self.command(action="SNAPSHOT")
        self.sync()
        self.sync(ack={"id": command_id, "status": "ok", "detail": "snapshot"},
                  telemetry={"rssi_dbm": -51})
        self.sync(telemetry={"rssi_dbm": -52})
        self.assertEqual(self.bench.state()["commands"][0]["snapshot"]["rssi_dbm"], -51)

    def test_offline_rejects_and_late_ack_does_not_replay(self):
        self.sync()
        command_id = self.command()
        self.sync()
        self.now += 5
        self.assertFalse(self.bench.state()["devices"]["esp32"]["online"])
        with self.assertRaises(ApiError) as caught:
            self.command()
        self.assertEqual(caught.exception.code, 409)
        self.now += 10
        self.assertEqual(self.sync(ack={"id": command_id, "status": "ok", "detail": "PONG"}), "\n")
        self.assertEqual(self.bench.state()["commands"][0]["state"], "expired")
        self.assertTrue(self.bench.state()["devices"]["esp32"]["online"])

    def test_reboot_cancels_old_session_queue(self):
        self.sync()
        self.command()
        boot = "aabbccddeeff0011"
        self.assertEqual(self.sync(boot=boot), "\n")
        self.assertEqual(self.bench.state()["commands"][0]["state"], "cancelled")

    def test_allowlist_and_queue_bounds(self):
        self.sync()
        for action in ("MOVE", "RESET", "SOUND_TEST"):
            with self.assertRaises(ApiError):
                self.command(action=action)
        for _ in range(8):
            self.command()
        with self.assertRaises(ApiError) as caught:
            self.command()
        self.assertEqual(caught.exception.code, 429)


class DriveTests(unittest.TestCase):
    def test_expired_key_and_old_sequence_do_not_restart_motion(self):
        now = 0.0
        drive = ManualDrive(lambda: now)
        relay = {"boot": BOOT * 2, "status": "READY"}
        self.assertEqual(drive.relay(relay), "0")
        session = drive.arm()
        move = {**session, "sequence": 1, "direction": "W"}
        drive.control(move)
        self.assertEqual(drive.relay(relay), "W")
        drive.control({**move, "sequence": 2, "direction": "0"})
        with self.assertRaises(DriveError):
            drive.control(move)
        self.assertEqual(drive.relay(relay), "0")
        drive.control({**move, "sequence": 3})
        now += 0.3
        self.assertEqual(drive.relay(relay), "0")
        with self.assertRaises(DriveError):
            drive.control({**move, "sequence": 4})

    def test_relay_reboot_discards_a_live_command(self):
        drive = ManualDrive()
        drive.relay({"boot": BOOT * 2, "status": "READY"})
        session = drive.arm()
        drive.control({**session, "sequence": 1, "direction": "A"})
        self.assertEqual(drive.relay({"boot": "a" * 32, "status": "READY"}), "0")
        self.assertFalse(drive.state()["armed"])

    def test_hp_does_not_forward_past_the_esp_ticket_deadline(self):
        key = b"a" * 64

        class Radio:
            def __init__(self):
                self.sent = []
                self.replies = 0

            def send(self, packet):
                self.sent.append(verify(packet, key))

            def recv(self, size):
                self.replies += 1
                nonce = self.sent[-1][2:] if self.replies > 1 else b"z" * 16
                return sign(b"R " + nonce + b" 0123456789abcdef READY", key)

            def settimeout(self, timeout):
                pass

        radio = Radio()
        relay_step(radio, key, lambda _: "D", iter([0, 0.01, 0.02, 0.07]).__next__)
        self.assertEqual(radio.sent[-1], b"M 0123456789abcdef D")
        radio.sent.clear()
        relay_step(radio, key, lambda _: "D", iter([0, 0.01, 0.20]).__next__)
        self.assertEqual(len(radio.sent), 1)


class HttpTests(unittest.TestCase):
    def setUp(self):
        server = create_server("127.0.0.1", 0, ADMIN, ESP, HP)
        self.url = f"http://127.0.0.1:{server.server_port}"
        self.agents = []
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)

    def api(self, path, body=None, token=ADMIN):
        data = None if body is None else json.dumps(body).encode()
        headers = {"Authorization": f"Bearer {token}", "Content-Type": "application/json"}
        with urlopen(Request(self.url + path, data=data, headers=headers), timeout=2) as response:
            return response.status, response.read()

    def state(self):
        return json.loads(self.api("/api/state")[1])

    def await_state(self, condition):
        deadline = time.monotonic() + 7
        while time.monotonic() < deadline:
            result = self.state()
            if condition(result):
                return result
            time.sleep(0.08)
        errors = [p.stderr.read().decode(errors="replace") for p in self.agents if p.poll() is not None]
        self.fail(f"Pengujian melewati 7 detik. Status terakhir: {result}. Galat agen: {errors}")

    def start_agent(self, name, *options):
        env = {**os.environ, "AGV_ESP_TOKEN": ESP, "AGV_HP_TOKEN": HP}
        agent = subprocess.Popen(
            [sys.executable, str(Path(__file__).with_name("agent.py")), name,
             "--url", self.url, "--interval", "0.25", *options],
            env=env, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
        )
        self.agents.append(agent)

        def stop():
            if agent.poll() is None:
                agent.terminate()
                agent.wait(timeout=3)
            agent.stderr.close()
        self.addCleanup(stop)
        return agent

    def test_authentication_and_dashboard(self):
        self.assertIn(b"Uji komunikasi AGV", self.api("/", token="")[1])
        self.assertEqual(self.api("/api/health", token="")[0], 200)
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/state", token=ESP)
        self.assertEqual(caught.exception.code, 401)
        with self.assertRaises(HTTPError) as caught:
            sync(self.url, ESP, "hp", BOOT, {}, None)
        self.assertEqual(caught.exception.code, 401)
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/command", {"device": "esp32", "name": "PING"}, token=ESP)
        self.assertEqual(caught.exception.code, 401)

    def test_gateway_phone_header_uses_matching_heartbeat(self):
        def online(gateway):
            return sync(self.url, ESP, gateway, BOOT, {}, None)[1]

        self.assertFalse(online("esp32"))
        sync(self.url, HP, "hp", BOOT, {}, None)
        self.assertTrue(online("esp32"))
        self.assertFalse(online("sim-esp32"))
        sync(self.url, HP, "sim-hp", BOOT, {}, None)
        self.assertTrue(online("sim-esp32"))
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/command", {"device": "hp", "name": "RGB_TEST"})
        self.assertEqual(caught.exception.code, 400)

    def test_manual_control_uses_hp_relay_and_admin_permissions(self):
        relay = {"boot": BOOT * 2, "status": "READY"}
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/device/hp/drive", relay, token=ESP)
        self.assertEqual(caught.exception.code, 401)
        self.assertEqual(self.api("/api/device/hp/drive", relay, token=HP)[1], b"0\n")
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/drive/arm", {}, token=HP)
        self.assertEqual(caught.exception.code, 401)
        session = json.loads(self.api("/api/drive/arm", {})[1])
        move = {**session, "sequence": 1, "direction": "W"}
        self.api("/api/drive", move)
        self.assertEqual(self.api("/api/device/hp/drive", relay, token=HP)[1], b"W\n")
        self.assertEqual(sync(self.url, ESP, "esp32", BOOT, {}, None)[0], None)
        self.api("/api/drive", {**move, "sequence": 2, "direction": "0", "disarm": True})
        self.assertEqual(self.api("/api/device/hp/drive", relay, token=HP)[1], b"0\n")

    def test_live_http_flow_with_simulators(self):
        self.start_agent("sim-esp32")
        def rgb_status(s):
            return s["devices"]["sim-esp32"]["telemetry"].get("rgb_status")

        self.await_state(lambda s: rgb_status(s) == "phone")
        phone = self.start_agent("sim-hp")
        state = self.await_state(lambda s: rgb_status(s) == "ready")
        telemetry = state["devices"]["sim-esp32"]["telemetry"]
        self.assertEqual(len(telemetry["f401"]["data"]["ir_raw"]), 8)
        self.assertEqual(len(telemetry["f103"]["data"]["mux_raw"]), 16)
        command_ids = set()
        for device, action in [
            ("sim-esp32", "PING"), ("sim-esp32", "SNAPSHOT"),
            ("sim-esp32", "RGB_TEST"), ("sim-hp", "SOUND_TEST"),
        ]:
            status, payload = self.api("/api/command", {"device": device, "name": action})
            self.assertEqual(status, 202)
            command_ids.add(json.loads(payload)["id"])
        state = self.await_state(lambda s: {c["id"] for c in s["commands"] if c["state"] == "ack_ok"} == command_ids)
        self.assertTrue(next(c for c in state["commands"] if c["name"] == "SNAPSHOT")["snapshot"]["f103"])
        self.assertIn("merah–hijau–biru", next(c for c in state["commands"] if c["name"] == "RGB_TEST")["detail"])
        phone.terminate()
        phone.wait(timeout=3)
        self.await_state(lambda s: not s["devices"]["sim-hp"]["online"] and rgb_status(s) == "phone")
        self.start_agent("sim-hp")
        self.await_state(lambda s: s["devices"]["sim-hp"]["online"] and rgb_status(s) == "ready")

    def test_real_phone_agent_without_android_api_still_acks(self):
        self.start_agent("hp")
        self.await_state(lambda s: s["devices"]["hp"]["online"])
        self.api("/api/command", {"device": "hp", "name": "SOUND_TEST"})
        state = self.await_state(lambda s: s["commands"] and s["commands"][0]["state"] == "ack_error")
        self.assertIn("Termux", state["commands"][0]["detail"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
