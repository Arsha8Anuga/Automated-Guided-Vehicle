"""Validasi hasil pengamatan sebelum dipetakan ke identitas stasiun MES."""
import copy
import json
import math


def reviewed_map(graph_json, active_map, assignments):
    if not isinstance(graph_json, str) or len(graph_json) > 131072:
        raise ValueError('Ukuran peta hasil eksplorasi tidak valid.')
    try:
        graph = json.loads(graph_json)
    except (ValueError, TypeError) as exc:
        raise ValueError('JSON hasil eksplorasi tidak valid.') from exc
    if not isinstance(graph, dict) or graph.get('units') != 'cm':
        raise ValueError('Satuan peta harus cm.')
    nodes, edges = graph.get('nodes'), graph.get('edges')
    if not isinstance(nodes, list) or not 2 <= len(nodes) <= 256 or not isinstance(edges, list) or not 1 <= len(edges) <= 1024:
        raise ValueError('Daftar node/jalur tidak valid.')
    if any(not isinstance(n, dict) for n in nodes) or any(not isinstance(e, dict) for e in edges):
        raise ValueError('Isi node/jalur tidak valid.')
    ids = [n.get('id') for n in nodes]
    uids = [n.get('rfid_uid') for n in nodes]
    if any(not isinstance(i, str) or not i.strip() for i in ids) or len(set(ids)) != len(ids):
        raise ValueError('ID node kosong atau ganda.')
    if any(not isinstance(u, str) or not u.strip() or u == 'TBD' for u in uids) or len(set(uids)) != len(uids):
        raise ValueError('UID RFID kosong atau ganda.')
    templates = {n['id']: n for n in active_map['nodes']}
    if (not isinstance(assignments, dict) or set(assignments) != set(ids)
            or any(not isinstance(v, str) for v in assignments.values())
            or len(set(assignments.values())) != len(ids) or set(assignments.values()) != set(templates)):
        raise ValueError('Pasangkan setiap node hasil ke satu identitas peta aktif tanpa duplikasi; semua identitas stasiun harus terwakili.')

    def finite(value):
        if isinstance(value, bool) or not isinstance(value, (float, int)) or not math.isfinite(value):
            raise ValueError('Koordinat, heading, dan panjang harus berupa angka hingga.')
        return float(value)

    result = {'map_id': active_map.get('map_id', 'default_3x3'), 'name': active_map.get('name', 'Arena'),
              'units': 'cm', 'origin': graph.get('origin', 'kiri-bawah'), 'nodes': [], 'edges': []}
    for n in nodes:
        t = copy.deepcopy(templates[assignments[n['id']]])
        t.update(x=finite(n.get('x')), y=finite(n.get('y')), rfid_uid=n['rfid_uid'])
        t.update(x_cm=t['x'], y_cm=t['y'])
        result['nodes'].append(t)
    adjacency = {i: set() for i in ids}
    seen = set()
    for e in edges:
        a, b = e.get('a'), e.get('b')
        if not isinstance(a, str) or not isinstance(b, str) or a not in adjacency or b not in adjacency or a == b:
            raise ValueError('Jalur memiliki ujung yang tidak valid.')
        key = tuple(sorted((a, b)))
        length = finite(e.get('length_cm'))
        if key in seen or not 0 < length <= 1000:
            raise ValueError('Jalur ganda atau panjang di luar batas pencarian 10 m.')
        seen.add(key); adjacency[a].add(b); adjacency[b].add(a)
        mapped_a, mapped_b = assignments[a], assignments[b]
        result['edges'].append({'id': '-'.join(sorted((mapped_a, mapped_b))), 'a': mapped_a, 'b': mapped_b,
                                'length_cm': length, 'heading_deg': finite(e.get('heading_deg')) % 360})
    reached, todo = set(), [ids[0]]
    while todo:
        node = todo.pop()
        if node not in reached:
            reached.add(node); todo.extend(adjacency[node] - reached)
    if len(reached) != len(nodes):
        raise ValueError('Peta hasil eksplorasi belum terhubung seluruhnya.')
    return result
