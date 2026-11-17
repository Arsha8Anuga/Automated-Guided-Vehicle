"""
Kalkulator ETA, Kalibrasi EWMA, Routing Dijkstra, dan KPI MES / OEE — AGV Kelompok 1.
Mengimplementasikan seluruh rumus Bagian 11 pada `docs/dokumen-agv.html` (FR-59, FR-62, FR-63, FR-64):
- ETA Teori:
  t_hat_m = sum(l_e / v_edge) + n_node * (dt_approach + t_node) + n_90 * t_90 + n_180 * t_180 + t_load + t_unload
  v1.2: dt_approach memakai jarak perlambatan efektif (NODE_CREEP mulai ir_offset + marker/2 sebelum node),
  t_node = node_overhead_s, dan t_90/t_180 dari parameter acuan yang terukur di simulator Unity.
- Kalibrasi EWMA per edge (alpha = 0.2 setelah >= 3 sampel):
  t_bar_e <- (1 - alpha) * t_bar_e + alpha * t_e
- KPI MES:
  * CT_m = t_completed - t_dispatched
  * LT_u = t_unit_completed - t_wo_released
  * Q_m  = t_dispatched - t_queued
  * R_p  = N_unit_completed / T_periode (unit/jam)
  * U    = sum(CT_m) / T_tersedia
  * A    = (T_tersedia - T_fault_safestop_estop) / T_tersedia
  * P    = min(1, sum(t_hat_m) / sum(t_m)), t_hat = ETA TEORI dengan parameter tetap (bukan ETA EWMA)
  * Q    = N_mission_tanpa_insiden / (N_mission_selesai + N_mission_gagal)
  * OEE  = A * P * Q
- Data kosong: A, P, Q, dan OEE bernilai None ("belum ada data"), tidak pernah 1.0.
- KPI dihitung per `source` ("real" / "sim") dan tidak pernah dicampur (kontrak v1.1).
"""

from __future__ import annotations

import heapq
import math
from typing import Any, Dict, List, Optional, Tuple

try:
    from .database import CONTRACTS, now_ms, strip_mongo_ids
except ImportError:
    from database import CONTRACTS, now_ms, strip_mongo_ids

EWMA_ALPHA = 0.2
EWMA_MIN_SAMPLES = 3
# Waktu putar di tempat (Bagian 11, FR-50). v1.2: nilai acuan diambil dari parameter kontrak
# `t_turn_90_s` / `t_turn_180_s` (terukur di simulator: putar 0,5 rad/s + fase cari garis + pengereman).
# Konstanta di bawah hanya cadangan bila parameter tidak tersedia, dan sama dengan default kontrak v1.2.
TURN_OMEGA_RAD_S = 0.5
DEFAULT_TURN_90_S = 3.99
DEFAULT_TURN_180_S = 7.13
DEFAULT_NODE_OVERHEAD_S = 0.10
DEFAULT_LOAD_S = 20.0
DEFAULT_UNLOAD_S = 20.0
# Insiden Quality (Bagian 11): PAYLOAD_LOST, BUMPER, atau gagal. TRAY_LIMIT tidak dipakai lagi (v1.1).
INCIDENT_ALARM_CODES = {"PAYLOAD_LOST", "BUMPER"}
DOWNTIME_STATES = {"FAULT", "SAFE_STOP", "E_STOP"}
DEFAULT_SOURCE = "real"
VALID_SOURCES = ("real", "sim")


def doc_source(doc: Optional[Dict[str, Any]]) -> str:
    """Sumber data sebuah dokumen; dokumen lama tanpa field `source` dianggap "real"."""
    return str((doc or {}).get("source") or DEFAULT_SOURCE)


def source_query(source: str) -> Dict[str, Any]:
    """Filter MongoDB per sumber data. Dokumen lama tanpa `source` ikut sumber "real"."""
    if source == "sim":
        return {"source": "sim"}
    return {"source": {"$ne": "sim"}}


def fixed_reference_params() -> Dict[str, Any]:
    """Parameter TETAP dari kontrak `default_params.json` (bukan nilai yang diubah operator)."""
    return {k: meta["default"] for k, meta in CONTRACTS["default_params"]["params"].items()}


def canonical_edge_id(node_u: str, node_v: str, edges: Optional[List[Dict[str, Any]]] = None) -> str:
    """Mengembalikan ID edge kanonik (mis. 'A-B') untuk pasangan dua node bersebelahan."""
    direct = f"{node_u}-{node_v}"
    reverse = f"{node_v}-{node_u}"
    if edges:
        known_ids = {e["id"] for e in edges}
        if direct in known_ids:
            return direct
        if reverse in known_ids:
            return reverse
    return direct if node_u <= node_v else reverse


def find_shortest_route(
    start_node: str,
    goal_node: str,
    edges: List[Dict[str, Any]],
    ignore_blocked: bool = False,
) -> Optional[List[str]]:
    """
    Menghitung rute terpendek dengan algoritma Dijkstra dari `start_node` ke `goal_node`
    menggunakan daftar `edges` aktif (mengabaikan edge yang `blocked == True`).
    """
    if start_node == goal_node:
        return [start_node]

    adj: Dict[str, List[Tuple[str, float]]] = {}
    for edge in edges:
        if not ignore_blocked and edge.get("blocked", False):
            continue
        u = edge["a"]
        v = edge["b"]
        cost = float(edge.get("length_cm", 100.0))
        adj.setdefault(u, []).append((v, cost))
        adj.setdefault(v, []).append((u, cost))

    for u in adj:
        adj[u].sort(key=lambda item: item[0])

    queue: List[Tuple[float, str, List[str]]] = [(0.0, start_node, [start_node])]
    visited: Dict[str, float] = {}

    while queue:
        cost, current, path = heapq.heappop(queue)
        if current == goal_node:
            return path
        if current in visited and visited[current] <= cost:
            continue
        visited[current] = cost
        for neighbor, weight in adj.get(current, []):
            new_cost = cost + weight
            if neighbor not in visited or new_cost < visited[neighbor]:
                heapq.heappush(queue, (new_cost, neighbor, path + [neighbor]))

    return None


def _directed_edge_heading(node_u: str, node_v: str, edge_doc: Dict[str, Any]) -> float:
    """Menghitung arah (derajat [0, 360)) ketika bergerak dari `node_u` ke `node_v`."""
    base_heading = float(edge_doc.get("heading_deg", 0.0))
    if edge_doc.get("a") == node_u and edge_doc.get("b") == node_v:
        return base_heading % 360.0
    return (base_heading + 180.0) % 360.0


def count_route_turns(route: List[str], edges_by_id: Dict[str, Dict[str, Any]]) -> Tuple[int, int]:
    """
    Menghitung jumlah belokan 90 derajat (`n_90`) dan putar balik 180 derajat (`n_180`)
    sepanjang `route` berdasarkan perubahan heading antar edge berurutan.
    """
    if len(route) < 3:
        return 0, 0

    n_90 = 0
    n_180 = 0
    prev_heading: Optional[float] = None

    for i in range(len(route) - 1):
        u, v = route[i], route[i + 1]
        eid = f"{u}-{v}" if f"{u}-{v}" in edges_by_id else f"{v}-{u}"
        edge_doc = edges_by_id.get(eid)
        if not edge_doc:
            continue
        heading = _directed_edge_heading(u, v, edge_doc)
        if prev_heading is not None:
            diff = abs((heading - prev_heading + 180.0) % 360.0 - 180.0)
            if abs(diff - 180.0) <= 25.0:
                n_180 += 1
            elif abs(diff - 90.0) <= 25.0:
                n_90 += 1
        prev_heading = heading

    return n_90, n_180


def compute_effective_approach_distance_m(params_map: Dict[str, Any]) -> float:
    """
    Jarak perlambatan efektif sebelum node (v1.2):
    d_eff = max(approach_distance_cm, ir_offset_cm + node_marker_cm / 2 - ir_spot_d_mm / 20)
    Array IR berada ir_offset di depan poros, sehingga penanda node terdeteksi (dan NODE_CREEP pada
    v_approach dimulai) saat poros masih sekitar 10 + 6 - 0,3 = 15,7 cm dari pusat node (ir_offset 10 cm sejak 17 Nov).
    """
    d_app_cm = float(params_map.get("approach_distance_cm", 15.0))
    creep_cm = (
        float(params_map.get("ir_offset_cm", 10.0))
        + float(params_map.get("node_marker_cm", 12.0)) / 2.0
        - float(params_map.get("ir_spot_d_mm", 6.0)) / 20.0
    )
    return max(d_app_cm, creep_cm) / 100.0


def compute_approach_delta_s(params_map: Dict[str, Any]) -> float:
    """
    Menghitung tambahan waktu melambat di node (Bagian 11):
    dt_approach = d_eff * (1 / v_app - 1 / v_edge)
    Default sejak 17 Nov (ir_offset 10 cm): 0.157 * (1 / 0.06 - 1 / 0.12) = 1.3083 s (v1.2 awal dengan 13 cm: 1.5583 s; v1.1 dengan 15 cm: 1.25 s)
    """
    d_app_m = compute_effective_approach_distance_m(params_map)
    v_edge = float(params_map.get("v_edge", 0.12))
    v_app = float(params_map.get("v_approach", 0.06))
    if v_edge <= 0 or v_app <= 0:
        return 1.25
    return max(0.0, d_app_m * ((1.0 / v_app) - (1.0 / v_edge)))


def get_effective_edge_time_s(edge_doc: Dict[str, Any], v_edge_ms: float = 0.12) -> float:
    """
    Mengembalikan waktu tempuh efektif satu edge (FR-59, Bagian 11):
    - Jika `sample_count >= 3` dan `ewma_time_s` tersedia, gunakan `ewma_time_s`.
    - Jika belum mencapai 3 sampel, gunakan waktu teori `l_e / v_edge`.
    """
    length_m = float(edge_doc.get("length_cm", 100.0)) / 100.0
    theory_s = length_m / max(v_edge_ms, 0.01)
    sample_count = int(edge_doc.get("sample_count", 0))
    ewma_s = edge_doc.get("ewma_time_s")
    if sample_count >= EWMA_MIN_SAMPLES and ewma_s is not None:
        return float(ewma_s)
    return float(theory_s)


def update_edge_ewma(db: Any, edge_id: str, elapsed_s: float, alpha: float = EWMA_ALPHA) -> Optional[Dict[str, Any]]:
    """
    Memperbarui statistik waktu tempuh edge dengan EWMA (alpha = 0.2):
    t_bar_e <- (1 - alpha) * t_bar_e + alpha * t_e
    Nilai teori dipakai untuk ETA sampai edge memiliki minimal 3 sampel (FR-59, Bagian 11).
    """
    edge_doc = db["edges"].find_one({"id": edge_id})
    if not edge_doc and "-" in edge_id:
        u, v = edge_id.split("-", 1)
        edge_doc = db["edges"].find_one({"id": f"{v}-{u}"})
    if not edge_doc:
        return None

    canonical_id = edge_doc["id"]
    samples: List[float] = list(edge_doc.get("samples", []))
    samples.append(float(elapsed_s))
    if len(samples) > 100:
        samples = samples[-100:]
    sample_count = int(edge_doc.get("sample_count", 0)) + 1

    theory_s = float(edge_doc.get("theory_time_s", 100.0 / 12.0))
    prev_ewma = float(edge_doc.get("ewma_time_s") if edge_doc.get("ewma_time_s") is not None else theory_s)
    if sample_count == 1:
        # Inisialisasi dari nilai teori lalu update EWMA dengan sampel pertama
        new_ewma = (1.0 - alpha) * theory_s + alpha * float(elapsed_s)
    else:
        new_ewma = (1.0 - alpha) * prev_ewma + alpha * float(elapsed_s)

    avg_s = sum(samples) / len(samples)
    updated_fields = {
        "sample_count": sample_count,
        "samples": samples,
        "avg_time_s": round(avg_s, 4),
        "ewma_time_s": round(new_ewma, 4),
        "updated_at": now_ms(),
    }
    db["edges"].update_one({"id": canonical_id}, {"$set": updated_fields})
    edge_doc.update(updated_fields)
    return edge_doc


def calculate_mission_eta(
    route: List[str],
    edges: List[Dict[str, Any]],
    params_map: Optional[Dict[str, Any]] = None,
    t_load_s: float = DEFAULT_LOAD_S,
    t_unload_s: float = DEFAULT_UNLOAD_S,
) -> Dict[str, Any]:
    """
    Menghitung ETA satu mission (Bagian 11, v1.2):
    t_hat_m = sum_{e in rute} t_bar_e + n_node * (dt_approach + t_node) + n_90 * t_90 + n_180 * t_180 + t_load + t_unload
    Contoh A -> C (rute ["A", "B", "C"], tanpa belok, v1.2):
    200/12 + 2*(1.5583 + 0.10) + 0 + 0 + 20 + 20 = 59.98 s
    (tanpa load/unload 19.98 s, sama dengan waktu terukur simulator Unity S3-S5).
    """
    params = params_map or {}
    v_edge = float(params.get("v_edge", 0.12))
    dt_approach = compute_approach_delta_s(params)
    t_node = float(params.get("node_overhead_s", DEFAULT_NODE_OVERHEAD_S))
    t_90 = float(params.get("t_turn_90_s", DEFAULT_TURN_90_S))
    t_180 = float(params.get("t_turn_180_s", DEFAULT_TURN_180_S))

    edges_by_id = {e["id"]: e for e in edges}
    edge_time_sum_s = 0.0
    theory_edge_sum_s = 0.0
    calibrated_edges = 0

    if len(route) >= 2:
        for i in range(len(route) - 1):
            u, v = route[i], route[i + 1]
            eid = canonical_edge_id(u, v, edges)
            edge_doc = edges_by_id.get(eid, {"length_cm": 100.0, "sample_count": 0})
            length_m = float(edge_doc.get("length_cm", 100.0)) / 100.0
            t_theory = length_m / max(v_edge, 0.01)
            theory_edge_sum_s += t_theory
            edge_time_sum_s += get_effective_edge_time_s(edge_doc, v_edge)
            if int(edge_doc.get("sample_count", 0)) >= EWMA_MIN_SAMPLES:
                calibrated_edges += 1

    n_node = max(0, len(route) - 1)
    n_90, n_180 = count_route_turns(route, edges_by_id)

    approach_total_s = n_node * (dt_approach + t_node)
    turn_total_s = n_90 * t_90 + n_180 * t_180

    eta_s = edge_time_sum_s + approach_total_s + turn_total_s + t_load_s + t_unload_s
    theory_eta_s = theory_edge_sum_s + approach_total_s + turn_total_s + t_load_s + t_unload_s

    return {
        "eta_s": round(eta_s, 3),
        "theory_eta_s": round(theory_eta_s, 3),
        "edge_time_s": round(edge_time_sum_s, 3),
        "approach_time_s": round(approach_total_s, 3),
        "turn_time_s": round(turn_total_s, 3),
        "load_time_s": round(t_load_s, 3),
        "unload_time_s": round(t_unload_s, 3),
        "n_node": n_node,
        "n_90": n_90,
        "n_180": n_180,
        "calibrated_edges": calibrated_edges,
        "method": "EWMA" if calibrated_edges > 0 else "THEORY",
    }


def calculate_theory_reference_s(route: List[str], edges: List[Dict[str, Any]]) -> Optional[float]:
    """
    Acuan TETAP Performance (Bagian 11): ETA teori satu mission dengan parameter tetap kontrak
    (panjang edge / v_edge + melambat di node + putar + load + unload).
    Tidak memakai statistik EWMA, supaya acuan tidak "belajar" dari waktu aktual.
    """
    if not route or len(route) < 2:
        return None
    return float(calculate_mission_eta(route, edges, fixed_reference_params())["theory_eta_s"])


def _compute_availability_and_available_time(
    state_logs: List[Dict[str, Any]],
    from_ts: int,
    to_ts: int,
    total_cycle_time_s: float,
) -> Tuple[float, float]:
    """
    Menghitung (T_tersedia_s, T_downtime_s) dari `agv_state_log` pada rentang [from_ts, to_ts].
    - T_tersedia: AGV online dan mode != MAINTENANCE.
    - T_downtime: AGV berada pada state FAULT, SAFE_STOP, atau E_STOP selama T_tersedia.
    Tanpa log state (belum ada data) T_tersedia = 0, sehingga Availability = None.
    """
    if not state_logs:
        return 0.0, 0.0

    sorted_logs = sorted(state_logs, key=lambda x: int(x.get("ts", 0)))

    # State awal pada `from_ts`: tidak diketahui/offline sampai ada log yang membuktikan sebaliknya
    current_state = "UNKNOWN"
    current_mode = "UNKNOWN"
    current_online = False

    for log in sorted_logs:
        ts = int(log.get("ts", 0))
        if ts <= from_ts:
            if log.get("state") is not None:
                current_state = str(log["state"])
            if log.get("mode") is not None:
                current_mode = str(log["mode"])
            if log.get("online") is not None:
                current_online = bool(log["online"])
        else:
            break

    t_available_ms = 0
    t_downtime_ms = 0
    cursor_ts = from_ts

    for log in sorted_logs:
        ts = int(log.get("ts", 0))
        if ts <= from_ts:
            continue
        seg_end = min(ts, to_ts)
        if seg_end > cursor_ts:
            dt = seg_end - cursor_ts
            if current_online and current_mode != "MAINTENANCE":
                t_available_ms += dt
                if current_state in DOWNTIME_STATES:
                    t_downtime_ms += dt
            cursor_ts = seg_end

        if log.get("state") is not None:
            current_state = str(log["state"])
        if log.get("mode") is not None:
            current_mode = str(log["mode"])
        if log.get("online") is not None:
            current_online = bool(log["online"])

        if cursor_ts >= to_ts:
            break

    if cursor_ts < to_ts:
        dt = to_ts - cursor_ts
        if current_online and current_mode != "MAINTENANCE":
            t_available_ms += dt
            if current_state in DOWNTIME_STATES:
                t_downtime_ms += dt

    t_available_s = t_available_ms / 1000.0
    t_downtime_s = t_downtime_ms / 1000.0

    return t_available_s, t_downtime_s


def calculate_kpi(
    db: Any,
    from_ts: Optional[int] = None,
    to_ts: Optional[int] = None,
    source: str = DEFAULT_SOURCE,
) -> Dict[str, Any]:
    """
    Menghitung seluruh KPI MES Bagian 11 pada rentang waktu `[from_ts, to_ts]`
    HANYA dari data ber-`source` yang diminta ("real" atau "sim"; tidak pernah dicampur):
    - CT_m (Cycle Time mission)
    - LT_u (Lead Time unit)
    - Q_m  (Queue Time mission)
    - R_p  (Production Rate dalam unit/jam)
    - U    (Utilisasi AGV)
    - A    (Availability)
    - P    (Performance)
    - Q    (Quality)
    - OEE  (A * P * Q)
    A, P, Q, dan OEE bernilai None bila tidak ada waktu tersedia / mission yang dievaluasi.
    """
    src_q = source_query(source)
    all_missions = strip_mongo_ids(list(db["missions"].find(src_q)))
    all_units = strip_mongo_ids(list(db["units"].find(src_q)))
    all_wos = {w["wo_id"]: w for w in strip_mongo_ids(list(db["work_orders"].find(src_q))) if "wo_id" in w}
    state_logs = strip_mongo_ids(list(db["agv_state_log"].find(src_q)))
    edges_all = strip_mongo_ids(list(db["edges"].find({})))

    # Filter rentang waktu jika diberikan
    def _in_range(ts_val: Optional[int]) -> bool:
        if ts_val is None:
            return True
        if from_ts is not None and ts_val < from_ts:
            return False
        if to_ts is not None and ts_val > to_ts:
            return False
        return True

    missions = [
        m for m in all_missions
        if _in_range(m.get("completed_at") or m.get("dispatched_at") or m.get("created_at"))
    ]
    units = [
        u for u in all_units
        if _in_range(u.get("completed_at") or u.get("created_at"))
    ]

    # 1. Cycle Time (CT_m) & Queue Time (Q_m)
    completed_missions = [m for m in missions if m.get("status") == "COMPLETED"]
    failed_missions = [m for m in missions if m.get("status") == "FAILED"]

    ct_list: List[float] = []
    qm_list: List[float] = []
    # Performance: hanya mission yang punya acuan teori tetap (theory_eta_s atau rute) yang dievaluasi
    ref_sum_s = 0.0
    actual_sum_s = 0.0

    for m in completed_missions:
        t_disp = m.get("dispatched_at")
        t_comp = m.get("completed_at")
        t_queued = m.get("queued_at") or m.get("created_at")

        if t_disp is not None and t_comp is not None and t_comp >= t_disp:
            ct_s = (float(t_comp) - float(t_disp)) / 1000.0
        elif m.get("cycle_time_s") is not None:
            ct_s = float(m["cycle_time_s"])
        else:
            ct_s = 0.0

        if ct_s > 0:
            ct_list.append(ct_s)
            ref_s = m.get("theory_eta_s")
            if ref_s is None:
                ref_s = calculate_theory_reference_s(list(m.get("route") or []), edges_all)
            if ref_s is not None and float(ref_s) > 0:
                ref_sum_s += float(ref_s)
                actual_sum_s += ct_s

        if t_disp is not None and t_queued is not None and t_disp >= t_queued:
            qm_s = (float(t_disp) - float(t_queued)) / 1000.0
            qm_list.append(qm_s)
        elif m.get("queue_time_s") is not None:
            qm_list.append(float(m["queue_time_s"]))

    avg_ct_s = (sum(ct_list) / len(ct_list)) if ct_list else 0.0
    total_ct_s = sum(ct_list)
    avg_qm_s = (sum(qm_list) / len(qm_list)) if qm_list else 0.0

    # 2. Lead Time Unit (LT_u = t_unit_selesai - t_WO_released)
    completed_units = [u for u in units if u.get("status") == "COMPLETED"]
    lt_list: List[float] = []
    for u in completed_units:
        t_u_done = u.get("completed_at")
        wo = all_wos.get(u.get("wo_id", ""), {})
        t_wo_rel = u.get("wo_released_at") or wo.get("released_at") or u.get("created_at")
        if t_u_done is not None and t_wo_rel is not None and t_u_done >= t_wo_rel:
            lt_list.append((float(t_u_done) - float(t_wo_rel)) / 1000.0)
        elif u.get("lead_time_s") is not None:
            lt_list.append(float(u["lead_time_s"]))

    avg_lt_s = (sum(lt_list) / len(lt_list)) if lt_list else 0.0

    # 3. Tentukan rentang waktu evaluasi (T_periode)
    timestamps: List[int] = []
    for m in missions:
        for k in ("created_at", "queued_at", "dispatched_at", "completed_at"):
            if m.get(k) is not None:
                timestamps.append(int(m[k]))
    for u in units:
        for k in ("created_at", "wo_released_at", "completed_at"):
            if u.get(k) is not None:
                timestamps.append(int(u[k]))
    for lg in state_logs:
        if lg.get("ts") is not None:
            timestamps.append(int(lg["ts"]))

    eff_from_ts = from_ts if from_ts is not None else (min(timestamps) if timestamps else now_ms() - 3600_000)
    eff_to_ts = to_ts if to_ts is not None else (max(timestamps) if timestamps else now_ms())
    if eff_to_ts <= eff_from_ts:
        eff_to_ts = eff_from_ts + max(int(total_ct_s * 1000), 1000)

    period_s = max(1.0, (eff_to_ts - eff_from_ts) / 1000.0)
    period_hours = period_s / 3600.0

    # 4. Production Rate: R_p = N_unit_selesai / T_periode (unit/jam)
    n_units_completed = len(completed_units)
    production_rate_uph = (n_units_completed / period_hours) if period_hours > 0 else 0.0

    # 5. Utilisasi (U) & Availability (A)
    t_available_s, t_downtime_s = _compute_availability_and_available_time(
        state_logs=state_logs,
        from_ts=eff_from_ts,
        to_ts=eff_to_ts,
        total_cycle_time_s=total_ct_s,
    )
    # Data kosong (Bagian 11): tanpa waktu tersedia -> None ("belum ada data"), bukan 1.0
    utilization: Optional[float] = (
        min(1.0, max(0.0, total_ct_s / t_available_s)) if t_available_s > 0 else None
    )
    availability: Optional[float] = (
        min(1.0, max(0.0, (t_available_s - t_downtime_s) / t_available_s)) if t_available_s > 0 else None
    )

    # 6. Performance: P = min(1, sum(t_hat_m) / sum(t_m)), t_hat = ETA teori parameter tetap (BUKAN ETA EWMA)
    performance: Optional[float] = (
        min(1.0, max(0.0, ref_sum_s / actual_sum_s)) if actual_sum_s > 0 else None
    )

    # 7. Quality: Q = N_mission_tanpa_insiden / (N_mission_selesai + N_mission_gagal)
    n_finished = len(completed_missions)
    n_failed = len(failed_missions)
    total_evaluated_missions = n_finished + n_failed

    n_without_incident = 0
    for m in completed_missions:
        mission_alarms = set(m.get("alarms", []))
        has_incident = bool(mission_alarms & INCIDENT_ALARM_CODES) or bool(m.get("had_incident", False))
        if not has_incident:
            n_without_incident += 1

    quality: Optional[float] = (
        min(1.0, max(0.0, n_without_incident / total_evaluated_missions))
        if total_evaluated_missions > 0
        else None
    )

    # 8. OEE = A * P * Q (None bila salah satu faktor belum punya data)
    oee: Optional[float] = (
        availability * performance * quality
        if availability is not None and performance is not None and quality is not None
        else None
    )

    def _r4(val: Optional[float]) -> Optional[float]:
        return round(val, 4) if val is not None else None

    return {
        "source": source,
        "from_ts": eff_from_ts,
        "to_ts": eff_to_ts,
        "period_s": round(period_s, 3),
        "ct_m_s": round(avg_ct_s, 3),
        "cycle_time_s": round(avg_ct_s, 3),
        "total_cycle_time_s": round(total_ct_s, 3),
        "lt_u_s": round(avg_lt_s, 3),
        "lead_time_s": round(avg_lt_s, 3),
        "q_m_s": round(avg_qm_s, 3),
        "queue_time_s": round(avg_qm_s, 3),
        "r_p_unit_per_hour": round(production_rate_uph, 4),
        "production_rate_uph": round(production_rate_uph, 4),
        "utilization": _r4(utilization),
        "u": _r4(utilization),
        "availability": _r4(availability),
        "a": _r4(availability),
        "performance": _r4(performance),
        "p": _r4(performance),
        "quality": _r4(quality),
        "q": _r4(quality),
        "oee": _r4(oee),
        "performance_reference": "THEORY_FIXED",
        "performance_ref_sum_s": round(ref_sum_s, 3),
        "performance_actual_sum_s": round(actual_sum_s, 3),
        "counts": {
            "missions_completed": n_finished,
            "missions_failed": n_failed,
            "missions_without_incident": n_without_incident,
            "units_completed": n_units_completed,
        },
        "t_available_s": round(t_available_s, 3),
        "t_downtime_s": round(t_downtime_s, 3),
    }


def compute_insights(db: Any, source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
    """
    Menghasilkan insight operasional (FR-62 anomali z-score & FR-63 perbandingan ETA EWMA vs regresi).
    """
    edges = strip_mongo_ids(list(db["edges"].find({})))
    missions = strip_mongo_ids(list(db["missions"].find({"status": "COMPLETED", **source_query(source)})))
    anomalies: List[Dict[str, Any]] = []

    for edge in edges:
        samples = [float(x) for x in edge.get("samples", [])]
        if len(samples) >= 3:
            mean = sum(samples) / len(samples)
            variance = sum((x - mean) ** 2 for x in samples) / len(samples)
            std = math.sqrt(variance) if variance > 0 else 0.0
            latest = samples[-1]
            if std > 0 and (latest - mean) / std > 2.0:
                anomalies.append({
                    "type": "EDGE_SLOWDOWN",
                    "object": edge["id"],
                    "value": round(latest, 3),
                    "z_score": round((latest - mean) / std, 2),
                    "ts": now_ms(),
                })

    ewma_errors: List[float] = []
    reg_errors: List[float] = []
    for m in missions:
        actual = m.get("cycle_time_s")
        eta_ewma = m.get("eta_s")
        if actual is not None and eta_ewma is not None:
            ewma_errors.append(abs(float(actual) - float(eta_ewma)))
            # Estimasi regresi linear sederhana berbasis panjang rute & belokan
            route_len = max(1, len(m.get("route", [])) - 1)
            reg_pred = 40.0 + 5.75 * route_len
            reg_errors.append(abs(float(actual) - reg_pred))

    mae_ewma = round(sum(ewma_errors) / len(ewma_errors), 3) if ewma_errors else None
    mae_reg = round(sum(reg_errors) / len(reg_errors), 3) if reg_errors else None

    return {
        "anomalies": anomalies,
        "eta_comparison": {
            "sample_missions": len(ewma_errors),
            "mae_ewma_s": mae_ewma,
            "mae_regression_s": mae_reg,
            "active_model": "EWMA",
        },
    }
