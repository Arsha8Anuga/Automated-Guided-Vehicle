"""Verifikasi broker MQTT loopback, penyimpanan mock dan API SCADA. Memerlukan amqtt."""
import asyncio
import json
import os
from pathlib import Path
import socket
import sys
import time

from amqtt.broker import Broker
from fastapi.testclient import TestClient
import mongomock
import paho.mqtt.client as mqtt


ROOT = Path(__file__).resolve().parents[2]


def check_backend(port):
    # Modul membuat app global saat import. Hanya app fixture yang boleh memakai broker loopback.
    os.environ["MQTT_MOCK"] = "1"
    os.environ["USE_MONGOMOCK"] = "1"
    os.environ["JWT_SECRET"] = "offline-agv-mqtt-fixture-do-not-deploy"
    sys.path.insert(0, str(ROOT / "server" / "backend"))
    from main import create_app

    os.environ["MQTT_MOCK"] = "0"
    os.environ["MQTT_HOST"] = "127.0.0.1"
    os.environ["MQTT_PORT"] = str(port)
    db = mongomock.MongoClient()["operasional_mqtt_fixture"]
    app = create_app(db=db, mock_mqtt=False)
    sender = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id="agv-offline-fixture")
    try:
        with TestClient(app) as client:
            login = client.post("/api/auth/login", json={"username": "operator1", "password": "operator123"})
            login.raise_for_status()
            headers = {"Authorization": "Bearer " + login.json()["access_token"]}
            sender.connect("127.0.0.1", port)
            sender.loop_start()
            contract = json.loads((ROOT / "contracts" / "mqtt" / "topics.json").read_text(encoding="utf-8"))
            examples = {row["topic"]: row["example_payload"] for row in contract["topics"]
                        if "example_payload" in row}
            sample = {
                **examples["agv/1/telemetry"], "ts": int(time.time() * 1000), "seq": 1,
                "source": "sim", "state": "IDLE", "mission_id": None,
                "line": {"status": "LINE", "pos_mm": -0.4, "ir_raw": [9, 8, 7, 6, 5, 4, 3, 2]},
            }
            expected_line = sample["line"]
            for _ in range(40):
                sender.publish("sim/1/telemetry", json.dumps(sample), qos=0).wait_for_publish(timeout=1)
                response = client.get("/api/agv/1?source=sim", headers=headers)
                response.raise_for_status()
                if response.json().get("line") == expected_line:
                    break
                time.sleep(0.05)
            else:
                raise AssertionError("Backend tidak menerima telemetri MQTT loopback")
            data = response.json()
            assert data["source"] == "sim" and data["ready"] is False
            assert data["line"] == expected_line
            assert db["telemetry"].find_one({"source": "sim"})["line"] == expected_line
            real = client.get("/api/agv/1?source=real", headers=headers)
            real.raise_for_status()
            assert real.json()["state"] == "UNKNOWN"
            assert db["telemetry"].count_documents({"source": "real"}) == 0
    finally:
        sender.disconnect()
        sender.loop_stop()
        app.state.mqtt_bridge.stop()


async def main():
    with socket.socket() as reserve:
        reserve.bind(("127.0.0.1", 0))
        port = reserve.getsockname()[1]
    broker = Broker({
        "listeners": {"default": {"type": "tcp", "bind": f"127.0.0.1:{port}"}},
        "plugins": {"amqtt.plugins.authentication.AnonymousAuthPlugin": {"allow_anonymous": True}},
    })
    await broker.start()
    try:
        await asyncio.to_thread(check_backend, port)
    finally:
        await broker.shutdown()
    print("MQTT loopback: payload kontrak, penyimpanan, API SCADA dan isolasi real/sim lulus.")


if __name__ == "__main__":
    asyncio.run(main())
