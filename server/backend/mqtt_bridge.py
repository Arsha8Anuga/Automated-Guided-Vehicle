"""
MQTT Bridge — AGV Kelompok 1 (Bagian 3, 7, 9b, 10, FR-14, FR-24, FR-25, FR-25a, FR-26, IF-15, IF-21, IF-22).
Menjembatani komunikasi 14 topik MQTT antara AGV (HP Agent + ESP32 Supervisor) dan Backend FastAPI:
- Subscribe ke:
  `agv/1/telemetry`, `agv/1/status`, `agv/1/conn/+`, `agv/1/supervisor`,
  `agv/1/event`, `agv/1/alarm`, `agv/1/mission/status`, `agv/1/cmd/ack`, `agv/1/map/ack`,
  beserta cerminannya di prefix simulator `sim/1/...` (kontrak v1.1).
- Memisahkan data per `source` ("real" / "sim"): snapshot, alarm, event, telemetry, dan log state
  disimpan terpisah dan tidak pernah dicampur. Sumber = "sim" bila topik berprefix `sim/1`
  atau payload membawa `"source": "sim"`.
- Snapshot AGV HANYA berisi apa yang dilaporkan AGV sendiri; backend tidak mengubah state/mode/ready
  sebelum ada laporan dari AGV.
- Mengelola `arena/edges` sebagai Single Source of Truth (gabungan blokir operator & deteksi,
  exponential backoff T_n = min(T_0 * 2^(n-1), T_max), dan batas pengulangan edge_block_repeat_limit = 3).
- Menyimpan log `telemetry` ke MongoDB dengan downsampling 1 Hz, serta mencatat perubahan
  state dan mode ke `agv_state_log`.
"""

from __future__ import annotations

import copy
import json
import logging
import os
import threading
from typing import Any, Dict, List, Optional

import paho.mqtt.client as mqtt

try:
    from .auth import record_audit_log
    from .database import CONTRACTS, compute_canonical_map_sha256, get_active_edges, now_ms, strip_mongo_id, strip_mongo_ids
    from .kpi_calculator import (
        DEFAULT_SOURCE,
        INCIDENT_ALARM_CODES,
        VALID_SOURCES,
        calculate_mission_eta,
        canonical_edge_id,
        doc_source,
        source_query,
        update_edge_ewma,
    )
    from .mes_service import ACTIVE_MISSION_STATUSES, MESService
    from .ws_hub import WebSocketHub
except ImportError:
    from auth import record_audit_log
    from database import CONTRACTS, compute_canonical_map_sha256, get_active_edges, now_ms, strip_mongo_id, strip_mongo_ids
    from kpi_calculator import (
        DEFAULT_SOURCE,
        INCIDENT_ALARM_CODES,
        VALID_SOURCES,
        calculate_mission_eta,
        canonical_edge_id,
        doc_source,
        source_query,
        update_edge_ewma,
    )
    from mes_service import ACTIVE_MISSION_STATUSES, MESService
    from ws_hub import WebSocketHub

logger = logging.getLogger("agv.mqtt_bridge")

# Prefix topik: AGV fisik (atau simulator yang menggantikannya) di `agv/1`, simulator berdampingan di `sim/1`
TOPIC_PREFIX_REAL = "agv/1"
TOPIC_PREFIX_SIM = "sim/1"

_AGV_TO_SERVER_TOPICS: List[tuple[str, int]] = [
    ("telemetry", 0),
    ("status", 1),
    ("conn/+", 1),
    ("supervisor", 1),
    ("event", 1),
    ("alarm", 1),
    ("mission/status", 1),
    ("cmd/ack", 1),
    ("map/ack", 1),
]

SUBSCRIBED_TOPICS: List[tuple[str, int]] = [
    (f"{prefix}/{suffix}", qos)
    for prefix in (TOPIC_PREFIX_REAL, TOPIC_PREFIX_SIM)
    for suffix, qos in _AGV_TO_SERVER_TOPICS
] + [
    ("arena/demo/auto_station", 1),
]


def _num(value: Any, default: float = 0.0) -> float:
    """Konversi aman ke float; None / nilai tidak valid (data belum ada) menjadi `default`."""
    try:
        return float(value) if value is not None else default
    except (TypeError, ValueError):
        return default


def make_initial_snapshot(source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
    """
    Snapshot awal sebelum ada pesan dari AGV: state UNKNOWN, koneksi offline, tidak siap,
    pose tidak valid, dan nilai terukur (baterai, suhu, pose) None sampai data nyata datang.
    """
    return {
        "agv_id": 1,
        "source": source,
        "state": "UNKNOWN",
        "substate": None,
        "stm_state": None,
        "esp_state": None,
        "mode": "UNKNOWN",
        "ready": False,
        "pose_valid": False,
        "map_version": None,
        "mission_id": None,
        "step": None,
        "pose": {
            "node": None,
            "facing_edge": None,
            "edge": None,
            "s_cm": None,
            "x_cm": None,
            "y_cm": None,
            "theta_deg": None,
        },
        "vel": {"v_mms": None, "w_mrads": None},
        "battery": {"soc": None, "v": None, "i_a": None, "level": None},
        "power": None,
        # v1.2 (opsional): status IR, encoder, IMU, dan skor anomali ML; diteruskan apa adanya
        "line": None,
        "enc": None,
        "imu": None,
        "ml": None,
        "payload": {"present": False, "weight_g": None, "stable": None},
        "temp_c": {"driver": None, "battery": None},
        "route": [],
        "semi_auto_queue": [],
        "active_alarms": [],
        "conn": {"hp": "offline", "esp": "offline"},
        "supervisor": {
            "esp_state": None,
            "hp_alive": False,
            "stm_alive": False,
            "safe_ok": False,
            "v_baterai": None,
        },
        "fw": {"stm": None, "esp": None, "hp": None},
        "rssi_dbm": None,
        "ts": None,
    }


def calculate_exponential_backoff_s(n: int, t0_s: float = 30.0, t_max_s: float = 240.0) -> float:
    """
    Menghitung waktu buka-otomatis ke-n dengan rumus exponential backoff (FR-25a):
    T_n = min(T_0 * 2^(n - 1), T_max)
    """
    if n < 1:
        return 0.0
    return float(min(t0_s * (2 ** (n - 1)), t_max_s))


class MQTTBridge:
    """Jembatan MQTT dan pengelola state real-time AGV 1 (per `source`) serta `arena/edges`."""

    def __init__(
        self,
        db: Any,
        ws_hub: WebSocketHub,
        mes_service: Optional[MESService] = None,
        mock_mode: bool = False,
    ) -> None:
        self.db = db
        self.ws_hub = ws_hub
        self.mes_service = mes_service
        self.mock_mode = mock_mode or os.getenv("MQTT_MOCK", "0") == "1"

        self._lock = threading.RLock()
        self._seq_counters: Dict[str, int] = {}
        self._last_telemetry_saved_ts: Dict[str, int] = {s: 0 for s in VALID_SOURCES}
        self._started: bool = False
        self._alarm_seq: int = self.db["alarms"].count_documents({})

        # Riwayat pesan MQTT yang di-publish oleh backend (berguna untuk verifikasi & test)
        self.published_messages: List[Dict[str, Any]] = []

        # Cache idempotensi perintah cmd_id -> hasil (IF-22)
        self.command_Registry: Dict[str, Dict[str, Any]] = {}

        # Snapshot in-memory AGV 1, satu per sumber data ("real" dan "sim"), tidak pernah dicampur
        self._snapshots: Dict[str, Dict[str, Any]] = {s: make_initial_snapshot(s) for s in VALID_SOURCES}

        # Prefix topik tempat tiap sumber terakhir terdengar. Simulator yang menggantikan AGV fisik
        # memakai `agv/1` dengan payload `"source": "sim"`; perintah untuknya dikirim ke prefix itu.
        self._prefix_by_source: Dict[str, str] = {"real": TOPIC_PREFIX_REAL, "sim": TOPIC_PREFIX_SIM}

        self._last_logged: Dict[str, Dict[str, Optional[str]]] = {
            s: {"state": None, "mode": None} for s in VALID_SOURCES
        }
        self._last_node: Dict[str, Optional[str]] = {s: None for s in VALID_SOURCES}

        self.client: Optional[mqtt.Client] = None
        self.connected: bool = False

    def set_mes_service(self, mes_service: MESService) -> None:
        self.mes_service = mes_service
        self.mes_service.set_mqtt_publisher(self.publish)

    @property
    def agv_snapshot(self) -> Dict[str, Any]:
        """Snapshot AGV sumber "real" (kompatibilitas pemanggil lama)."""
        return self._snapshots[DEFAULT_SOURCE]

    def get_agv_snapshot(self, source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        with self._lock:
            return copy.deepcopy(self._snapshots[source if source in self._snapshots else DEFAULT_SOURCE])

    def topic_for(self, suffix: str, source: str = DEFAULT_SOURCE) -> str:
        """Topik server -> AGV (mis. `mission`, `cmd`) pada prefix tempat sumber tersebut berada."""
        with self._lock:
            prefix = self._prefix_by_source.get(source, TOPIC_PREFIX_REAL)
        return f"{prefix}/{suffix}"

    def _next_seq(self, topic: str) -> int:
        with self._lock:
            val = self._seq_counters.get(topic, 0) + 1
            self._seq_counters[topic] = val
            return val

    # -------------------------------------------------------------------------
    # Koneksi Broker MQTT
    # -------------------------------------------------------------------------
    def start(self) -> None:
        """Memulai koneksi ke broker Mosquitto (jika tidak dalam mock_mode) dan mem-publish state retained awal."""
        # `start()` dipanggil dari create_app dan lifespan; cukup sekali agar tidak ada dua klien
        # MQTT ber-client_id sama yang saling memutus koneksi.
        if self._started:
            return
        self._started = True

        # Saat backend baru hidup, status AGV belum diketahui: catat UNKNOWN/offline supaya waktu
        # ketika backend mati tidak dihitung sebagai waktu tersedia (Availability).
        boot_ts = now_ms()
        for src_name in VALID_SOURCES:
            if src_name == DEFAULT_SOURCE or self.db["agv_state_log"].count_documents({"source": src_name}) > 0:
                self._record_state_change("UNKNOWN", "UNKNOWN", ts=boot_ts, src="init", online=False, source=src_name)

        if not self.mock_mode:
            host = os.getenv("MQTT_HOST", "localhost")
            port = int(os.getenv("MQTT_PORT", "1883"))
            username = os.getenv("MQTT_USERNAME", "backend")
            password = os.getenv("MQTT_PASSWORD", "backend123")

            try:
                self.client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id="agv-backend")
            except Exception:
                self.client = mqtt.Client(client_id="agv-backend")

            self.client.username_pw_set(username, password)
            self.client.on_connect = self._on_connect
            self.client.on_message = self._on_mqtt_message
            self.client.on_disconnect = self._on_disconnect

            try:
                self.client.connect_async(host, port, keepalive=30)
                self.client.loop_start()
            except Exception as exc:
                logger.warning("Gagal memulai koneksi MQTT ke %s:%s: %s", host, port, exc)

        # Publikasikan peta aktif dan status edge awal (retained)
        self.publish_arena_map()
        self.publish_arena_edges()

    def stop(self) -> None:
        if self.client is not None:
            try:
                self.client.loop_stop()
                self.client.disconnect()
            except Exception:
                pass
            self.connected = False
        self._started = False

    def _on_connect(self, client: Any, userdata: Any, flags: Any, rc: Any, *args: Any) -> None:
        self.connected = True
        for topic, qos in SUBSCRIBED_TOPICS:
            client.subscribe(topic, qos=qos)
        self.publish_arena_map()
        terrain = getattr(self, 'terrain_service', None)
        if terrain:
            session = terrain.latest('sim')
            if session and session['status'] in ('REQUESTED', 'LOADED', 'REVIEWED'):
                terrain.publish(session)
        self.publish_arena_edges()

    def _on_disconnect(self, client: Any, userdata: Any, *args: Any) -> None:
        self.connected = False

    def _on_mqtt_message(self, client: Any, userdata: Any, msg: Any) -> None:
        try:
            raw_text = msg.payload.decode("utf-8")
            payload = json.loads(raw_text) if raw_text.strip().startswith("{") else {"status": raw_text.strip()}
            self.handle_incoming_message(msg.topic, payload)
        except Exception:
            logger.exception("Gagal memproses pesan MQTT pada topik %s", getattr(msg, "topic", "?"))

    # -------------------------------------------------------------------------
    # Publikasi Pesan MQTT dengan Amplop Standar (Bagian 7)
    # -------------------------------------------------------------------------
    def publish(
        self,
        topic: str,
        payload_body: Dict[str, Any],
        qos: int = 1,
        retain: bool = False,
        src: str = "backend",
        source: Optional[str] = None,
    ) -> Dict[str, Any]:
        """
        Mem-publish pesan JSON ke topik MQTT dengan amplop standar `{v, ts, seq, src, ...}`.
        Bila `source` diberikan dan topik berawalan `agv/1/`, topik dialihkan ke prefix sumber
        tersebut (mis. `sim/1/mission`) dan amplop membawa field `source`.
        """
        if source is not None and topic.startswith(TOPIC_PREFIX_REAL + "/"):
            topic = self.topic_for(topic[len(TOPIC_PREFIX_REAL) + 1:], source)
        ts = int(payload_body.get("ts") or now_ms())
        seq = self._next_seq(topic)
        envelope: Dict[str, Any] = {
            "v": 1,
            "ts": ts,
            "seq": seq,
            "src": src,
        }
        for k, v in payload_body.items():
            if k not in ("v", "seq", "src"):
                envelope[k] = v
        if source is not None:
            envelope["source"] = source

        record = {
            "topic": topic,
            "qos": qos,
            "retain": retain,
            "payload": copy.deepcopy(envelope),
            "ts": ts,
        }
        with self._lock:
            self.published_messages.append(record)
            if len(self.published_messages) > 500:
                self.published_messages = self.published_messages[-500:]

        if self.client is not None and not self.mock_mode:
            try:
                self.client.publish(topic, json.dumps(envelope), qos=qos, retain=retain)
            except Exception:
                pass

        return envelope

    def publish_arena_edges(self, ts: Optional[int] = None) -> Dict[str, Any]:
        """
        Mem-publish `arena/edges` (QoS 1, retained=True) sebagai Single Source of Truth
        untuk seluruh edge pada versi peta aktif.
        """
        active_map = self.db["maps"].find_one({"state": "ACTIVE"}) or self.db["maps"].find_one({"status": "ACTIVE"})
        map_version = int(active_map["map_version"]) if active_map else 1
        edges_docs = get_active_edges(self.db)

        edges_payload = [
            {
                "id": e["id"],
                "blocked": bool(e.get("blocked", False)),
                "source": e.get("source"),
                "urgent": bool(e.get("urgent", False)),
                "repeat_count": int(e.get("repeat_count", 0)),
                "reopen_at_ts": e.get("reopen_at_ts"),
            }
            for e in edges_docs
        ]
        body: Dict[str, Any] = {
            "map_version": map_version,
            "edges": edges_payload,
        }
        if ts is not None:
            body["ts"] = ts
        return self.publish("arena/edges", body, qos=1, retain=True, src="backend")

    def publish_arena_map(self, map_doc: Optional[Dict[str, Any]] = None) -> Optional[Dict[str, Any]]:
        """Mem-publish `arena/map` (QoS 1, retained=True) sesuai Bagian 9b."""
        target = map_doc or self.db["maps"].find_one({"state": "ACTIVE"}) or self.db["maps"].find_one({"status": "ACTIVE"})
        if not target:
            return None
        body = {
            "map_version": int(target["map_version"]),
            "sha256": target["sha256"],
            "state": target.get("state", "ACTIVE"),
            "map": target["map"],
        }
        return self.publish("arena/map", body, qos=1, retain=True, src="backend")

    # -------------------------------------------------------------------------
    # Pengelolaan Blokir Edge & Exponential Backoff (FR-24, FR-25, FR-25a, FR-26)
    # -------------------------------------------------------------------------
    def _get_backoff_params(self) -> tuple[float, float, int]:
        docs = {d["key"]: d["value"] for d in self.db["params"].find({})}
        t0_s = float(docs.get("edge_reopen_base_s", 30.0))
        t_max_s = float(docs.get("edge_reopen_max_s", 240.0))
        repeat_limit = int(docs.get("edge_block_repeat_limit", 3))
        return t0_s, t_max_s, repeat_limit

    def _resolve_edge_doc(self, edge_ref: Any) -> Optional[Dict[str, Any]]:
        """Menormalisasi referensi edge (mis. `'E-H'`, `'H-E'`, atau `['E', 'H']`) ke dokumen edge di DB."""
        if isinstance(edge_ref, (list, tuple)) and len(edge_ref) == 2:
            u, v = str(edge_ref[0]), str(edge_ref[1])
            candidates = [f"{u}-{v}", f"{v}-{u}"]
        elif isinstance(edge_ref, str):
            if "-" in edge_ref:
                u, v = edge_ref.split("-", 1)
                candidates = [f"{u}-{v}", f"{v}-{u}"]
            else:
                candidates = [edge_ref]
        else:
            return None

        for cid in candidates:
            doc = self.db["edges"].find_one({"id": cid})
            if doc:
                return doc
        return None

    def handle_edge_blocked_detected(
        self,
        edge_ref: Any,
        ts: Optional[int] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Optional[Dict[str, Any]]:
        """
        Menangani event `edge_blocked_detected` dari AGV (FR-25, FR-25a):
        - Jika edge sudah diblokir oleh OPERATOR, tetap dijaga sebagai blokir OPERATOR (FR-24).
        - Menaikkan `repeat_count` (n = 1, 2, 3, ...).
        - Menghitung waktu buka-otomatis dengan rumus exponential backoff:
          T_n = min(T_0 * 2^(n-1), T_max).
        - Jika `repeat_count >= edge_block_repeat_limit` (default 3):
          edge dikunci permanen (`locked_permanent = True`, `reopen_at_ts = None`)
          sampai dibuka oleh operator (FR-25a).
        - Mem-publish ulang `arena/edges` (retained).
        """
        event_ts = ts if ts is not None else now_ms()
        edge_doc = self._resolve_edge_doc(edge_ref)
        if not edge_doc:
            return None

        edge_id = edge_doc["id"]

        # FR-24: Edge yang diblokir oleh operator hanya dapat dibuka oleh operator
        if edge_doc.get("blocked") and edge_doc.get("source") == "OPERATOR":
            self.publish_arena_edges(ts=event_ts)
            return strip_mongo_id(edge_doc)

        t0_s, t_max_s, repeat_limit = self._get_backoff_params()
        new_repeat = int(edge_doc.get("repeat_count", 0)) + 1
        backoff_s = calculate_exponential_backoff_s(new_repeat, t0_s=t0_s, t_max_s=t_max_s)

        if new_repeat >= repeat_limit:
            locked_permanent = True
            reopen_at_ts = None
        else:
            locked_permanent = False
            reopen_at_ts = event_ts + int(backoff_s * 1000)

        update_fields = {
            "blocked": True,
            "source": "DETECTED",
            "urgent": False,
            "repeat_count": new_repeat,
            "backoff_s": backoff_s,
            "reopen_at_ts": reopen_at_ts,
            "locked_permanent": locked_permanent,
            "updated_at": event_ts,
        }
        self.db["edges"].update_one({"id": edge_id}, {"$set": update_fields})
        edge_doc.update(update_fields)

        # Catat halangan pada mission aktif (FR-42, FR-64)
        self.db["missions"].update_many(
            {"status": {"$in": list(ACTIVE_MISSION_STATUSES)}, **source_query(source)},
            {"$inc": {"obstacle_count": 1}},
        )

        self.publish_arena_edges(ts=event_ts)
        all_edges = get_active_edges(self.db)
        self.ws_hub.broadcast("edges", all_edges)
        return strip_mongo_id(edge_doc)

    def check_and_reopen_expired_edges(self, current_ts: Optional[int] = None) -> List[str]:
        """
        Membuka kembali secara otomatis edge dengan `source == 'DETECTED'` yang
        waktu buka-otomatisnya (`reopen_at_ts`) sudah terlewati dan belum mencapai
        batas pengulangan permanen (`locked_permanent == False`) sesuai FR-25 & FR-25a.
        """
        now_val = current_ts if current_ts is not None else now_ms()
        expired_edges = list(
            self.db["edges"].find(
                {
                    "blocked": True,
                    "source": "DETECTED",
                    "locked_permanent": {"$ne": True},
                    "reopen_at_ts": {"$ne": None, "$lte": now_val},
                }
            )
        )
        reopened_ids: List[str] = []
        for edge in expired_edges:
            eid = edge["id"]
            self.db["edges"].update_one(
                {"id": eid},
                {
                    "$set": {
                        "blocked": False,
                        "source": None,
                        "urgent": False,
                        "reopen_at_ts": None,
                        "updated_at": now_val,
                    }
                },
            )
            reopened_ids.append(eid)

        if reopened_ids:
            self.publish_arena_edges(ts=now_val)
            all_edges = get_active_edges(self.db)
            self.ws_hub.broadcast("edges", all_edges)

        return reopened_ids

    def set_operator_edge_block(
        self,
        edge_id: str,
        blocked: bool,
        urgent: bool = False,
        user: Optional[Dict[str, Any]] = None,
        ts: Optional[int] = None,
    ) -> Optional[Dict[str, Any]]:
        """
        Mengubah status blokir edge oleh operator melalui SCADA (FR-20, FR-24, FR-26):
        - Jika `blocked == True`: ditandai dengan `source = 'OPERATOR'`, `reopen_at_ts = None`,
          dan hanya dapat dibuka kembali oleh operator.
        - Jika `blocked == False`: membuka blokir edge (baik dari operator maupun deteksi
          yang terkunci setelah mencapai repeat limit) dan me-reset `repeat_count = 0`.
        """
        op_ts = ts if ts is not None else now_ms()
        edge_doc = self._resolve_edge_doc(edge_id)
        if not edge_doc:
            return None

        canonical_id = edge_doc["id"]
        if blocked:
            update_fields = {
                "blocked": True,
                "source": "OPERATOR",
                "urgent": bool(urgent),
                "reopen_at_ts": None,
                "locked_permanent": True,
                "updated_at": op_ts,
            }
        else:
            update_fields = {
                "blocked": False,
                "source": None,
                "urgent": False,
                "repeat_count": 0,
                "backoff_s": 0.0,
                "reopen_at_ts": None,
                "locked_permanent": False,
                "updated_at": op_ts,
            }

        self.db["edges"].update_one({"id": canonical_id}, {"$set": update_fields})
        edge_doc.update(update_fields)

        if user:
            record_audit_log(
                self.db,
                user,
                "set_edge_block",
                {"edge_id": canonical_id, "blocked": blocked, "urgent": urgent},
                ts=op_ts,
            )

        self.publish_arena_edges(ts=op_ts)
        all_edges = get_active_edges(self.db)
        self.ws_hub.broadcast("edges", all_edges)
        return strip_mongo_id(edge_doc)

    # -------------------------------------------------------------------------
    # Pencatatan Perubahan State ke `agv_state_log`
    # -------------------------------------------------------------------------
    def _record_state_change(
        self,
        new_state: Optional[str],
        new_mode: Optional[str],
        ts: int,
        src: str = "hp",
        online: Optional[bool] = None,
        source: str = DEFAULT_SOURCE,
    ) -> Optional[Dict[str, Any]]:
        with self._lock:
            agv = self._snapshots[source]
            last = self._last_logged[source]
            state_val = new_state or agv.get("state") or "UNKNOWN"
            mode_val = new_mode or agv.get("mode") or "UNKNOWN"
            is_online = (
                online
                if online is not None
                else (agv["conn"].get("hp") == "online" or agv["conn"].get("esp") == "online")
            )
            if state_val == last["state"] and mode_val == last["mode"] and online is None:
                return None

            log_doc = {
                "ts": ts,
                "source": source,
                "prev_state": last["state"],
                "state": state_val,
                "prev_mode": last["mode"],
                "mode": mode_val,
                "online": is_online,
                "src": src,
            }
            last["state"] = state_val
            last["mode"] = mode_val

        self.db["agv_state_log"].insert_one(dict(log_doc))
        return log_doc

    # -------------------------------------------------------------------------
    # Router Pesan Masuk MQTT (9 Topik AGV -> Server)
    # -------------------------------------------------------------------------
    def handle_incoming_message(self, topic: str, payload: Dict[str, Any]) -> Any:
        """
        Memproses pesan masuk dari salah satu topik AGV (`agv/1/...`) atau simulator (`sim/1/...`).
        - `source` = "sim" bila topik berprefix `sim/1` atau payload membawa `"source": "sim"`; selain itu "real".
        - Keadaan arena bersama (`arena/edges`, aktivasi peta, draf peta) hanya diubah oleh pesan di
          prefix `agv/1`, supaya simulator yang berjalan berdampingan di `sim/1` tidak memblokir edge
          atau mengganti peta AGV fisik.
        """
        if topic == "arena/demo/auto_station":
            if not isinstance(payload, dict):
                return None
            return self._handle_auto_station(payload)
        if topic.startswith(TOPIC_PREFIX_SIM + "/"):
            prefix = TOPIC_PREFIX_SIM
        elif topic.startswith(TOPIC_PREFIX_REAL + "/"):
            prefix = TOPIC_PREFIX_REAL
        else:
            return None
        if not isinstance(payload, dict):
            return None
        suffix = topic[len(prefix) + 1:]
        source = "sim" if (prefix == TOPIC_PREFIX_SIM or payload.get("source") == "sim") else "real"
        shared = prefix == TOPIC_PREFIX_REAL
        with self._lock:
            self._prefix_by_source[source] = prefix

        if suffix == "telemetry":
            return self._handle_telemetry(payload, source)
        if suffix == "status":
            return self._handle_status(payload, source)
        if suffix.startswith("conn/"):
            endpoint = suffix.split("/")[-1]
            return self._handle_conn(endpoint, payload, source)
        if suffix == "supervisor":
            return self._handle_supervisor(payload, source)
        if suffix == "event":
            return self._handle_event(payload, source, shared)
        if suffix == "alarm":
            return self._handle_alarm(payload, source)
        if suffix == "mission/status":
            return self._handle_mission_status(payload, source)
        if suffix == "cmd/ack":
            return self._handle_cmd_ack(payload, source)
        if suffix == "map/ack":
            return self._handle_map_ack(payload, source, shared)
        return None

    def _handle_telemetry(self, payload: Dict[str, Any], source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        agv = self._snapshots[source]
        ts = int(payload.get("ts") or now_ms())
        new_state = payload.get("state")
        new_mode = payload.get("mode")

        with self._lock:
            if new_state:
                agv["state"] = new_state
            if "substate" in payload:
                agv["substate"] = payload["substate"]
            if payload.get("stm_state"):
                agv["stm_state"] = payload["stm_state"]
            if new_mode:
                agv["mode"] = new_mode
            if "mission_id" in payload:
                agv["mission_id"] = payload["mission_id"]
            if "step" in payload:
                agv["step"] = payload["step"]
            if payload.get("pose"):
                agv["pose"].update(payload["pose"])
                if payload["pose"].get("node"):
                    self._last_node[source] = payload["pose"]["node"]
            if payload.get("vel"):
                agv["vel"].update(payload["vel"])
            if payload.get("battery"):
                agv["battery"].update(payload["battery"])
            if payload.get("power") is not None:
                # Blok `power` (v1.1) disimpan dan diteruskan apa adanya
                agv["power"] = copy.deepcopy(payload["power"])
            for block in ("line", "enc", "imu", "ml"):
                # Blok v1.2 disimpan dan diteruskan apa adanya (tanpa perubahan perilaku backend)
                if payload.get(block) is not None:
                    agv[block] = copy.deepcopy(payload[block])
            if payload.get("payload"):
                agv["payload"].update(payload["payload"])
            if payload.get("temp_c"):
                agv["temp_c"].update(payload["temp_c"])
            if "route" in payload and payload["route"] is not None:
                agv["route"] = payload["route"]
            if "rssi_dbm" in payload:
                agv["rssi_dbm"] = payload["rssi_dbm"]
            agv["ts"] = ts

            # `ready` TIDAK disimpulkan backend dari telemetry: hanya dari laporan `status` AGV (FR-39).
            snap = copy.deepcopy(agv)

        if new_state or new_mode:
            self._record_state_change(new_state, new_mode, ts=ts, src=payload.get("src", "hp"), source=source)

        # Jika AGV melaporkan siap, langsung coba dispatch mission FIFO sumber ini tanpa menunggu polling
        if snap.get("ready") and self.mes_service:
            self.mes_service.dispatch_next_mission(ts=ts, source=source)

        # Downsampling 1 Hz ke koleksi `telemetry` (simpan maksimal 1 sampel per 1000 ms, per sumber)
        should_save = False
        with self._lock:
            last_saved = self._last_telemetry_saved_ts[source]
            if (ts - last_saved) >= 1000 or last_saved == 0:
                self._last_telemetry_saved_ts[source] = ts
                should_save = True

        if should_save:
            telem_doc = copy.deepcopy(payload)
            telem_doc["ts"] = ts
            telem_doc["source"] = source
            self.db["telemetry"].insert_one(telem_doc)

        # Akumulasi agregat operasional mission aktif (FR-64)
        mission_id = payload.get("mission_id") or snap.get("mission_id")
        if mission_id:
            self._update_mission_operational_stats(mission_id, payload, source)

        # Broadcast ke WebSocket (dibatasi <= 5 Hz oleh WebSocketHub)
        self.ws_hub.broadcast("telemetry", snap)
        return snap

    def _update_mission_operational_stats(
        self,
        mission_id: str,
        telem: Dict[str, Any],
        source: str = DEFAULT_SOURCE,
    ) -> None:
        m_doc = self.db["missions"].find_one({"mission_id": mission_id, **source_query(source)})
        if not m_doc:
            return
        stats = dict(m_doc.get("operational_stats") or {})
        n = int(stats.get("telemetry_samples", 0))
        # Nilai None (belum terukur) diperlakukan 0 agar agregat tidak gagal
        i_a = _num((telem.get("battery") or {}).get("i_a"))
        v_bat = _num((telem.get("battery") or {}).get("v"))
        soc = (telem.get("battery") or {}).get("soc")
        t_drv = _num((telem.get("temp_c") or {}).get("driver"))
        t_bat = _num((telem.get("temp_c") or {}).get("battery"))

        prev_avg_i = float(stats.get("current_avg_a", 0.0))
        new_avg_i = ((prev_avg_i * n) + i_a) / (n + 1)
        new_peak_i = max(float(stats.get("current_peak_a", 0.0)), i_a)
        new_max_drv = max(float(stats.get("temp_driver_max_c", 0.0)), t_drv)
        new_max_bat = max(float(stats.get("temp_battery_max_c", 0.0)), t_bat)
        # Estimasi tambahan energi untuk interval ~0.2 s: P * dt / 3600
        energy_wh = float(stats.get("energy_wh", 0.0)) + (v_bat * i_a * 0.2 / 3600.0)

        stats.update({
            "current_avg_a": round(new_avg_i, 4),
            "current_peak_a": round(new_peak_i, 4),
            "temp_driver_max_c": round(new_max_drv, 2),
            "temp_battery_max_c": round(new_max_bat, 2),
            "energy_wh": round(energy_wh, 5),
            "telemetry_samples": n + 1,
        })
        if stats.get("battery_soc_start") is None and soc is not None:
            stats["battery_soc_start"] = soc
        if soc is not None:
            stats["battery_soc_end"] = soc

        update_doc: Dict[str, Any] = {"operational_stats": stats}
        weight_g = (telem.get("payload") or {}).get("weight_g")
        if weight_g is not None and m_doc.get("loading_weight_g") is None and (telem.get("payload") or {}).get("present"):
            update_doc["loading_weight_g"] = weight_g

        self.db["missions"].update_one({"mission_id": mission_id}, {"$set": update_doc})

    def _handle_status(self, payload: Dict[str, Any], source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        agv = self._snapshots[source]
        ts = int(payload.get("ts") or now_ms())
        new_state = payload.get("state")
        new_mode = payload.get("mode")

        with self._lock:
            if new_state:
                agv["state"] = new_state
            if new_mode:
                agv["mode"] = new_mode
            if "ready" in payload:
                agv["ready"] = bool(payload["ready"])
            if "pose_valid" in payload:
                agv["pose_valid"] = bool(payload["pose_valid"])
            if "map_version" in payload and payload["map_version"] is not None:
                agv["map_version"] = int(payload["map_version"])
            if "active_alarms" in payload and payload["active_alarms"] is not None:
                agv["active_alarms"] = list(payload["active_alarms"])
            if payload.get("fw"):
                agv["fw"].update(payload["fw"])
            agv["ts"] = ts
            snap = copy.deepcopy(agv)

        self._record_state_change(new_state, new_mode, ts=ts, src=payload.get("src", "hp"), source=source)

        # Cek sinkronisasi versi peta (IF-21, Bagian 9b); dilewati bila AGV belum melaporkan versi petanya
        active_map = self.db["maps"].find_one({"state": "ACTIVE"}) or self.db["maps"].find_one({"status": "ACTIVE"})
        active_map_ver = int(active_map["map_version"]) if active_map else 1
        agv_map_ver = snap.get("map_version")
        if agv_map_ver is None:
            pass
        elif int(agv_map_ver) != active_map_ver:
            self._handle_alarm({
                "ts": ts,
                "src": "backend",
                "alarm_id": f"A-MAP-{agv_map_ver}-{active_map_ver}",
                "code": "MAP_MISMATCH",
                "severity": "WARNING",
                "active": True,
                "data": {"agv_map_version": agv_map_ver, "backend_map_version": active_map_ver},
            }, source)
        else:
            existing_mm = self.db["alarms"].find_one({"code": "MAP_MISMATCH", "active": True, **source_query(source)})
            if existing_mm:
                self._handle_alarm({
                    "ts": ts,
                    "src": "backend",
                    "alarm_id": existing_mm["alarm_id"],
                    "code": "MAP_MISMATCH",
                    "severity": "WARNING",
                    "active": False,
                }, source)

        snap = self.get_agv_snapshot(source)
        self.ws_hub.broadcast("status", snap)

        # Jika AGV siap di mode AUTO & IDLE, coba dispatch antrean FIFO MES sumber ini
        if self.mes_service:
            self.mes_service.dispatch_next_mission(ts=ts, source=source)

        return snap

    def _handle_conn(self, endpoint: str, payload: Dict[str, Any], source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        agv = self._snapshots[source]
        ts = int(payload.get("ts") or now_ms())
        status_str = str(payload.get("status", "offline")).lower()
        with self._lock:
            agv["conn"][endpoint] = status_str
            agv["ts"] = ts
            is_online = (
                agv["conn"].get("hp") == "online"
                or agv["conn"].get("esp") == "online"
            )
            conn_data = copy.deepcopy(agv["conn"])

        self._record_state_change(None, None, ts=ts, src=endpoint, online=is_online, source=source)
        self.ws_hub.broadcast(
            "conn",
            {"source": source, "endpoint": endpoint, "status": status_str, "conn": conn_data, "ts": ts},
        )
        return conn_data

    def _handle_supervisor(self, payload: Dict[str, Any], source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        agv = self._snapshots[source]
        ts = int(payload.get("ts") or now_ms())
        with self._lock:
            sup = agv["supervisor"]
            for key in ("esp_state", "hp_alive", "stm_alive", "safe_ok", "v_baterai"):
                if key in payload:
                    sup[key] = payload[key]
            if "esp_state" in payload:
                agv["esp_state"] = payload["esp_state"]
            agv["ts"] = ts
            sup_copy = copy.deepcopy(sup)

        self.ws_hub.broadcast("status", self.get_agv_snapshot(source))
        return sup_copy

    def _handle_event(
        self,
        payload: Dict[str, Any],
        source: str = DEFAULT_SOURCE,
        shared: bool = True,
    ) -> Dict[str, Any]:
        """
        `shared=False` (pesan dari prefix `sim/1`): event tetap dicatat dan snapshot simulator
        diperbarui, tetapi keadaan arena bersama (blokir edge, statistik EWMA nyata, draf peta) tidak diubah.
        """
        agv = self._snapshots[source]
        ts = int(payload.get("ts") or now_ms())
        event_type = payload.get("event")
        data = payload.get("data") or {}
        if event_type == 'terrain_loaded' and getattr(self, 'terrain_service', None):
            self.terrain_service.loaded(data, source)

        event_doc = {
            "ts": ts,
            "source": source,
            "seq": payload.get("seq", 0),
            "src": payload.get("src", "hp"),
            "event": event_type,
            "data": data,
        }
        self.db["events"].insert_one(dict(event_doc))

        if event_type == "node_reached":
            node_id = data.get("node")
            elapsed_s = data.get("elapsed_edge_s")
            edge_ref = data.get("edge")
            mission_id = data.get("mission_id")

            prev_node = self._last_node[source]
            if node_id:
                with self._lock:
                    agv["pose"]["node"] = node_id
                    self._last_node[source] = node_id

            # Tentukan ID edge yang baru saja diselesaikan
            edge_id: Optional[str] = None
            if edge_ref:
                resolved = self._resolve_edge_doc(edge_ref)
                if resolved:
                    edge_id = resolved["id"]
            elif prev_node and node_id and prev_node != node_id:
                edges_all = get_active_edges(self.db)
                candidate = canonical_edge_id(prev_node, node_id, edges_all)
                if self.db["edges"].find_one({"id": candidate}):
                    edge_id = candidate

            if edge_id:
                if shared:
                    # Reset repeat_count ketika edge berhasil dilalui tanpa halangan
                    self.db["edges"].update_one(
                        {"id": edge_id, "source": {"$ne": "OPERATOR"}},
                        {"$set": {"repeat_count": 0, "backoff_s": 0.0}},
                    )
                if elapsed_s is not None and _num(elapsed_s) > 0:
                    if source == "sim":
                        # Waktu tempuh simulator = acuan teoretis per edge; disimpan terpisah dari EWMA nyata
                        self._record_sim_edge_time(edge_id, float(elapsed_s))
                    else:
                        update_edge_ewma(self.db, edge_id, float(elapsed_s))
                    if mission_id:
                        self.db["missions"].update_one(
                            {"mission_id": mission_id, **source_query(source)},
                            {"$set": {f"operational_stats.edge_times_s.{edge_id}": float(elapsed_s)}},
                        )

        elif event_type == "edge_blocked_detected":
            edge_ref = data.get("edge") or data.get("edge_id") or payload.get("edge")
            if edge_ref and shared:
                self.handle_edge_blocked_detected(edge_ref, ts=ts, source=source)

        elif event_type == "reroute":
            mission_id = data.get("mission_id") or agv.get("mission_id")
            new_route = data.get("route")
            if mission_id:
                update_q: Dict[str, Any] = {"$inc": {"reroute_count": 1}}
                if new_route:
                    edges = get_active_edges(self.db)
                    params = {d["key"]: d["value"] for d in self.db["params"].find({})}
                    eta_info = calculate_mission_eta(new_route, edges, params)
                    update_q["$set"] = {
                        "route": new_route,
                        "eta_s": eta_info["eta_s"],
                        "eta": eta_info["eta_s"],
                        "eta_detail": eta_info,
                    }
                self.db["missions"].update_one({"mission_id": mission_id, **source_query(source)}, update_q)

        elif event_type == "payload_removed":
            mission_id = data.get("mission_id") or agv.get("mission_id")
            weight_g = data.get("weight_g", 0)
            with self._lock:
                agv["payload"]["present"] = False
                agv["payload"]["weight_g"] = weight_g
            if mission_id:
                self.db["missions"].update_one(
                    {"mission_id": mission_id, **source_query(source)},
                    {"$set": {"unloading_weight_g": weight_g}},
                )

        elif event_type == "pose_set":
            node = data.get("node")
            facing_edge = data.get("facing_edge")
            with self._lock:
                if node:
                    agv["pose"]["node"] = node
                    self._last_node[source] = node
                if facing_edge:
                    agv["pose"]["facing_edge"] = facing_edge
                agv["pose_valid"] = True

        elif event_type == "node_learned":
            # Bagian 9b: simpan hasil kalibrasi UID RFID & heading magnet ke draf peta
            node_id = data.get("node")
            rfid_uid = data.get("rfid_uid")
            mag_heading_deg = data.get("mag_heading_deg")
            if node_id and shared:
                self._apply_node_learned_to_draft(node_id, rfid_uid, mag_heading_deg, ts)

        self.ws_hub.broadcast("event", event_doc)
        return event_doc

    def _record_sim_edge_time(self, edge_id: str, elapsed_s: float) -> None:
        """Menyimpan rata-rata waktu tempuh simulator per edge (`sim_avg_time_s`), terpisah dari data nyata."""
        edge_doc = self.db["edges"].find_one({"id": edge_id})
        if not edge_doc:
            return
        n = int(edge_doc.get("sim_sample_count", 0))
        prev_avg = _num(edge_doc.get("sim_avg_time_s"))
        new_avg = ((prev_avg * n) + float(elapsed_s)) / (n + 1)
        self.db["edges"].update_one(
            {"id": edge_id},
            {"$set": {"sim_sample_count": n + 1, "sim_avg_time_s": round(new_avg, 4)}},
        )

    def _apply_node_learned_to_draft(
        self,
        node_id: str,
        rfid_uid: Optional[str],
        mag_heading_deg: Optional[float],
        ts: int,
    ) -> None:
        draft_doc = self.db["maps"].find_one({"state": "DRAFT"})
        if not draft_doc:
            active_doc = self.db["maps"].find_one({"state": "ACTIVE"}) or self.db["maps"].find_one({"status": "ACTIVE"})
            if not active_doc:
                return
            map_copy = copy.deepcopy(active_doc["map"])
            new_ver = int(active_doc["map_version"]) + 1
            map_copy["map_version"] = new_ver
            draft_doc = {
                "draft_id": f"DRAFT-v{new_ver}",
                "map_version": new_ver,
                "state": "DRAFT",
                "status": "DRAFT",
                "map": map_copy,
                "sha256": compute_canonical_map_sha256(map_copy),
                "created_at": ts,
                "updated_at": ts,
            }
            self.db["maps"].insert_one(dict(draft_doc))

        map_data = copy.deepcopy(draft_doc["map"])
        for n in map_data.get("nodes", []):
            if n.get("id") == node_id:
                if rfid_uid is not None:
                    n["rfid_uid"] = rfid_uid
                if mag_heading_deg is not None:
                    n["mag_heading_deg"] = mag_heading_deg
        new_sha = compute_canonical_map_sha256(map_data)
        self.db["maps"].update_one(
            {"map_version": draft_doc["map_version"], "state": "DRAFT"},
            {"$set": {"map": map_data, "sha256": new_sha, "updated_at": ts}},
        )

    def _handle_alarm(self, payload: Dict[str, Any], source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        """
        Siklus hidup alarm per `source`. `data` (mis. `data.side` pada alarm BUMPER) diteruskan apa adanya.
        Field `origin` = komponen pengirim (stm/esp/hp/backend); `source` = sumber data ("real"/"sim").
        """
        agv = self._snapshots[source]
        src_q = source_query(source)
        ts = int(payload.get("ts") or now_ms())
        code = str(payload.get("code", "UNKNOWN"))
        alarm_meta = CONTRACTS["enums"]["alarm_codes"].get(code, {})
        severity = payload.get("severity") or alarm_meta.get("severity", "WARNING")
        active = bool(payload.get("active", True))
        self._alarm_seq += 1
        alarm_id = payload.get("alarm_id") or f"A-{self._alarm_seq:06d}"

        if active:
            existing = (
                self.db["alarms"].find_one({"alarm_id": alarm_id, **src_q})
                or self.db["alarms"].find_one({"code": code, "active": True, **src_q})
            )
            if existing:
                alarm_id = existing["alarm_id"]
                self.db["alarms"].update_one(
                    {"alarm_id": alarm_id, **src_q},
                    {"$set": {"active": True, "severity": severity, "data": payload.get("data") or {}, "updated_at": ts}},
                )
            else:
                alarm_doc = {
                    "alarm_id": alarm_id,
                    "code": code,
                    "severity": severity,
                    "source": source,
                    "origin": payload.get("src") or alarm_meta.get("source", "STM32"),
                    "active": True,
                    "ts": ts,
                    "raised_at": ts,
                    "cleared_at": None,
                    "acked": False,
                    "ack_by": None,
                    "acked_by": None,
                    "acked_at": None,
                    "data": payload.get("data") or {},
                }
                self.db["alarms"].insert_one(dict(alarm_doc))

            with self._lock:
                if code not in agv["active_alarms"]:
                    agv["active_alarms"].append(code)

            # Catat alarm pada mission aktif (FR-42 & perhitungan Quality Q Bagian 11)
            active_update: Dict[str, Any] = {"$addToSet": {"alarms": code}}
            if code in INCIDENT_ALARM_CODES:
                active_update["$set"] = {"had_incident": True}
            self.db["missions"].update_many(
                {"status": {"$in": list(ACTIVE_MISSION_STATUSES)}, **src_q},
                active_update,
            )
        else:
            query = {"alarm_id": payload["alarm_id"]} if payload.get("alarm_id") else {"code": code, "active": True}
            query.update(src_q)
            self.db["alarms"].update_many(
                query,
                {"$set": {"active": False, "cleared_at": ts}},
            )
            with self._lock:
                if code in agv["active_alarms"]:
                    agv["active_alarms"].remove(code)

        alarm_out = strip_mongo_id(self.db["alarms"].find_one({"alarm_id": alarm_id, **src_q})) or {
            "alarm_id": alarm_id,
            "source": source,
            "code": code,
            "severity": severity,
            "active": active,
            "ts": ts,
        }
        self.ws_hub.broadcast("alarm", alarm_out)
        return alarm_out

    def _handle_mission_status(
        self,
        payload: Dict[str, Any],
        source: str = DEFAULT_SOURCE,
    ) -> Optional[Dict[str, Any]]:
        agv = self._snapshots[source]
        mission_id = payload.get("mission_id")
        status_val = payload.get("status")
        route = payload.get("route")
        with self._lock:
            if status_val in ("COMPLETED", "FAILED", "CANCELLED"):
                if agv.get("mission_id") == mission_id:
                    agv["mission_id"] = None
                    agv["step"] = None
            else:
                agv["mission_id"] = mission_id
                agv["step"] = status_val
                if route:
                    agv["route"] = route

        if self.mes_service:
            return self.mes_service.handle_mission_status_update(payload, source=source)
        return None

    def _apply_acked_command(self, record: Dict[str, Any]) -> None:
        """
        Pembukuan backend yang baru diterapkan SETELAH AGV meng-ack perintah (accepted/done).
        Hanya antrean node Semi-Auto: kontrak tidak punya field telemetry untuk antrean ini.
        State, mode, pose_valid, dan ready tidak pernah diubah di sini; itu murni dari laporan AGV.
        """
        agv = self._snapshots[record.get("source") or DEFAULT_SOURCE]
        cmd_type = record.get("type")
        nodes = list((record.get("args") or {}).get("nodes") or [])
        if cmd_type == "queue_set":
            agv["semi_auto_queue"] = nodes
        elif cmd_type == "queue_append":
            agv["semi_auto_queue"].extend(nodes)
        elif cmd_type == "queue_clear":
            agv["semi_auto_queue"] = []

    def _handle_cmd_ack(self, payload: Dict[str, Any], source: str = DEFAULT_SOURCE) -> Dict[str, Any]:
        ts = int(payload.get("ts") or now_ms())
        cmd_id = str(payload.get("cmd_id", ""))
        result = payload.get("result", "done")
        reason = payload.get("reason")

        ack_data = {
            "source": source,
            "cmd_id": cmd_id,
            "result": result,
            "reason": reason,
            "ts": ts,
        }
        with self._lock:
            if cmd_id in self.command_Registry:
                record = self.command_Registry[cmd_id]
                record["status"] = result
                record["ack_result"] = result
                record["ack_reason"] = reason
                record["ack_ts"] = ts
                if result in ("accepted", "done") and not record.get("applied"):
                    self._apply_acked_command(record)
                    record["applied"] = True
            else:
                self.command_Registry[cmd_id] = {
                    "cmd_id": cmd_id,
                    "source": source,
                    "status": result,
                    "ack_result": result,
                    "ack_reason": reason,
                    "ack_ts": ts,
                }

        self.db["audit_log"].insert_one({
            "who": "agv_hp",
            "username": "agv_hp",
            "role": "system",
            "action": "cmd_ack",
            "data": ack_data,
            "ts": ts,
        })
        self.ws_hub.broadcast("cmd_ack", ack_data)
        return ack_data

    def _handle_map_ack(
        self,
        payload: Dict[str, Any],
        source: str = DEFAULT_SOURCE,
        shared: bool = True,
    ) -> Dict[str, Any]:
        """
        Menangani `agv/1/map/ack` sesuai Bagian 9b:
        - `LOADED`: hanya berlaku untuk dokumen peta versi tersebut yang SUDAH diterbitkan
          (state `PENDING`, atau `ACTIVE` untuk ack ulang) DAN `sha256` ack sama dengan `sha256` tersimpan.
          Bila tidak cocok, ack diabaikan dan alarm `MAP_MISMATCH` dinaikkan.
          Bila cocok: mengaktifkan peta baru (`ACTIVE`), memensiunkan peta lama (`RETIRED`),
          mereset blokir edge dari `DETECTED` namun mempertahankan blokir `OPERATOR`,
          lalu mem-publish `arena/edges` versi baru.
        - `REJECTED`: menandai versi `PENDING` sebagai `REJECTED`, mempertahankan peta `ACTIVE` lama.
        - `shared=False` (ack dari prefix `sim/1`): hanya versi peta di snapshot simulator yang diperbarui;
          peta aktif bersama tidak diubah.
        """
        agv = self._snapshots[source]
        ts = int(payload.get("ts") or now_ms())
        map_version = int(payload.get("map_version") or 1)
        sha256_val = payload.get("sha256")
        result = payload.get("result", "LOADED")
        reason = payload.get("reason")

        ack_info = {
            "source": source,
            "map_version": map_version,
            "sha256": sha256_val,
            "result": result,
            "reason": reason,
            "applied": False,
            "ts": ts,
        }

        target_map = self.db["maps"].find_one({"map_version": map_version, "state": {"$in": ["PENDING", "ACTIVE"]}})
        if result == "LOADED" and (not target_map or not sha256_val or sha256_val != target_map.get("sha256")):
            # Ack untuk versi yang tidak pernah diterbitkan, atau isi peta di AGV berbeda (sha256 tidak cocok)
            self._handle_alarm({
                "ts": ts,
                "src": "backend",
                "alarm_id": f"A-MAPSHA-{map_version}",
                "code": "MAP_MISMATCH",
                "severity": "WARNING",
                "active": True,
                "data": {
                    "reason": "MAP_NOT_PUBLISHED" if not target_map else "SHA256_MISMATCH",
                    "map_version": map_version,
                    "agv_sha256": sha256_val,
                    "backend_sha256": target_map.get("sha256") if target_map else None,
                },
            }, source)
            ack_info["ignored_reason"] = "MAP_NOT_PUBLISHED" if not target_map else "SHA256_MISMATCH"
            self.ws_hub.broadcast("status", self.get_agv_snapshot(source))
            return ack_info

        if result == "LOADED" and target_map:
            with self._lock:
                agv["map_version"] = map_version
            ack_info["applied"] = True

        if result == "LOADED" and target_map and shared:
            # Pensiunkan peta ACTIVE sebelumnya
            self.db["maps"].update_many(
                {"state": "ACTIVE", "map_version": {"$ne": map_version}},
                {"$set": {"state": "RETIRED", "status": "RETIRED"}},
            )
            self.db["maps"].update_one(
                {"_id": target_map["_id"]},
                {"$set": {"state": "ACTIVE", "status": "ACTIVE", "acked_at": ts}},
            )

            # Bagian 9b aturan 6: reset blokir DETECTED, bawa blokir OPERATOR bila ID edge masih ada
            old_operator_blocks = {
                e["id"]: e
                for e in self.db["edges"].find({"blocked": True, "source": "OPERATOR"})
            }
            new_edges_spec = (target_map.get("map") or {}).get("edges", [])
            if new_edges_spec:
                v_edge_param = self.db["params"].find_one({"key": "v_edge"})
                v_edge_val = float(v_edge_param["value"]) if v_edge_param else 0.12
                for edge_spec in new_edges_spec:
                    eid = edge_spec["id"]
                    op_blk = old_operator_blocks.get(eid)
                    length_cm = float(edge_spec.get("length_cm", 100.0))
                    theory_s = (length_cm / 100.0) / max(v_edge_val, 0.01)
                    self.db["edges"].update_one(
                        {"id": eid},
                        {
                            "$set": {
                                "id": eid,
                                "a": edge_spec["a"],
                                "b": edge_spec["b"],
                                "length_cm": length_cm,
                                "heading_deg": float(edge_spec.get("heading_deg", 0.0)),
                                "map_version": map_version,
                                "blocked": bool(op_blk),
                                "source": "OPERATOR" if op_blk else None,
                                "urgent": bool(op_blk.get("urgent", False)) if op_blk else False,
                                "repeat_count": 0,
                                "backoff_s": 0.0,
                                "reopen_at_ts": None,
                                "locked_permanent": bool(op_blk),
                                "theory_time_s": round(theory_s, 4),
                                "updated_at": ts,
                            }
                        },
                        upsert=True,
                    )

            # Clear alarm MAP_MISMATCH sumber ini jika ada
            self.db["alarms"].update_many(
                {"code": "MAP_MISMATCH", "active": True, **source_query(source)},
                {"$set": {"active": False, "cleared_at": ts}},
            )
            with self._lock:
                if "MAP_MISMATCH" in agv["active_alarms"]:
                    agv["active_alarms"].remove("MAP_MISMATCH")

            if target_map.get('terrain_session_id'):
                self.db['terrain_sessions'].update_one({'request_id': target_map['terrain_session_id'], 'source': source},
                    {'$set': {'status': 'REVIEWED', 'reviewed_map_version': map_version}})
            if self.mes_service:
                self.mes_service.sync_stations_from_active_map(target_map)
                self.ws_hub.broadcast('templates', self.mes_service.list_templates())
            self.ws_hub.broadcast('map', strip_mongo_id(self.db['maps'].find_one({'_id': target_map['_id']})))
            self.publish_arena_map()
            self.publish_arena_edges(ts=ts)
            if self.mes_service:
                self.mes_service.dispatch_next_mission(ts=ts, source=source)

        elif result == "REJECTED" and shared:
            pending_map = self.db["maps"].find_one({"map_version": map_version, "state": "PENDING"})
            if pending_map:
                self.db["maps"].update_one(
                    {"_id": pending_map["_id"]},
                    {"$set": {"state": "REJECTED", "status": "REJECTED", "reject_reason": reason, "acked_at": ts}},
                )
                ack_info["applied"] = True
                self.publish_arena_map()

        self.ws_hub.broadcast("status", self.get_agv_snapshot(source))
        return ack_info

    def _handle_auto_station(self, payload: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        """Sinkronisasi toggle Mode Auto-Station (3s) dari Unity atau retained broker."""
        enabled: Optional[bool] = None
        if "enabled" in payload:
            raw_val = payload.get("enabled")
            if isinstance(raw_val, bool):
                enabled = raw_val
            elif isinstance(raw_val, (int, float)):
                enabled = bool(raw_val)
            elif isinstance(raw_val, str):
                enabled = raw_val.strip().lower() in ("true", "1", "on", "yes")
        elif "status" in payload:
            raw_status = str(payload.get("status", "")).strip().lower()
            if raw_status in ("true", "1", "on", "yes"):
                enabled = True
            elif raw_status in ("false", "0", "off", "no"):
                enabled = False

        if enabled is None:
            return None

        src = str(payload.get("src") or "mqtt")
        ts = int(payload.get("ts") or now_ms())
        if self.mes_service:
            if src == "backend" and self.mes_service.auto_station_mode == enabled:
                return {"enabled": enabled, "delay_s": self.mes_service.auto_station_delay_s}
            return self.mes_service.set_auto_station_mode(
                enabled=enabled,
                publish_mqtt=False,
                src=src,
                ts=ts,
            )
        return {"enabled": enabled}
