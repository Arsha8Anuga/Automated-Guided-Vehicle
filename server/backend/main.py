"""
FastAPI Backend Application — AGV Kelompok 1 (Bagian 3, 4, 7, 8, 9b, 10, 11).
Menyediakan seluruh REST API (`/api/*`), WebSocket Hub (`/ws`), modul MES, modul SCADA,
dan jembatan MQTT (`MQTTBridge`).
"""

from __future__ import annotations

import asyncio
import logging
import os
from contextlib import asynccontextmanager
from typing import Any, Dict, List, Optional

from fastapi import Depends, FastAPI, HTTPException, Query, Request, WebSocket, WebSocketDisconnect, status
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, Field

try:
    from .auth import create_access_token, get_user_from_token, record_audit_log, require_role
    from .database import (
        CONTRACTS,
        create_mongo_database,
        get_db_mode,
        now_ms,
        seed_database,
        strip_mongo_ids,
        verify_password,
    )
    from .kpi_calculator import VALID_SOURCES
    from .mes_service import DEFAULT_PAYLOAD_MAX_G, MESService, normalize_source
    from .mqtt_bridge import MQTTBridge
    from .scada_service import SCADAService
    from .terrain_service import TerrainService
    from .ws_hub import WebSocketHub
except ImportError:
    from auth import create_access_token, get_user_from_token, record_audit_log, require_role
    from database import (
        CONTRACTS,
        create_mongo_database,
        get_db_mode,
        now_ms,
        seed_database,
        strip_mongo_ids,
        verify_password,
    )
    from kpi_calculator import VALID_SOURCES
    from mes_service import DEFAULT_PAYLOAD_MAX_G, MESService, normalize_source
    from mqtt_bridge import MQTTBridge
    from scada_service import SCADAService
    from terrain_service import TerrainService
    from ws_hub import WebSocketHub

logger = logging.getLogger("agv.main")


# -----------------------------------------------------------------------------
# Model Request / Response Pydantic
# -----------------------------------------------------------------------------
class LoginRequest(BaseModel):
    username: str
    password: str


class CommandRequest(BaseModel):
    cmd_id: Optional[str] = None
    type: str
    args: Dict[str, Any] = Field(default_factory=dict)


class EdgeBlockRequest(BaseModel):
    blocked: bool
    urgent: bool = False


class ParamUpdateRequest(BaseModel):
    key: Optional[str] = None
    value: Optional[Any] = None
    params: Optional[Dict[str, Any]] = None


class WorkOrderCreateRequest(BaseModel):
    template: str = "PRODUK-STD"
    qty: int = 1
    wo_id: Optional[str] = None
    payload_max_g: int = DEFAULT_PAYLOAD_MAX_G  # 1000 g (usulan OPEN-18)
    source: str = "real"  # "real" | "sim": ke AGV mana WO ini dikerjakan


class MissionCreateRequest(BaseModel):
    from_node: Optional[str] = Field(default=None, alias="from")
    to_node: Optional[str] = Field(default=None, alias="to")
    payload_max_g: int = DEFAULT_PAYLOAD_MAX_G  # 1000 g (usulan OPEN-18)
    wo_id: Optional[str] = None
    unit: int = 1
    source: str = "real"  # "real" | "sim"

    model_config = {"populate_by_name": True}


class MissionCancelRequest(BaseModel):
    follow_up: str = "NEAREST_NODE"
    node: Optional[str] = None


class AutoStationRequest(BaseModel):
    enabled: bool


# -----------------------------------------------------------------------------
# Factory Aplikasi FastAPI
# -----------------------------------------------------------------------------
def create_app(db: Optional[Any] = None, mock_mqtt: bool = False) -> FastAPI:
    """
    Membangun instance FastAPI lengkap dengan seeding kontrak otomatis,
    MQTT Bridge, MES Service, SCADA Service, dan WebSocket Hub.
    """
    if db is None:
        try:
            candidate_db = create_mongo_database()
            # Cek konektivitas singkat ke MongoDB
            candidate_db.command("ping")
            active_db = candidate_db
        except Exception as exc:
            # Fallback ke mongomock TIDAK diam-diam: dicatat keras dan terlihat di GET /api/health (db_mode)
            logger.warning(
                "!!! MongoDB tidak dapat dihubungi (%s). Backend jatuh ke DATABASE MOCK di memori: "
                "SEMUA DATA HILANG saat restart. Nyalakan MongoDB / periksa MONGO_URI.",
                exc,
            )
            active_db = create_mongo_database(use_mock=True)
    else:
        active_db = db
    db_mode = get_db_mode(active_db)

    # Lakukan seeding awal dari contracts/ jika koleksi kosong
    seed_database(active_db)

    ws_hub = WebSocketHub(max_telemetry_hz=5.0)
    mqtt_bridge = MQTTBridge(db=active_db, ws_hub=ws_hub, mock_mode=mock_mqtt)
    mes_service = MESService(
        db=active_db,
        ws_hub=ws_hub,
        agv_state_getter=mqtt_bridge.get_agv_snapshot,
        mqtt_publisher=mqtt_bridge.publish,
    )
    mqtt_bridge.set_mes_service(mes_service)
    scada_service = SCADAService(db=active_db, mqtt_bridge=mqtt_bridge, ws_hub=ws_hub)
    terrain_service = TerrainService(active_db, mqtt_bridge)
    mqtt_bridge.terrain_service = terrain_service
    try:
        from .intelligence import IntelligenceService
    except ImportError:
        from intelligence import IntelligenceService
    intelligence = IntelligenceService(active_db, mes_service)
    mes_service.intelligence = intelligence

    def build_full_snapshot(source: str = "real") -> Dict[str, Any]:
        """Snapshot lengkap SATU sumber data ("real" atau "sim"); edge, peta, dan parameter dipakai bersama."""
        return {
            "source": source,
            "agv": scada_service.get_agv_status(source),
            "edges": scada_service.list_edges(),
            "alarms": scada_service.list_alarms(active_only=True, source=source),
            "map": scada_service.get_active_map(),
            "map_sync": scada_service.get_map_sync_status(source),
            "params": scada_service.list_params(),
            "work_orders": mes_service.list_work_orders(source=source),
            "missions": mes_service.list_missions(source=source),
            "kpi": mes_service.get_kpi(source=source),
            "auto_station_mode": mes_service.auto_station_mode,
        }

    ws_hub.set_snapshot_provider(build_full_snapshot)

    @asynccontextmanager
    async def lifespan(application: FastAPI):
        loop = asyncio.get_running_loop()
        ws_hub.set_event_loop(loop)
        seed_database(active_db)
        mqtt_bridge.start()

        stop_event = asyncio.Event()

        async def _background_maintenance_loop() -> None:
            while not stop_event.is_set():
                try:
                    mqtt_bridge.check_and_reopen_expired_edges()
                    for src_name in VALID_SOURCES:
                        mes_service.dispatch_next_mission(source=src_name)
                except Exception:
                    logger.exception("Loop pemeliharaan latar belakang gagal")
                await asyncio.sleep(0.5)

        bg_task = asyncio.create_task(_background_maintenance_loop())
        try:
            yield
        finally:
            stop_event.set()
            bg_task.cancel()
            mes_service.cancel_all_auto_station_timers()
            mqtt_bridge.stop()

    application = FastAPI(
        title="AGV Kelompok 1 — Backend SCADA & MES",
        version=CONTRACTS["enums"].get("contract_version", "1.0.0"),
        lifespan=lifespan,
    )

    # CORS dibatasi: daftar origin dari env CORS_ORIGINS (dipisah koma), default dev server Vite
    cors_origins = [
        o.strip() for o in os.getenv("CORS_ORIGINS", "http://localhost:5173").split(",") if o.strip()
    ]
    application.add_middleware(
        CORSMiddleware,
        allow_origins=cors_origins,
        allow_credentials=True,
        allow_methods=["*"],
        allow_headers=["*"],
    )

    # Simpan service pada app.state agar mudah diakses
    application.state.db = active_db
    application.state.ws_hub = ws_hub
    application.state.mqtt_bridge = mqtt_bridge
    application.state.mes_service = mes_service
    application.state.scada_service = scada_service
    application.state.intelligence = intelligence

    @application.get('/api/intelligence/routes')
    async def predict_routes(from_node: str = Query(alias='from'), to_node: str = Query(alias='to'),
                             source: str = Query(default='real'), user=Depends(require_role('viewer'))):
        src = normalize_source(source)
        candidates = intelligence.routes(from_node, to_node, src)
        return {'source':src, 'candidates':candidates, 'advisory':True}

    @application.get('/api/intelligence')
    async def get_intelligence(source: str = Query(default='real'), user=Depends(require_role('viewer'))):
        return intelligence.snapshot(normalize_source(source))

    @application.post('/api/intelligence/train')
    async def train_intelligence(source: str = Query(default='real'), user=Depends(require_role('engineer'))):
        try:
            result = await asyncio.to_thread(intelligence.train, normalize_source(source))
        except ValueError as exc:
            raise HTTPException(status_code=422, detail=str(exc)) from exc
        record_audit_log(active_db, user, 'train_intelligence', {'source': source})
        return result

    @application.post('/api/intelligence/exploration/draft')
    async def review_exploration(request: Request, source: str = Query(default='sim'),
                                 user=Depends(require_role('engineer'))):
        body = await request.json()
        if not isinstance(body, dict):
            raise HTTPException(400, 'Isi peninjauan harus berupa objek.')
        return scada_service.review_exploration_map(body, user, normalize_source(source))

    @application.get('/api/intelligence/dataset')
    async def export_intelligence_dataset(source: str = Query(default='real'),
                                         kind: str = Query(default='missions', pattern='^(missions|telemetry)$'),
                                         limit: int = Query(default=1000, ge=1, le=10000),
                                         user=Depends(require_role('engineer'))):
        return {'source': normalize_source(source), 'kind': kind,
                'rows': intelligence.dataset(normalize_source(source), kind, limit)}

    @application.post('/api/intelligence/label-normal')
    async def label_normal_telemetry(request: Request, source: str = Query(default='real'),
                                    user=Depends(require_role('engineer'))):
        body = await request.json()
        try:
            start, end = int(body['from_ts']), int(body['to_ts'])
        except (KeyError, TypeError, ValueError):
            raise HTTPException(status_code=422, detail='from_ts dan to_ts wajib berupa timestamp ms.')
        if end <= start or end-start > 3600000:
            raise HTTPException(status_code=422, detail='Pilih rentang normal maksimal satu jam.')
        src = normalize_source(source)
        result = active_db['telemetry'].update_many(
            {'source': src, 'ts': {'$gte': start, '$lte': end}, 'state': 'MOVING', 'substate': 'FOLLOW_LINE'},
            {'$set': {'training_label': 'normal', 'labeled_by': user['username']}})
        record_audit_log(active_db, user, 'label_normal', {'source':src,'from_ts':start,'to_ts':end})
        return {'source':src, 'labeled':result.modified_count}

    # Pastikan bridge sudah diinisialisasi bahkan sebelum lifespan dipanggil
    mqtt_bridge.start()

    # -------------------------------------------------------------------------
    # 0. Health (`/api/health`) — tanpa autentikasi, tanpa data sensitif
    # -------------------------------------------------------------------------
    @application.get("/api/health")
    async def get_health():
        return {
            "status": "ok",
            "contract_version": CONTRACTS["enums"].get("contract_version"),
            # "mock" = mongomock di memori (data hilang saat restart); "mongo" = MongoDB sungguhan
            "db_mode": db_mode,
            "mqtt_mode": "mock" if mqtt_bridge.mock_mode else "broker",
            "mqtt_connected": bool(mqtt_bridge.connected),
            "ts": now_ms(),
        }

    # -------------------------------------------------------------------------
    # 1. Autentikasi (`/api/auth/login`)
    # -------------------------------------------------------------------------
    @application.post("/api/auth/login")
    async def login(req: LoginRequest):
        user_doc = active_db["users"].find_one({"username": req.username})
        if not user_doc or not verify_password(req.password, user_doc.get("password_hash", ""), username=req.username):
            raise HTTPException(
                status_code=status.HTTP_401_UNAUTHORIZED,
                detail="Username atau password salah",
            )
        role = user_doc["role"]
        token = create_access_token(username=req.username, role=role)
        record_audit_log(active_db, {"username": req.username, "role": role}, "login", {"username": req.username})
        return {
            "access_token": token,
            "token_type": "bearer",
            "username": req.username,
            "role": role,
        }

    # -------------------------------------------------------------------------
    # 2. SCADA — Status & Perintah AGV (`/api/agv/1`, `/api/agv/1/commands`)
    # -------------------------------------------------------------------------
    # Pemisahan sumber data (kontrak v1.1): seluruh endpoint data menerima `?source=real|sim` (default real).
    # `/api/agv/1` = AGV nyata; `/api/agv/1?source=sim` = simulator Unity.
    @application.get("/api/agv/1")
    async def get_agv_1(
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        return scada_service.get_agv_status(normalize_source(source))

    @application.post("/api/agv/1/commands")
    async def post_agv_1_command(
        req: CommandRequest,
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        # Perintah hanya di-publish dan dicatat `pending`; state AGV berubah setelah AGV melaporkannya
        return scada_service.send_command(
            cmd_type=req.type,
            args=req.args,
            user=user,
            cmd_id=req.cmd_id,
            source=normalize_source(source),
        )

    # -------------------------------------------------------------------------
    # 3. SCADA — Alarm (`/api/alarms`, `/api/alarms/{id}/ack`)
    # -------------------------------------------------------------------------
    @application.get("/api/alarms")
    async def get_alarms(
        active: Optional[bool] = Query(default=None),
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        return scada_service.list_alarms(active_only=active, source=normalize_source(source))

    @application.post("/api/alarms/{alarm_id}/ack")
    async def ack_alarm(
        alarm_id: str,
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return scada_service.acknowledge_alarm(alarm_id=alarm_id, user=user, source=normalize_source(source))

    # -------------------------------------------------------------------------
    # 4. SCADA — Edge (`/api/edges`, `/api/edges/{id}`)
    # -------------------------------------------------------------------------
    @application.get("/api/edges")
    async def get_edges(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return scada_service.list_edges()

    @application.put("/api/edges/{edge_id}")
    async def put_edge(
        edge_id: str,
        req: EdgeBlockRequest,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return scada_service.update_edge_block(
            edge_id=edge_id,
            blocked=req.blocked,
            urgent=req.urgent,
            user=user,
        )

    # -------------------------------------------------------------------------
    # 5. SCADA — Parameter Perilaku FR-28 (`/api/params`)
    # -------------------------------------------------------------------------
    @application.get("/api/params")
    async def get_params(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return scada_service.list_params()

    @application.put("/api/params")
    async def put_params(
        request: Request,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        body = await request.json()
        if isinstance(body, dict) and "key" in body and "value" in body:
            return scada_service.update_single_param(
                key=str(body["key"]),
                value=body["value"],
                user=user,
            )
        if isinstance(body, dict) and "params" in body and isinstance(body["params"], dict):
            results = []
            for k, v in body["params"].items():
                results.append(scada_service.update_single_param(key=str(k), value=v, user=user))
            return results
        if isinstance(body, dict):
            results = []
            for k, v in body.items():
                results.append(scada_service.update_single_param(key=str(k), value=v, user=user))
            return results[0] if len(results) == 1 else results
        raise HTTPException(status_code=status.HTTP_400_BAD_REQUEST, detail="Format body parameter tidak valid")

    @application.put("/api/params/{param_key}")
    async def put_param_by_key(
        param_key: str,
        request: Request,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        body = await request.json()
        val = body.get("value") if isinstance(body, dict) and "value" in body else body
        return scada_service.update_single_param(key=param_key, value=val, user=user)

    # -------------------------------------------------------------------------
    # 6. SCADA — Peta & Sinkronisasi Bagian 9b (`/api/map`, `/api/map/sync-status`, `/api/map/drafts`)
    # -------------------------------------------------------------------------
    @application.get('/api/map/presets')
    async def terrain_presets(user=Depends(require_role('viewer'))):
        return terrain_service.presets()

    @application.get('/api/map/terrain')
    async def current_terrain(source: str = Query(default='sim'), user=Depends(require_role('viewer'))):
        return terrain_service.public(terrain_service.latest(normalize_source(source)))

    @application.post('/api/map/generate')
    async def generate_terrain(request: Request, source: str = Query(default='sim'), user=Depends(require_role('engineer'))):
        body = await request.json()
        if not isinstance(body, dict): raise HTTPException(400, 'Definisi arena harus objek.')
        return terrain_service.generate(body, normalize_source(source), user)

    @application.post('/api/map/explore/start')
    async def start_terrain_exploration(source: str = Query(default='sim'), user=Depends(require_role('engineer'))):
        return scada_service.send_command('explore_start', {}, user, source=normalize_source(source))

    @application.post('/api/map/explore/stop')
    async def stop_terrain_exploration(source: str = Query(default='sim'), user=Depends(require_role('engineer'))):
        return scada_service.send_command('explore_stop', {}, user, source=normalize_source(source))

    @application.get("/api/map")
    async def get_map(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return scada_service.get_active_map()

    @application.get("/api/map/sync-status")
    async def get_map_sync_status(
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        return scada_service.get_map_sync_status(normalize_source(source))

    @application.get("/api/map/drafts")
    async def get_map_drafts(user: Dict[str, Any] = Depends(require_role("engineer"))):
        return scada_service.list_map_drafts()

    @application.put("/api/map/drafts")
    async def put_map_draft(
        request: Request,
        user: Dict[str, Any] = Depends(require_role("engineer")),
    ):
        body = await request.json()
        return scada_service.save_map_draft(draft_payload=body, user=user)

    @application.post("/api/map/drafts/{draft_id}/publish")
    async def publish_map_draft(
        draft_id: str,
        user: Dict[str, Any] = Depends(require_role("engineer")),
    ):
        return scada_service.publish_map_draft(draft_id=draft_id, user=user)

    # -------------------------------------------------------------------------
    # 7. MES — Templates, Work Orders, Steps, Missions, KPI, Edge Stats, Insights
    # -------------------------------------------------------------------------
    @application.get("/api/mes/templates")
    async def get_mes_templates(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return mes_service.list_templates()

    @application.post("/api/mes/templates", status_code=status.HTTP_201_CREATED)
    async def post_mes_template(
        request: Request,
        user: Dict[str, Any] = Depends(require_role("engineer")),
    ):
        body = await request.json()
        return mes_service.create_template(data=body, user=user)

    @application.get("/api/mes/work-orders")
    async def get_work_orders(
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        return mes_service.list_work_orders(source=normalize_source(source))

    @application.post("/api/mes/work-orders", status_code=status.HTTP_201_CREATED)
    async def post_work_order(
        req: WorkOrderCreateRequest,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return mes_service.create_work_order(
            template_name=req.template,
            qty=req.qty,
            wo_id=req.wo_id,
            payload_max_g=req.payload_max_g,
            user=user,
            source=req.source,
        )

    @application.post("/api/mes/work-orders/{wo_id}/release")
    async def release_work_order(
        wo_id: str,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return mes_service.release_work_order(wo_id=wo_id, user=user)

    @application.post("/api/mes/work-orders/{wo_id}/cancel")
    async def cancel_work_order(
        wo_id: str,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return mes_service.cancel_work_order(wo_id=wo_id, user=user)

    @application.post("/api/mes/steps/{step_id}/complete")
    async def complete_mes_step(
        step_id: str,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return mes_service.complete_station_step(step_id=step_id, user=user)

    @application.get("/api/mes/missions")
    async def get_mes_missions(
        status_filter: Optional[str] = Query(default=None, alias="status"),
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        return mes_service.list_missions(status_filter=status_filter, source=normalize_source(source))

    @application.post("/api/mes/missions", status_code=status.HTTP_201_CREATED)
    async def post_mes_mission(
        req: MissionCreateRequest,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        from_n = req.from_node
        to_n = req.to_node
        if not from_n or not to_n:
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail="Field 'from' dan 'to' wajib diisi untuk membuat mission transport",
            )
        return mes_service.create_manual_mission(
            from_node=from_n,
            to_node=to_n,
            payload_max_g=req.payload_max_g,
            wo_id=req.wo_id,
            unit=req.unit,
            user=user,
            source=req.source,
        )

    @application.post("/api/mes/missions/{mission_id}/cancel")
    async def cancel_mes_mission(
        mission_id: str,
        req: MissionCancelRequest = MissionCancelRequest(),
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return mes_service.cancel_mission(
            mission_id=mission_id,
            follow_up=req.follow_up,
            node=req.node,
            user=user,
        )

    @application.get("/api/mes/kpi")
    async def get_mes_kpi(
        from_ts: Optional[int] = Query(default=None, alias="from"),
        to_ts: Optional[int] = Query(default=None, alias="to"),
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        # KPI per sumber data; "real" dan "sim" tidak pernah dicampur
        return mes_service.get_kpi(from_ts=from_ts, to_ts=to_ts, source=source)

    @application.get("/api/mes/edge-stats")
    async def get_mes_edge_stats(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return mes_service.get_edge_stats()

    @application.get("/api/mes/insights")
    async def get_mes_insights(
        source: str = Query(default="real"),
        user: Dict[str, Any] = Depends(require_role("viewer")),
    ):
        return mes_service.get_insights(source=source)

    @application.get("/api/mes/auto-station")
    async def get_mes_auto_station(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return mes_service.get_auto_station_status()

    @application.post("/api/mes/auto-station")
    async def post_mes_auto_station(
        req: AutoStationRequest,
        user: Dict[str, Any] = Depends(require_role("operator")),
    ):
        return mes_service.set_auto_station_mode(
            enabled=req.enabled,
            user=user,
            publish_mqtt=True,
            src="backend",
        )

    @application.get("/api/audit-logs")
    async def get_audit_logs(user: Dict[str, Any] = Depends(require_role("viewer"))):
        return strip_mongo_ids(list(active_db["audit_log"].find({}).sort("ts", -1)))

    # -------------------------------------------------------------------------
    # 8. WebSocket Hub (`/ws`)
    # -------------------------------------------------------------------------
    # Wajib `?token=<jwt>` (peran viewer ke atas); tanpa token valid koneksi ditolak (close 1008).
    # Opsional `?source=real|sim` menentukan isi pesan `snapshot` pertama. Pesan siaran berikutnya
    # membawa field `source` di `data`, sehingga klien menyaring sesuai sumber yang sedang dilihat.
    @application.websocket("/ws")
    async def websocket_endpoint(websocket: WebSocket):
        try:
            get_user_from_token(websocket.query_params.get("token"))
            ws_source = normalize_source(websocket.query_params.get("source"))
        except HTTPException:
            await websocket.close(code=status.WS_1008_POLICY_VIOLATION)
            return
        await ws_hub.connect(websocket, source=ws_source)
        try:
            while True:
                data = await websocket.receive_text()
                if data == "ping":
                    await websocket.send_json({"type": "pong", "data": {"ts": now_ms()}})
        except WebSocketDisconnect:
            ws_hub.disconnect(websocket)
        except Exception:
            ws_hub.disconnect(websocket)

    return application


app = create_app()
