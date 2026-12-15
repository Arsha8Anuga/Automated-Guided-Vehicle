"""
Modul SCADA (Supervisory Control and Data Acquisition) — AGV Kelompok 1 (Bagian 3, 6, 8, 9b, FR-24..FR-28, FR-40, IF-21, IF-22).
Mengelola:
- Snapshot real-time AGV (`GET /api/agv/1`)
- Validasi & pengiriman perintah supervisory (`POST /api/agv/1/commands`) dengan idempotensi `cmd_id` (IF-22)
- Manajemen siklus hidup & acknowledge alarm (`GET /api/alarms`, `POST /api/alarms/{id}/ack`)
- Manajemen blokir edge (`GET /api/edges`, `PUT /api/edges/{id}`)
- Konfigurasi parameter perilaku 3 kelas (`O`, `S`, `A`) sesuai FR-28 & SR-36 (`GET / PUT /api/params`)
- Manajemen versi peta, draf peta, dan status sinkronisasi (`GET /api/map`, `/api/map/sync-status`, `/api/map/drafts`, `/api/map/drafts/{id}/publish`)
"""

from __future__ import annotations

import copy
import hashlib
import uuid
from typing import Any, Dict, List, Optional

from fastapi import HTTPException, status

try:
    from .auth import record_audit_log
    from .exploration_maps import reviewed_map
    from .database import CONTRACTS, compute_canonical_map_sha256, get_active_edges, now_ms, strip_mongo_id, strip_mongo_ids
    from .kpi_calculator import DEFAULT_SOURCE, canonical_edge_id, source_query
    from .mqtt_bridge import MQTTBridge
    from .ws_hub import WebSocketHub
except ImportError:
    from auth import record_audit_log
    from exploration_maps import reviewed_map
    from database import CONTRACTS, compute_canonical_map_sha256, get_active_edges, now_ms, strip_mongo_id, strip_mongo_ids
    from kpi_calculator import DEFAULT_SOURCE, canonical_edge_id, source_query
    from mqtt_bridge import MQTTBridge
    from ws_hub import WebSocketHub

VALID_CMD_TYPES = set(CONTRACTS["enums"]["cmd_types"])
VALID_MODES = set(CONTRACTS["enums"]["modes"])
VALID_DECISION_CHOICES = set(CONTRACTS["enums"]["decision_choices"])
VALID_CANCEL_FOLLOW_UPS = set(CONTRACTS["enums"]["cancel_follow_ups"])


class SCADAService:
    """Layanan validasi kontrol SCADA, parameter FR-28, alarm, edge, dan sinkronisasi peta."""

    def __init__(self, db: Any, mqtt_bridge: MQTTBridge, ws_hub: WebSocketHub) -> None:
        self.db = db
        self.mqtt_bridge = mqtt_bridge
        self.ws_hub = ws_hub

    # -------------------------------------------------------------------------
    # Snapshot AGV (`GET /api/agv/1`)
    # -------------------------------------------------------------------------
    def get_agv_status(self, source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        return self.mqtt_bridge.get_agv_snapshot(source)

    # -------------------------------------------------------------------------
    # Validasi & Pengiriman Perintah (`POST /api/agv/1/commands`, IF-22)
    # -------------------------------------------------------------------------
    def send_command(
        self,
        cmd_type: str,
        args: Optional[Dict[str, Any]],
        user: Dict[str, Any],
        cmd_id: Optional[str] = None,
        ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Dict[str, Any]:
        """
        Memvalidasi dan mengirim perintah ke AGV melalui topik `agv/1/cmd` (atau `sim/1/cmd` untuk simulator).
        Menegakkan:
        - Idempotensi `cmd_id` (IF-22): perintah dengan `cmd_id` duplikat tidak dieksekusi ulang.
        - Validasi jenis perintah, mode/state AGV (FR-40), dan peran pengguna, berdasarkan state yang
          DILAPORKAN AGV.
        Backend TIDAK mengubah snapshot AGV (state/mode/pose_valid/ready) di sini: perintah hanya
        di-publish dan dicatat `pending`. Kebenaran state datang dari `status`/`telemetry` AGV, dan hasil
        perintah dari `cmd/ack`.
        """
        cmd_ts = ts if ts is not None else now_ms()
        effective_cmd_id = cmd_id or f"C-{uuid.uuid4().hex[:8].upper()}"
        cmd_args = dict(args or {})

        # IF-22: Idempotensi perintah dengan cmd_id yang sama
        if effective_cmd_id in self.mqtt_bridge.command_Registry:
            cached = copy.deepcopy(self.mqtt_bridge.command_Registry[effective_cmd_id])
            cached["duplicate"] = True
            return cached

        if cmd_type not in VALID_CMD_TYPES:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Jenis perintah '{cmd_type}' tidak dikenal dalam kontrak enums.json",
            )

        agv = self.mqtt_bridge.get_agv_snapshot(source)
        agv_state = agv.get("state") or "UNKNOWN"
        agv_mode = agv.get("mode") or "UNKNOWN"
        v_mms = abs(float((agv.get("vel") or {}).get("v_mms") or 0))
        is_stationary = (agv_state != "MOVING") and (v_mms == 0)

        # Validasi spesifik per tipe perintah (Bagian 6 tabel cmd.type)
        if cmd_type in ('explore_start', 'explore_stop'):
            if user.get('role') != 'engineer':
                raise HTTPException(status_code=403, detail='Verifikasi peta memerlukan engineer.')
            if source != 'sim':
                raise HTTPException(status_code=400, detail='Verifikasi peta saat ini tersedia pada simulator.')
            terrain = self.db['terrain_sessions'].find_one({'source': source}, sort=[('created_at', -1), ('map_version', -1)])
            if cmd_type == 'explore_start' and terrain and (terrain['status'] not in ('LOADED','REVIEWED') or (agv.get('map_version') or 0) < terrain['map_version']):
                raise HTTPException(409, 'Tunggu arena dilaporkan dimuat oleh simulator.')
            if cmd_type == 'explore_start' and (agv_mode != 'SEMI_AUTO' or agv_state != 'IDLE'
                    or not agv.get('pose_valid') or agv.get('mission_id') or agv.get('semi_auto_queue')
                    or (agv.get('payload') or {}).get('present')):
                raise HTTPException(status_code=400, detail='Perlu Semi-Otomatis, idle, pose valid, tanpa antrean/misi/muatan.')

        if cmd_type == "start":
            if agv_mode not in ("AUTO", "SEMI_AUTO"):
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="Perintah 'start' hanya diizinkan pada mode AUTO atau SEMI_AUTO",
                )

        elif cmd_type == "pause":
            if agv_state not in ("MOVING", "VERIFY_POSE"):
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Perintah 'pause' membutuhkan AGV sedang bergerak (state saat ini: {agv_state})",
                )

        elif cmd_type == "resume":
            if agv_state != "PAUSED":
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Perintah 'resume' hanya valid saat state PAUSED (state saat ini: {agv_state})",
                )

        elif cmd_type == "stop":
            # Boleh kapan saja; AGV yang melakukan deselerasi terkontrol dan melaporkan state barunya
            pass

        elif cmd_type == "reset_fault":
            if agv_state == "E_STOP":
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="Tidak dapat reset_fault selama tombol E-Stop masih tertekan (state E_STOP)",
                )

        elif cmd_type == "set_mode":
            target_mode = str(cmd_args.get("mode", "")).upper()
            if target_mode not in VALID_MODES:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Mode '{target_mode}' tidak valid. Pilihan: {sorted(VALID_MODES)}",
                )
            if not is_stationary or agv_state == "E_STOP":
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="Perpindahan mode hanya dapat dilakukan saat AGV diam (FR-40)",
                )
            if target_mode == "MAINTENANCE" and user["role"] != "engineer":
                raise HTTPException(
                    status_code=status.HTTP_403_FORBIDDEN,
                    detail="Hanya peran 'engineer' yang diizinkan masuk ke mode MAINTENANCE",
                )
            if target_mode in ("AUTO", "SEMI_AUTO") and not agv.get("pose_valid", False):
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="Masuk ke mode AUTO atau SEMI_AUTO mensyaratkan pose terkonfirmasi valid (FR-40)",
                )

        elif cmd_type == "set_pose":
            if not is_stationary:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="set_pose hanya dapat dilakukan saat AGV diam",
                )
            node_id = cmd_args.get("node")
            active_map = self.get_active_map()
            pose_map = active_map.get('map') or {}
            terrain = self.db['terrain_sessions'].find_one({'source': 'sim'}, sort=[('created_at', -1), ('map_version', -1)]) if source == 'sim' else None
            if terrain and terrain['status'] in ('LOADED', 'REVIEWED') and (agv.get('map_version') or 0) >= terrain['map_version']:
                pose_map = terrain['definition']
            nodes_by_id = {n["id"]: n for n in pose_map.get("nodes", [])}
            if not node_id or node_id not in nodes_by_id:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Node pose '{node_id}' tidak terdaftar di peta aktif (FR-30)",
                )
            # Pose baru berlaku setelah AGV sendiri melaporkannya (event `pose_set` + `status`)

        elif cmd_type == "decision":
            choice = cmd_args.get("choice")
            if choice not in VALID_DECISION_CHOICES:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Pilihan decision '{choice}' tidak valid. Pilihan: {sorted(VALID_DECISION_CHOICES)}",
                )

        elif cmd_type == "cancel_mission":
            follow_up = cmd_args.get("follow_up", "NEAREST_NODE")
            if follow_up not in VALID_CANCEL_FOLLOW_UPS:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"follow_up '{follow_up}' tidak valid. Pilihan: {sorted(VALID_CANCEL_FOLLOW_UPS)}",
                )

        elif cmd_type in ("queue_set", "queue_append", "queue_clear"):
            if agv_mode != "SEMI_AUTO":
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Perintah '{cmd_type}' hanya valid pada mode SEMI_AUTO (FR-52)",
                )
            # Antrean di snapshot baru diperbarui setelah AGV meng-ack perintah (lihat MQTTBridge._apply_acked_command)
            if cmd_type != "queue_clear":
                nodes = list(cmd_args.get("nodes") or [])
                if not nodes:
                    raise HTTPException(
                        status_code=status.HTTP_400_BAD_REQUEST,
                        detail="Daftar 'nodes' tidak boleh kosong",
                    )
                self._validate_semi_auto_nodes(agv, nodes, append=(cmd_type == "queue_append"))

        elif cmd_type == "manual_vel":
            if agv_mode not in ("MANUAL", "MAINTENANCE"):
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="Perintah 'manual_vel' hanya diizinkan pada mode MANUAL atau MAINTENANCE (FR-12)",
                )
            v_param = self.db["params"].find_one({"key": "v_manual_max"})
            max_v_mms = float(v_param["value"] if v_param else 0.10) * 1000.0
            req_v = (
                float(cmd_args["v_mms"])
                if "v_mms" in cmd_args
                else float(cmd_args.get("v", 0.0)) * 1000.0
            )
            if abs(req_v) > max_v_mms + 1e-6:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Kecepatan manual ({req_v} mm/s) melebihi batas v_manual_max ({max_v_mms} mm/s, SR-35)",
                )

        elif cmd_type == "shutdown_hp":
            if not is_stationary or agv_mode != "MANUAL":
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail="Perintah 'shutdown_hp' mensyaratkan AGV diam dan berada pada mode MANUAL (SOP-09)",
                )

        elif cmd_type == "learn_node":
            if user["role"] != "engineer" or agv_mode != "MAINTENANCE" or not is_stationary:
                raise HTTPException(
                    status_code=status.HTTP_403_FORBIDDEN,
                    detail="Perintah 'learn_node' hanya boleh dijalankan oleh engineer pada mode MAINTENANCE saat AGV diam",
                )

        elif cmd_type == "set_param":
            key = str(cmd_args.get("key", ""))
            val = cmd_args.get("value")
            self.update_single_param(key, val, user, ts=cmd_ts, publish_cmd=False, source=source)

        # Publikasikan perintah ke topik MQTT `agv/1/cmd` (prefix mengikuti `source`)
        mqtt_envelope = self.mqtt_bridge.publish(
            "agv/1/cmd",
            {
                "ts": cmd_ts,
                "cmd_id": effective_cmd_id,
                "type": cmd_type,
                "args": cmd_args,
                "by": user["username"],
            },
            qos=1,
            retain=False,
            src="scada",
            source=source,
        )

        # Perintah dicatat `pending` sampai AGV membalas lewat `cmd/ack` (accepted / rejected / done).
        # Dispatcher MES dipicu oleh laporan `status` AGV, bukan oleh pengiriman perintah ini.
        result_record = {
            "cmd_id": effective_cmd_id,
            "source": source,
            "type": cmd_type,
            "args": cmd_args,
            "by": user["username"],
            "status": "pending",
            "ack_result": None,
            "duplicate": False,
            "ts": cmd_ts,
            "mqtt_seq": mqtt_envelope["seq"],
        }
        with self.mqtt_bridge._lock:
            self.mqtt_bridge.command_Registry[effective_cmd_id] = copy.deepcopy(result_record)

        record_audit_log(
            self.db,
            user,
            "command",
            {"cmd_id": effective_cmd_id, "type": cmd_type, "args": cmd_args, "source": source},
            ts=cmd_ts,
        )
        return result_record

    def _validate_semi_auto_nodes(self, agv: Dict[str, Any], nodes: List[str], append: bool = False) -> None:
        """
        Validasi antrean node Semi-Auto (FR-54):
        Pasangan node berurutan harus merupakan edge yang sah di peta aktif dan tidak sedang terblokir.
        """
        edges = get_active_edges(self.db)
        edges_by_id = {e["id"]: e for e in edges}

        current_queue = list(agv.get("semi_auto_queue") or [])
        anchor_node = (current_queue[-1] if (append and current_queue) else (agv.get("pose") or {}).get("node"))
        sequence = ([anchor_node] + nodes) if anchor_node else list(nodes)

        for i in range(len(sequence) - 1):
            u, v = sequence[i], sequence[i + 1]
            if u == v:
                continue
            eid = canonical_edge_id(u, v, edges)
            edge_doc = edges_by_id.get(eid)
            if not edge_doc:
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Pasangan node ({u} -> {v}) bukan merupakan edge di peta (FR-54)",
                )
            if edge_doc.get("blocked"):
                raise HTTPException(
                    status_code=status.HTTP_400_BAD_REQUEST,
                    detail=f"Edge '{eid}' sedang terblokir (FR-54)",
                )

    # -------------------------------------------------------------------------
    # Manajemen Alarm (`GET /api/alarms`, `POST /api/alarms/{id}/ack`)
    # -------------------------------------------------------------------------
    def list_alarms(
        self,
        active_only: Optional[bool] = None,
        source: Optional[str] = None,
    ) -> List[Dict[str, Any]]:
        query: Dict[str, Any] = source_query(source) if source else {}
        if active_only is not None:
            query["active"] = bool(active_only)
        return strip_mongo_ids(list(self.db["alarms"].find(query).sort("raised_at", -1)))

    def acknowledge_alarm(
        self,
        alarm_id: str,
        user: Dict[str, Any],
        ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Dict[str, Any]:
        ack_ts = ts if ts is not None else now_ms()
        src_q = source_query(source)
        alarm_doc = (
            self.db["alarms"].find_one({"alarm_id": alarm_id, **src_q})
            or self.db["alarms"].find_one({"code": alarm_id, **src_q})
        )
        if not alarm_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Alarm '{alarm_id}' tidak ditemukan",
            )
        real_id = alarm_doc["alarm_id"]
        self.db["alarms"].update_one(
            {"_id": alarm_doc["_id"]},
            {
                "$set": {
                    "acked": True,
                    "ack_by": user["username"],
                    "acked_by": user["username"],
                    "acked_at": ack_ts,
                }
            },
        )
        record_audit_log(self.db, user, "ack_alarm", {"alarm_id": real_id, "code": alarm_doc.get("code")}, ts=ack_ts)
        updated = strip_mongo_id(self.db["alarms"].find_one({"_id": alarm_doc["_id"]}))
        self.ws_hub.broadcast("alarm", updated)
        return updated

    # -------------------------------------------------------------------------
    # Manajemen Edge (`GET /api/edges`, `PUT /api/edges/{id}`)
    # -------------------------------------------------------------------------
    def list_edges(self) -> List[Dict[str, Any]]:
        return get_active_edges(self.db)

    def update_edge_block(
        self,
        edge_id: str,
        blocked: bool,
        urgent: bool = False,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
    ) -> Dict[str, Any]:
        updated = self.mqtt_bridge.set_operator_edge_block(
            edge_id=edge_id,
            blocked=blocked,
            urgent=urgent,
            user=user,
            ts=ts,
        )
        if not updated:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Edge '{edge_id}' tidak ditemukan di peta aktif",
            )
        return updated

    # -------------------------------------------------------------------------
    # Manajemen Parameter Perilaku 3 Kelas (FR-28, SR-36)
    # -------------------------------------------------------------------------
    def list_params(self) -> List[Dict[str, Any]]:
        return strip_mongo_ids(list(self.db["params"].find({})))

    def update_single_param(
        self,
        key: str,
        value: Any,
        user: Dict[str, Any],
        ts: Optional[int] = None,
        publish_cmd: bool = True,
        source: str = DEFAULT_SOURCE,
    ) -> Dict[str, Any]:
        """
        Memperbarui satu parameter sesuai aturan 3 kelas FR-28:
        - Kelas `O` (Operasional): boleh diubah oleh `operator` atau `engineer`.
        - Kelas `S` (Safety): HANYA boleh diubah oleh `engineer` DAN saat AGV berada
          di mode `MAINTENANCE` (FR-28, SR-36). Mode diambil dari laporan AGV sendiri, bukan asumsi backend.
        - Kelas `A` (Batas absolut firmware): TIDAK DAPAT diubah dari luar (ditolak 403).
        """
        param_doc = self.db["params"].find_one({"key": key})
        if not param_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Parameter '{key}' tidak ditemukan",
            )

        param_class = param_doc.get("class", "O")
        agv_mode = self.mqtt_bridge.get_agv_snapshot(source).get("mode") or "UNKNOWN"

        # FR-28 Kelas A: Konstanta proteksi hardware/firmware, tidak boleh diubah dari luar
        if param_class == "A":
            raise HTTPException(
                status_code=status.HTTP_403_FORBIDDEN,
                detail=f"Parameter '{key}' berkelas 'A' (batas absolut firmware) dan tidak dapat diubah dari luar (FR-28)",
            )

        # FR-28 Kelas S: Parameter safety hanya oleh engineer di mode MAINTENANCE
        if param_class == "S":
            if user["role"] != "engineer":
                raise HTTPException(
                    status_code=status.HTTP_403_FORBIDDEN,
                    detail=f"Parameter safety '{key}' (kelas 'S') hanya dapat diubah oleh peran 'engineer' (FR-28)",
                )
            if agv_mode != "MAINTENANCE":
                raise HTTPException(
                    status_code=status.HTTP_403_FORBIDDEN,
                    detail=f"Parameter safety '{key}' (kelas 'S') hanya dapat diubah saat AGV berada pada mode MAINTENANCE (saat ini: {agv_mode}, FR-28/SR-36)",
                )

        # Validasi nilai numerik dan batas minimum (mis. obstacle_zone_cm >= 20)
        try:
            num_val = float(value) if isinstance(param_doc["default"], float) else (
                int(value) if isinstance(param_doc["default"], int) and float(value).is_integer() else float(value)
            )
        except (TypeError, ValueError) as exc:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Nilai parameter '{key}' harus berupa angka valid",
            ) from exc

        if num_val <= 0:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Nilai parameter '{key}' harus lebih besar dari 0",
            )

        min_allowed = param_doc.get("min")
        if min_allowed is not None and num_val < float(min_allowed):
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"Nilai parameter '{key}' ({num_val}) di bawah batas minimum keselamatan ({min_allowed}, PR-16)",
            )

        upd_ts = ts if ts is not None else now_ms()
        old_val = param_doc.get("value")
        self.db["params"].update_one(
            {"key": key},
            {"$set": {"value": num_val, "updated_at": upd_ts, "updated_by": user["username"]}},
        )

        record_audit_log(
            self.db,
            user,
            "update_param",
            {"key": key, "class": param_class, "old_value": old_val, "new_value": num_val, "mode": agv_mode},
            ts=upd_ts,
        )

        if publish_cmd:
            self.mqtt_bridge.publish(
                "agv/1/cmd",
                {
                    "ts": upd_ts,
                    "cmd_id": f"C-PRM-{uuid.uuid4().hex[:6].upper()}",
                    "type": "set_param",
                    "args": {"key": key, "value": num_val},
                    "by": user["username"],
                },
                qos=1,
                retain=False,
                src="scada",
                source=source,
            )

        updated = strip_mongo_id(self.db["params"].find_one({"key": key}))
        return updated

    # -------------------------------------------------------------------------
    # Manajemen Peta & Sinkronisasi (Bagian 9 & 9b)
    # -------------------------------------------------------------------------
    def get_active_map(self) -> Dict[str, Any]:
        doc = self.db["maps"].find_one({"state": "ACTIVE"}) or self.db["maps"].find_one({"status": "ACTIVE"})
        if not doc:
            doc = self.db["maps"].find_one({}, sort=[("map_version", -1)])
        result = strip_mongo_id(doc) or {}
        if result.get('map'):
            result.setdefault('map_id', result['map'].get('map_id', 'default_3x3'))
            result.setdefault('name', result['map'].get('name', 'Arena aktif'))
        return result

    def get_map_sync_status(self, source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        active_doc = self.get_active_map()
        pending_doc = strip_mongo_id(self.db["maps"].find_one({"state": "PENDING"}))
        agv = self.mqtt_bridge.get_agv_snapshot(source)
        backend_ver = int(active_doc.get("map_version", 1))
        # None = AGV belum melaporkan versi petanya (belum sinkron)
        agv_ver = int(agv["map_version"]) if agv.get("map_version") is not None else None
        synced = agv_ver is not None and backend_ver == agv_ver
        return {
            "synced": synced,
            "backend_map_version": backend_ver,
            "server_map_version": backend_ver,
            "agv_map_version": agv_ver,
            "sha256": active_doc.get("sha256"),
            "pending_map_version": pending_doc.get("map_version") if pending_doc else None,
            "state": active_doc.get("state", "ACTIVE"),
        }

    def list_map_drafts(self) -> List[Dict[str, Any]]:
        drafts = strip_mongo_ids(list(self.db["maps"].find({"state": "DRAFT"}).sort("map_version", -1)))
        return drafts

    def review_exploration_map(self, body: Dict[str, Any], user: Dict[str, Any], source: str) -> Dict[str, Any]:
        if source != 'sim':
            raise HTTPException(400, 'Peninjauan hasil eksplorasi saat ini khusus simulator.')
        event = self.db['events'].find_one({'source': source, 'event': 'exploration_progress'}, sort=[('ts', -1)])
        report = (event or {}).get('data') or {}
        if report.get('status') not in ('COMPLETED', 'SAVED') or report.get('frontier_count', 0) != 0:
            raise HTTPException(409, 'Eksplorasi belum lengkap; draf tidak dibuat.')
        graph = report.get('graph_json') or ''
        if not isinstance(graph, str):
            raise HTTPException(400, 'JSON hasil eksplorasi tidak valid.')
        digest = hashlib.sha256(graph.encode()).hexdigest()
        active = self.get_active_map()
        if body.get('graph_sha256') != digest or body.get('base_map_version') != active['map_version']:
            raise HTTPException(409, 'Hasil eksplorasi atau peta aktif berubah. Muat ulang dan tinjau kembali.')
        if self.db['maps'].find_one({'state': {'$in': ['DRAFT', 'PENDING']}}):
            raise HTTPException(409, 'Masih ada draf atau penerbitan peta; selesaikan lebih dahulu.')
        session = self.db['terrain_sessions'].find_one({'source': source}, sort=[('created_at', -1), ('map_version', -1)])
        target_map = active['map']
        if session:
            import json
            if session['status'] not in ('LOADED', 'REVIEWED') or json.loads(graph).get('map_version') not in (session['map_version'], session.get('reviewed_map_version')):
                raise HTTPException(409, 'Hasil eksplorasi belum cocok dengan arena yang dilaporkan dimuat simulator.')
            target_map = session['definition']
        try:
            candidate = reviewed_map(graph, target_map, body.get('assignments'))
        except ValueError as exc:
            raise HTTPException(400, str(exc)) from exc
        draft = self.save_map_draft({'map': candidate}, user)
        provenance = {'origin_source': source, 'exploration_ts': event['ts'],
                      'exploration_sha256': digest, 'based_on_map_version': active['map_version']}
        if session:
            provenance['terrain_session_id'] = session['request_id']
        self.db['maps'].update_one({'draft_id': draft['draft_id']}, {'$set': provenance})
        return dict(draft, **provenance)

    def save_map_draft(self, draft_payload: Dict[str, Any], user: Dict[str, Any], ts: Optional[int] = None) -> Dict[str, Any]:
        save_ts = ts if ts is not None else now_ms()
        map_content = copy.deepcopy(draft_payload.get("map") or draft_payload)
        nodes = map_content.get("nodes", [])
        edges = map_content.get("edges", [])
        if not nodes or not edges:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail="Draf peta harus memiliki daftar 'nodes' dan 'edges'",
            )

        highest = self.db["maps"].find_one({}, sort=[("map_version", -1)])
        existing_draft = self.db["maps"].find_one({"state": "DRAFT"})
        if existing_draft:
            draft_ver = int(existing_draft["map_version"])
            draft_id = existing_draft.get("draft_id") or f"DRAFT-v{draft_ver}"
        else:
            terrain = self.db['terrain_sessions'].find_one({}, sort=[('map_version', -1)]) or {}
            draft_ver = max(int(highest['map_version']) if highest else 1, terrain.get('map_version', 1)) + 1
            draft_id = draft_payload.get("draft_id") or f"DRAFT-v{draft_ver}"

        map_content["map_version"] = draft_ver
        sha256_hex = compute_canonical_map_sha256(map_content)

        draft_doc = {
            "draft_id": draft_id,
            "map_version": draft_ver,
            "sha256": sha256_hex,
            "state": "DRAFT",
            "status": "DRAFT",
            "map": map_content,
            "updated_at": save_ts,
            "updated_by": user["username"],
        }
        self.db["maps"].update_one(
            {"map_version": draft_ver, "state": "DRAFT"},
            {"$set": draft_doc, "$setOnInsert": {"created_at": save_ts}},
            upsert=True,
        )
        record_audit_log(
            self.db,
            user,
            "save_map_draft",
            {"draft_id": draft_id, "map_version": draft_ver, "sha256": sha256_hex},
            ts=save_ts,
        )
        return draft_doc

    def publish_map_draft(self, draft_id: str, user: Dict[str, Any], ts: Optional[int] = None) -> Dict[str, Any]:
        """
        Menerbitkan draf peta sebagai versi baru dengan status `PENDING` (Bagian 9b),
        lalu mem-publish ke topik `arena/map` (retained) untuk menunggu `agv/1/map/ack`.
        """
        pub_ts = ts if ts is not None else now_ms()
        draft_doc = self.db["maps"].find_one({"draft_id": draft_id, "state": "DRAFT"})
        if not draft_doc:
            try:
                ver_num = int(str(draft_id).replace("DRAFT-v", ""))
                draft_doc = self.db["maps"].find_one({"map_version": ver_num, "state": "DRAFT"})
            except ValueError:
                pass
        if not draft_doc:
            draft_doc = self.db["maps"].find_one({"state": "DRAFT"})

        if not draft_doc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Draf peta '{draft_id}' tidak ditemukan",
            )

        if draft_doc.get('origin_source') == 'sim':
            if self.mqtt_bridge.topic_for('map/ack', 'sim').startswith('sim/'):
                raise HTTPException(409, 'Aktivasi peta bersama memerlukan simulator pengganti pada agv/1; sim/1 tidak mengubah peta AGV fisik.')
            real = self.mqtt_bridge.get_agv_snapshot('real')
            if any(v == 'online' for v in (real.get('conn') or {}).values()):
                raise HTTPException(409, 'AGV fisik sedang online; peta UID simulator tidak boleh menggantikan peta bersama.')
            if draft_doc.get('based_on_map_version') != self.get_active_map()['map_version']:
                raise HTTPException(409, 'Peta aktif sudah berubah; tinjau ulang hasil eksplorasi.')
        for source in ('real', 'sim'):
            snapshot = self.mqtt_bridge.get_agv_snapshot(source)
            if snapshot.get('state') == 'MOVING' or snapshot.get('mission_id') or abs(float((snapshot.get('vel') or {}).get('v_mms') or 0)) > 0:
                raise HTTPException(409, 'Penerbitan peta menunggu robot diam dan tanpa misi aktif.')

        map_content = copy.deepcopy(draft_doc["map"])
        map_ver = int(draft_doc["map_version"])
        map_content["map_version"] = map_ver
        sha256_hex = compute_canonical_map_sha256(map_content)

        self.db["maps"].update_one(
            {"_id": draft_doc["_id"]},
            {
                "$set": {
                    "state": "PENDING",
                    "status": "PENDING",
                    "sha256": sha256_hex,
                    "map": map_content,
                    "published_at": pub_ts,
                    "published_by": user["username"],
                }
            },
        )
        published_doc = strip_mongo_id(self.db["maps"].find_one({"_id": draft_doc["_id"]}))
        self.mqtt_bridge.publish_arena_map(published_doc)
        record_audit_log(
            self.db,
            user,
            "publish_map_draft",
            {"draft_id": draft_id, "map_version": map_ver, "sha256": sha256_hex},
            ts=pub_ts,
        )
        return published_doc
