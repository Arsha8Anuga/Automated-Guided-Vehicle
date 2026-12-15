"""
Suite Pengujian Otomatis Backend SCADA & MES — AGV Kelompok 1.
Menggunakan `mongomock` dan `mock_mqtt=True` agar seluruh pengujian berjalan mandiri
tanpa bergantung pada broker Mosquitto atau server MongoDB eksternal.

Cakupan Pengujian:
1. Seeding kontrak otomatis (`maps`, `edges`, `params`, `templates`, `users`) & SHA-256 kanonik.
2. Autentikasi JWT & RBAC peran (`viewer1`, `operator1`, `engineer1`), aturan parameter FR-28 (`O`, `S`, `A`),
   idempotensi perintah `cmd_id` (IF-22), dan pencatatan `audit_log`.
3. Siklus penuh Work Order `PRODUK-STD` (buat -> release -> dispatch FIFO -> mission 1 A->C ->
   proses stasiun C -> mission 2 C->G -> proses stasiun G -> mission 3 G->I -> WO COMPLETED).
4. Pengelolaan `arena/edges`: blokir operator (FR-24), deteksi halangan real-time (`edge_blocked_detected`),
   rumus exponential backoff T_n = min(T_0 * 2^(n-1), T_max), auto-reopen, dan penguncian permanen
   setelah mencapai `edge_block_repeat_limit = 3` (FR-25, FR-25a).
5. Downsampling telemetry 1 Hz, `agv_state_log`, WebSocket `/ws` snapshot & broadcast,
   perhitungan ETA teori (59.98 s untuk A->B->C, kontrak v1.2) + kalibrasi EWMA (alpha=0.2 setelah >= 3 sampel),
   serta akurasi perhitungan seluruh KPI MES & OEE Bagian 11 (CT_m, LT_u, Q_m, R_p, U, A, P, Q, OEE).
"""

from __future__ import annotations

import sys
from pathlib import Path
from typing import Any, Dict

import mongomock
import pytest
from fastapi.testclient import TestClient

# Pastikan direktori `server/backend` ada di sys.path baik saat dijalankan dari root maupun server/backend
BACKEND_DIR = Path(__file__).resolve().parent.parent
if str(BACKEND_DIR) not in sys.path:
    sys.path.insert(0, str(BACKEND_DIR))

from database import compute_canonical_map_sha256, load_all_contracts  # noqa: E402
from kpi_calculator import calculate_mission_eta, update_edge_ewma  # noqa: E402
from main import create_app  # noqa: E402
from mqtt_bridge import calculate_exponential_backoff_s  # noqa: E402


@pytest.fixture()
def test_env():
    """Menyiapkan aplikasi FastAPI dengan database `mongomock` terisolasi dan mock MQTT."""
    mock_client = mongomock.MongoClient()
    db = mock_client["agv_kelompok1_test"]
    app = create_app(db=db, mock_mqtt=True)
    client = TestClient(app)
    return {
        "app": app,
        "client": client,
        "db": db,
        "mqtt_bridge": app.state.mqtt_bridge,
        "mes_service": app.state.mes_service,
        "scada_service": app.state.scada_service,
        "ws_hub": app.state.ws_hub,
    }


def _login_headers(client: TestClient, username: str, password: str) -> Dict[str, str]:
    resp = client.post("/api/auth/login", json={"username": username, "password": password})
    assert resp.status_code == 200, resp.text
    token = resp.json()["access_token"]
    return {"Authorization": f"Bearer {token}"}


def _agv_reports_status(mqtt_bridge, ts: int = 1791370000000, prefix: str = "agv/1", **overrides: Any) -> None:
    """
    Mensimulasikan laporan `status` dari AGV (HP agent). Sejak revisi 13 Nov backend tidak lagi
    mengubah state/mode sendiri saat perintah dikirim; hanya laporan AGV yang mengubah snapshot.
    """
    payload: Dict[str, Any] = {
        "v": 1,
        "ts": ts,
        "seq": 1,
        "src": "hp",
        "state": "IDLE",
        "mode": "AUTO",
        "ready": True,
        "pose_valid": True,
        "map_version": 1,
        "active_alarms": [],
    }
    payload.update(overrides)
    mqtt_bridge.handle_incoming_message(f"{prefix}/status", payload)


# =============================================================================
# 1. Pengujian Seeding Kontrak Awal
# =============================================================================
def test_startup_contract_seeding(test_env):
    db = test_env["db"]
    contracts = load_all_contracts()

    # 1. Koleksi `maps`: map_v1.json berstatus ACTIVE + sha256 kanonik
    active_map = db["maps"].find_one({"state": "ACTIVE"})
    assert active_map is not None
    assert active_map["map_version"] == 1
    expected_sha = compute_canonical_map_sha256(contracts["map_v1"])
    assert active_map["sha256"] == expected_sha
    assert len(active_map["map"]["nodes"]) == 9
    assert len(active_map["map"]["edges"]) == 12

    # 2. Koleksi `edges`: 12 edge diinisialisasi
    edges = list(db["edges"].find({}))
    assert len(edges) == 12
    edge_ids = {e["id"] for e in edges}
    assert "A-B" in edge_ids and "E-H" in edge_ids and "F-I" in edge_ids

    # 3. Koleksi `params`: seluruh parameter dari default_params.json beserta kelas O, S, A
    params = list(db["params"].find({}))
    assert len(params) == len(contracts["default_params"]["params"])
    classes = {p["key"]: p["class"] for p in params}
    assert classes["obstacle_wait_s"] == "O"
    assert classes["v_max"] == "S"
    assert classes["cmd_timeout_ms"] == "A"

    # 4. Koleksi `templates`: template default PRODUK-STD (5 langkah)
    tpl = db["templates"].find_one({"name": "PRODUK-STD"})
    assert tpl is not None
    assert len(tpl["steps"]) == 5
    assert tpl["steps"][0] == {"step_no": 1, "type": "transport", "from": "A", "to": "C"}
    assert tpl["steps"][1] == {"step_no": 2, "type": "process", "station": "C"}
    assert tpl["steps"][2] == {"step_no": 3, "type": "transport", "from": "C", "to": "G"}
    assert tpl["steps"][3] == {"step_no": 4, "type": "process", "station": "G"}
    assert tpl["steps"][4] == {"step_no": 5, "type": "transport", "from": "G", "to": "I"}

    # 5. Koleksi `users`: 3 akun uji (viewer1, operator1, engineer1)
    users = {u["username"]: u["role"] for u in db["users"].find({})}
    assert users == {
        "viewer1": "viewer",
        "operator1": "operator",
        "engineer1": "engineer",
    }


# =============================================================================
# 2. Pengujian Login JWT, RBAC Peran, Kelas Parameter FR-28, & Idempotensi IF-22
# =============================================================================
def test_login_rbac_fr28_params_and_cmd_idempotency(test_env):
    client: TestClient = test_env["client"]
    db = test_env["db"]
    mqtt_bridge = test_env["mqtt_bridge"]

    # Login gagal dengan password salah
    bad_login = client.post("/api/auth/login", json={"username": "operator1", "password": "wrong-password"})
    assert bad_login.status_code == 401

    viewer_hdr = _login_headers(client, "viewer1", "viewer123")
    operator_hdr = _login_headers(client, "operator1", "operator123")
    engineer_hdr = _login_headers(client, "engineer1", "engineer123")

    # Viewer boleh GET /api/agv/1 namun ditolak (403) saat kirim perintah atau buat WO
    # (Revisi 13 Nov) Sebelum ada pesan dari AGV, snapshot berstatus UNKNOWN/offline, bukan IDLE.
    r_view = client.get("/api/agv/1", headers=viewer_hdr)
    assert r_view.status_code == 200
    assert r_view.json()["state"] == "UNKNOWN"

    # AGV melapor: IDLE, mode AUTO
    _agv_reports_status(mqtt_bridge)
    assert client.get("/api/agv/1", headers=viewer_hdr).json()["state"] == "IDLE"

    r_view_cmd = client.post(
        "/api/agv/1/commands",
        json={"cmd_id": "C-VIEW-1", "type": "stop", "args": {}},
        headers=viewer_hdr,
    )
    assert r_view_cmd.status_code == 403

    r_view_wo = client.post(
        "/api/mes/work-orders",
        json={"template": "PRODUK-STD", "qty": 1},
        headers=viewer_hdr,
    )
    assert r_view_wo.status_code == 403

    # Aturan Parameter FR-28:
    # - Kelas O (`obstacle_wait_s`): operator boleh mengubah
    r_param_o = client.put(
        "/api/params",
        json={"key": "obstacle_wait_s", "value": 15},
        headers=operator_hdr,
    )
    assert r_param_o.status_code == 200
    assert r_param_o.json()["value"] == 15

    # - Kelas A (`cmd_timeout_ms`): konstanta firmware absolut, bahkan engineer pun ditolak (403)
    r_param_a = client.put(
        "/api/params",
        json={"key": "cmd_timeout_ms", "value": 300},
        headers=engineer_hdr,
    )
    assert r_param_a.status_code == 403

    # - Kelas S (`v_max`): operator ditolak (403), engineer di mode AUTO juga ditolak (403)
    r_param_s_op = client.put(
        "/api/params",
        json={"key": "v_max", "value": 0.22},
        headers=operator_hdr,
    )
    assert r_param_s_op.status_code == 403

    r_param_s_eng_auto = client.put(
        "/api/params",
        json={"key": "v_max", "value": 0.22},
        headers=engineer_hdr,
    )
    assert r_param_s_eng_auto.status_code == 403

    # Pindah mode ke MAINTENANCE oleh engineer (AGV sedang IDLE/diam)
    r_mode_maint = client.post(
        "/api/agv/1/commands",
        json={"cmd_id": "C-MAINT-01", "type": "set_mode", "args": {"mode": "MAINTENANCE"}},
        headers=engineer_hdr,
    )
    assert r_mode_maint.status_code == 200
    assert r_mode_maint.json()["status"] == "pending"
    # (Revisi 13 Nov) Mode baru berlaku setelah AGV sendiri meng-ack dan melaporkannya lewat `status`
    assert client.get("/api/agv/1", headers=viewer_hdr).json()["mode"] == "AUTO"
    mqtt_bridge.handle_incoming_message(
        "agv/1/cmd/ack",
        {"v": 1, "ts": 1791370001000, "seq": 1, "src": "hp", "cmd_id": "C-MAINT-01", "result": "done", "reason": None},
    )
    _agv_reports_status(mqtt_bridge, ts=1791370001100, mode="MAINTENANCE", ready=False)
    assert client.get("/api/agv/1", headers=viewer_hdr).json()["mode"] == "MAINTENANCE"

    # Sekarang engineer di mode MAINTENANCE berhasil mengubah parameter kelas S (`v_max` & `obstacle_zone_cm`)
    r_param_s_ok = client.put(
        "/api/params",
        json={"key": "v_max", "value": 0.22},
        headers=engineer_hdr,
    )
    assert r_param_s_ok.status_code == 200
    assert r_param_s_ok.json()["value"] == 0.22

    # Validasi batas minimum PR-16: `obstacle_zone_cm` < 20 ditolak (400)
    r_param_min_fail = client.put(
        "/api/params",
        json={"key": "obstacle_zone_cm", "value": 15},
        headers=engineer_hdr,
    )
    assert r_param_min_fail.status_code == 400

    # Idempotensi `cmd_id` (IF-22): kirim ulang `cmd_id` yang sama tidak mem-publish ulang ke MQTT
    pub_count_before = len([m for m in mqtt_bridge.published_messages if m["topic"] == "agv/1/cmd"])
    r_dup = client.post(
        "/api/agv/1/commands",
        json={"cmd_id": "C-MAINT-01", "type": "set_mode", "args": {"mode": "MAINTENANCE"}},
        headers=engineer_hdr,
    )
    pub_count_after = len([m for m in mqtt_bridge.published_messages if m["topic"] == "agv/1/cmd"])
    assert r_dup.status_code == 200
    assert r_dup.json()["duplicate"] is True
    assert pub_count_after == pub_count_before

    # Kembalikan mode ke AUTO dan pastikan audit_log tercatat
    client.post(
        "/api/agv/1/commands",
        json={"cmd_id": "C-AUTO-01", "type": "set_mode", "args": {"mode": "AUTO"}},
        headers=engineer_hdr,
    )
    audit_count = db["audit_log"].count_documents({})
    assert audit_count >= 4


# =============================================================================
# 3. Pengujian Siklus Penuh Work Order `PRODUK-STD` & Antrean Mission FIFO
# =============================================================================
def test_work_order_produk_std_full_lifecycle(test_env):
    client: TestClient = test_env["client"]
    mqtt_bridge = test_env["mqtt_bridge"]
    operator_hdr = _login_headers(client, "operator1", "operator123")

    # Pastikan AGV siap di mode AUTO, state IDLE, ready=True, map_version=1
    t0 = 1791371000000
    mqtt_bridge.handle_incoming_message(
        "agv/1/status",
        {
            "v": 1,
            "ts": t0,
            "seq": 1,
            "src": "hp",
            "state": "IDLE",
            "mode": "AUTO",
            "ready": True,
            "pose_valid": True,
            "map_version": 1,
            "active_alarms": [],
        },
    )

    # 1. Buat Work Order PRODUK-STD (1 unit)
    r_create = client.post(
        "/api/mes/work-orders",
        json={"template": "PRODUK-STD", "qty": 1, "wo_id": "WO-101"},
        headers=operator_hdr,
    )
    assert r_create.status_code == 201
    assert r_create.json()["status"] == "DRAFT"

    # 2. Release Work Order -> otomatis membuat dokumen unit & men-dispatch mission 1 (A -> C)
    r_rel = client.post("/api/mes/work-orders/WO-101/release", headers=operator_hdr)
    assert r_rel.status_code == 200
    rel_data = r_rel.json()
    assert len(rel_data["units"]) == 1
    unit_doc = rel_data["units"][0]
    assert len(unit_doc["steps"]) == 5

    # Mission pertama (A -> C) harus sudah ter-dispatch ke topik `agv/1/mission`
    m1_id = rel_data["dispatched_mission"]
    assert m1_id is not None
    published_missions = [m for m in mqtt_bridge.published_messages if m["topic"] == "agv/1/mission"]
    assert len(published_missions) >= 1
    assert published_missions[-1]["payload"]["mission_id"] == m1_id
    assert published_missions[-1]["payload"]["from"] == "A"
    assert published_missions[-1]["payload"]["to"] == "C"

    # 3. Simulasikan siklus Mission 1 (A -> C): ACCEPTED -> TO_PICKUP -> LOADING -> TO_DROPOFF -> UNLOADING -> COMPLETED
    def _simulate_mission_completion(mission_id: str, route: list[str], start_ts: int, duration_s: int = 50):
        mqtt_bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": start_ts + 1000, "src": "hp", "mission_id": mission_id, "status": "ACCEPTED", "route": route},
        )
        mqtt_bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": start_ts + 2000, "src": "hp", "mission_id": mission_id, "status": "TO_PICKUP", "route": route},
        )
        mqtt_bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": start_ts + 5000, "src": "hp", "mission_id": mission_id, "status": "LOADING", "route": route},
        )
        mqtt_bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": start_ts + 25000, "src": "hp", "mission_id": mission_id, "status": "TO_DROPOFF", "route": route},
        )
        mqtt_bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": start_ts + 35000, "src": "hp", "mission_id": mission_id, "status": "UNLOADING", "route": route},
        )
        # AGV kembali IDLE & ready saat mission COMPLETED
        end_ts = start_ts + duration_s * 1000
        mqtt_bridge.handle_incoming_message(
            "agv/1/status",
            {
                "ts": end_ts,
                "src": "hp",
                "state": "IDLE",
                "mode": "AUTO",
                "ready": True,
                "pose_valid": True,
                "map_version": 1,
                "active_alarms": [],
            },
        )
        mqtt_bridge.handle_incoming_message(
            "agv/1/mission/status",
            {"ts": end_ts, "src": "hp", "mission_id": mission_id, "status": "COMPLETED", "route": route},
        )
        return end_ts

    t1_end = _simulate_mission_completion(m1_id, ["A", "B", "C"], t0 + 1000, duration_s=50)

    # Setelah Mission 1 (A->C) selesai, langkah ke-2 (`WO-101-U1-S2`, proses di stasiun C) harus berstatus WAITING_PROCESS
    wos = client.get("/api/mes/work-orders", headers=operator_hdr).json()
    wo_101 = next(w for w in wos if w["wo_id"] == "WO-101")
    step2 = wo_101["units"][0]["steps"][1]
    assert step2["step_id"] == "WO-101-U1-S2"
    assert step2["type"] == "process"
    assert step2["station"] == "C"
    assert step2["status"] == "WAITING_PROCESS"

    # 4. Operator menyelesaikan langkah proses di stasiun C (`POST /api/mes/steps/WO-101-U1-S2/complete`)
    r_step2 = client.post("/api/mes/steps/WO-101-U1-S2/complete", headers=operator_hdr)
    assert r_step2.status_code == 200
    step2_res = r_step2.json()
    assert step2_res["status"] == "COMPLETED"
    m2_id = step2_res["next_mission"]["mission_id"]
    assert step2_res["next_mission"]["from"] == "C"
    assert step2_res["next_mission"]["to"] == "G"
    assert step2_res["dispatched_mission"] == m2_id

    # 5. Simulasikan penyelesaian Mission 2 (C -> G)
    t2_end = _simulate_mission_completion(m2_id, ["C", "B", "A", "D", "G"], t1_end + 5000, duration_s=60)

    # 6. Operator menyelesaikan langkah proses ke-4 di stasiun G (`POST /api/mes/steps/WO-101-U1-S4/complete`)
    r_step4 = client.post("/api/mes/steps/WO-101-U1-S4/complete", headers=operator_hdr)
    assert r_step4.status_code == 200
    step4_res = r_step4.json()
    m3_id = step4_res["next_mission"]["mission_id"]
    assert step4_res["next_mission"]["from"] == "G"
    assert step4_res["next_mission"]["to"] == "I"
    assert step4_res["dispatched_mission"] == m3_id

    # 7. Simulasikan penyelesaian Mission 3 (G -> I)
    _simulate_mission_completion(m3_id, ["G", "H", "I"], t2_end + 5000, duration_s=50)

    # 8. Pastikan Unit 1 dan Work Order WO-101 berstatus COMPLETED!
    wos_final = client.get("/api/mes/work-orders", headers=operator_hdr).json()
    wo_final = next(w for w in wos_final if w["wo_id"] == "WO-101")
    assert wo_final["status"] == "COMPLETED"
    assert wo_final["units"][0]["status"] == "COMPLETED"
    assert wo_final["units"][0]["lead_time_s"] is not None


# =============================================================================
# 4. Pengujian Blokir Edge, Exponential Backoff FR-25a, & Batas Pengulangan
# =============================================================================
def test_edge_block_exponential_backoff_and_repeat_limit(test_env):
    client: TestClient = test_env["client"]
    mqtt_bridge = test_env["mqtt_bridge"]
    operator_hdr = _login_headers(client, "operator1", "operator123")

    # Uji fungsi matematika rumus FR-25a: T_n = min(T_0 * 2^(n-1), T_max)
    assert calculate_exponential_backoff_s(1, t0_s=30, t_max_s=240) == 30.0
    assert calculate_exponential_backoff_s(2, t0_s=30, t_max_s=240) == 60.0
    assert calculate_exponential_backoff_s(3, t0_s=30, t_max_s=240) == 120.0
    assert calculate_exponential_backoff_s(4, t0_s=30, t_max_s=240) == 240.0
    assert calculate_exponential_backoff_s(5, t0_s=30, t_max_s=240) == 240.0

    base_ts = 1791372000000

    # Deteksi 1 pada edge E-H (n = 1 -> T_1 = 30 s, reopen_at_ts = base_ts + 30_000)
    mqtt_bridge.handle_incoming_message(
        "agv/1/event",
        {
            "v": 1,
            "ts": base_ts,
            "seq": 1,
            "src": "hp",
            "event": "edge_blocked_detected",
            "data": {"edge": ["E", "H"]},
        },
    )
    edges = {e["id"]: e for e in client.get("/api/edges", headers=operator_hdr).json()}
    eh = edges["E-H"]
    assert eh["blocked"] is True
    assert eh["source"] == "DETECTED"
    assert eh["repeat_count"] == 1
    assert eh["backoff_s"] == 30.0
    assert eh["reopen_at_ts"] == base_ts + 30_000
    assert eh["locked_permanent"] is False

    # Setelah 31 detik, auto-reopen membuka kembali edge E-H namun menyimpan repeat_count = 1
    reopened = mqtt_bridge.check_and_reopen_expired_edges(current_ts=base_ts + 31_000)
    assert "E-H" in reopened
    eh = {e["id"]: e for e in client.get("/api/edges", headers=operator_hdr).json()}["E-H"]
    assert eh["blocked"] is False
    assert eh["repeat_count"] == 1

    # Deteksi 2 berturut-turut pada edge E-H (n = 2 -> T_2 = 60 s, reopen_at_ts = t2 + 60_000)
    t2 = base_ts + 40_000
    mqtt_bridge.handle_incoming_message(
        "agv/1/event",
        {
            "v": 1,
            "ts": t2,
            "seq": 2,
            "src": "hp",
            "event": "edge_blocked_detected",
            "data": {"edge": "E-H"},
        },
    )
    eh = {e["id"]: e for e in client.get("/api/edges", headers=operator_hdr).json()}["E-H"]
    assert eh["blocked"] is True
    assert eh["repeat_count"] == 2
    assert eh["backoff_s"] == 60.0
    assert eh["reopen_at_ts"] == t2 + 60_000
    assert eh["locked_permanent"] is False

    # Auto-reopen setelah 61 detik
    mqtt_bridge.check_and_reopen_expired_edges(current_ts=t2 + 61_000)

    # Deteksi 3 berturut-turut (n = 3 == edge_block_repeat_limit = 3):
    # Edge terkunci permanen (locked_permanent = True, reopen_at_ts = None) sampai dibuka operator!
    t3 = t2 + 70_000
    mqtt_bridge.handle_incoming_message(
        "agv/1/event",
        {
            "v": 1,
            "ts": t3,
            "seq": 3,
            "src": "hp",
            "event": "edge_blocked_detected",
            "data": {"edge": ["E", "H"]},
        },
    )
    eh = {e["id"]: e for e in client.get("/api/edges", headers=operator_hdr).json()}["E-H"]
    assert eh["blocked"] is True
    assert eh["repeat_count"] == 3
    assert eh["backoff_s"] == 120.0
    assert eh["reopen_at_ts"] is None
    assert eh["locked_permanent"] is True

    # Bahkan setelah 1000 detik berlalu, edge TIDAK dibuka otomatis karena sudah mencapai batas pengulangan
    reopened_after_limit = mqtt_bridge.check_and_reopen_expired_edges(current_ts=t3 + 1_000_000)
    assert "E-H" not in reopened_after_limit
    eh = {e["id"]: e for e in client.get("/api/edges", headers=operator_hdr).json()}["E-H"]
    assert eh["blocked"] is True

    # Operator membuka kembali edge E-H melalui PUT /api/edges/E-H -> ter-reset bersih
    r_unblock = client.put("/api/edges/E-H", json={"blocked": False, "urgent": False}, headers=operator_hdr)
    assert r_unblock.status_code == 200
    assert r_unblock.json()["blocked"] is False
    assert r_unblock.json()["repeat_count"] == 0
    assert r_unblock.json()["locked_permanent"] is False

    # Pastikan `arena/edges` dipublikasikan sebagai retained MQTT message
    arena_edges_msgs = [m for m in mqtt_bridge.published_messages if m["topic"] == "arena/edges"]
    assert len(arena_edges_msgs) >= 4
    assert arena_edges_msgs[-1]["retain"] is True


# =============================================================================
# 5. Pengujian ETA Teori, Kalibrasi EWMA, Downsampling Telemetry, WebSocket, & KPI/OEE
# =============================================================================
def test_eta_ewma_telemetry_ws_and_kpi_oee_accuracy(test_env):
    client: TestClient = test_env["client"]
    db = test_env["db"]
    mqtt_bridge = test_env["mqtt_bridge"]
    viewer_hdr = _login_headers(client, "viewer1", "viewer123")
    operator_hdr = _login_headers(client, "operator1", "operator123")

    # 1. Verifikasi rumus ETA teori Bagian 11 untuk A -> B -> C (tanpa belok):
    # Kontrak v1.2 (v_edge 0.12, v_approach 0.06, perlambatan efektif 18,7 cm, node_overhead 0,10 s):
    # 200/12 + 2*(1.5583 + 0.10) + 20 + 20 = 59.9833 s
    edges_initial = client.get("/api/edges", headers=viewer_hdr).json()
    params_map = {p["key"]: p["value"] for p in client.get("/api/params", headers=viewer_hdr).json()}
    eta_theory = calculate_mission_eta(["A", "B", "C"], edges_initial, params_map)
    eta_v11 = 200.0 / 12.0 + 2 * (0.157 * (1 / 0.06 - 1 / 0.12) + 0.10) + 40.0
    t_edge = 100.0 / 12.0  # 8.3333 s per edge 100 cm
    assert eta_theory["eta_s"] == pytest.approx(eta_v11, abs=1e-3)
    assert eta_theory["method"] == "THEORY"

    # 2. Verifikasi Kalibrasi EWMA (alpha = 0.2 setelah >= 3 sampel pada edge A-B):
    # Sampel 1 & 2 belum menggeser ETA dari nilai teori (8.33 s), sampel ke-3 mengaktifkan EWMA!
    update_edge_ewma(db, "A-B", 10.0)  # sample 1: ewma = 0.8*8.3333 + 0.2*10 = 8.6667
    update_edge_ewma(db, "A-B", 10.0)  # sample 2: ewma = 0.8*8.6667 + 0.2*10 = 8.9333
    edges_2 = client.get("/api/edges", headers=viewer_hdr).json()
    assert calculate_mission_eta(["A", "B", "C"], edges_2, params_map)["eta_s"] == pytest.approx(eta_v11, abs=1e-3)

    update_edge_ewma(db, "A-B", 10.0)  # sample 3: ewma = 0.8*8.9333 + 0.2*10 = 9.1467
    edges_3 = client.get("/api/edges", headers=viewer_hdr).json()
    eta_calibrated = calculate_mission_eta(["A", "B", "C"], edges_3, params_map)
    ewma_3 = 0.8 * (0.8 * (0.8 * t_edge + 2.0) + 2.0) + 2.0
    assert eta_calibrated["method"] == "EWMA"
    assert eta_calibrated["eta_s"] == pytest.approx(eta_v11 + (ewma_3 - t_edge), abs=1e-3)

    # 3. Verifikasi Downsampling Telemetry 1 Hz (5 pesan dalam 800 ms hanya disimpan 1 kali, pesan ke-6 pada +1100 ms disimpan)
    t_base = 1791375000000
    for offset_ms in (0, 200, 400, 600, 800, 1100):
        mqtt_bridge.handle_incoming_message(
            "agv/1/telemetry",
            {
                "v": 1,
                "ts": t_base + offset_ms,
                "seq": offset_ms,
                "src": "hp",
                "state": "MOVING",
                "mode": "AUTO",
                "pose": {"node": None, "edge": ["A", "B"], "s_cm": 20.0, "x_cm": 60.0, "y_cm": 40.0, "theta_deg": 0.0},
                "vel": {"v_mms": 120, "w_mrads": 0},
                "battery": {"soc": 0.85, "v": 13.2, "i_a": 1.1, "level": "OK"},
                "payload": {"present": True, "weight_g": 800},
                "temp_c": {"driver": 40.0, "battery": 32.0},
            },
        )
    assert db["telemetry"].count_documents({}) == 2

    # 4. Verifikasi WebSocket `/ws`: kirim `snapshot` lengkap saat terhubung
    # (Revisi 13 Nov) `/ws` sekarang mewajibkan `?token=<jwt>`
    ws_token = viewer_hdr["Authorization"].split(" ", 1)[1]
    with client.websocket_connect(f"/ws?token={ws_token}") as ws:
        first_msg = ws.receive_json()
        assert first_msg["type"] == "snapshot"
        assert "agv" in first_msg["data"]
        assert "edges" in first_msg["data"]
        assert "kpi" in first_msg["data"]

    # 5. Verifikasi Akurasi Perhitungan KPI & OEE Bagian 11:
    # Bersihkan koleksi transaksional untuk skenario perhitungan eksak
    db["missions"].delete_many({})
    db["units"].delete_many({})
    db["work_orders"].delete_many({})
    db["agv_state_log"].delete_many({})

    # Rentang evaluasi: 3600 detik (1 jam: t = 1_000_000 ms s/d 4_600_000 ms)
    # Selama 3600 s tersedia, AGV mengalami FAULT selama 360 s (10% waktu) -> Availability A = (3600 - 360)/3600 = 0.90
    t_start = 1_000_000
    t_end = 4_600_000
    db["agv_state_log"].insert_many([
        {"ts": t_start, "state": "IDLE", "mode": "AUTO", "online": True},
        {"ts": t_start + 1_000_000, "state": "FAULT", "mode": "AUTO", "online": True},
        {"ts": t_start + 1_360_000, "state": "IDLE", "mode": "AUTO", "online": True},
    ])

    # Buat 2 mission selesai tanpa insiden:
    # - Mission 1: queued=1_000_000, dispatched=1_010_000 (Q_m=10s), completed=1_070_000 (CT_m=60s), theory_eta_s=54.0s
    # - Mission 2: queued=2_000_000, dispatched=2_020_000 (Q_m=20s), completed=2_060_000 (CT_m=40s), theory_eta_s=36.0s
    # Total CT_m = 100s, rata-rata CT_m = 50s, rata-rata Q_m = 15s.
    # (Revisi 13 Nov) Acuan Performance = ETA TEORI tetap (`theory_eta_s`), bukan `eta_s` hasil kalibrasi EWMA.
    # `eta_s` sengaja diisi sama dengan waktu aktual (seolah EWMA sudah "belajar") untuk membuktikan
    # bahwa nilai itu tidak lagi dipakai: kalau dipakai, P akan menjadi 1.0.
    # Total teori = 90s, Total Actual = 100s -> Performance P = min(1, 90 / 100) = 0.90
    # Tambah 1 mission selesai tetapi dengan insiden BUMPER, dan 1 mission FAILED:
    # Total mission dievaluasi = 3 selesai + 1 gagal = 4; tanpa insiden = 2 -> Quality Q = 2 / 4 = 0.50
    # OEE = A * P * Q = 0.90 * 0.90 * 0.50 = 0.405
    db["missions"].insert_many([
        {
            "mission_id": "M-KPI-1",
            "status": "COMPLETED",
            "queued_at": t_start,
            "dispatched_at": t_start + 10_000,
            "completed_at": t_start + 70_000,
            "eta_s": 60.0,
            "theory_eta_s": 54.0,
            "alarms": [],
            "had_incident": False,
        },
        {
            "mission_id": "M-KPI-2",
            "status": "COMPLETED",
            "queued_at": t_start + 500_000,
            "dispatched_at": t_start + 520_000,
            "completed_at": t_start + 560_000,
            "eta_s": 40.0,
            "theory_eta_s": 36.0,
            "alarms": [],
            "had_incident": False,
        },
        {
            "mission_id": "M-KPI-3",
            "status": "COMPLETED",
            "queued_at": t_start + 600_000,
            "dispatched_at": t_start + 610_000,
            "completed_at": t_start + 690_000,  # CT_m = 80s, theory_eta_s = 72s
            "eta_s": 80.0,
            "theory_eta_s": 72.0,
            "alarms": ["BUMPER"],
            "had_incident": True,
        },
        {
            "mission_id": "M-KPI-4",
            "status": "FAILED",
            "queued_at": t_start + 700_000,
            "dispatched_at": t_start + 705_000,
            "completed_at": t_start + 720_000,
            "eta_s": 50.0,
            "alarms": [],
            "had_incident": True,
        },
    ])

    # 2 unit selesai dalam periode 1 jam -> R_p = 2.0 unit/jam, LT_u rata-rata = 300 s
    db["work_orders"].insert_one({"wo_id": "WO-KPI", "status": "COMPLETED", "released_at": t_start})
    db["units"].insert_many([
        {"unit_id": "WO-KPI-U1", "wo_id": "WO-KPI", "status": "COMPLETED", "wo_released_at": t_start, "completed_at": t_start + 250_000},
        {"unit_id": "WO-KPI-U2", "wo_id": "WO-KPI", "status": "COMPLETED", "wo_released_at": t_start, "completed_at": t_start + 350_000},
    ])

    kpi_resp = client.get(f"/api/mes/kpi?from={t_start}&to={t_end}", headers=operator_hdr)
    assert kpi_resp.status_code == 200
    kpi: Dict[str, Any] = kpi_resp.json()

    # CT_m rata-rata dari 3 mission selesai (60 + 40 + 80) / 3 = 60.0 s; total = 180.0 s
    assert kpi["ct_m_s"] == pytest.approx(60.0, abs=1e-2)
    assert kpi["total_cycle_time_s"] == pytest.approx(180.0, abs=1e-2)
    # LT_u rata-rata dari 2 unit selesai (250 + 350) / 2 = 300.0 s
    assert kpi["lt_u_s"] == pytest.approx(300.0, abs=1e-2)
    # Q_m rata-rata dari 3 mission selesai (10 + 20 + 10) / 3 = 13.333 s
    assert kpi["q_m_s"] == pytest.approx(13.333, abs=1e-2)
    # Production rate R_p = 2 unit / 1 jam = 2.0 unit/jam
    assert kpi["r_p_unit_per_hour"] == pytest.approx(2.0, abs=1e-3)
    # Utilisasi U = 180 / 3600 = 0.05
    assert kpi["utilization"] == pytest.approx(0.05, abs=1e-3)
    # Availability A = (3600 - 360) / 3600 = 0.90
    assert kpi["availability"] == pytest.approx(0.90, abs=1e-3)
    # Performance P = (54 + 36 + 72) / (60 + 40 + 80) = 162 / 180 = 0.90
    assert kpi["performance"] == pytest.approx(0.90, abs=1e-3)
    # Quality Q = 2 / (3 + 1) = 0.50
    assert kpi["quality"] == pytest.approx(0.50, abs=1e-3)
    # OEE = 0.90 * 0.90 * 0.50 = 0.405
    assert kpi["oee"] == pytest.approx(0.405, abs=1e-3)


# =============================================================================
# 6. Pengujian Siklus Alarm, Sinkronisasi Peta Bagian 9b, & Proteksi Dispatcher
# =============================================================================
def test_alarms_map_sync_and_dispatcher_guards(test_env):
    client: TestClient = test_env["client"]
    mqtt_bridge = test_env["mqtt_bridge"]
    operator_hdr = _login_headers(client, "operator1", "operator123")
    engineer_hdr = _login_headers(client, "engineer1", "engineer123")

    ts = 1791378000000

    # 1. Siklus Alarm: raise -> list active -> ack -> clear
    mqtt_bridge.handle_incoming_message(
        "agv/1/alarm",
        {
            "v": 1,
            "ts": ts,
            "seq": 1,
            "src": "stm",
            "alarm_id": "A-000777",
            "code": "OBSTACLE",
            "severity": "WARNING",
            "active": True,
            "data": {"edge": ["A", "B"], "distance_cm": 25},
        },
    )
    active_alarms = client.get("/api/alarms?active=true", headers=operator_hdr).json()
    assert any(a["alarm_id"] == "A-000777" for a in active_alarms)

    r_ack = client.post("/api/alarms/A-000777/ack", headers=operator_hdr)
    assert r_ack.status_code == 200
    assert r_ack.json()["ack_by"] == "operator1"

    mqtt_bridge.handle_incoming_message(
        "agv/1/alarm",
        {"v": 1, "ts": ts + 2000, "seq": 2, "src": "stm", "alarm_id": "A-000777", "code": "OBSTACLE", "active": False},
    )
    active_after_clear = client.get("/api/alarms?active=true", headers=operator_hdr).json()
    assert not any(a["alarm_id"] == "A-000777" for a in active_after_clear)

    # 2. Sinkronisasi Peta Bagian 9b: event `node_learned` -> draf peta -> publish -> `agv/1/map/ack` LOADED
    mqtt_bridge.handle_incoming_message(
        "agv/1/event",
        {
            "v": 1,
            "ts": ts + 3000,
            "seq": 10,
            "src": "hp",
            "event": "node_learned",
            "data": {"node": "A", "rfid_uid": "04A1B2C3D4", "mag_heading_deg": 2.5},
        },
    )
    drafts = client.get("/api/map/drafts", headers=engineer_hdr).json()
    assert len(drafts) == 1
    draft_id = drafts[0]["draft_id"]

    r_pub = client.post(f"/api/map/drafts/{draft_id}/publish", headers=engineer_hdr)
    assert r_pub.status_code == 200
    assert r_pub.json()["state"] == "PENDING"
    assert r_pub.json()["map_version"] == 2
    new_sha = r_pub.json()["sha256"]

    # HP agent mengirim `agv/1/map/ack` LOADED
    mqtt_bridge.handle_incoming_message(
        "agv/1/map/ack",
        {
            "v": 1,
            "ts": ts + 5000,
            "seq": 11,
            "src": "hp",
            "map_version": 2,
            "sha256": new_sha,
            "result": "LOADED",
            "reason": None,
        },
    )
    sync_status = client.get("/api/map/sync-status", headers=operator_hdr).json()
    assert sync_status["synced"] is True
    assert sync_status["backend_map_version"] == 2
    assert sync_status["agv_map_version"] == 2


def test_auto_station_mode_toggle_mqtt_sync_and_auto_complete(test_env):
    import time

    client = test_env["client"]
    mqtt_bridge = test_env["mqtt_bridge"]
    mes_service = test_env["mes_service"]
    db = test_env["db"]

    viewer_hdr = _login_headers(client, "viewer1", "viewer123")
    operator_hdr = _login_headers(client, "operator1", "operator123")

    # Viewer hanya boleh GET, dilarang POST toggle
    assert client.get("/api/mes/auto-station", headers=viewer_hdr).json()["enabled"] is False
    assert client.post("/api/mes/auto-station", json={"enabled": True}, headers=viewer_hdr).status_code == 403

    # Percepat delay khusus uji unit agar eksekusi tetap singkat
    mes_service.auto_station_delay_s = 0.2

    # Operator menyalakan Mode Auto-Station -> retained MQTT + WS
    r_on = client.post("/api/mes/auto-station", json={"enabled": True}, headers=operator_hdr)
    assert r_on.status_code == 200
    assert r_on.json()["enabled"] is True
    demo_msgs = [m for m in mqtt_bridge.published_messages if m["topic"] == "arena/demo/auto_station"]
    assert demo_msgs and demo_msgs[-1]["retain"] is True
    assert demo_msgs[-1]["payload"]["enabled"] is True

    # Pastikan AGV READY dan buat Work Order PRODUK-STD (1 unit)
    mqtt_bridge.handle_incoming_message(
        "agv/1/status",
        {"ts": 2000000, "state": "IDLE", "substate": None, "stm_state": "DISABLED", "mode": "AUTO", "ready": True, "pose_valid": True, "map_version": 1, "active_alarms": []},
    )
    wo = client.post("/api/mes/work-orders", json={"template": "PRODUK-STD", "qty": 1}, headers=operator_hdr).json()
    rel = client.post(f"/api/mes/work-orders/{wo['wo_id']}/release", headers=operator_hdr).json()
    m1_id = rel["queued_missions"][0]

    # Simulasikan AGV menyelesaikan mission 1 (A->C) sehingga Step 2 (Proses C) menjadi WAITING_PROCESS
    mqtt_bridge.handle_incoming_message(
        "agv/1/mission/status",
        {"ts": 2005000, "mission_id": m1_id, "status": "COMPLETED", "route": ["A", "B", "C"]},
    )
    mqtt_bridge.handle_incoming_message(
        "agv/1/status",
        {"ts": 2005100, "state": "IDLE", "substate": None, "stm_state": "DISABLED", "mode": "AUTO", "ready": True, "pose_valid": True, "map_version": 1, "active_alarms": []},
    )

    # Tunggu sebentar agar background timer auto-station menuntaskan Proses C dan men-dispatch C->G
    deadline = time.monotonic() + 2.0
    next_m = None
    while time.monotonic() < deadline:
        next_m = db["missions"].find_one({"from": "C", "to": "G"})
        if next_m and next_m.get("status") == "DISPATCHED":
            break
        time.sleep(0.05)

    assert next_m is not None
    assert next_m["status"] == "DISPATCHED"

    # Sinkronisasi dua arah dari Unity ("src": "hp") mematikan toggle
    mqtt_bridge.handle_incoming_message(
        "arena/demo/auto_station",
        {"v": 1, "ts": 2006000, "seq": 1, "src": "hp", "enabled": False},
    )
    assert client.get("/api/mes/auto-station", headers=viewer_hdr).json()["enabled"] is False

