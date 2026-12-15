"""
Preset Medan Dinamis & Generator Medan Custom (map_v2) — AGV Kelompok 1.
Mendukung:
- `default_3x3`: Arena asli 9 node (A–I, 280 × 280 cm, 12 edge)
- `medan_baru_cabang`: Medan L-Cabang 7 node (N1–N7, 6 edge) dengan 1 Gudang Bahan, 2 Stasiun Proses bercabang, dan 1 Gudang Jadi
- `medan_baru_loop`: Medan Loop Industri 10 node (M1–M10, 13 edge) dengan jalur bypass ganda
- `custom`: Pembuat medan custom ortogonal berdasarkan jumlah node dan jumlah stasiun (atau daftar nodes/edges eksplisit)
- Normalisasi skema dua arah (`x`/`x_cm`, `y`/`y_cm`, `role`/`station_role`, `a`/`from`, `b`/`to`)
- Penyusunan rute alur produksi MES dinamis (`Gudang Bahan -> Proses -> Gudang Jadi`) dari stasiun yang ditemukan.
"""

from __future__ import annotations

import copy
import math
from typing import Any, Dict, List, Optional, Tuple


def canonical_pair_edge_id(u: str, v: str) -> str:
    """ID edge kanonik leksikografis konsisten lintas Python, C#, dan TypeScript."""
    return f"{u}-{v}" if u <= v else f"{v}-{u}"


def compute_heading_deg(x1: float, y1: float, x2: float, y2: float) -> float:
    """Menghitung sudut arah (derajat, 0 = +X Timur, +90 = +Y Utara) dari titik 1 ke titik 2."""
    dx = float(x2) - float(x1)
    dy = float(y2) - float(y1)
    if abs(dx) < 1e-6 and abs(dy) < 1e-6:
        return 0.0
    deg = math.degrees(math.atan2(dy, dx))
    return round(deg, 2)


def normalize_node_v2(raw: Dict[str, Any], index_fallback: int = 1) -> Dict[str, Any]:
    """Menormalisasi objek node agar selalu memiliki field v1 (`x`, `y`, `role`) dan v2 (`x_cm`, `y_cm`, `station_role`)."""
    node_id = str(raw.get("id") or f"N{index_fallback}").strip()
    x_val = float(raw.get("x_cm") if raw.get("x_cm") is not None else raw.get("x", 40.0))
    y_val = float(raw.get("y_cm") if raw.get("y_cm") is not None else raw.get("y", 40.0))
    x_clean: Any = int(round(x_val)) if abs(x_val - round(x_val)) < 1e-4 else round(x_val, 2)
    y_clean: Any = int(round(y_val)) if abs(y_val - round(y_val)) < 1e-4 else round(y_val, 2)

    raw_role = raw.get("role") if raw.get("role") is not None else raw.get("station_role")
    if isinstance(raw_role, str):
        raw_role = raw_role.strip() or None
    if raw_role in ("junction", "tee", "cross", "none", "null"):
        role_v1: Optional[str] = None
    else:
        role_v1 = raw_role

    raw_type = str(raw.get("type") or "").strip().lower()
    if role_v1 and raw_type not in ("station",):
        node_type = "station"
    elif raw_type in ("station", "tee", "cross", "junction", "turn", "dead_end"):
        node_type = "tee" if raw_type in ("junction", "turn", "dead_end") else raw_type
    else:
        node_type = "station" if role_v1 else "tee"

    station_role = role_v1 if role_v1 else "junction"
    rfid_uid = str(raw.get("rfid_uid") or f"04FA{index_fallback:04X}").strip()

    return {
        "id": node_id,
        "x": x_clean,
        "y": y_clean,
        "x_cm": x_clean,
        "y_cm": y_clean,
        "type": node_type,
        "role": role_v1,
        "station_role": station_role,
        "rfid_uid": rfid_uid,
        "mag_heading_deg": raw.get("mag_heading_deg"),
    }


def normalize_edge_v2(
    raw: Dict[str, Any],
    nodes_by_id: Optional[Dict[str, Dict[str, Any]]] = None,
) -> Dict[str, Any]:
    """Menormalisasi objek edge agar memiliki field v1 (`a`, `b`) dan v2 (`from`, `to`)."""
    u = str(raw.get("from") or raw.get("a") or "").strip()
    v = str(raw.get("to") or raw.get("b") or "").strip()
    if (not u or not v) and raw.get("id") and "-" in str(raw["id"]):
        parts = str(raw["id"]).split("-", 1)
        u = u or parts[0].strip()
        v = v or parts[1].strip()
    if not u or not v or u == v:
        raise ValueError(f"Definisi edge tidak valid: {raw}")

    edge_id = canonical_pair_edge_id(u, v)
    a_node, b_node = (u, v) if u <= v else (v, u)

    length_cm = raw.get("length_cm")
    heading_deg = raw.get("heading_deg")
    if nodes_by_id and a_node in nodes_by_id and b_node in nodes_by_id:
        na = nodes_by_id[a_node]
        nb = nodes_by_id[b_node]
        dist = math.hypot(float(nb["x_cm"]) - float(na["x_cm"]), float(nb["y_cm"]) - float(na["y_cm"]))
        if length_cm is None or float(length_cm) <= 0:
            length_cm = round(dist, 2)
        heading_deg = compute_heading_deg(na["x_cm"], na["y_cm"], nb["x_cm"], nb["y_cm"])

    len_val = float(length_cm if length_cm is not None else 100.0)
    len_clean: Any = int(round(len_val)) if abs(len_val - round(len_val)) < 1e-4 else round(len_val, 2)
    hdg_val = float(heading_deg if heading_deg is not None else 0.0)
    hdg_clean: Any = int(round(hdg_val)) if abs(hdg_val - round(hdg_val)) < 1e-4 else round(hdg_val, 2)

    return {
        "id": edge_id,
        "a": a_node,
        "b": b_node,
        "from": a_node,
        "to": b_node,
        "length_cm": len_clean,
        "heading_deg": hdg_clean,
    }


TERRAIN_PRESETS: Dict[str, Dict[str, Any]] = {
    "default_3x3": {
        "map_id": "default_3x3",
        "name": "Arena Default 3×3",
        "description": "Arena asli 9 node (A–I, 280 × 280 cm) dengan 4 stasiun sudut.",
        "start_node": "A",
        "default_explored": True,
        "nodes": [
            {"id": "A", "x_cm": 40, "y_cm": 40, "type": "station", "station_role": "gudang_bahan", "rfid_uid": "04A10001"},
            {"id": "B", "x_cm": 140, "y_cm": 40, "type": "tee", "station_role": "junction", "rfid_uid": "04A10002"},
            {"id": "C", "x_cm": 240, "y_cm": 40, "type": "station", "station_role": "proses_1", "rfid_uid": "04A10003"},
            {"id": "D", "x_cm": 40, "y_cm": 140, "type": "tee", "station_role": "junction", "rfid_uid": "04A10004"},
            {"id": "E", "x_cm": 140, "y_cm": 140, "type": "cross", "station_role": "junction", "rfid_uid": "04A10005"},
            {"id": "F", "x_cm": 240, "y_cm": 140, "type": "tee", "station_role": "junction", "rfid_uid": "04A10006"},
            {"id": "G", "x_cm": 40, "y_cm": 240, "type": "station", "station_role": "proses_2", "rfid_uid": "04A10007"},
            {"id": "H", "x_cm": 140, "y_cm": 240, "type": "tee", "station_role": "junction", "rfid_uid": "04A10008"},
            {"id": "I", "x_cm": 240, "y_cm": 240, "type": "station", "station_role": "gudang_jadi", "rfid_uid": "04A10009"},
        ],
        "edges": [
            {"from": "A", "to": "B", "length_cm": 100},
            {"from": "B", "to": "C", "length_cm": 100},
            {"from": "D", "to": "E", "length_cm": 100},
            {"from": "E", "to": "F", "length_cm": 100},
            {"from": "G", "to": "H", "length_cm": 100},
            {"from": "H", "to": "I", "length_cm": 100},
            {"from": "A", "to": "D", "length_cm": 100},
            {"from": "D", "to": "G", "length_cm": 100},
            {"from": "B", "to": "E", "length_cm": 100},
            {"from": "E", "to": "H", "length_cm": 100},
            {"from": "C", "to": "F", "length_cm": 100},
            {"from": "F", "to": "I", "length_cm": 100},
        ],
    },
    "medan_baru_cabang": {
        "map_id": "medan_baru_cabang",
        "name": "Medan Baru: Jalur Cabang",
        "description": "Medan L-Cabang 7 node (N1–N7) dengan 1 Gudang Bahan, 2 Stasiun Proses bercabang, dan 1 Gudang Jadi.",
        "start_node": "N1",
        "default_explored": False,
        "nodes": [
            {"id": "N1", "x_cm": 40, "y_cm": 40, "type": "station", "station_role": "gudang_bahan", "rfid_uid": "04B20001"},
            {"id": "N2", "x_cm": 140, "y_cm": 40, "type": "tee", "station_role": "junction", "rfid_uid": "04B20002"},
            {"id": "N3", "x_cm": 240, "y_cm": 40, "type": "station", "station_role": "proses_1", "rfid_uid": "04B20003"},
            {"id": "N4", "x_cm": 140, "y_cm": 140, "type": "tee", "station_role": "junction", "rfid_uid": "04B20004"},
            {"id": "N5", "x_cm": 40, "y_cm": 140, "type": "station", "station_role": "proses_2", "rfid_uid": "04B20005"},
            {"id": "N6", "x_cm": 140, "y_cm": 240, "type": "tee", "station_role": "junction", "rfid_uid": "04B20006"},
            {"id": "N7", "x_cm": 240, "y_cm": 240, "type": "station", "station_role": "gudang_jadi", "rfid_uid": "04B20007"},
        ],
        "edges": [
            {"from": "N1", "to": "N2", "length_cm": 100},
            {"from": "N2", "to": "N3", "length_cm": 100},
            {"from": "N2", "to": "N4", "length_cm": 100},
            {"from": "N4", "to": "N5", "length_cm": 100},
            {"from": "N4", "to": "N6", "length_cm": 100},
            {"from": "N6", "to": "N7", "length_cm": 100},
        ],
    },
    "medan_baru_loop": {
        "map_id": "medan_baru_loop",
        "name": "Medan Baru: Loop Industri",
        "description": "Medan 10 node (M1–M10) dengan jalur loop utama dan bypass ganda industri.",
        "start_node": "M1",
        "default_explored": False,
        "nodes": [
            {"id": "M1", "x_cm": 40, "y_cm": 40, "type": "station", "station_role": "gudang_bahan", "rfid_uid": "04C30001"},
            {"id": "M2", "x_cm": 140, "y_cm": 40, "type": "tee", "station_role": "junction", "rfid_uid": "04C30002"},
            {"id": "M3", "x_cm": 240, "y_cm": 40, "type": "station", "station_role": "proses_1", "rfid_uid": "04C30003"},
            {"id": "M4", "x_cm": 340, "y_cm": 40, "type": "tee", "station_role": "junction", "rfid_uid": "04C30004"},
            {"id": "M5", "x_cm": 40, "y_cm": 140, "type": "tee", "station_role": "junction", "rfid_uid": "04C30005"},
            {"id": "M6", "x_cm": 140, "y_cm": 140, "type": "cross", "station_role": "junction", "rfid_uid": "04C30006"},
            {"id": "M7", "x_cm": 240, "y_cm": 140, "type": "cross", "station_role": "junction", "rfid_uid": "04C30007"},
            {"id": "M8", "x_cm": 340, "y_cm": 140, "type": "station", "station_role": "proses_2", "rfid_uid": "04C30008"},
            {"id": "M9", "x_cm": 140, "y_cm": 240, "type": "tee", "station_role": "junction", "rfid_uid": "04C30009"},
            {"id": "M10", "x_cm": 240, "y_cm": 240, "type": "station", "station_role": "gudang_jadi", "rfid_uid": "04C30010"},
        ],
        "edges": [
            {"from": "M1", "to": "M2", "length_cm": 100},
            {"from": "M2", "to": "M3", "length_cm": 100},
            {"from": "M3", "to": "M4", "length_cm": 100},
            {"from": "M1", "to": "M5", "length_cm": 100},
            {"from": "M2", "to": "M6", "length_cm": 100},
            {"from": "M3", "to": "M7", "length_cm": 100},
            {"from": "M4", "to": "M8", "length_cm": 100},
            {"from": "M5", "to": "M6", "length_cm": 100},
            {"from": "M6", "to": "M7", "length_cm": 100},
            {"from": "M7", "to": "M8", "length_cm": 100},
            {"from": "M6", "to": "M9", "length_cm": 100},
            {"from": "M7", "to": "M10", "length_cm": 100},
            {"from": "M9", "to": "M10", "length_cm": 100},
        ],
    },
}


def build_normalized_preset(preset_id: str) -> Dict[str, Any]:
    """Membangun struktur peta terstandarisasi dari salah satu preset bawaan."""
    if preset_id not in TERRAIN_PRESETS:
        raise KeyError(f"Preset medan '{preset_id}' tidak ditemukan")
    raw = copy.deepcopy(TERRAIN_PRESETS[preset_id])
    nodes = [normalize_node_v2(n, i + 1) for i, n in enumerate(raw["nodes"])]
    nodes_by_id = {n["id"]: n for n in nodes}
    edges_seen = {}
    for e in raw["edges"]:
        ne = normalize_edge_v2(e, nodes_by_id)
        edges_seen[ne["id"]] = ne
    edges = list(edges_seen.values())
    return {
        "map_id": raw["map_id"],
        "name": raw["name"],
        "description": raw["description"],
        "start_node": raw["start_node"],
        "default_explored": bool(raw.get("default_explored", False)),
        "units": "cm",
        "origin": "kiri-bawah",
        "nodes": nodes,
        "edges": edges,
    }


def generate_custom_terrain(
    node_count: int = 8,
    station_count: int = 4,
    include_loop: bool = True,
    name: Optional[str] = None,
    explicit_nodes: Optional[List[Dict[str, Any]]] = None,
    explicit_edges: Optional[List[Dict[str, Any]]] = None,
    map_id: Optional[str] = None,
) -> Dict[str, Any]:
    """
    Membuat definisi medan custom ortogonal:
    - Jika `explicit_nodes` & `explicit_edges` diberikan, validasi dan normalisasi langsung.
    - Jika parameter `node_count` & `station_count` diberikan, susun graph grid/cabang ortogonal
      dengan jarak antar-node 100 cm, 1 `gudang_bahan` di node awal, `station_count - 2` stasiun `proses_k`,
      dan 1 `gudang_jadi` di node terjauh.
    """
    if explicit_nodes and explicit_edges:
        nodes = [normalize_node_v2(n, i + 1) for i, n in enumerate(explicit_nodes)]
        nodes_by_id = {n["id"]: n for n in nodes}
        edges_seen: Dict[str, Dict[str, Any]] = {}
        for e in explicit_edges:
            ne = normalize_edge_v2(e, nodes_by_id)
            if ne["a"] in nodes_by_id and ne["b"] in nodes_by_id:
                edges_seen[ne["id"]] = ne
        start_node = next(
            (n["id"] for n in nodes if n.get("role") == "gudang_bahan"),
            nodes[0]["id"],
        )
        cid = map_id or f"custom_{len(nodes)}n"
        return {
            "map_id": cid,
            "name": name or f"Medan Custom ({len(nodes)} Node)",
            "description": f"Medan custom {len(nodes)} node dan {len(edges_seen)} jalur.",
            "start_node": start_node,
            "default_explored": False,
            "units": "cm",
            "origin": "kiri-bawah",
            "nodes": nodes,
            "edges": list(edges_seen.values()),
        }

    n_total = max(4, min(16, int(node_count or 8)))
    s_total = max(3, min(n_total, int(station_count or 4)))
    process_count = max(1, min(4, s_total - 2))

    # Susun koordinat pada kisi ortogonal (jarak 100 cm, mulai dari (40, 40))
    cols = max(2, math.ceil(math.sqrt(n_total)))
    coords: List[Tuple[int, int]] = []
    r = 0
    while len(coords) < n_total:
        row_cols = range(cols) if (r % 2 == 0) else range(cols - 1, -1, -1)
        for c in row_cols:
            if len(coords) >= n_total:
                break
            coords.append((40 + c * 100, 40 + r * 100))
        r += 1

    # Urutkan kembali agar penomoran node C1..Cn rapi dari bawah ke atas, kiri ke kanan
    coords_sorted = sorted(coords, key=lambda pt: (pt[1], pt[0]))
    coord_to_id: Dict[Tuple[int, int], str] = {}
    raw_nodes: List[Dict[str, Any]] = []
    for idx, (cx, cy) in enumerate(coords_sorted, start=1):
        nid = f"C{idx}"
        coord_to_id[(cx, cy)] = nid
        raw_nodes.append({
            "id": nid,
            "x_cm": cx,
            "y_cm": cy,
            "type": "tee",
            "station_role": "junction",
            "rfid_uid": f"04D4{idx:04X}",
        })

    # Hubungkan tetangga ortogonal berjarak tepat 100 cm
    possible_grid_edges: List[Tuple[str, str]] = []
    for cx, cy in coords_sorted:
        u = coord_to_id[(cx, cy)]
        for nx, ny in ((cx + 100, cy), (cx, cy + 100)):
            if (nx, ny) in coord_to_id:
                possible_grid_edges.append((u, coord_to_id[(nx, ny)]))

    # Bangun spanning tree terlebih dahulu agar dijamin terhubung, lalu tambah loop opsional
    parent = {n["id"]: n["id"] for n in raw_nodes}

    def find(x: str) -> str:
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    chosen_edges: List[Dict[str, Any]] = []
    extra_edges: List[Tuple[str, str]] = []
    for u, v in possible_grid_edges:
        ru, rv = find(u), find(v)
        if ru != rv:
            parent[ru] = rv
            chosen_edges.append({"from": u, "to": v, "length_cm": 100})
        else:
            extra_edges.append((u, v))

    if include_loop and extra_edges:
        # Tambahkan hingga separuh edge ekstra agar memiliki jalur alternatif namun tetap memiliki cabang menarik
        take_n = max(1, (len(extra_edges) + 1) // 2)
        for u, v in extra_edges[:take_n]:
            chosen_edges.append({"from": u, "to": v, "length_cm": 100})

    # Hitung derajat tiap node untuk menentukan cross vs tee
    degree: Dict[str, int] = {n["id"]: 0 for n in raw_nodes}
    for e in chosen_edges:
        degree[e["from"]] += 1
        degree[e["to"]] += 1

    for n in raw_nodes:
        if degree[n["id"]] >= 4:
            n["type"] = "cross"
        else:
            n["type"] = "tee"

    # Tetapkan peran stasiun: C1 = gudang_bahan, C_last = gudang_jadi, dan stasiun proses tersebar merata di tengah
    raw_nodes[0]["type"] = "station"
    raw_nodes[0]["station_role"] = "gudang_bahan"
    raw_nodes[-1]["type"] = "station"
    raw_nodes[-1]["station_role"] = "gudang_jadi"

    middle_indices = list(range(1, len(raw_nodes) - 1))
    # Utamakan node berderajat rendah (cabang) atau tersebar merata
    step_span = max(1, len(middle_indices) / float(process_count))
    picked_indices: List[int] = []
    for p_idx in range(process_count):
        cand_pos = min(len(middle_indices) - 1, int(round((p_idx + 0.5) * step_span - 0.5)))
        chosen_i = middle_indices[cand_pos]
        while chosen_i in picked_indices and chosen_i + 1 < len(raw_nodes) - 1:
            chosen_i += 1
        if chosen_i not in picked_indices and 0 < chosen_i < len(raw_nodes) - 1:
            picked_indices.append(chosen_i)

    for p_num, node_idx in enumerate(sorted(picked_indices), start=1):
        raw_nodes[node_idx]["type"] = "station"
        raw_nodes[node_idx]["station_role"] = f"proses_{p_num}"

    nodes = [normalize_node_v2(n, i + 1) for i, n in enumerate(raw_nodes)]
    nodes_by_id = {n["id"]: n for n in nodes}
    edges = [normalize_edge_v2(e, nodes_by_id) for e in chosen_edges]

    cid = map_id or f"custom_{n_total}n_{process_count + 2}s"
    return {
        "map_id": cid,
        "name": name or f"Medan Custom ({n_total} Node • {process_count + 2} Stasiun)",
        "description": (
            f"Medan custom {n_total} node dengan 1 Gudang Bahan, "
            f"{process_count} Stasiun Proses, dan 1 Gudang Jadi."
        ),
        "start_node": nodes[0]["id"],
        "default_explored": False,
        "units": "cm",
        "origin": "kiri-bawah",
        "nodes": nodes,
        "edges": edges,
    }


def extract_discovered_stations(map_data: Dict[str, Any]) -> Dict[str, Any]:
    """
    Mengekstrak stasiun yang sudah dipetakan dari `map_data["nodes"]`:
    - `gudang_bahan`: node peran `gudang_bahan`
    - `proses`: daftar terurut node peran `proses` / `proses_1` / `proses_2` / dst.
    - `gudang_jadi`: node peran `gudang_jadi`
    """
    nodes = list((map_data or {}).get("nodes") or [])
    stations = [
        n for n in nodes
        if n.get("type") == "station"
        or (n.get("role") and str(n.get("role")) not in ("junction", "tee", "cross"))
        or (n.get("station_role") and str(n.get("station_role")) not in ("junction", "tee", "cross"))
    ]

    def _role(n: Dict[str, Any]) -> str:
        return str(n.get("role") or n.get("station_role") or "").strip().lower()

    gudang_bahan = next((n["id"] for n in stations if _role(n) == "gudang_bahan"), None)
    gudang_jadi = next((n["id"] for n in stations if _role(n) == "gudang_jadi"), None)

    def _proc_sort_key(n: Dict[str, Any]) -> Tuple[int, str]:
        r = _role(n)
        if r.startswith("proses_"):
            suffix = r.split("_", 1)[1]
            if suffix.isdigit():
                return (int(suffix), str(n["id"]))
        return (99, str(n["id"]))

    proses_nodes = sorted(
        [n for n in stations if _role(n).startswith("proses")],
        key=_proc_sort_key,
    )
    proses_ids = [str(n["id"]) for n in proses_nodes]

    all_station_ids = [str(n["id"]) for n in stations]
    return {
        "gudang_bahan": gudang_bahan,
        "proses": proses_ids,
        "gudang_jadi": gudang_jadi,
        "all_stations": all_station_ids,
    }


def build_workflow_steps_from_map(map_data: Dict[str, Any]) -> List[Dict[str, Any]]:
    """
    Menyusun langkah template `PRODUK-STD` secara dinamis dari stasiun pada peta aktif:
    `Gudang Bahan -> Proses 1 (-> Proses 2 ...) -> Gudang Jadi`.
    Pada `default_3x3` menghasilkan persis:
    1: transport A->C, 2: process C, 3: transport C->G, 4: process G, 5: transport G->I.
    """
    info = extract_discovered_stations(map_data)
    all_st = info["all_stations"]
    if len(all_st) < 2:
        return []

    origin = info["gudang_bahan"] or all_st[0]
    finish = info["gudang_jadi"]
    if not finish or finish == origin:
        candidates = [s for s in all_st if s != origin and s not in info["proses"]]
        finish = candidates[-1] if candidates else (all_st[-1] if all_st[-1] != origin else None)

    process_list = [p for p in info["proses"] if p != origin and p != finish]

    steps: List[Dict[str, Any]] = []
    step_no = 1
    prev_node = origin

    for proc_st in process_list:
        steps.append({"step_no": step_no, "type": "transport", "from": prev_node, "to": proc_st})
        step_no += 1
        steps.append({"step_no": step_no, "type": "process", "station": proc_st})
        step_no += 1
        prev_node = proc_st

    if finish and finish != prev_node:
        steps.append({"step_no": step_no, "type": "transport", "from": prev_node, "to": finish})

    return steps


def validate_terrain(spec: Dict[str, Any], raw: bool = False) -> None:
    """Tolak graf yang tidak dapat dibangun/dipindai secara konsisten oleh arena garis."""
    import re
    nodes, edges = spec.get('nodes'), spec.get('edges')
    if not isinstance(nodes, list) or not 4 <= len(nodes) <= 16 or not isinstance(edges, list) or not 1 <= len(edges) <= 32:
        raise ValueError('Arena memerlukan 4–16 node dan 1–32 jalur.')
    def finite(value):
        if isinstance(value, bool) or not isinstance(value, (float, int)) or not math.isfinite(value):
            raise ValueError('Koordinat dan panjang harus angka hingga.')
        return float(value)
    normalized = []
    for i, n in enumerate(nodes):
        if not isinstance(n, dict) or not isinstance(n.get('id'), str) or not re.fullmatch(r'[A-Z][A-Z0-9_]{0,31}', n['id']):
            raise ValueError('ID node harus unik, huruf besar/angka/underscore, maksimal 32 karakter.')
        if any(n.get(k) is not None and not isinstance(n[k], str) for k in ('role','station_role')):
            raise ValueError('Peran stasiun harus teks.')
        for old, alias in [('x', 'x_cm'), ('y', 'y_cm')]:
            finite(n.get(old, n.get(alias)))
            if old in n and alias in n and abs(finite(n[old])-finite(n[alias])) > 1e-6:
                raise ValueError('Koordinat v1 dan v2 berbeda.')
        normalized.append(normalize_node_v2(n, i+1))
    ids = [n['id'] for n in normalized]; uids = [n['rfid_uid'] for n in normalized]
    if len(set(ids)) != len(ids) or len(set(uids)) != len(uids) or any(not u or u == 'TBD' for u in uids):
        raise ValueError('ID node dan UID RFID harus unik dan terisi.')
    roles = [n.get('role') for n in normalized if n.get('role')]
    if roles.count('gudang_bahan') != 1 or roles.count('gudang_jadi') != 1 or not 1 <= sum(r.startswith('proses_') for r in roles) <= 4 or len(set(roles)) != len(roles):
        raise ValueError('Tetapkan satu gudang bahan, satu gudang jadi, dan 1–4 proses dengan peran unik.')
    if any(r not in ['gudang_bahan','gudang_jadi','proses_1','proses_2','proses_3','proses_4'] for r in roles):
        raise ValueError('Peran stasiun tidak dikenal.')
    by_id = {n['id']: n for n in normalized}; adjacency = {i:set() for i in ids}; seen=set()
    for e in edges:
        if not isinstance(e, dict): raise ValueError('Definisi jalur tidak valid.')
        for old, alias in [('a','from'),('b','to')]:
            if old in e and alias in e and e[old] != e[alias]: raise ValueError('Alias ujung jalur berbeda.')
        a,b=e.get('a',e.get('from')),e.get('b',e.get('to'))
        if not isinstance(a,str) or not isinstance(b,str) or a not in by_id or b not in by_id or a==b:
            raise ValueError('Ujung jalur tidak ditemukan atau sama.')
        pair=tuple(sorted((a,b)))
        if pair in seen:raise ValueError('Jalur ganda.')
        seen.add(pair); adjacency[a].add(b);adjacency[b].add(a)
        na,nb=by_id[a],by_id[b];dx,dy=nb['x']-na['x'],nb['y']-na['y'];dist=math.hypot(dx,dy)
        if not 20 <= dist <= 1000 or (abs(dx)>1e-6 and abs(dy)>1e-6):
            raise ValueError('Jalur harus ortogonal, panjang 20–1000 cm.')
        if e.get('length_cm') is not None and abs(finite(e['length_cm'])-dist) > .05:
            raise ValueError('Panjang jalur berbeda dari geometri dunia.')
        for n in normalized:
            if n['id'] in (a,b):continue
            if abs(dx)<1e-6 and abs(n['x']-na['x'])<1e-6 and min(na['y'],nb['y'])<n['y']<max(na['y'],nb['y']):
                raise ValueError('Pisahkan jalur pada setiap node yang dilalui.')
            if abs(dy)<1e-6 and abs(n['y']-na['y'])<1e-6 and min(na['x'],nb['x'])<n['x']<max(na['x'],nb['x']):
                raise ValueError('Pisahkan jalur pada setiap node yang dilalui.')
    if any(len(v)>4 for v in adjacency.values()):raise ValueError('Simpang maksimal empat cabang.')
    reached,todo=set(),[ids[0]]
    while todo:
        node=todo.pop()
        if node not in reached:reached.add(node);todo.extend(adjacency[node]-reached)
    if len(reached)!=len(ids):raise ValueError('Graf arena tidak terhubung.')
    segments=[]
    for a,b in seen:
        na,nb=by_id[a],by_id[b];segments.append((a,b,na,nb))
    for i,(a,b,na,nb) in enumerate(segments):
        for c,d,nc,nd in segments[i+1:]:
            if {a,b}&{c,d}:continue
            h=(na,nb,nc,nd) if abs(na['y']-nb['y'])<1e-6 else (nc,nd,na,nb)
            h1,h2,v1,v2=h
            if abs(h1['y']-h2['y'])<1e-6 and abs(v1['x']-v2['x'])<1e-6 and min(h1['x'],h2['x'])<=v1['x']<=max(h1['x'],h2['x']) and min(v1['y'],v2['y'])<=h1['y']<=max(v1['y'],v2['y']):
                raise ValueError('Persilangan jalur harus memiliki node eksplisit.')
