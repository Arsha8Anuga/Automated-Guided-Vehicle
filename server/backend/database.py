"""
Database, Kontrak Loader, dan Seeding Awal MongoDB — AGV Kelompok 1.
Memuat kontrak langsung dari `contracts/` (Single Source of Truth) dan melakukan
seeding ke koleksi MongoDB (`maps`, `edges`, `params`, `templates`, `users`).
"""

from __future__ import annotations

import copy
import hashlib
import json
import logging
import os
import time
from pathlib import Path
from typing import Any, Dict, List, Optional

import pymongo
from passlib.context import CryptContext

logger = logging.getLogger("agv.database")

# Konteks hashing password dengan passlib[bcrypt]
pwd_context = CryptContext(schemes=["bcrypt"], deprecated="auto", bcrypt__rounds=4)


def now_ms() -> int:
    """Mengembalikan waktu saat ini dalam epoch milidetik UTC."""
    return int(time.time() * 1000)


def find_repo_root() -> Path:
    """Menemukan direktori root monorepo `agv-kelompok1` yang memiliki folder `contracts/`."""
    current = Path(__file__).resolve()
    for parent in [current.parent, current.parent.parent, current.parent.parent.parent]:
        if (parent / "contracts").is_dir():
            return parent
    return Path.cwd()


REPO_ROOT = find_repo_root()
CONTRACTS_DIR = REPO_ROOT / "contracts"


def _load_json_contract(relative_candidates: List[str]) -> Dict[str, Any]:
    """Memuat file JSON dari salah satu kandidat path di dalam `contracts/`."""
    for rel in relative_candidates:
        candidate = CONTRACTS_DIR / rel
        if candidate.is_file():
            with open(candidate, "r", encoding="utf-8") as f:
                return json.load(f)
    raise FileNotFoundError(
        f"Kontrak tidak ditemukan di {CONTRACTS_DIR} untuk kandidat: {relative_candidates}"
    )


def load_all_contracts() -> Dict[str, Any]:
    """
    Memuat keempat kontrak resmi dari `contracts/`:
    - enums.json
    - map_v1.json
    - default_params.json
    - topics.json
    """
    enums_data = _load_json_contract(["enums/enums.json", "enums.json"])
    map_v1_data = _load_json_contract(["maps/map_v1.json", "map_v1.json"])
    default_params_data = _load_json_contract(["params/default_params.json", "default_params.json"])
    topics_data = _load_json_contract(["mqtt/topics.json", "topics.json"])
    return {
        "enums": enums_data,
        "map_v1": map_v1_data,
        "default_params": default_params_data,
        "topics": topics_data,
    }


CONTRACTS = load_all_contracts()


def compute_canonical_map_sha256(map_payload: Dict[str, Any]) -> str:
    """
    Menghitung sidik jari SHA-256 dari JSON peta kanonik
    (kunci terurut, tanpa spasi tambahan) sesuai Bagian 9b.
    """
    clean_map = {
        "map_version": map_payload.get("map_version", 1),
        "units": map_payload.get("units", "cm"),
        "origin": map_payload.get("origin", "kiri-bawah"),
        "nodes": map_payload.get("nodes", []),
        "edges": map_payload.get("edges", []),
    }
    canonical_json = json.dumps(clean_map, sort_keys=True, separators=(",", ":"))
    return hashlib.sha256(canonical_json.encode("utf-8")).hexdigest()


def hash_password(password: str) -> str:
    """Menghasilkan hash bcrypt dari password plaintext."""
    return pwd_context.hash(password)


def verify_password(plain_password: str, hashed_password: str, username: Optional[str] = None) -> bool:
    """
    Memverifikasi password HANYA terhadap hash bcrypt di DB (tanpa jalan pintas apa pun).
    Argumen `username` dipertahankan demi kompatibilitas pemanggil dan tidak dipakai.
    """
    if not plain_password or not hashed_password:
        return False
    try:
        return bool(pwd_context.verify(plain_password, hashed_password))
    except Exception:
        return False


def strip_mongo_id(doc: Optional[Dict[str, Any]]) -> Optional[Dict[str, Any]]:
    """Menghapus `_id` ObjectId dari dokumen MongoDB agar aman diserialisasi ke JSON."""
    if doc is None:
        return None
    result = dict(doc)
    result.pop("_id", None)
    return result


def strip_mongo_ids(docs: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    """Menghapus `_id` dari daftar dokumen MongoDB."""
    return [strip_mongo_id(d) for d in docs if d is not None]


def get_active_edges(db: Any) -> List[Dict[str, Any]]:
    """Riwayat edge lama dipertahankan, tetapi bukan lagi bagian topologi aktif."""
    active = db['maps'].find_one({'state': 'ACTIVE'}) or db['maps'].find_one({'status': 'ACTIVE'})
    ids = [e['id'] for e in (active or {}).get('map', {}).get('edges', [])]
    return strip_mongo_ids(list(db['edges'].find({'id': {'$in': ids}})))


def seed_database(db: Any) -> Dict[str, Any]:
    """
    Melakukan seeding awal ke MongoDB jika koleksi masih kosong (Bagian 8, 9, 10, 11):
    1. `maps`: simpan `map_v1.json` dengan status `ACTIVE` dan hitung `sha256` kanoniknya.
    2. `edges`: inisialisasi 12 edge dari peta aktif.
    3. `params`: inisialisasi seluruh parameter dari `default_params.json` beserta kelasnya (`O`, `S`, `A`).
    4. `templates`: buat template default `PRODUK-STD` (1: transport A->C, 2: process C, 3: transport C->G, 4: process G, 5: transport G->I).
    5. `users`: buat 3 akun uji (`viewer1`, `operator1`, `engineer1`).
    """
    ts = now_ms()
    contracts = load_all_contracts()
    map_v1 = copy.deepcopy(contracts["map_v1"])
    default_params = copy.deepcopy(contracts["default_params"])

    # 1. Seeding `maps`
    if db["maps"].count_documents({}) == 0:
        sha256_hex = compute_canonical_map_sha256(map_v1)
        map_doc = {
            "map_version": map_v1["map_version"],
            "sha256": sha256_hex,
            "state": "ACTIVE",
            "status": "ACTIVE",
            "map": map_v1,
            "created_at": ts,
            "acked_at": ts,
        }
        db["maps"].insert_one(map_doc)

    # 2. Seeding `edges` (12 edge dari peta aktif)
    if db["edges"].count_documents({}) == 0:
        v_edge_default = float(default_params["params"]["v_edge"]["default"])  # v1.1: 0.12 m/s
        edge_docs = []
        for edge in map_v1["edges"]:
            length_cm = float(edge["length_cm"])
            theory_time_s = (length_cm / 100.0) / v_edge_default  # 1.0 m / 0.12 m/s = 8.33 s
            edge_docs.append({
                "id": edge["id"],
                "a": edge["a"],
                "b": edge["b"],
                "length_cm": length_cm,
                "heading_deg": float(edge["heading_deg"]),
                "map_version": map_v1["map_version"],
                "blocked": False,
                "source": None,
                "urgent": False,
                "repeat_count": 0,
                "reopen_at_ts": None,
                "locked_permanent": False,
                "backoff_s": 0.0,
                "sample_count": 0,
                "samples": [],
                "theory_time_s": round(theory_time_s, 4),
                "ewma_time_s": round(theory_time_s, 4),
                "avg_time_s": None,
                "updated_at": ts,
            })
        if edge_docs:
            db["edges"].insert_many(edge_docs)

    # 3. Seeding `params` (seluruh parameter dari default_params.json beserta kelas O, S, A)
    if db["params"].count_documents({}) == 0:
        param_docs = []
        for key, meta in default_params["params"].items():
            param_docs.append({
                "key": key,
                "value": meta["default"],
                "default": meta["default"],
                "unit": meta["unit"],
                "class": meta["class"],
                "min": meta.get("min"),
                "symbol": meta.get("symbol"),
                "requirement": meta.get("requirement", []),
                "description": meta.get("description", ""),
                "updated_at": ts,
                "updated_by": "system",
            })
        if param_docs:
            db["params"].insert_many(param_docs)
    else:
        # Migrasi kontrak (mis. v1.0 -> v1.1) untuk database yang sudah terisi:
        # - parameter baru di kontrak ditambahkan;
        # - default yang berubah diperbarui; nilai aktif ikut berubah HANYA bila belum pernah diubah operator.
        v_edge_changed = False
        for key, meta in default_params["params"].items():
            existing = db["params"].find_one({"key": key})
            if existing is None:
                db["params"].insert_one({
                    "key": key,
                    "value": meta["default"],
                    "default": meta["default"],
                    "unit": meta["unit"],
                    "class": meta["class"],
                    "min": meta.get("min"),
                    "symbol": meta.get("symbol"),
                    "requirement": meta.get("requirement", []),
                    "description": meta.get("description", ""),
                    "updated_at": ts,
                    "updated_by": "system",
                })
            elif existing.get("default") != meta["default"]:
                new_fields: Dict[str, Any] = {
                    "default": meta["default"],
                    "description": meta.get("description", ""),
                    "updated_at": ts,
                }
                if existing.get("value") == existing.get("default"):
                    new_fields["value"] = meta["default"]
                    new_fields["updated_by"] = "system"
                db["params"].update_one({"key": key}, {"$set": new_fields})
                if key == "v_edge":
                    v_edge_changed = True
        if v_edge_changed:
            v_edge_default = float(default_params["params"]["v_edge"]["default"])
            for edge_doc in list(db["edges"].find({})):
                theory_time_s = round((float(edge_doc.get("length_cm", 100.0)) / 100.0) / v_edge_default, 4)
                edge_fields: Dict[str, Any] = {"theory_time_s": theory_time_s}
                if int(edge_doc.get("sample_count", 0)) == 0:
                    edge_fields["ewma_time_s"] = theory_time_s
                db["edges"].update_one({"id": edge_doc["id"]}, {"$set": edge_fields})

    # 4. Seeding `templates` (Template default PRODUK-STD)
    if db["templates"].count_documents({}) == 0:
        produk_std = {
            "name": "PRODUK-STD",
            "description": "Skenario produksi standar Grid 3x3: A (Gudang Bahan) -> C (Proses 1) -> G (Proses 2) -> I (Gudang Jadi)",
            "steps": [
                {"step_no": 1, "type": "transport", "from": "A", "to": "C"},
                {"step_no": 2, "type": "process", "station": "C"},
                {"step_no": 3, "type": "transport", "from": "C", "to": "G"},
                {"step_no": 4, "type": "process", "station": "G"},
                {"step_no": 5, "type": "transport", "from": "G", "to": "I"},
            ],
            "created_at": ts,
        }
        db["templates"].insert_one(produk_std)

    # 5. Seeding `users` (viewer1, operator1, engineer1)
    if db["users"].count_documents({}) == 0:
        default_users = [
            {
                "username": "viewer1",
                "password_hash": hash_password("viewer123"),
                "role": "viewer",
                "created_at": ts,
            },
            {
                "username": "operator1",
                "password_hash": hash_password("operator123"),
                "role": "operator",
                "created_at": ts,
            },
            {
                "username": "engineer1",
                "password_hash": hash_password("engineer123"),
                "role": "engineer",
                "created_at": ts,
            },
        ]
        db["users"].insert_many(default_users)

    # Buat index utama sesuai Bagian 10
    try:
        db["templates"].create_index("name", unique=True)
        db["work_orders"].create_index([("status", pymongo.ASCENDING), ("released_at", pymongo.ASCENDING)])
        db["units"].create_index("wo_id")
        db["missions"].create_index([("status", pymongo.ASCENDING), ("created_at", pymongo.ASCENDING)])
        db["insights"].create_index("ts")
        db["events"].create_index("ts")
        db["alarms"].create_index("active")
        db["agv_state_log"].create_index("ts")
        db["telemetry"].create_index("ts")
        db["edges"].create_index("id", unique=True)
        db["params"].create_index("key", unique=True)
        db["maps"].create_index("map_version")
        db["audit_log"].create_index("ts")
        db["users"].create_index("username", unique=True)
    except Exception:
        pass

    return {
        "maps": db["maps"].count_documents({}),
        "edges": db["edges"].count_documents({}),
        "params": db["params"].count_documents({}),
        "templates": db["templates"].count_documents({}),
        "users": db["users"].count_documents({}),
    }


def create_mongo_database(mongo_uri: Optional[str] = None, db_name: Optional[str] = None, use_mock: bool = False) -> Any:
    """
    Membuat koneksi database MongoDB (atau `mongomock` saat pengujian atau bila `USE_MONGOMOCK=1`).
    Pemakaian `mongomock` selalu dicatat dengan peringatan keras: data hanya di memori dan HILANG saat restart.
    """
    if use_mock or os.getenv("USE_MONGOMOCK", "0") == "1":
        import mongomock
        logger.warning(
            "!!! DATABASE MOCK (mongomock) AKTIF: data hanya di memori dan HILANG saat backend berhenti. "
            "Jangan dipakai untuk pengambilan data. Cek GET /api/health (db_mode)."
        )
        client = mongomock.MongoClient()
        return client[db_name or "agv_kelompok1"]

    uri = mongo_uri or os.getenv("MONGO_URI", "mongodb://localhost:27017")
    name = db_name or os.getenv("MONGO_DB_NAME", "agv_kelompok1")
    client = pymongo.MongoClient(uri, serverSelectionTimeoutMS=2000)
    return client[name]


def get_db_mode(db: Any) -> str:
    """Mengembalikan "mock" bila database adalah `mongomock` (di memori), selain itu "mongo"."""
    return "mock" if type(db).__module__.split(".")[0] == "mongomock" else "mongo"
