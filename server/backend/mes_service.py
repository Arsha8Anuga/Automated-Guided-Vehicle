"""
Modul MES (Manufacturing Execution System) — AGV Kelompok 1 (Bagian 4, 8, 10, 11).
Mengelola:
- Template proses (`PRODUK-STD`: 1: transport A->C, 2: process C, 3: transport C->G, 4: process G, 5: transport G->I)
- Pembuatan, release, dan pembatalan Work Order (`work_orders`)
- Pelacakan progres unit (`units`) dan penyelesaian langkah proses di stasiun (`POST /api/mes/steps/{id}/complete`)
- Antrean mission FIFO (`QUEUED`) dan background dispatcher otomatis ke `agv/1/mission`
- Pelacakan siklus hidup mission (`ACCEPTED` -> `TO_PICKUP` -> `LOADING` -> `TO_DROPOFF` -> `UNLOADING` -> `COMPLETED`)
- Pemisahan data per `source` ("real" / "sim"): Work Order, unit, dan mission membawa `source`;
  mission ber-source "sim" hanya di-dispatch ke simulator (`sim/1/mission`) dan KPI tidak pernah dicampur.
"""

from __future__ import annotations

import threading
from typing import Any, Callable, Dict, List, Optional, Tuple

from fastapi import HTTPException, status

try:
    from .auth import record_audit_log
    from .database import get_active_edges, CONTRACTS, now_ms, strip_mongo_id, strip_mongo_ids
    from .kpi_calculator import (
        DEFAULT_SOURCE,
        VALID_SOURCES,
        calculate_kpi,
        calculate_mission_eta,
        calculate_theory_reference_s,
        compute_insights,
        doc_source,
        find_shortest_route,
        source_query,
    )
    from .terrain_presets import extract_discovered_stations, build_workflow_steps_from_map
    from .ws_hub import WebSocketHub
except ImportError:
    from auth import record_audit_log
    from database import get_active_edges, CONTRACTS, now_ms, strip_mongo_id, strip_mongo_ids
    from kpi_calculator import (
        DEFAULT_SOURCE,
        VALID_SOURCES,
        calculate_kpi,
        calculate_mission_eta,
        calculate_theory_reference_s,
        compute_insights,
        doc_source,
        find_shortest_route,
        source_query,
    )
    from terrain_presets import extract_discovered_stations, build_workflow_steps_from_map
    from ws_hub import WebSocketHub

ACTIVE_MISSION_STATUSES = {
    "DISPATCHED",
    "ACCEPTED",
    "TO_PICKUP",
    "LOADING",
    "TO_DROPOFF",
    "UNLOADING",
    "WAIT_DECISION",
}

BATTERY_BLOCK_ALARMS = {"BATTERY_WARN", "BATTERY_LOW", "BATTERY_CRIT"}

# Batas payload default 1000 g (usulan OPEN-18, belum final); di atasnya AGV menaikkan alarm OVERWEIGHT
DEFAULT_PAYLOAD_MAX_G = 1000


def normalize_source(source: Optional[str]) -> str:
    """Memvalidasi nilai `source` dari API; None/kosong dianggap "real"."""
    val = (source or DEFAULT_SOURCE).strip().lower()
    if val not in VALID_SOURCES:
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail=f"source '{source}' tidak valid. Pilihan: {list(VALID_SOURCES)}",
        )
    return val


class MESService:
    """Layanan eksekusi produksi MES, antrean FIFO mission, dan dispatcher otomatis."""

    def __init__(
        self,
        db: Any,
        ws_hub: WebSocketHub,
        agv_state_getter: Callable[..., Dict[str, Any]],
        mqtt_publisher: Optional[Callable[..., Any]] = None,
    ) -> None:
        self.db = db
        self.ws_hub = ws_hub
        self.get_agv_state = agv_state_getter
        self.publish_mqtt = mqtt_publisher
        self._wo_seq = self.db["work_orders"].count_documents({})
        self._mission_seq = self.db["missions"].count_documents({})
        self.auto_station_mode: bool = False
        self.auto_station_delay_s: float = 3.0
        self._auto_station_lock = threading.RLock()
        self._auto_station_timers: Dict[str, threading.Timer] = {}

    def set_mqtt_publisher(self, publisher: Callable[..., Any]) -> None:
        self.publish_mqtt = publisher

    # -------------------------------------------------------------------------
    # Mode Demo Auto-Station (3s)
    # -------------------------------------------------------------------------
    def get_auto_station_status(self) -> Dict[str, Any]:
        with self._auto_station_lock:
            return {
                "enabled": bool(self.auto_station_mode),
                "delay_s": float(self.auto_station_delay_s),
            }

    def set_auto_station_mode(
        self,
        enabled: bool,
        user: Optional[Dict[str, Any]] = None,
        publish_mqtt: bool = True,
        src: str = "backend",
        ts: Optional[int] = None,
    ) -> Dict[str, Any]:
        op_ts = ts if ts is not None else now_ms()
        with self._auto_station_lock:
            self.auto_station_mode = bool(enabled)
            if self.auto_station_mode:
                self._schedule_pending_auto_station_steps()
            else:
                self.cancel_all_auto_station_timers()

        if publish_mqtt and self.publish_mqtt:
            self.publish_mqtt(
                "arena/demo/auto_station",
                {"enabled": bool(self.auto_station_mode), "ts": op_ts},
                1,
                True,
                src,
            )

        if user:
            record_audit_log(
                self.db,
                user,
                "set_auto_station_mode",
                {"enabled": bool(self.auto_station_mode), "delay_s": self.auto_station_delay_s},
                ts=op_ts,
            )

        payload = {
            "enabled": bool(self.auto_station_mode),
            "delay_s": float(self.auto_station_delay_s),
            "src": src,
            "ts": op_ts,
        }
        self.ws_hub.broadcast("auto_station", payload)
        return payload

    def _schedule_pending_auto_station_steps(self) -> None:
        if not self.auto_station_mode:
            return
        active_units = list(self.db["units"].find({"status": "IN_PROGRESS"}))
        for unit in active_units:
            for st in unit.get("steps", []):
                if st.get("type") == "process" and st.get("status") == "WAITING_PROCESS":
                    self._schedule_auto_station_step(str(st.get("step_id", "")))

    def _schedule_auto_station_step(self, step_id: str, delay_s: Optional[float] = None) -> None:
        with self._auto_station_lock:
            if not self.auto_station_mode or not step_id:
                return
            if step_id in self._auto_station_timers:
                return
            wait_s = max(0.05, float(delay_s if delay_s is not None else self.auto_station_delay_s))
            timer = threading.Timer(wait_s, self._auto_station_timer_callback, args=(step_id,))
            timer.daemon = True
            self._auto_station_timers[step_id] = timer
            timer.start()

    def _cancel_auto_station_step(self, step_id: str) -> None:
        with self._auto_station_lock:
            timer = self._auto_station_timers.pop(step_id, None)
            if timer is not None:
                timer.cancel()

    def cancel_all_auto_station_timers(self) -> None:
        with self._auto_station_lock:
            for timer in list(self._auto_station_timers.values()):
                timer.cancel()
            self._auto_station_timers.clear()

    def _auto_station_timer_callback(self, step_id: str) -> None:
        with self._auto_station_lock:
            self._auto_station_timers.pop(step_id, None)
            if not self.auto_station_mode:
                return
        try:
            unit_doc = self.db["units"].find_one({"steps.step_id": step_id, "status": "IN_PROGRESS"})
            if not unit_doc:
                return
            target = next((s for s in unit_doc.get("steps", []) if s.get("step_id") == step_id), None)
            if not target or target.get("status") != "WAITING_PROCESS":
                return
            self.complete_station_step(
                step_id=step_id,
                user={"username": "auto_station", "role": "system"},
            )
        except Exception:
            pass

    def _next_wo_id(self) -> str:
        self._wo_seq += 1
        while self.db["work_orders"].find_one({"wo_id": f"WO-{self._wo_seq:03d}"}):
            self._wo_seq += 1
        return f"WO-{self._wo_seq:03d}"

    def _next_mission_id(self) -> str:
        self._mission_seq += 1
        while self.db["missions"].find_one({"mission_id": f"M-{self._mission_seq:04d}"}):
            self._mission_seq += 1
        return f"M-{self._mission_seq:04d}"

    def _get_params_dict(self) -> Dict[str, Any]:
        docs = list(self.db["params"].find({}))
        return {d["key"]: d["value"] for d in docs if "key" in d}

    def _get_edges_list(self) -> List[Dict[str, Any]]:
        return get_active_edges(self.db)

    def _get_active_map_version(self) -> int:
        active_map = self.db["maps"].find_one({"state": "ACTIVE"})
        if not active_map:
            active_map = self.db["maps"].find_one({"status": "ACTIVE"})
        return int(active_map["map_version"]) if active_map else 1

    # -------------------------------------------------------------------------
    # Templates
    # -------------------------------------------------------------------------
    def sync_stations_from_active_map(self, active_map_doc=None):
        doc = active_map_doc or self.db['maps'].find_one({'state': 'ACTIVE'}) or {}
        steps = build_workflow_steps_from_map(doc.get('map') or {})
        if steps:
            self.db['templates'].update_one({'name': 'PRODUK-STD'}, {'$set': {
                'steps': steps, 'map_version': doc.get('map_version'), 'updated_at': now_ms(),
                'description': 'Alur produksi dari peran stasiun pada peta yang sudah dikonfirmasi AGV.'}}, upsert=True)
        return steps

    def list_templates(self) -> List[Dict[str, Any]]:
        return strip_mongo_ids(list(self.db["templates"].find({})))

    def create_template(self, data: Dict[str, Any], user: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
        name = str(data.get("name", "")).strip()
        steps = data.get("steps", [])
        if not name or not steps:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail="Nama template dan daftar langkah ('steps') wajib diisi",
            )
        if self.db["templates"].find_one({"name": name}):
            raise HTTPException(
                status_code=status.HTTP_409_CONFLICT,
                detail=f"Template '{name}' sudah ada",
            )
        normalized_steps = []
        for idx, step in enumerate(steps, start=1):
            step_type = step.get("type")
            if step_type not in ("transport", "process"):
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Tipe langkah harus 'transport' atau 'process', ditemukan: {step_type}",
                )
            item: Dict[str, Any] = {"step_no": step.get("step_no", idx), "type": step_type}
            if step_type == "transport":
                item["from"] = step["from"]
                item["to"] = step["to"]
            else:
                item["station"] = step["station"]
            normalized_steps.append(item)

        doc = {
            "name": name,
            "description": data.get("description", ""),
            "steps": normalized_steps,
            "created_at": now_ms(),
        }
        self.db["templates"].insert_one(dict(doc))
        if user:
            record_audit_log(self.db, user, "create_template", {"name": name})
        return doc

    # -------------------------------------------------------------------------
    # Work Orders & Units
    # -------------------------------------------------------------------------
    def list_work_orders(self, source: Optional[str] = None) -> List[Dict[str, Any]]:
        query = source_query(source) if source else {}
        wos = strip_mongo_ids(list(self.db["work_orders"].find(query).sort("created_at", -1)))
        for wo in wos:
            wo["units"] = strip_mongo_ids(
                list(self.db["units"].find({"wo_id": wo["wo_id"]}).sort("unit_index", 1))
            )
        return wos

    def create_work_order(
        self,
        template_name: str = "PRODUK-STD",
        qty: int = 1,
        wo_id: Optional[str] = None,
        payload_max_g: int = DEFAULT_PAYLOAD_MAX_G,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Dict[str, Any]:
        source = normalize_source(source)
        if qty < 1:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail="Jumlah unit (qty) minimal 1",
            )
        tpl = self.db["templates"].find_one({"name": template_name})
        if not tpl:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Template '{template_name}' tidak ditemukan",
            )
        new_wo_id = wo_id or self._next_wo_id()
        if self.db["work_orders"].find_one({"wo_id": new_wo_id}):
            raise HTTPException(
                status_code=status.HTTP_409_CONFLICT,
                detail=f"Work Order '{new_wo_id}' sudah ada",
            )
        created_ts = ts if ts is not None else now_ms()
        wo_doc = {
            "wo_id": new_wo_id,
            "template": template_name,
            "qty": int(qty),
            "payload_max_g": int(payload_max_g),
            "source": source,
            "status": "DRAFT",
            "created_at": created_ts,
            "released_at": None,
            "completed_at": None,
            "created_by": user["username"] if user else "system",
        }
        self.db["work_orders"].insert_one(dict(wo_doc))
        if user:
            record_audit_log(self.db, user, "create_work_order", {"wo_id": new_wo_id, "template": template_name, "qty": qty}, ts=created_ts)
        self.ws_hub.broadcast("work_order", wo_doc)
        return wo_doc

    def _enqueue_mission_for_unit_step(
        self,
        wo_doc: Dict[str, Any],
        unit_doc: Dict[str, Any],
        step_obj: Dict[str, Any],
        ts: int,
    ) -> Dict[str, Any]:
        """Membuat dokumen mission berstatus `QUEUED` untuk langkah transport suatu unit."""
        mission_id = self._next_mission_id()
        from_node = step_obj["from"]
        to_node = step_obj["to"]
        edges = self._get_edges_list()
        params = self._get_params_dict()
        route = (self.intelligence.best_route(from_node, to_node, doc_source(wo_doc)) if hasattr(self, "intelligence") else find_shortest_route(from_node, to_node, edges)) or [from_node, to_node]
        eta_info = calculate_mission_eta(route, edges, params)
        active_map_version = self._get_active_map_version()

        mission_doc = {
            "mission_id": mission_id,
            "source": doc_source(wo_doc),
            "seq_no": self._mission_seq,
            "wo_id": wo_doc["wo_id"],
            "unit": unit_doc["unit_index"],
            "unit_id": unit_doc["unit_id"],
            "step_id": step_obj["step_id"],
            "step_no": step_obj["step_no"],
            "from": from_node,
            "to": to_node,
            "payload_max_g": int(wo_doc.get("payload_max_g", DEFAULT_PAYLOAD_MAX_G)),
            "map_version": active_map_version,
            "status": "QUEUED",
            "route": route,
            "eta_s": eta_info["eta_s"],
            "eta": eta_info["eta_s"],
            "eta_detail": eta_info,
            # Acuan tetap Performance (teori, parameter kontrak); TIDAK dikalibrasi EWMA
            "theory_eta_s": calculate_theory_reference_s(route, edges),
            "reason": None,
            "created_at": ts,
            "queued_at": ts,
            "dispatched_at": None,
            "accepted_at": None,
            "completed_at": None,
            "cycle_time_s": None,
            "queue_time_s": None,
            "timeline": {
                "CREATED": ts,
                "QUEUED": ts,
            },
            "loading_weight_g": None,
            "unloading_weight_g": None,
            "obstacle_count": 0,
            "reroute_count": 0,
            "alarms": [],
            "had_incident": False,
            "operational_stats": {
                "current_avg_a": 0.0,
                "current_peak_a": 0.0,
                "temp_driver_max_c": 0.0,
                "temp_battery_max_c": 0.0,
                "energy_wh": 0.0,
                "edge_times_s": {},
                "battery_soc_start": None,
                "battery_soc_end": None,
                "telemetry_samples": 0,
            },
        }
        self.db["missions"].insert_one(dict(mission_doc))
        return mission_doc

    def release_work_order(
        self,
        wo_id: str,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
    ) -> Dict[str, Any]:
        """
        Me-release Work Order (Bagian 4):
        - Mengubah status WO menjadi `RELEASED`
        - Membuat dokumen `units` untuk setiap unit (1..qty)
        - Mengantrekan langkah pertama (`transport A -> C`) ke koleksi `missions` (`QUEUED`, FIFO)
        - Memicu dispatcher otomatis bila AGV siap.
        """
        wo_doc = self.db["work_orders"].find_one({"wo_id": wo_id})
        if not wo_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Work Order '{wo_id}' tidak ditemukan",
            )
        if doc_source(wo_doc) == 'sim':
            terrain = self.db['terrain_sessions'].find_one({'source': 'sim'}, sort=[('created_at', -1), ('map_version', -1)])
            if terrain and terrain['status'] != 'REVIEWED':
                raise HTTPException(409, 'Arena simulator belum selesai dipetakan, ditinjau, dan dikonfirmasi.')
        if wo_doc["status"] != "DRAFT":
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Work Order '{wo_id}' tidak dapat di-release dari status '{wo_doc['status']}'",
            )
        tpl = self.db["templates"].find_one({"name": wo_doc["template"]})
        if not tpl:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Template '{wo_doc['template']}' tidak ditemukan",
            )

        release_ts = ts if ts is not None else now_ms()
        self.db["work_orders"].update_one(
            {"wo_id": wo_id},
            {"$set": {"status": "RELEASED", "released_at": release_ts}},
        )
        wo_doc["status"] = "RELEASED"
        wo_doc["released_at"] = release_ts

        created_units: List[Dict[str, Any]] = []
        created_missions: List[Dict[str, Any]] = []

        for u_idx in range(1, int(wo_doc["qty"]) + 1):
            unit_id = f"{wo_id}-U{u_idx}"
            unit_steps: List[Dict[str, Any]] = []
            for s in tpl["steps"]:
                step_no = int(s["step_no"])
                step_id = f"{unit_id}-S{step_no}"
                step_entry: Dict[str, Any] = {
                    "step_id": step_id,
                    "step_no": step_no,
                    "type": s["type"],
                    "from": s.get("from"),
                    "to": s.get("to"),
                    "station": s.get("station"),
                    "status": "PENDING",
                    "mission_id": None,
                    "started_at": None,
                    "completed_at": None,
                }
                unit_steps.append(step_entry)

            unit_doc: Dict[str, Any] = {
                "unit_id": unit_id,
                "wo_id": wo_id,
                "source": doc_source(wo_doc),
                "index": u_idx,
                "unit_index": u_idx,
                "status": "IN_PROGRESS",
                "current_step_index": 0,
                "steps": unit_steps,
                "created_at": release_ts,
                "wo_released_at": release_ts,
                "completed_at": None,
                "lead_time_s": None,
            }

            # Langkah pertama tiap unit langsung masuk antrean mission jika bertipe transport
            first_step = unit_steps[0]
            if first_step["type"] == "transport":
                mission_doc = self._enqueue_mission_for_unit_step(wo_doc, unit_doc, first_step, release_ts)
                first_step["status"] = "QUEUED"
                first_step["mission_id"] = mission_doc["mission_id"]
                first_step["started_at"] = release_ts
                created_missions.append(mission_doc)
            else:
                first_step["status"] = "WAITING_PROCESS"
                first_step["started_at"] = release_ts

            self.db["units"].insert_one(dict(unit_doc))
            created_units.append(unit_doc)
            if first_step["status"] == "WAITING_PROCESS":
                self._schedule_auto_station_step(first_step["step_id"])

        if user:
            record_audit_log(
                self.db,
                user,
                "release_work_order",
                {"wo_id": wo_id, "units": len(created_units), "queued_missions": [m["mission_id"] for m in created_missions]},
                ts=release_ts,
            )

        # Coba dispatch otomatis jika AGV (sumber WO ini) melaporkan IDLE & Ready
        dispatched = self.dispatch_next_mission(ts=release_ts, source=doc_source(wo_doc))

        updated_wo = strip_mongo_id(self.db["work_orders"].find_one({"wo_id": wo_id})) or strip_mongo_id(wo_doc)
        updated_wo["units"] = strip_mongo_ids(list(self.db["units"].find({"wo_id": wo_id}).sort("unit_index", 1)))
        updated_wo["queued_missions"] = [m["mission_id"] for m in created_missions]
        updated_wo["dispatched_mission"] = dispatched["mission_id"] if dispatched else None

        self.ws_hub.broadcast("work_order", updated_wo)
        for m in created_missions:
            latest_m = strip_mongo_id(self.db["missions"].find_one({"mission_id": m["mission_id"]}))
            self.ws_hub.broadcast("mission", latest_m)

        return updated_wo

    def cancel_work_order(
        self,
        wo_id: str,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
    ) -> Dict[str, Any]:
        wo_doc = self.db["work_orders"].find_one({"wo_id": wo_id})
        if not wo_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Work Order '{wo_id}' tidak ditemukan",
            )
        if wo_doc["status"] in ("COMPLETED", "CANCELLED"):
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Work Order '{wo_id}' sudah berstatus '{wo_doc['status']}'",
            )
        cancel_ts = ts if ts is not None else now_ms()
        self.db["work_orders"].update_one(
            {"wo_id": wo_id},
            {"$set": {"status": "CANCELLED", "cancelled_at": cancel_ts}},
        )
        self.db["units"].update_many(
            {"wo_id": wo_id, "status": {"$ne": "COMPLETED"}},
            {"$set": {"status": "CANCELLED"}},
        )
        for u_doc in self.db["units"].find({"wo_id": wo_id}):
            for st in u_doc.get("steps", []):
                if st.get("step_id"):
                    self._cancel_auto_station_step(str(st["step_id"]))
        # Batalkan seluruh mission QUEUED milik WO ini
        queued_missions = list(self.db["missions"].find({"wo_id": wo_id, "status": "QUEUED"}))
        for qm in queued_missions:
            self.db["missions"].update_one(
                {"mission_id": qm["mission_id"]},
                {
                    "$set": {
                        "status": "CANCELLED",
                        "reason": "WO_CANCELLED",
                        "completed_at": cancel_ts,
                        "timeline.CANCELLED": cancel_ts,
                    }
                },
            )

        if user:
            record_audit_log(self.db, user, "cancel_work_order", {"wo_id": wo_id}, ts=cancel_ts)

        updated_wo = strip_mongo_id(self.db["work_orders"].find_one({"wo_id": wo_id}))
        self.ws_hub.broadcast("work_order", updated_wo)
        return updated_wo

    # -------------------------------------------------------------------------
    # Dispatcher FIFO (FR-37, FR-39, FR-58, IF-21)
    # -------------------------------------------------------------------------
    def is_agv_ready_for_dispatch(self, source: str = DEFAULT_SOURCE) -> Tuple[bool, str]:
        """
        Memeriksa apakah AGV (sumber `source`) memenuhi seluruh syarat untuk menerima mission baru.
        Seluruh syarat dibaca dari laporan AGV sendiri (status/telemetry), bukan asumsi backend:
        1. state == 'IDLE'
        2. mode == 'AUTO' (FR-58)
        3. ready == True (FR-39)
        4. map_version sinkron dengan peta ACTIVE di backend (IF-21)
        5. baterai di atas tingkat peringatan (FR-37)
        6. tidak ada mission lain (sumber yang sama) yang sedang aktif berjalan.
        """
        agv = self.get_agv_state(source)
        if agv.get("state") != "IDLE":
            return False, f"AGV state bukan IDLE (saat ini: {agv.get('state')})"
        if agv.get("mode") != "AUTO":
            return False, f"AGV mode bukan AUTO (saat ini: {agv.get('mode')})"
        if not agv.get("pose_valid", False):
            return False, "AGV pose_valid == false"
        if not agv.get("ready", False):
            return False, "AGV ready == false"

        active_map_ver = self._get_active_map_version()
        agv_map_ver = agv.get("map_version")
        if agv_map_ver is None or int(agv_map_ver) != active_map_ver:
            return False, f"Peta tidak sinkron (AGV={agv_map_ver}, Backend={active_map_ver})"

        active_alarms = set(agv.get("active_alarms", []))
        if active_alarms & BATTERY_BLOCK_ALARMS:
            return False, f"Alarm baterai aktif: {sorted(active_alarms & BATTERY_BLOCK_ALARMS)}"

        # Nilai baterai yang belum dilaporkan (None) tidak diasumsikan sehat maupun rendah:
        # pemeriksaan hanya untuk nilai yang ada; `ready` dan alarm baterai dari AGV tetap wajib lolos.
        battery = agv.get("battery") or {}
        bat_level = battery.get("level")
        bat_soc = battery.get("soc")
        bat_v = battery.get("v")
        if (
            (bat_level is not None and str(bat_level).upper() not in ("OK", "NORMAL"))
            or (bat_soc is not None and float(bat_soc) <= 0.30)
            or (bat_v is not None and float(bat_v) < 12.0)
        ):
            return False, f"Baterai pada/di bawah tingkat peringatan (level={bat_level}, soc={bat_soc}, v={bat_v})"

        active_mission = self.db["missions"].find_one(
            {"status": {"$in": list(ACTIVE_MISSION_STATUSES)}, **source_query(source)}
        )
        if active_mission:
            return False, f"Masih ada mission aktif: {active_mission['mission_id']}"

        return True, "OK"

    def dispatch_next_mission(
        self,
        ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Optional[Dict[str, Any]]:
        """
        Mengambil mission `QUEUED` tertua (FIFO) milik `source` dan mem-publish ke `agv/1/mission`
        (atau `sim/1/mission` untuk simulator) bila AGV sumber itu melaporkan seluruh syarat kesiapan.
        """
        can_dispatch, _reason = self.is_agv_ready_for_dispatch(source)
        if not can_dispatch:
            return None

        queued_list = list(
            self.db["missions"]
            .find({"status": "QUEUED", **source_query(source)})
            .sort([("queued_at", 1), ("seq_no", 1)])
        )
        if not queued_list:
            return None

        next_mission = queued_list[0]
        mission_id = next_mission["mission_id"]
        dispatch_ts = ts if ts is not None else now_ms()
        queued_ts = int(next_mission.get("queued_at") or next_mission.get("created_at") or dispatch_ts)
        queue_time_s = round(max(0.0, (dispatch_ts - queued_ts) / 1000.0), 3)
        active_map_ver = self._get_active_map_version()

        agv = self.get_agv_state(source)
        soc_now = (agv.get("battery") or {}).get("soc")
        try:
            from .intelligence import capture_input
        except ImportError:
            from intelligence import capture_input
        if hasattr(self, 'intelligence'):
            baseline = calculate_mission_eta(next_mission.get('route') or [], self.intelligence.edges(source), self._get_params_dict())
            next_mission = dict(next_mission, eta_s=baseline['eta_s'], eta_detail=baseline)
        prediction_input = capture_input(next_mission, agv)

        timeline = dict(next_mission.get("timeline") or {})
        timeline["DISPATCHED"] = dispatch_ts

        self.db["missions"].update_one(
            {"mission_id": mission_id},
            {
                "$set": {
                    "status": "DISPATCHED",
                    "dispatched_at": dispatch_ts,
                    "queue_time_s": queue_time_s,
                    "map_version": active_map_ver,
                    "timeline": timeline,
                    "operational_stats.battery_soc_start": soc_now,
                    "prediction_input": prediction_input,
                }
            },
        )

        # Perbarui status langkah pada unit dan Work Order
        wo_id = next_mission.get("wo_id")
        unit_id = next_mission.get("unit_id")
        step_id = next_mission.get("step_id")
        if wo_id:
            self.db["work_orders"].update_one(
                {"wo_id": wo_id, "status": "RELEASED"},
                {"$set": {"status": "IN_PROGRESS"}},
            )
        if unit_id and step_id:
            unit_doc = self.db["units"].find_one({"unit_id": unit_id})
            if unit_doc:
                steps = list(unit_doc.get("steps", []))
                for s in steps:
                    if s.get("step_id") == step_id:
                        s["status"] = "DISPATCHED"
                        if not s.get("started_at"):
                            s["started_at"] = dispatch_ts
                self.db["units"].update_one({"unit_id": unit_id}, {"$set": {"steps": steps}})

        # Publish ke MQTT topik `agv/1/mission`
        mqtt_payload = {
            "mission_id": mission_id,
            "wo_id": wo_id,
            "unit": next_mission.get("unit", 1),
            "from": next_mission["from"],
            "to": next_mission["to"],
            "route": next_mission.get("route"),
            "payload_max_g": int(next_mission.get("payload_max_g", DEFAULT_PAYLOAD_MAX_G)),
            "map_version": active_map_ver,
        }
        if self.publish_mqtt:
            # `source` mengalihkan topik ke prefix sumber (mis. `sim/1/mission`)
            self.publish_mqtt("agv/1/mission", mqtt_payload, 1, False, "mes", source)

        updated_mission = strip_mongo_id(self.db["missions"].find_one({"mission_id": mission_id}))
        self.ws_hub.broadcast("mission", updated_mission)
        return updated_mission

    # -------------------------------------------------------------------------
    # Konfirmasi Langkah Proses di Stasiun (POST /api/mes/steps/{id}/complete)
    # -------------------------------------------------------------------------
    def complete_station_step(
        self,
        step_id: str,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
    ) -> Dict[str, Any]:
        """
        Menyelesaikan langkah proses di stasiun (mis. stasiun C atau G) dan memajukan
        unit ke tahap berikutnya (otomatis mengantrekan mission transport berikutnya).
        """
        complete_ts = ts if ts is not None else now_ms()
        unit_doc = self.db["units"].find_one({"steps.step_id": step_id})

        # Fallback: jika dipanggil dengan unit_id atau nama stasiun
        if not unit_doc:
            unit_doc = self.db["units"].find_one({"unit_id": step_id})
        if not unit_doc and step_id in ("C", "G"):
            unit_doc = self.db["units"].find_one(
                {"status": "IN_PROGRESS", "steps": {"$elemMatch": {"station": step_id, "status": "WAITING_PROCESS"}}}
            )

        if not unit_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Langkah proses '{step_id}' tidak ditemukan",
            )

        steps: List[Dict[str, Any]] = list(unit_doc.get("steps", []))
        target_idx: Optional[int] = None
        for idx, s in enumerate(steps):
            if s.get("step_id") == step_id:
                target_idx = idx
                break
        if target_idx is None:
            for idx, s in enumerate(steps):
                if s.get("type") == "process" and s.get("status") in ("WAITING_PROCESS", "IN_PROGRESS", "PENDING"):
                    target_idx = idx
                    break

        if target_idx is None:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Tidak ada langkah proses aktif yang cocok untuk '{step_id}'",
            )

        target_step = steps[target_idx]
        if target_step.get("type") != "process":
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Langkah '{target_step.get('step_id')}' bukan langkah proses stasiun (type={target_step.get('type')})",
            )
        if target_step.get("status") == "COMPLETED":
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Langkah '{target_step.get('step_id')}' sudah selesai sebelumnya",
            )

        # Pastikan langkah sebelumnya sudah selesai
        if target_idx > 0 and steps[target_idx - 1].get("status") != "COMPLETED":
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Langkah sebelumnya ('{steps[target_idx - 1].get('step_id')}') belum selesai",
            )

        self._cancel_auto_station_step(str(target_step["step_id"]))

        if not target_step.get("started_at"):
            target_step["started_at"] = complete_ts
        target_step["status"] = "COMPLETED"
        target_step["completed_at"] = complete_ts

        wo_doc = self.db["work_orders"].find_one({"wo_id": unit_doc["wo_id"]}) or {"wo_id": unit_doc["wo_id"], "payload_max_g": DEFAULT_PAYLOAD_MAX_G, "source": doc_source(unit_doc)}
        next_mission: Optional[Dict[str, Any]] = None
        next_idx = target_idx + 1

        if next_idx < len(steps):
            next_step = steps[next_idx]
            unit_doc["current_step_index"] = next_idx
            if next_step["type"] == "transport":
                next_mission = self._enqueue_mission_for_unit_step(wo_doc, unit_doc, next_step, complete_ts)
                next_step["status"] = "QUEUED"
                next_step["mission_id"] = next_mission["mission_id"]
                next_step["started_at"] = complete_ts
            else:
                next_step["status"] = "WAITING_PROCESS"
                next_step["started_at"] = complete_ts
        else:
            unit_doc["status"] = "COMPLETED"
            unit_doc["completed_at"] = complete_ts
            t_rel = unit_doc.get("wo_released_at") or wo_doc.get("released_at") or unit_doc.get("created_at") or complete_ts
            unit_doc["lead_time_s"] = round(max(0.0, (complete_ts - int(t_rel)) / 1000.0), 3)

        self.db["units"].update_one(
            {"unit_id": unit_doc["unit_id"]},
            {
                "$set": {
                    "steps": steps,
                    "current_step_index": unit_doc["current_step_index"],
                    "status": unit_doc["status"],
                    "completed_at": unit_doc["completed_at"],
                    "lead_time_s": unit_doc["lead_time_s"],
                }
            },
        )

        self._check_and_complete_work_order(unit_doc["wo_id"], complete_ts)
        if next_idx < len(steps) and steps[next_idx].get("status") == "WAITING_PROCESS":
            self._schedule_auto_station_step(str(steps[next_idx]["step_id"]))

        if user:
            record_audit_log(
                self.db,
                user,
                "complete_station_step",
                {
                    "step_id": target_step["step_id"],
                    "station": target_step.get("station"),
                    "unit_id": unit_doc["unit_id"],
                    "wo_id": unit_doc["wo_id"],
                    "next_mission_id": next_mission["mission_id"] if next_mission else None,
                },
                ts=complete_ts,
            )

        dispatched = self.dispatch_next_mission(ts=complete_ts, source=doc_source(unit_doc))
        updated_unit = strip_mongo_id(self.db["units"].find_one({"unit_id": unit_doc["unit_id"]}))
        updated_wo = strip_mongo_id(self.db["work_orders"].find_one({"wo_id": unit_doc["wo_id"]}))
        self.ws_hub.broadcast("work_order", updated_wo)
        if next_mission:
            latest_m = strip_mongo_id(self.db["missions"].find_one({"mission_id": next_mission["mission_id"]}))
            self.ws_hub.broadcast("mission", latest_m)

        return {
            "step_id": target_step["step_id"],
            "status": "COMPLETED",
            "unit": updated_unit,
            "next_mission": strip_mongo_id(next_mission) if next_mission else None,
            "dispatched_mission": dispatched["mission_id"] if dispatched else None,
        }

    def _check_and_complete_work_order(self, wo_id: str, ts: int) -> bool:
        """Memeriksa apakah seluruh unit dalam Work Order telah selesai (`COMPLETED`)."""
        units = list(self.db["units"].find({"wo_id": wo_id}))
        if units and all(u.get("status") == "COMPLETED" for u in units):
            self.db["work_orders"].update_one(
                {"wo_id": wo_id},
                {"$set": {"status": "COMPLETED", "completed_at": ts}},
            )
            return True
        return False

    # -------------------------------------------------------------------------
    # Pemrosesan Laporan Status Mission dari AGV (`agv/1/mission/status`)
    # -------------------------------------------------------------------------
    def handle_mission_status_update(
        self,
        payload: Dict[str, Any],
        source: str = DEFAULT_SOURCE,
    ) -> Optional[Dict[str, Any]]:
        """
        Memproses pesan `agv/1/mission/status`:
        - Memperbarui status mission, rute, ETA, dan timeline
        - Saat `COMPLETED`, menyelesaikan langkah transport unit, mengaktifkan langkah
          proses berikutnya (atau menyelesaikan unit & Work Order), dan men-dispatch
          mission berikutnya dari antrean FIFO.
        """
        mission_id = payload.get("mission_id")
        new_status = payload.get("status")
        if not mission_id or not new_status:
            return None

        # Laporan dari sumber lain (mis. simulator melaporkan mission AGV nyata) diabaikan
        mission_doc = self.db["missions"].find_one({"mission_id": mission_id, **source_query(source)})
        if not mission_doc:
            return None

        ts = int(payload.get("ts") or now_ms())
        route = payload.get("route") or mission_doc.get("route") or [mission_doc["from"], mission_doc["to"]]
        reason = payload.get("reason")

        timeline = dict(mission_doc.get("timeline") or {})
        timeline[new_status] = ts

        update_fields: Dict[str, Any] = {
            "status": new_status,
            "route": route,
            "reason": reason,
            "timeline": timeline,
        }

        if new_status == "ACCEPTED":
            edges = self._get_edges_list()
            params = self._get_params_dict()
            eta_info = calculate_mission_eta(route, edges, params)
            update_fields["accepted_at"] = ts
            update_fields["eta_s"] = eta_info["eta_s"]
            update_fields["eta"] = eta_info["eta_s"]
            update_fields["eta_detail"] = eta_info
            update_fields["theory_eta_s"] = calculate_theory_reference_s(route, edges)

        elif new_status == "LOADING":
            agv = self.get_agv_state(source)
            weight_g = (agv.get("payload") or {}).get("weight_g")
            if weight_g is not None:
                update_fields["loading_weight_g"] = weight_g

        elif new_status == "UNLOADING":
            agv = self.get_agv_state(source)
            weight_g = (agv.get("payload") or {}).get("weight_g")
            if weight_g is not None:
                update_fields["unloading_weight_g"] = weight_g

        elif new_status == "COMPLETED":
            disp_ts = int(mission_doc.get("dispatched_at") or mission_doc.get("created_at") or ts)
            queued_ts = int(mission_doc.get("queued_at") or mission_doc.get("created_at") or disp_ts)
            ct_s = round(max(0.0, (ts - disp_ts) / 1000.0), 3)
            qm_s = round(max(0.0, (disp_ts - queued_ts) / 1000.0), 3)
            agv = self.get_agv_state(source)
            soc_end = (agv.get("battery") or {}).get("soc")

            update_fields["completed_at"] = ts
            update_fields["cycle_time_s"] = ct_s
            update_fields["queue_time_s"] = qm_s
            update_fields["operational_stats.battery_soc_end"] = soc_end

        elif new_status in ("FAILED", "CANCELLED"):
            update_fields["completed_at"] = ts

        self.db["missions"].update_one({"mission_id": mission_id}, {"$set": update_fields})

        # Sinkronkan progres unit & Work Order
        unit_id = mission_doc.get("unit_id")
        step_id = mission_doc.get("step_id")
        wo_id = mission_doc.get("wo_id")

        if unit_id and step_id:
            unit_doc = self.db["units"].find_one({"unit_id": unit_id})
            if unit_doc:
                steps: List[Dict[str, Any]] = list(unit_doc.get("steps", []))
                step_idx: Optional[int] = None
                for idx, s in enumerate(steps):
                    if s.get("step_id") == step_id:
                        step_idx = idx
                        break

                if step_idx is not None:
                    if new_status == "COMPLETED":
                        steps[step_idx]["status"] = "COMPLETED"
                        steps[step_idx]["completed_at"] = ts
                        next_idx = step_idx + 1
                        if next_idx < len(steps):
                            unit_doc["current_step_index"] = next_idx
                            next_step = steps[next_idx]
                            if next_step["type"] == "process":
                                next_step["status"] = "WAITING_PROCESS"
                                next_step["started_at"] = ts
                            elif next_step["type"] == "transport":
                                wo_doc = self.db["work_orders"].find_one({"wo_id": wo_id}) or {"wo_id": wo_id, "payload_max_g": DEFAULT_PAYLOAD_MAX_G, "source": source}
                                next_m = self._enqueue_mission_for_unit_step(wo_doc, unit_doc, next_step, ts)
                                next_step["status"] = "QUEUED"
                                next_step["mission_id"] = next_m["mission_id"]
                                next_step["started_at"] = ts
                        else:
                            unit_doc["status"] = "COMPLETED"
                            unit_doc["completed_at"] = ts
                            wo_doc = self.db["work_orders"].find_one({"wo_id": wo_id}) or {}
                            t_rel = unit_doc.get("wo_released_at") or wo_doc.get("released_at") or unit_doc.get("created_at") or ts
                            unit_doc["lead_time_s"] = round(max(0.0, (ts - int(t_rel)) / 1000.0), 3)
                    elif new_status in ("FAILED", "CANCELLED"):
                        steps[step_idx]["status"] = new_status
                    else:
                        steps[step_idx]["status"] = new_status

                    self.db["units"].update_one(
                        {"unit_id": unit_id},
                        {
                            "$set": {
                                "steps": steps,
                                "current_step_index": unit_doc["current_step_index"],
                                "status": unit_doc["status"],
                                "completed_at": unit_doc["completed_at"],
                                "lead_time_s": unit_doc["lead_time_s"],
                            }
                        },
                    )
                    if wo_id and new_status == "COMPLETED":
                        self._check_and_complete_work_order(wo_id, ts)
                    if (
                        new_status == "COMPLETED"
                        and step_idx + 1 < len(steps)
                        and steps[step_idx + 1].get("status") == "WAITING_PROCESS"
                    ):
                        self._schedule_auto_station_step(str(steps[step_idx + 1]["step_id"]))

        updated_mission = strip_mongo_id(self.db["missions"].find_one({"mission_id": mission_id}))
        self.ws_hub.broadcast("mission", updated_mission)

        if wo_id:
            updated_wo = strip_mongo_id(self.db["work_orders"].find_one({"wo_id": wo_id}))
            if updated_wo:
                updated_wo["units"] = strip_mongo_ids(list(self.db["units"].find({"wo_id": wo_id}).sort("unit_index", 1)))
                self.ws_hub.broadcast("work_order", updated_wo)

        if new_status in ("COMPLETED", "FAILED", "CANCELLED"):
            self.dispatch_next_mission(ts=ts, source=source)
            kpi_data = calculate_kpi(self.db, source=source)
            self.ws_hub.broadcast("kpi", kpi_data)

        return updated_mission

    # -------------------------------------------------------------------------
    # Daftar, Buat, dan Batalkan Mission Manual (FR-38)
    # -------------------------------------------------------------------------
    def list_missions(
        self,
        status_filter: Optional[str] = None,
        source: Optional[str] = None,
    ) -> List[Dict[str, Any]]:
        query: Dict[str, Any] = source_query(source) if source else {}
        if status_filter:
            query["status"] = status_filter
        return strip_mongo_ids(list(self.db["missions"].find(query).sort("seq_no", 1)))

    def create_manual_mission(
        self,
        from_node: str,
        to_node: str,
        payload_max_g: int = DEFAULT_PAYLOAD_MAX_G,
        wo_id: Optional[str] = None,
        unit: int = 1,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Dict[str, Any]:
        source = normalize_source(source)
        created_ts = ts if ts is not None else now_ms()
        edges = self._get_edges_list()
        params = self._get_params_dict()
        route = self.intelligence.best_route(from_node, to_node, source) if hasattr(self, "intelligence") else find_shortest_route(from_node, to_node, edges) or [from_node, to_node]
        eta_info = calculate_mission_eta(route, edges, params)
        mission_id = self._next_mission_id()
        active_map_version = self._get_active_map_version()

        mission_doc = {
            "mission_id": mission_id,
            "source": source,
            "seq_no": self._mission_seq,
            "wo_id": wo_id,
            "unit": unit,
            "unit_id": None,
            "step_id": None,
            "step_no": None,
            "from": from_node,
            "to": to_node,
            "payload_max_g": int(payload_max_g),
            "map_version": active_map_version,
            "status": "QUEUED",
            "route": route,
            "eta_s": eta_info["eta_s"],
            "eta": eta_info["eta_s"],
            "eta_detail": eta_info,
            "theory_eta_s": calculate_theory_reference_s(route, edges),
            "reason": None,
            "created_at": created_ts,
            "queued_at": created_ts,
            "dispatched_at": None,
            "accepted_at": None,
            "completed_at": None,
            "cycle_time_s": None,
            "queue_time_s": None,
            "timeline": {"CREATED": created_ts, "QUEUED": created_ts},
            "loading_weight_g": None,
            "unloading_weight_g": None,
            "obstacle_count": 0,
            "reroute_count": 0,
            "alarms": [],
            "had_incident": False,
            "operational_stats": {
                "current_avg_a": 0.0,
                "current_peak_a": 0.0,
                "temp_driver_max_c": 0.0,
                "temp_battery_max_c": 0.0,
                "energy_wh": 0.0,
                "edge_times_s": {},
                "battery_soc_start": None,
                "battery_soc_end": None,
                "telemetry_samples": 0,
            },
        }
        self.db["missions"].insert_one(dict(mission_doc))
        if user:
            record_audit_log(
                self.db,
                user,
                "create_mission",
                {"mission_id": mission_id, "from": from_node, "to": to_node},
                ts=created_ts,
            )
        self.dispatch_next_mission(ts=created_ts, source=source)
        latest = strip_mongo_id(self.db["missions"].find_one({"mission_id": mission_id}))
        self.ws_hub.broadcast("mission", latest)
        return latest

    def cancel_mission(
        self,
        mission_id: str,
        follow_up: str = "NEAREST_NODE",
        node: Optional[str] = None,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
    ) -> Dict[str, Any]:
        """
        Membatalkan mission dengan tindakan lanjutan sesuai FR-38:
        `UNLOAD_AT`, `NEAREST_NODE` (default), atau `RETURN_ORIGIN`.
        """
        valid_follow_ups = CONTRACTS["enums"]["cancel_follow_ups"]
        if follow_up not in valid_follow_ups:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"follow_up tidak valid: '{follow_up}'. Harus salah satu dari {valid_follow_ups}",
            )
        mission_doc = self.db["missions"].find_one({"mission_id": mission_id})
        if not mission_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Mission '{mission_id}' tidak ditemukan",
            )
        if mission_doc["status"] in ("COMPLETED", "FAILED", "CANCELLED"):
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Mission '{mission_id}' sudah berakhir dengan status '{mission_doc['status']}'",
            )

        cancel_ts = ts if ts is not None else now_ms()
        was_active = mission_doc["status"] in ACTIVE_MISSION_STATUSES
        timeline = dict(mission_doc.get("timeline") or {})
        timeline["CANCELLED"] = cancel_ts

        self.db["missions"].update_one(
            {"mission_id": mission_id},
            {
                "$set": {
                    "status": "CANCELLED",
                    "follow_up": follow_up,
                    "follow_up_node": node,
                    "reason": f"CANCELLED_BY_OPERATOR ({follow_up})",
                    "completed_at": cancel_ts,
                    "timeline": timeline,
                }
            },
        )

        if was_active and self.publish_mqtt:
            cmd_payload = {
                "cmd_id": f"C-CANCEL-{mission_id}",
                "type": "cancel_mission",
                "args": {
                    "mission_id": mission_id,
                    "follow_up": follow_up,
                    "node": node,
                },
                "by": user["username"] if user else "operator",
            }
            self.publish_mqtt("agv/1/cmd", cmd_payload, 1, False, "scada", doc_source(mission_doc))

        if user:
            record_audit_log(
                self.db,
                user,
                "cancel_mission",
                {"mission_id": mission_id, "follow_up": follow_up, "node": node},
                ts=cancel_ts,
            )

        updated = strip_mongo_id(self.db["missions"].find_one({"mission_id": mission_id}))
        self.ws_hub.broadcast("mission", updated)
        return updated

    def get_edge_stats(self) -> List[Dict[str, Any]]:
        return get_active_edges(self.db)

    def get_kpi(
        self,
        from_ts: Optional[int] = None,
        to_ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Dict[str, Any]:
        """KPI per sumber data ("real" default, "sim"); tidak pernah dicampur."""
        return calculate_kpi(self.db, from_ts=from_ts, to_ts=to_ts, source=normalize_source(source))

    def get_insights(self, source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        return compute_insights(self.db, source=normalize_source(source))
