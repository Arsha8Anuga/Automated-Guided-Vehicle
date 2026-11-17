"""
Uji S6a (14 November 2026) — kontrak v1.2 dan acuan KPI dari simulator.

Cakupan:
 1. Parameter v1.2 ada di kontrak dengan kelas yang benar.
 2. Acuan waktu teori sama dengan waktu terukur simulator Unity (A->C 19,480 s, A->E 23,440 s tanpa load/unload).
 3. Jarak perlambatan efektif = max(approach_distance_cm, ir_offset + marker/2 - spot/2).
 4. Blok telemetri v1.2 (line, enc, imu, ml) diteruskan dan disimpan apa adanya; tanpa blok, nilainya None.
"""

from __future__ import annotations

import sys
from pathlib import Path

import mongomock
import pytest
from fastapi.testclient import TestClient

BACKEND_DIR = Path(__file__).resolve().parent.parent
if str(BACKEND_DIR) not in sys.path:
    sys.path.insert(0, str(BACKEND_DIR))

from database import load_all_contracts  # noqa: E402
from kpi_calculator import (  # noqa: E402
    calculate_mission_eta,
    compute_approach_delta_s,
    compute_effective_approach_distance_m,
    fixed_reference_params,
)
from main import create_app  # noqa: E402

T0 = 1791390000000

# Waktu misi terukur di simulator Unity (S6b, 17 Nov 2026), tanpa load/unload
SIM_A_TO_C_S = 19.480
SIM_A_TO_E_S = 23.440


@pytest.fixture()
def env():
    db = mongomock.MongoClient()["agv_kelompok1_s6a"]
    app = create_app(db=db, mock_mqtt=True)
    return {"client": TestClient(app), "db": db, "bridge": app.state.mqtt_bridge}


def _hdr(client: TestClient) -> dict:
    r = client.post("/api/auth/login", json={"username": "operator1", "password": "operator123"})
    assert r.status_code == 200, r.text
    return {"Authorization": f"Bearer {r.json()['access_token']}"}


def test_v12_params_present_with_classes():
    params = load_all_contracts()["default_params"]["params"]
    expected = {
        "ir_offset_cm": (10, "A"),
        "ir_spot_d_mm": (6, "A"),
        "ir_adc_white": (300, "O"),
        "ir_adc_black": (3800, "O"),
        "node_marker_cm": (12, "O"),
        "node_creep_margin_cm": (2, "S"),
        "pid_kp": (0.020, "O"),
        "pid_ki": (0.0, "O"),
        "pid_kd": (0.001, "O"),
        "pid_w_max": (0.50, "S"),
        "encoder_cpr": (5880, "A"),
        "rfid_read_radius_mm": (20, "O"),
        "rfid_search_mm": (80, "S"),
        "psi_align_max_deg": (0.05, "O"),
        "gyro_bias_gain": (0.5, "O"),
        "node_overhead_s": (0.10, "O"),
        "t_turn_90_s": (3.960, "O"),
        "t_turn_180_s": (7.095, "O"),
    }
    for key, (default, cls) in expected.items():
        assert (params[key]["default"], params[key]["class"]) == (default, cls), key
        assert params[key]["description"]
    # Parameter lama tidak berubah nilainya
    assert params["approach_distance_cm"]["default"] == 15
    assert params["heading_tolerance_deg"]["default"] == 12
    assert params["line_lost_cm"]["default"] == 5


def test_theory_reference_matches_simulator_times(env):
    edges = env["client"].get("/api/edges", headers=_hdr(env["client"])).json()
    p = fixed_reference_params()
    a_c = calculate_mission_eta(["A", "B", "C"], edges, p, t_load_s=0.0, t_unload_s=0.0)
    a_e = calculate_mission_eta(["A", "B", "E"], edges, p, t_load_s=0.0, t_unload_s=0.0)
    assert (a_c["n_90"], a_e["n_90"]) == (0, 1)
    assert a_c["theory_eta_s"] == pytest.approx(SIM_A_TO_C_S, abs=0.01)
    assert a_e["theory_eta_s"] == pytest.approx(SIM_A_TO_E_S, abs=0.01)


def test_effective_approach_distance():
    p = fixed_reference_params()
    assert compute_effective_approach_distance_m(p) == pytest.approx(0.157, abs=1e-9)
    assert compute_approach_delta_s(p) == pytest.approx(0.157 * (1 / 0.06 - 1 / 0.12), abs=1e-9)
    # Bila operator memperpanjang zona approach melebihi jarak NODE_CREEP, nilai operator yang dipakai
    p2 = dict(p, approach_distance_cm=25)
    assert compute_effective_approach_distance_m(p2) == pytest.approx(0.25, abs=1e-9)
    # Penanda node lebih besar menggeser awal perlambatan
    p3 = dict(p, node_marker_cm=16)
    assert compute_effective_approach_distance_m(p3) == pytest.approx(0.177, abs=1e-9)


def test_v12_telemetry_blocks_passthrough(env):
    client, db, bridge = env["client"], env["db"], env["bridge"]
    hdr = _hdr(client)

    agv = client.get("/api/agv/1", headers=hdr).json()
    assert (agv["line"], agv["enc"], agv["imu"], agv["ml"]) == (None, None, None, None)

    blocks = {
        "line": {"status": "LINE", "pos_mm": -0.4},
        "enc": {"ticks_l": 31200, "ticks_r": 31201, "cpr": 5880},
        "imu": {"yaw_deg": 0.02, "bias_est_dps": 0.0},
        "ml": {"anomaly_score": None},
    }
    bridge.handle_incoming_message(
        "sim/1/telemetry",
        {"v": 1, "ts": T0, "seq": 1, "src": "hp", "source": "sim", "state": "MOVING", "mode": "AUTO", **blocks},
    )
    sim = client.get("/api/agv/1?source=sim", headers=hdr).json()
    for key, value in blocks.items():
        assert sim[key] == value, key
    stored = db["telemetry"].find_one({"source": "sim"})
    for key, value in blocks.items():
        assert stored[key] == value, key

    # Telemetri tanpa blok v1.2 (firmware lama) tidak menghapus nilai terakhir dan tidak error
    bridge.handle_incoming_message(
        "sim/1/telemetry",
        {"v": 1, "ts": T0 + 2000, "seq": 2, "src": "hp", "source": "sim", "state": "MOVING", "mode": "AUTO"},
    )
    sim2 = client.get("/api/agv/1?source=sim", headers=hdr).json()
    assert sim2["enc"] == blocks["enc"]
    # Data real tidak tercampur
    real = client.get("/api/agv/1", headers=hdr).json()
    assert real["enc"] is None
