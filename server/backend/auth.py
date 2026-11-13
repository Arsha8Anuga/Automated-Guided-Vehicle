"""
Autentikasi JWT & Role-Based Access Control (RBAC) — AGV Kelompok 1 (Bagian 8).
Mendukung tiga peran dari `contracts/enums/enums.json`:
- `viewer`: akses baca ke status AGV, alarm, edge, parameter, peta, WO, mission, KPI.
- `operator`: mencakup `viewer` + perintah kontrol operasional, ack alarm, blokir edge,
  kelola Work Order, konfirmasi langkah stasiun, ubah parameter kelas `O`.
- `engineer`: mencakup `operator` + mode `MAINTENANCE`, parameter kelas `S` (safety),
  template proses, edit & publish draf peta, serta perintah `learn_node`.
"""

from __future__ import annotations

import logging
import os
import secrets
import time
from typing import Any, Callable, Dict, List, Optional

import jwt
from fastapi import Depends, HTTPException, Request, status
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer

try:
    from .database import CONTRACTS, now_ms
except ImportError:
    from database import CONTRACTS, now_ms

logger = logging.getLogger("agv.auth")

# JWT_SECRET wajib dari environment. Tanpa itu dibuat secret acak per proses (tidak ada default di kode):
# token lama tidak berlaku setelah restart dan tidak bisa dipakai lintas instance backend.
JWT_SECRET = os.getenv("JWT_SECRET", "").strip()
if not JWT_SECRET:
    JWT_SECRET = secrets.token_urlsafe(48)
    logger.warning(
        "JWT_SECRET tidak diset di environment: memakai secret acak untuk proses ini saja. "
        "Semua token menjadi tidak berlaku setiap kali backend di-restart. Set JWT_SECRET untuk pemakaian nyata."
    )
JWT_ALGORITHM = "HS256"
JWT_EXPIRE_SECONDS = int(os.getenv("JWT_EXPIRE_SECONDS", str(24 * 3600)))

VALID_ROLES: List[str] = CONTRACTS["enums"]["user_roles"]  # ["viewer", "operator", "engineer"]
ROLE_LEVEL: Dict[str, int] = {
    "viewer": 1,
    "operator": 2,
    "engineer": 3,
}

security_scheme = HTTPBearer(auto_error=False)


def create_access_token(username: str, role: str, expires_delta_s: int = JWT_EXPIRE_SECONDS) -> str:
    """Membuat token JWT bertanda tangan untuk pengguna yang berhasil login."""
    if role not in ROLE_LEVEL:
        raise ValueError(f"Peran tidak dikenal: {role}")
    now_s = int(time.time())
    payload = {
        "sub": username,
        "username": username,
        "role": role,
        "iat": now_s,
        "exp": now_s + expires_delta_s,
    }
    return jwt.encode(payload, JWT_SECRET, algorithm=JWT_ALGORITHM)


def decode_access_token(token: str) -> Dict[str, Any]:
    """Mendekode dan memvalidasi token JWT."""
    try:
        payload = jwt.decode(token, JWT_SECRET, algorithms=[JWT_ALGORITHM])
        return payload
    except jwt.ExpiredSignatureError as exc:
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Token JWT telah kedaluwarsa",
        ) from exc
    except jwt.InvalidTokenError as exc:
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Token JWT tidak valid",
        ) from exc


def get_user_from_token(token: Optional[str]) -> Dict[str, Any]:
    """Memvalidasi token JWT mentah (mis. dari query `/ws?token=`) dan mengembalikan identitas pengguna."""
    if not token:
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Autentikasi diperlukan (token tidak ditemukan)",
        )
    payload = decode_access_token(token)
    username = payload.get("username") or payload.get("sub")
    role = payload.get("role")
    if not username or role not in ROLE_LEVEL:
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Payload token tidak memiliki identitas atau peran valid",
        )
    return {"username": username, "role": role}


def get_current_user(
    request: Request,
    credentials: Optional[HTTPAuthorizationCredentials] = Depends(security_scheme),
) -> Dict[str, Any]:
    """FastAPI dependency untuk mengambil pengguna saat ini dari header Authorization Bearer."""
    token: Optional[str] = None
    if credentials is not None and credentials.credentials:
        token = credentials.credentials
    else:
        auth_header = request.headers.get("Authorization", "")
        if auth_header.lower().startswith("bearer "):
            token = auth_header.split(" ", 1)[1].strip()

    if not token:
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Autentikasi diperlukan (Bearer token tidak ditemukan)",
        )

    payload = decode_access_token(token)
    username = payload.get("username") or payload.get("sub")
    role = payload.get("role")
    if not username or role not in ROLE_LEVEL:
        raise HTTPException(
            status_code=status.HTTP_401_UNAUTHORIZED,
            detail="Payload token tidak memiliki identitas atau peran valid",
        )
    return {"username": username, "role": role}


def require_role(min_role: str) -> Callable[..., Dict[str, Any]]:
    """
    Membuat dependency FastAPI yang memvalidasi peran pengguna minimal `min_role`
    (`viewer` <= `operator` <= `engineer`).
    """
    required_level = ROLE_LEVEL[min_role]

    def _role_checker(user: Dict[str, Any] = Depends(get_current_user)) -> Dict[str, Any]:
        user_level = ROLE_LEVEL.get(user["role"], 0)
        if user_level < required_level:
            raise HTTPException(
                status_code=status.HTTP_403_FORBIDDEN,
                detail=f"Akses ditolak: membutuhkan peran minimal '{min_role}', peran Anda '{user['role']}'",
            )
        return user

    return _role_checker


def record_audit_log(
    db: Any,
    user: Dict[str, Any] | str,
    action: str,
    data: Optional[Dict[str, Any]] = None,
    ts: Optional[int] = None,
) -> Dict[str, Any]:
    """Mencatat aksi operator/engineer ke koleksi `audit_log` (Bagian 8, Bagian 10, SR-36)."""
    if isinstance(user, dict):
        username = user.get("username", "unknown")
        role = user.get("role", "unknown")
    else:
        username = str(user)
        role = "system"
    entry = {
        "who": username,
        "username": username,
        "role": role,
        "action": action,
        "data": data or {},
        "ts": ts if ts is not None else now_ms(),
    }
    db["audit_log"].insert_one(dict(entry))
    return entry
