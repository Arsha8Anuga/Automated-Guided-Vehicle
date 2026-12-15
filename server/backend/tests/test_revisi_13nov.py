"""
Uji regresi Revisi 13 November 2026 — AGV Kelompok 1 (kontrak v1.1 + perbaikan backend bagian 7).

Cakupan:
 A. Kontrak v1.1 (versi, parameter, enum, kedua salinan identik).
 1. `verify_password` tanpa jalan pintas.
 2. KPI data kosong -> None (JSON null), bukan 1.0.
 3. Performance memakai acuan teori tetap, bukan ETA EWMA.
 4. Backend tidak mengubah state AGV sebelum AGV melapor / meng-ack.
 5. Snapshot awal UNKNOWN/offline dan aman terhadap nilai None.
 6. Pemisahan data per `source` (real / sim) dan topik `sim/1/...`.
 7. Blok `power`, state CHARGING, alarm CHARGER_CONNECTED, dan BUMPER `data.side`.
 8. Keamanan: JWT_SECRET, token `/ws`, CORS, `/api/health`, verifikasi sha256 `map/ack`.
 9. ACL Mosquitto dan akun `sim`.
"""

from __future__ import annotations

import os
import subprocess
import sys
from pathlib import Path
from typing import Any, Dict

import mongomock
import pytest
from fastapi.testclient import TestClient
from starlette.websockets import WebSocketDisconnect

BACKEND_DIR = Path(__file__).resolve().parent.parent
REPO_ROOT = BACKEND_DIR.parent.parent
if str(BACKEND_DIR) not in sys.path:
    sys.path.insert(0, str(BACKEND_DIR))

from database import hash_password, load_all_contracts, verify_password  # noqa: E402
from kpi_calculator import calculate_kpi, calculate_theory_reference_s, update_edge_ewma  # noqa: E402
from main import create_app  # noqa: E402

T0 = 1791380000000


@pytest.fixture()
def env():
    db = mongomock.MongoClient()["agv_kelompok1_rev13"]
    app = create_app(db=db, mock_mqtt=True)
    client = TestClient(app)
    return {
        "app": app,
        "client": client,
        "db": db,
        "bridge": app.state.mqtt_bridge,
        "mes": app.state.mes_service,
        "scada": app.state.scada_service,
    }


def _hdr(client: TestClient, username: str, password: str) -> Dict[str, str]:
    resp = client.post("/api/auth/login", json={"username": username, "password": password})
    assert resp.status_code == 200, resp.text
    return {"Authorization": f"Bearer {resp.json()['access_token']}"}


def _status(bridge, prefix: str = "agv/1", ts: int = T0, **overrides: Any) -> None:
    """Laporan `status` dari AGV (atau simulator bila prefix `sim/1`)."""
    payload: Dict[str, Any] = {
        "v": 1, "ts": ts, "seq": 1, "src": "hp",
        "state": "IDLE", "mode": "AUTO", "ready": True, "pose_valid": True,
        "map_version": 1, "active_alarms": [],
    }
    payload.update(overrides)
    bridge.handle_incoming_message(f"{prefix}/status", payload)


def _published(bridge, topic: str):
    return [m for m in bridge.published_messages if m["topic"] == topic]


# =============================================================================
# A. Kontrak v1.1
# =============================================================================
def test_contract_v12_values_and_copies_identical():
    c = load_all_contracts()
    for name in ("enums", "default_params", "topics"):
        assert c[name]["contract_version"] == "1.4.0"

    params = c["default_params"]["params"]
    assert (params["v_max"]["default"], params["v_max"]["class"]) == (0.15, "S")
    assert (params["v_edge"]["default"], params["v_edge"]["class"]) == (0.12, "O")
    assert (params["v_approach"]["default"], params["v_approach"]["class"]) == (0.06, "O")
    assert (params["v_manual_max"]["default"], params["v_manual_max"]["class"]) == (0.10, "S")
    # OPEN-17 diputuskan: VMOT_6V dari XL4015 (6,0-6,5 V), jadi `pwm_duty_max` TIDAK ada di kontrak
    assert "pwm_duty_max" not in params

    enums = c["enums"]
    assert "CHARGING" in enums["agv_states"]
    assert enums["alarm_codes"]["CHARGER_CONNECTED"]["severity"] == "INFO"
    assert "TURN_AREA_BLOCKED" not in enums["alarm_codes"]
    assert enums["alarm_codes"]["TRAY_LIMIT"]["deprecated"] is True
    assert enums["alarm_codes"]["BUMPER"]["data"]["side"] == ["FRONT", "LEFT", "RIGHT", "UNKNOWN"]

    topics = {t["topic"]: t for t in c["topics"]["topics"]}
    telem = topics["agv/1/telemetry"]["example_payload"]
    assert telem["source"] == "real"
    assert set(telem["power"]) == {"vbat_v", "ibat_a", "cells_v", "rails_a"}
    assert topics["agv/1/mission"]["example_payload"]["payload_max_g"] == 1000
    assert c["topics"]["simulator"]["account"] == "sim"

    # Salinan StreamingAssets Unity harus identik dengan contracts/
    unity_dir = REPO_ROOT / "unity-sim" / "Assets" / "StreamingAssets" / "contracts"
    for rel in ("enums/enums.json", "params/default_params.json", "mqtt/topics.json", "maps/map_v1.json"):
        assert (REPO_ROOT / "contracts" / rel).read_bytes() == (unity_dir / rel).read_bytes(), rel


# =============================================================================
# 1. Password: hanya verifikasi bcrypt
# =============================================================================
def test_password_shortcuts_removed(env):
    client: TestClient = env["client"]
    hashed = hash_password("operator123")
    assert verify_password("operator123", hashed, username="operator1") is True
    for shortcut in ("operator1", "password", "password123", "agv123", ""):
        assert verify_password(shortcut, hashed, username="operator1") is False

    for user in ("viewer1", "operator1", "engineer1"):
        for shortcut in (user, "password", "password123", "agv123"):
            r = client.post("/api/auth/login", json={"username": user, "password": shortcut})
            assert r.status_code == 401, (user, shortcut)

    # Akun seed tidak berubah
    for user, pw in (("viewer1", "viewer123"), ("operator1", "operator123"), ("engineer1", "engineer123")):
        assert client.post("/api/auth/login", json={"username": user, "password": pw}).status_code == 200


# =============================================================================
# 2 & 5. Snapshot awal UNKNOWN/offline; KPI kosong = null
# =============================================================================
def test_initial_snapshot_offline_and_empty_kpi_is_null(env):
    client: TestClient = env["client"]
    bridge = env["bridge"]
    hdr = _hdr(client, "operator1", "operator123")

    for query in ("", "?source=sim"):
        agv = client.get(f"/api/agv/1{query}", headers=hdr).json()
        assert agv["state"] == "UNKNOWN"
        assert agv["conn"] == {"hp": "offline", "esp": "offline"}
        assert agv["ready"] is False
        assert agv["pose_valid"] is False
        assert agv["battery"] == {"soc": None, "v": None, "i_a": None, "level": None}
        assert agv["power"] is None
    assert client.get("/api/agv/1?source=sim", headers=hdr).json()["source"] == "sim"
    assert client.get("/api/agv/1?source=salah", headers=hdr).status_code == 400

    sync = client.get("/api/map/sync-status", headers=hdr).json()
    assert sync["synced"] is False
    assert sync["agv_map_version"] is None

    # KPI tanpa data: null, bukan 1.0 (OEE tidak boleh 100 % tanpa produksi)
    for query in ("", "?source=sim"):
        kpi = client.get(f"/api/mes/kpi{query}", headers=hdr).json()
        for key in ("availability", "performance", "quality", "oee", "a", "p", "q"):
            assert kpi[key] is None, (query, key)
        assert kpi["counts"]["missions_completed"] == 0

    # AGV offline: mission tetap QUEUED, tidak ada yang di-publish ke agv/1/mission
    r = client.post("/api/mes/missions", json={"from": "A", "to": "C"}, headers=hdr)
    assert r.status_code == 201
    assert r.json()["status"] == "QUEUED"
    assert r.json()["payload_max_g"] == 1000
    assert _published(bridge, "agv/1/mission") == []

    # Telemetry dengan nilai null (sensor belum terbaca) tidak membuat backend gagal
    _status(bridge)
    m_id = _published(bridge, "agv/1/mission")[-1]["payload"]["mission_id"]
    bridge.handle_incoming_message(
        "agv/1/telemetry",
        {
            "v": 1, "ts": T0 + 500, "seq": 2, "src": "hp", "state": "MOVING", "mode": "AUTO",
            "mission_id": m_id,
            "battery": {"soc": None, "v": None, "i_a": None, "level": None},
            "temp_c": {"driver": None, "battery": None},
            "payload": {"present": False, "weight_g": None},
        },
    )
    stats = env["db"]["missions"].find_one({"mission_id": m_id})["operational_stats"]
    assert stats["telemetry_samples"] == 1
    assert client.get("/api/mes/kpi", headers=hdr).status_code == 200

    # WebSocket snapshot tetap terkirim dengan KPI null
    token = hdr["Authorization"].split(" ", 1)[1]
    with client.websocket_connect(f"/ws?token={token}") as ws:
        first = ws.receive_json()
        assert first["type"] == "snapshot"
        assert first["data"]["kpi"]["oee"] is None


# =============================================================================
# 3. Performance memakai acuan teori tetap, bukan ETA EWMA
# =============================================================================
def test_performance_uses_fixed_theory_reference_not_ewma(env):
    client: TestClient = env["client"]
    db = env["db"]
    bridge = env["bridge"]
    hdr = _hdr(client, "operator1", "operator123")

    edges = client.get("/api/edges", headers=hdr).json()
    theory = calculate_theory_reference_s(["A", "B", "C"], edges)
    # Bagian 11 (v1.2, ir_offset 10 cm sejak 17 Nov): 200/12 + 2 * (0.157 * (1/0.06 - 1/0.12) + 0.10) + 20 + 20 = 59.48 s
    assert theory == pytest.approx(200.0 / 12.0 + 2 * (0.157 * (1 / 0.06 - 1 / 0.12) + 0.10) + 40.0, abs=1e-3)
    # Belok 90 derajat (v1.2): acuan terukur simulator S6b 17 Nov: t_turn_90_s = 3.960 s
    theory_turn = calculate_theory_reference_s(["A", "B", "E"], edges)
    assert theory_turn - theory == pytest.approx(3.960, abs=1e-3)

    _status(bridge)
    r = client.post("/api/mes/missions", json={"from": "A", "to": "C"}, headers=hdr)
    m_id = r.json()["mission_id"]
    assert r.json()["status"] == "DISPATCHED"
    assert r.json()["theory_eta_s"] == pytest.approx(theory, abs=1e-3)
    db["missions"].update_one({"mission_id": m_id}, {"$set": {"dispatched_at": T0}})

    # AGV lambat: tiap edge 20 s. EWMA belajar dari waktu aktual ini.
    for _ in range(5):
        update_edge_ewma(db, "A-B", 20.0)
        update_edge_ewma(db, "B-C", 20.0)
    # Operator juga mengubah v_edge (kelas O); acuan Performance tidak boleh ikut berubah
    assert client.put("/api/params", json={"key": "v_edge", "value": 0.05}, headers=hdr).status_code == 200

    actual_s = 100.0
    for i, st in enumerate(("ACCEPTED", "TO_PICKUP", "LOADING", "TO_DROPOFF", "UNLOADING")):
        bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": T0 + 1000 * (i + 1), "src": "hp", "mission_id": m_id, "status": st, "route": ["A", "B", "C"]},
        )
    bridge.handle_incoming_message(
        "agv/1/mission/status",
        {"ts": T0 + int(actual_s * 1000), "src": "hp", "mission_id": m_id, "status": "COMPLETED", "route": ["A", "B", "C"]},
    )

    doc = db["missions"].find_one({"mission_id": m_id})
    # ETA untuk perkiraan MES (FR-59) tetap dikalibrasi EWMA dan sudah jauh di atas teori ...
    assert doc["eta_detail"]["method"] == "EWMA"
    assert doc["eta_s"] > theory + 10
    # ... tetapi acuan Performance tetap teori
    assert doc["theory_eta_s"] == pytest.approx(theory, abs=1e-3)

    kpi = client.get("/api/mes/kpi", headers=hdr).json()
    assert kpi["performance_reference"] == "THEORY_FIXED"
    assert kpi["performance"] == pytest.approx(theory / actual_s, abs=1e-3)
    assert kpi["performance"] < 0.7

    # Mission lama tanpa `theory_eta_s` tetapi punya rute: acuan dihitung dari rute, bukan dari eta_s
    db["missions"].update_one({"mission_id": m_id}, {"$unset": {"theory_eta_s": ""}, "$set": {"eta_s": actual_s}})
    assert calculate_kpi(db)["performance"] == pytest.approx(theory / actual_s, abs=1e-3)


# =============================================================================
# 4. Tidak ada perubahan state optimistis sebelum AGV melapor
# =============================================================================
def test_no_optimistic_state_mutation_before_agv_reports(env):
    client: TestClient = env["client"]
    bridge = env["bridge"]
    op = _hdr(client, "operator1", "operator123")
    eng = _hdr(client, "engineer1", "engineer123")

    # AGV melapor POSE_UNKNOWN di mode AUTO (pose belum valid, belum siap)
    _status(bridge, state="POSE_UNKNOWN", ready=False, pose_valid=False)
    client.post("/api/mes/missions", json={"from": "A", "to": "C"}, headers=op)
    assert _published(bridge, "agv/1/mission") == []

    # `start` TIDAK boleh membuat pose_valid/ready menjadi true dan tidak men-dispatch mission
    r = client.post("/api/agv/1/commands", json={"cmd_id": "C-START-1", "type": "start", "args": {}}, headers=op)
    assert r.status_code == 200
    assert r.json()["status"] == "pending"
    assert r.json()["ack_result"] is None
    agv = client.get("/api/agv/1", headers=op).json()
    assert agv["state"] == "POSE_UNKNOWN"
    assert agv["pose_valid"] is False
    assert agv["ready"] is False
    assert _published(bridge, "agv/1/cmd")[-1]["payload"]["cmd_id"] == "C-START-1"
    assert _published(bridge, "agv/1/mission") == []

    # set_pose juga hanya di-publish; pose di snapshot tetap milik AGV
    r = client.post(
        "/api/agv/1/commands",
        json={"cmd_id": "C-POSE-1", "type": "set_pose", "args": {"node": "A", "facing_edge": "A-B"}},
        headers=op,
    )
    assert r.status_code == 200
    agv = client.get("/api/agv/1", headers=op).json()
    assert agv["pose_valid"] is False and agv["pose"]["node"] is None and agv["state"] == "POSE_UNKNOWN"
    assert _published(bridge, "agv/1/mission") == []

    # Telemetry IDLE + AUTO tidak boleh membuat backend menyimpulkan ready=true
    bridge.handle_incoming_message(
        "agv/1/telemetry",
        {"v": 1, "ts": T0 + 100, "seq": 1, "src": "hp", "state": "IDLE", "mode": "AUTO",
         "battery": {"soc": 0.9, "v": 13.2, "i_a": 0.3, "level": "OK"}},
    )
    assert client.get("/api/agv/1", headers=op).json()["ready"] is False
    assert _published(bridge, "agv/1/mission") == []

    # AGV meng-ack, mengirim event pose_set, lalu melapor siap -> barulah snapshot berubah & mission di-dispatch
    bridge.handle_incoming_message(
        "agv/1/cmd/ack", {"v": 1, "ts": T0 + 200, "seq": 1, "src": "hp", "cmd_id": "C-POSE-1", "result": "done"}
    )
    assert bridge.command_Registry["C-POSE-1"]["status"] == "done"
    bridge.handle_incoming_message(
        "agv/1/event",
        {"v": 1, "ts": T0 + 250, "seq": 1, "src": "hp", "event": "pose_set", "data": {"node": "A", "facing_edge": "A-B"}},
    )
    _status(bridge, ts=T0 + 300)
    agv = client.get("/api/agv/1", headers=op).json()
    assert agv["state"] == "IDLE" and agv["pose_valid"] is True and agv["ready"] is True
    assert len(_published(bridge, "agv/1/mission")) == 1

    # pause / stop / resume / reset_fault tidak mengubah state di snapshot
    _status(bridge, ts=T0 + 400, state="MOVING", ready=False)
    assert client.post("/api/agv/1/commands", json={"type": "pause", "args": {}}, headers=op).status_code == 200
    assert client.get("/api/agv/1", headers=op).json()["state"] == "MOVING"
    assert client.post("/api/agv/1/commands", json={"type": "stop", "args": {}}, headers=op).status_code == 200
    assert client.get("/api/agv/1", headers=op).json()["state"] == "MOVING"
    _status(bridge, ts=T0 + 500, state="FAULT", ready=False)
    assert client.post("/api/agv/1/commands", json={"type": "reset_fault", "args": {}}, headers=op).status_code == 200
    assert client.get("/api/agv/1", headers=op).json()["state"] == "FAULT"

    # FR-28 kelas S: mode harus mode yang DILAPORKAN AGV, bukan mode yang baru diminta
    _status(bridge, ts=T0 + 600, state="IDLE", ready=False)
    client.post("/api/agv/1/commands", json={"type": "set_mode", "args": {"mode": "MAINTENANCE"}}, headers=eng)
    assert client.get("/api/agv/1", headers=op).json()["mode"] == "AUTO"
    assert client.put("/api/params", json={"key": "v_max", "value": 0.14}, headers=eng).status_code == 403
    _status(bridge, ts=T0 + 700, state="IDLE", mode="MAINTENANCE", ready=False)
    assert client.put("/api/params", json={"key": "v_max", "value": 0.14}, headers=eng).status_code == 200

    # Antrean Semi-Auto baru tercatat setelah AGV meng-ack perintahnya
    _status(bridge, ts=T0 + 800, state="IDLE", mode="SEMI_AUTO", ready=False)
    r = client.post(
        "/api/agv/1/commands",
        json={"cmd_id": "C-Q-1", "type": "queue_set", "args": {"nodes": ["B", "C"]}},
        headers=op,
    )
    assert r.status_code == 200
    assert client.get("/api/agv/1", headers=op).json()["semi_auto_queue"] == []
    bridge.handle_incoming_message(
        "agv/1/cmd/ack", {"v": 1, "ts": T0 + 900, "seq": 2, "src": "hp", "cmd_id": "C-Q-1", "result": "accepted"}
    )
    assert client.get("/api/agv/1", headers=op).json()["semi_auto_queue"] == ["B", "C"]
    # Perintah yang ditolak AGV tidak diterapkan
    client.post("/api/agv/1/commands", json={"cmd_id": "C-Q-2", "type": "queue_clear", "args": {}}, headers=op)
    bridge.handle_incoming_message(
        "agv/1/cmd/ack",
        {"v": 1, "ts": T0 + 950, "seq": 3, "src": "hp", "cmd_id": "C-Q-2", "result": "rejected", "reason": "BUSY"},
    )
    assert client.get("/api/agv/1", headers=op).json()["semi_auto_queue"] == ["B", "C"]
    assert bridge.command_Registry["C-Q-2"]["status"] == "rejected"


# =============================================================================
# 6. Pemisahan data per source (real / sim)
# =============================================================================
def test_data_separated_by_source_real_vs_sim(env):
    client: TestClient = env["client"]
    db = env["db"]
    bridge = env["bridge"]
    hdr = _hdr(client, "operator1", "operator123")

    # Hanya simulator yang online (prefix sim/1); AGV nyata tetap UNKNOWN/offline
    bridge.handle_incoming_message("sim/1/conn/hp", {"v": 1, "ts": T0, "seq": 1, "src": "hp", "status": "online"})
    _status(bridge, prefix="sim/1", ts=T0)
    bridge.handle_incoming_message(
        "sim/1/telemetry",
        {"v": 1, "ts": T0 + 10, "seq": 1, "src": "hp", "source": "sim", "state": "IDLE", "mode": "AUTO",
         "pose": {"node": "A", "edge": None, "s_cm": 0.0, "x_cm": 40.0, "y_cm": 40.0, "theta_deg": 0.0},
         "battery": {"soc": 1.0, "v": 13.2, "i_a": 0.2, "level": "OK"}},
    )
    real = client.get("/api/agv/1", headers=hdr).json()
    sim = client.get("/api/agv/1?source=sim", headers=hdr).json()
    assert (real["state"], real["conn"]["hp"], real["source"]) == ("UNKNOWN", "offline", "real")
    assert (sim["state"], sim["conn"]["hp"], sim["source"]) == ("IDLE", "online", "sim")
    assert sim["pose"]["node"] == "A"
    assert db["telemetry"].find_one({})["source"] == "sim"
    assert db["agv_state_log"].count_documents({"source": "sim", "state": "IDLE"}) == 1

    # Mission ber-source sim dikirim ke sim/1/mission; mission real tetap antre (AGV nyata offline)
    r_sim = client.post("/api/mes/missions", json={"from": "A", "to": "C", "source": "sim"}, headers=hdr)
    r_real = client.post("/api/mes/missions", json={"from": "A", "to": "C"}, headers=hdr)
    assert r_sim.status_code == 201 and r_real.status_code == 201
    assert (r_sim.json()["source"], r_sim.json()["status"]) == ("sim", "DISPATCHED")
    assert (r_real.json()["source"], r_real.json()["status"]) == ("real", "QUEUED")
    sim_pub = _published(bridge, "sim/1/mission")
    assert len(sim_pub) == 1
    assert sim_pub[0]["payload"]["mission_id"] == r_sim.json()["mission_id"]
    assert sim_pub[0]["payload"]["source"] == "sim"
    assert _published(bridge, "agv/1/mission") == []
    assert client.post("/api/mes/missions", json={"from": "A", "to": "C", "source": "x"}, headers=hdr).status_code == 400

    # Perintah untuk simulator ke sim/1/cmd
    client.post("/api/agv/1/commands?source=sim", json={"cmd_id": "C-SIM-1", "type": "stop", "args": {}}, headers=hdr)
    assert _published(bridge, "sim/1/cmd")[-1]["payload"]["cmd_id"] == "C-SIM-1"
    assert _published(bridge, "agv/1/cmd") == []

    # Simulator menyelesaikan mission-nya dalam 60 s
    sim_id = r_sim.json()["mission_id"]
    db["missions"].update_one({"mission_id": sim_id}, {"$set": {"dispatched_at": T0}})
    # Laporan status mission sim yang salah alamat (prefix agv/1 tanpa source) tidak boleh menyentuh mission sim
    bridge.handle_incoming_message(
        "agv/1/mission/status", {"ts": T0 + 500, "src": "hp", "mission_id": sim_id, "status": "FAILED"}
    )
    assert db["missions"].find_one({"mission_id": sim_id})["status"] == "DISPATCHED"
    bridge.handle_incoming_message(
        "sim/1/event",
        {"v": 1, "ts": T0 + 9000, "seq": 1, "src": "hp", "source": "sim", "event": "node_reached",
         "data": {"node": "B", "edge": ["A", "B"], "mission_id": sim_id, "elapsed_edge_s": 8.33}},
    )
    bridge.handle_incoming_message(
        "sim/1/mission/status",
        {"ts": T0 + 60_000, "src": "hp", "source": "sim", "mission_id": sim_id, "status": "COMPLETED",
         "route": ["A", "B", "C"]},
    )

    # Waktu edge simulator disimpan terpisah; EWMA nyata tidak tersentuh
    ab = db["edges"].find_one({"id": "A-B"})
    assert ab["sample_count"] == 0
    assert ab["sim_sample_count"] == 1 and ab["sim_avg_time_s"] == pytest.approx(8.33)
    assert db["events"].find_one({"event": "node_reached"})["source"] == "sim"

    # KPI tidak pernah dicampur: sim punya data, real tetap null
    kpi_sim = client.get("/api/mes/kpi?source=sim", headers=hdr).json()
    kpi_real = client.get("/api/mes/kpi", headers=hdr).json()
    assert kpi_sim["source"] == "sim" and kpi_real["source"] == "real"
    assert kpi_sim["counts"]["missions_completed"] == 1
    assert kpi_sim["quality"] == 1.0
    assert kpi_sim["performance"] == pytest.approx((200.0 / 12.0 + 2 * (0.157 * (1 / 0.06 - 1 / 0.12) + 0.10) + 40.0) / 60.0, abs=1e-3)
    assert kpi_sim["availability"] == 1.0
    assert kpi_real["counts"]["missions_completed"] == 0
    for key in ("availability", "performance", "quality", "oee"):
        assert kpi_real[key] is None
    assert client.get("/api/mes/kpi?source=campur", headers=hdr).status_code == 400

    # Daftar mission & alarm per source
    assert [m["mission_id"] for m in client.get("/api/mes/missions?source=sim", headers=hdr).json()] == [sim_id]
    assert [m["mission_id"] for m in client.get("/api/mes/missions", headers=hdr).json()] == [r_real.json()["mission_id"]]
    bridge.handle_incoming_message(
        "sim/1/alarm",
        {"v": 1, "ts": T0 + 61_000, "seq": 1, "src": "stm", "source": "sim", "alarm_id": "A-000001",
         "code": "OBSTACLE", "severity": "WARNING", "active": True, "data": {}},
    )
    assert client.get("/api/alarms?active=true", headers=hdr).json() == []
    sim_alarms = client.get("/api/alarms?active=true&source=sim", headers=hdr).json()
    assert len(sim_alarms) == 1 and sim_alarms[0]["source"] == "sim" and sim_alarms[0]["origin"] == "stm"
    assert client.get("/api/agv/1", headers=hdr).json()["active_alarms"] == []
    assert client.get("/api/agv/1?source=sim", headers=hdr).json()["active_alarms"] == ["OBSTACLE"]

    # Halangan yang dideteksi simulator di sim/1 tidak memblokir edge arena bersama
    bridge.handle_incoming_message(
        "sim/1/event",
        {"v": 1, "ts": T0 + 62_000, "seq": 2, "src": "hp", "source": "sim", "event": "edge_blocked_detected",
         "data": {"edge": ["E", "H"]}},
    )
    assert db["edges"].find_one({"id": "E-H"})["blocked"] is False


def test_simulator_standing_in_on_agv_prefix_is_still_tagged_sim(env):
    """Unity menggantikan AGV fisik: topik `agv/1/...` dengan payload `"source": "sim"`."""
    client: TestClient = env["client"]
    db = env["db"]
    bridge = env["bridge"]
    hdr = _hdr(client, "operator1", "operator123")

    _status(bridge, prefix="agv/1", source="sim")
    assert client.get("/api/agv/1", headers=hdr).json()["state"] == "UNKNOWN"
    assert client.get("/api/agv/1?source=sim", headers=hdr).json()["state"] == "IDLE"

    # Mission simulator dikirim ke prefix tempat simulator berada (agv/1), dan tetap bertanda sim
    r = client.post("/api/mes/missions", json={"from": "A", "to": "C", "source": "sim"}, headers=hdr)
    assert r.json()["status"] == "DISPATCHED"
    pub = _published(bridge, "agv/1/mission")
    assert len(pub) == 1 and pub[0]["payload"]["source"] == "sim"
    assert _published(bridge, "sim/1/mission") == []

    # Sebagai pengganti AGV, deteksi halangannya memang mengubah arena/edges
    bridge.handle_incoming_message(
        "agv/1/event",
        {"v": 1, "ts": T0, "seq": 1, "src": "hp", "source": "sim", "event": "edge_blocked_detected",
         "data": {"edge": ["E", "H"]}},
    )
    assert db["edges"].find_one({"id": "E-H"})["blocked"] is True
    assert db["events"].find_one({"event": "edge_blocked_detected"})["source"] == "sim"


# =============================================================================
# 7. power, CHARGING, CHARGER_CONNECTED, BUMPER data.side
# =============================================================================
def test_power_block_charging_state_and_bumper_side(env):
    client: TestClient = env["client"]
    db = env["db"]
    bridge = env["bridge"]
    hdr = _hdr(client, "operator1", "operator123")

    power = {
        "vbat_v": 13.18, "ibat_a": 0.92, "cells_v": [3.29, 3.30, 3.28, 3.31],
        "rails_a": {"vmot_l": 0.21, "vmot_r": 0.19, "v5": 0.35, "v5_esp": 0.12, "v3v3": 0.08, "vhp": 0.60, "chg": 0.0},
    }
    bridge.handle_incoming_message(
        "agv/1/telemetry",
        {"v": 1, "ts": T0, "seq": 1, "src": "hp", "source": "real", "state": "CHARGING", "mode": "AUTO",
         "battery": {"soc": 0.5, "v": 13.18, "i_a": 0.92, "level": "OK"}, "power": power},
    )
    agv = client.get("/api/agv/1", headers=hdr).json()
    assert agv["state"] == "CHARGING"
    assert agv["power"] == power
    stored = db["telemetry"].find_one({})
    assert stored["power"] == power and stored["source"] == "real"
    assert db["agv_state_log"].find_one({"state": "CHARGING"})["source"] == "real"

    # Saat CHARGING, mission tidak di-dispatch walau `ready` dilaporkan true
    _status(bridge, ts=T0 + 100, state="CHARGING")
    r = client.post("/api/mes/missions", json={"from": "A", "to": "C"}, headers=hdr)
    assert r.json()["status"] == "QUEUED"

    # CHARGER_CONNECTED: severity INFO diambil dari kontrak bila tidak dikirim
    bridge.handle_incoming_message(
        "agv/1/alarm", {"v": 1, "ts": T0 + 200, "seq": 1, "src": "stm", "code": "CHARGER_CONNECTED", "active": True}
    )
    # BUMPER membawa data.side
    bridge.handle_incoming_message(
        "agv/1/alarm",
        {"v": 1, "ts": T0 + 300, "seq": 2, "src": "stm", "alarm_id": "A-BMP-1", "code": "BUMPER",
         "severity": "CRITICAL", "active": True, "data": {"side": "LEFT"}},
    )
    alarms = {a["code"]: a for a in client.get("/api/alarms?active=true", headers=hdr).json()}
    assert alarms["CHARGER_CONNECTED"]["severity"] == "INFO"
    assert alarms["BUMPER"]["data"] == {"side": "LEFT"}
    assert set(client.get("/api/agv/1", headers=hdr).json()["active_alarms"]) == {"CHARGER_CONNECTED", "BUMPER"}

    r_ack = client.post("/api/alarms/A-BMP-1/ack", headers=hdr)
    assert r_ack.status_code == 200 and r_ack.json()["data"]["side"] == "LEFT"


# =============================================================================
# 8. Keamanan
# =============================================================================
def test_jwt_secret_from_env_or_dev_fallback():
    def _run(extra_env: Dict[str, str], snippet: str = "import auth; print(auth.JWT_SECRET)") -> str:
        child_env = {k: v for k, v in os.environ.items() if k != "JWT_SECRET"}
        child_env.update({"USE_MONGOMOCK": "1", "MQTT_MOCK": "1"})
        child_env.update(extra_env)
        out = subprocess.run(
            [sys.executable, "-c", snippet], cwd=str(BACKEND_DIR), env=child_env,
            capture_output=True, text=True, timeout=60,
        )
        assert out.returncode == 0, out.stderr
        return out.stdout.strip()

    assert _run({"JWT_SECRET": "rahasia-dari-env"}) == "rahasia-dari-env"
    first, second = _run({}), _run({"JWT_SECRET": "   "})
    assert first == second == "agv-kelompok1-dev-secret-key"
    assert len(first) >= 16
    assert "agv-kelompok1-super-secret" not in (BACKEND_DIR / "auth.py").read_text(encoding="utf-8")

    # Token yang dibuat sebelum restart tetap valid saat backend start ulang tanpa JWT_SECRET env
    token = _run({}, "import auth; print(auth.create_access_token('op1', 'operator'))")
    verified = _run({}, f"import auth; u = auth.get_user_from_token({token!r}); print(u['username'], u['role'])")
    assert verified == "op1 operator"


def test_websocket_requires_valid_token(env):
    client: TestClient = env["client"]
    for url in ("/ws", "/ws?token=bukan-jwt"):
        with pytest.raises(WebSocketDisconnect):
            with client.websocket_connect(url) as ws:
                ws.receive_json()

    token = _hdr(client, "viewer1", "viewer123")["Authorization"].split(" ", 1)[1]
    with client.websocket_connect(f"/ws?token={token}&source=sim") as ws:
        first = ws.receive_json()
        assert first["type"] == "snapshot"
        assert first["data"]["source"] == "sim"
        assert first["data"]["agv"]["source"] == "sim"
        ws.send_text("ping")
        assert ws.receive_json()["type"] == "pong"


def test_cors_origins_from_env_and_health_endpoint(monkeypatch):
    def _preflight(client: TestClient, origin: str):
        return client.options(
            "/api/agv/1",
            headers={"Origin": origin, "Access-Control-Request-Method": "GET"},
        )

    monkeypatch.delenv("CORS_ORIGINS", raising=False)
    client = TestClient(create_app(db=mongomock.MongoClient()["cors_default"], mock_mqtt=True))
    ok = _preflight(client, "http://localhost:5173")
    assert ok.headers.get("access-control-allow-origin") == "http://localhost:5173"
    assert ok.headers.get("access-control-allow-credentials") == "true"
    assert "access-control-allow-origin" not in _preflight(client, "http://jahat.example").headers

    monkeypatch.setenv("CORS_ORIGINS", "http://scada.lab:8080, http://mes.lab:8080")
    client2 = TestClient(create_app(db=mongomock.MongoClient()["cors_env"], mock_mqtt=True))
    assert _preflight(client2, "http://mes.lab:8080").headers.get("access-control-allow-origin") == "http://mes.lab:8080"
    assert "access-control-allow-origin" not in _preflight(client2, "http://localhost:5173").headers

    # Health tanpa autentikasi; mongomock terlihat jelas sebagai db_mode "mock"
    health = client.get("/api/health")
    assert health.status_code == 200
    body = health.json()
    assert body["db_mode"] == "mock"
    assert body["contract_version"] == "1.4.0"
    assert body["mqtt_mode"] == "mock"


def test_map_ack_requires_matching_sha256_and_published_state(env):
    client: TestClient = env["client"]
    db = env["db"]
    bridge = env["bridge"]
    op = _hdr(client, "operator1", "operator123")
    eng = _hdr(client, "engineer1", "engineer123")

    bridge.handle_incoming_message(
        "agv/1/event",
        {"v": 1, "ts": T0, "seq": 1, "src": "hp", "event": "node_learned",
         "data": {"node": "A", "rfid_uid": "04A1B2C3D4", "mag_heading_deg": 2.5}},
    )
    draft = client.get("/api/map/drafts", headers=eng).json()[0]

    def _ack(sha: Any, result: str = "LOADED", version: int = 2, ts: int = T0 + 1000):
        return bridge.handle_incoming_message(
            "agv/1/map/ack",
            {"v": 1, "ts": ts, "seq": 1, "src": "hp", "map_version": version, "sha256": sha,
             "result": result, "reason": None},
        )

    # Ack untuk DRAF yang belum pernah diterbitkan: diabaikan walau sha256 cocok
    info = _ack(draft["sha256"])
    assert info["applied"] is False and info["ignored_reason"] == "MAP_NOT_PUBLISHED"
    assert db["maps"].find_one({"map_version": 2})["state"] == "DRAFT"
    assert db["maps"].find_one({"map_version": 1})["state"] == "ACTIVE"

    pub = client.post(f"/api/map/drafts/{draft['draft_id']}/publish", headers=eng).json()
    assert pub["state"] == "PENDING"

    # sha256 salah / kosong: peta tidak diaktifkan, alarm MAP_MISMATCH naik
    for bad_sha in ("0" * 64, None):
        info = _ack(bad_sha)
        assert info["applied"] is False and info["ignored_reason"] == "SHA256_MISMATCH"
    assert db["maps"].find_one({"map_version": 2})["state"] == "PENDING"
    assert db["maps"].find_one({"map_version": 1})["state"] == "ACTIVE"
    mm = [a for a in client.get("/api/alarms?active=true", headers=op).json() if a["code"] == "MAP_MISMATCH"]
    assert len(mm) == 1 and mm[0]["data"]["reason"] == "SHA256_MISMATCH"
    assert client.get("/api/map/sync-status", headers=op).json()["backend_map_version"] == 1

    # Ack dari simulator di sim/1 tidak mengaktifkan peta bersama
    bridge.handle_incoming_message(
        "sim/1/map/ack",
        {"v": 1, "ts": T0 + 1500, "seq": 1, "src": "hp", "source": "sim", "map_version": 2,
         "sha256": pub["sha256"], "result": "LOADED"},
    )
    assert db["maps"].find_one({"map_version": 2})["state"] == "PENDING"
    assert client.get("/api/agv/1?source=sim", headers=op).json()["map_version"] == 2

    # sha256 benar: aktif, peta lama RETIRED, alarm MAP_MISMATCH pulih
    info = _ack(pub["sha256"], ts=T0 + 2000)
    assert info["applied"] is True
    assert db["maps"].find_one({"map_version": 2})["state"] == "ACTIVE"
    assert db["maps"].find_one({"map_version": 1})["state"] == "RETIRED"
    assert not [a for a in client.get("/api/alarms?active=true", headers=op).json() if a["code"] == "MAP_MISMATCH"]
    sync = client.get("/api/map/sync-status", headers=op).json()
    assert sync["synced"] is True and sync["agv_map_version"] == 2

    # REJECTED terhadap peta yang sudah ACTIVE tidak boleh menjatuhkannya
    _ack(pub["sha256"], result="REJECTED", ts=T0 + 3000)
    assert db["maps"].find_one({"map_version": 2})["state"] == "ACTIVE"


# =============================================================================
# 9. ACL Mosquitto & akun sim
# =============================================================================
def test_mosquitto_acl_fine_grained_and_sim_account():
    infra = REPO_ROOT / "server" / "infra"
    acl_text = (infra / "mosquitto" / "acl.conf").read_text(encoding="utf-8")

    rules: Dict[str, set] = {}
    current = None
    for raw in acl_text.splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("user "):
            current = line.split(None, 1)[1]
            rules[current] = set()
        elif line.startswith("topic ") and current:
            rules[current].add(line.split(None, 1)[1])

    assert set(rules) == {"backend", "hp", "esp32", "sim"}
    # Baris selimut yang membatalkan aturan rinci harus hilang
    for user in ("hp", "esp32"):
        assert "readwrite agv/1/#" not in rules[user]
        assert not any(r.startswith("readwrite") for r in rules[user]), rules[user]
        assert not any("sim/" in r for r in rules[user])
    assert "write agv/1/telemetry" in rules["hp"] and "read agv/1/cmd" in rules["hp"]
    assert "write agv/1/cmd" not in rules["hp"] and "write agv/1/mission" not in rules["hp"]
    assert rules["esp32"] >= {"write agv/1/conn/esp", "write agv/1/supervisor", "write agv/1/alarm"}
    assert "write agv/1/telemetry" not in rules["esp32"]

    # Akun sim: hanya sim/# (baca-tulis) dan arena/# (baca)
    assert rules["sim"] == {"readwrite sim/#", "read arena/#"}
    # Backend tetap bisa membaca/menulis yang dibutuhkan, termasuk sim/#
    assert {"readwrite agv/1/#", "readwrite arena/#", "readwrite sim/#"} <= rules["backend"]

    compose = (infra / "docker-compose.yml").read_text(encoding="utf-8")
    assert "mosquitto_passwd -b /tmp/mosquitto_cfg/passwd sim sim123" in compose
