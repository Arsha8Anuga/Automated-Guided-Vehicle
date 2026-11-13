"""
WebSocket Hub (`/ws`) — AGV Kelompok 1 (Bagian 8).
Mengelola koneksi WebSocket klien browser, mengirim `snapshot` lengkap saat terhubung,
dan mem-broadcast perubahan secara real-time dengan pembatasan frekuensi (throttling)
maksimal 5 Hz untuk pesan `telemetry`.
"""

from __future__ import annotations

import asyncio
import time
from typing import Any, Callable, Dict, List, Optional

from fastapi import WebSocket


class WebSocketHub:
    """Manajer koneksi dan siaran WebSocket `/ws`."""

    def __init__(self, max_telemetry_hz: float = 5.0) -> None:
        self.active_connections: List[WebSocket] = []
        self.min_telemetry_interval_s: float = 1.0 / max_telemetry_hz  # 0.2 s (5 Hz)
        self._last_telemetry_push_s: float = 0.0
        self.history: List[Dict[str, Any]] = []
        self._snapshot_provider: Optional[Callable[..., Dict[str, Any]]] = None
        self._loop: Optional[asyncio.AbstractEventLoop] = None

    def set_snapshot_provider(self, provider: Callable[..., Dict[str, Any]]) -> None:
        """Mendaftarkan fungsi pembuat payload snapshot lengkap."""
        self._snapshot_provider = provider

    def set_event_loop(self, loop: asyncio.AbstractEventLoop) -> None:
        """Menyimpan referensi event loop utama aplikasi."""
        self._loop = loop

    async def connect(self, websocket: WebSocket, source: str = "real") -> None:
        """Menerima koneksi WebSocket baru dan langsung mengirim `snapshot` lengkap sumber `source`."""
        await websocket.accept()
        self.active_connections.append(websocket)
        snapshot_data = self._snapshot_provider(source) if self._snapshot_provider else {}
        msg = {"type": "snapshot", "data": snapshot_data}
        self._record(msg)
        await websocket.send_json(msg)

    def disconnect(self, websocket: WebSocket) -> None:
        """Melepaskan koneksi WebSocket yang terputus."""
        if websocket in self.active_connections:
            self.active_connections.remove(websocket)

    def _record(self, message: Dict[str, Any]) -> None:
        self.history.append(message)
        if len(self.history) > 200:
            self.history = self.history[-200:]

    async def broadcast_async(self, msg_type: str, data: Any, force: bool = False) -> bool:
        """
        Mem-broadcast pesan `{"type": msg_type, "data": data}` ke seluruh klien.
        Untuk `msg_type == "telemetry"`, dibatasi maksimal 5 Hz kecuali `force=True`.
        """
        now_s = time.monotonic()
        if msg_type == "telemetry" and not force:
            if (now_s - self._last_telemetry_push_s) < self.min_telemetry_interval_s:
                return False
            self._last_telemetry_push_s = now_s

        envelope = {"type": msg_type, "data": data}
        self._record(envelope)

        disconnected: List[WebSocket] = []
        for ws in list(self.active_connections):
            try:
                await ws.send_json(envelope)
            except Exception:
                disconnected.append(ws)

        for ws in disconnected:
            self.disconnect(ws)
        return True

    def broadcast(self, msg_type: str, data: Any, force: bool = False) -> bool:
        """
        Mem-broadcast pesan baik dari konteks sinkron (thread MQTT / TestClient)
        maupun asinkron.
        """
        now_s = time.monotonic()
        if msg_type == "telemetry" and not force:
            if (now_s - self._last_telemetry_push_s) < self.min_telemetry_interval_s:
                return False
            self._last_telemetry_push_s = now_s

        envelope = {"type": msg_type, "data": data}
        self._record(envelope)

        if not self.active_connections:
            return True

        try:
            running_loop = asyncio.get_running_loop()
            running_loop.create_task(self._send_to_all(envelope))
            return True
        except RuntimeError:
            pass

        if self._loop is not None and self._loop.is_running():
            asyncio.run_coroutine_threadsafe(self._send_to_all(envelope), self._loop)
            return True

        try:
            asyncio.run(self._send_to_all(envelope))
        except Exception:
            pass
        return True

    async def _send_to_all(self, envelope: Dict[str, Any]) -> None:
        disconnected: List[WebSocket] = []
        for ws in list(self.active_connections):
            try:
                await ws.send_json(envelope)
            except Exception:
                disconnected.append(ws)
        for ws in disconnected:
            self.disconnect(ws)
