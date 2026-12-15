"""Arena simulator dari kontribusi rekan; konfigurasi dunia terpisah dari peta produksi."""
import copy
import uuid
from fastapi import HTTPException
try:
    from .database import now_ms, compute_canonical_map_sha256, strip_mongo_id
    from .terrain_presets import TERRAIN_PRESETS, build_normalized_preset, generate_custom_terrain, validate_terrain
except ImportError:
    from database import now_ms, compute_canonical_map_sha256, strip_mongo_id
    from terrain_presets import TERRAIN_PRESETS, build_normalized_preset, generate_custom_terrain, validate_terrain


class TerrainService:
    def __init__(self, db, bridge):
        self.db, self.bridge = db, bridge

    def latest(self, source):
        if source != 'sim':
            return None
        return self.db['terrain_sessions'].find_one({'source': source}, sort=[('created_at', -1), ('map_version', -1)])

    def public(self, doc):
        if not doc:
            return None
        return {k: copy.deepcopy(doc[k]) for k in ('request_id', 'source', 'status', 'map_id', 'name', 'map_version',
                'base_map_version', 'start_node', 'definition', 'sha256', 'reason') if k in doc}

    def presets(self):
        items = []
        for key in TERRAIN_PRESETS:
            m = build_normalized_preset(key)
            items.append({'map_id': key, 'name': m['name'], 'description': m['description'], 'start_node': m['start_node'],
                          'node_count': len(m['nodes']), 'edge_count': len(m['edges']),
                          'station_count': sum(n['type'] == 'station' for n in m['nodes'])})
        return items

    def generate(self, body, source, user):
        if source != 'sim':
            raise HTTPException(400, 'Pemilih arena hanya untuk simulator.')
        snapshot = self.bridge.get_agv_snapshot(source)
        safety_alarms = [a for a in (snapshot.get('active_alarms') or []) if a not in ('POSE_UNKNOWN','MAP_MISMATCH')]
        if snapshot.get('state') not in ('UNKNOWN', 'IDLE', 'POSE_UNKNOWN', 'BOOT') or snapshot.get('mission_id') or snapshot.get('semi_auto_queue') or safety_alarms or (snapshot.get('payload') or {}).get('present'):
            raise HTTPException(409, 'Ganti arena memerlukan robot diam, tanpa misi, antrean, alarm atau muatan.')
        if self.db['missions'].find_one({'source': source, 'status': {'$nin': ['COMPLETED','FAILED','CANCELLED']}}):
            raise HTTPException(409, 'Selesaikan atau batalkan misi simulator lebih dahulu.')
        if self.db['maps'].find_one({'state': {'$in': ['DRAFT', 'PENDING']}}):
            raise HTTPException(409, 'Selesaikan draf/penerbitan peta lebih dahulu.')
        try:
            if body.get('name') is not None and (not isinstance(body['name'], str) or len(body['name']) > 80):
                raise ValueError('Nama arena harus teks maksimal 80 karakter.')
            preset = body.get('preset', 'default_3x3')
            if preset == 'custom':
                nodes, edges = body.get('nodes'), body.get('edges')
                if (nodes is None) != (edges is None):
                    raise ValueError('nodes dan edges harus diberikan bersama.')
                if nodes is not None:
                    validate_terrain({'nodes': nodes, 'edges': edges}, raw=True)
                nc, sc = body.get('node_count', 8), body.get('station_count', 4)
                if type(nc) is not int or type(sc) is not int or not 4 <= nc <= 16 or not 3 <= sc <= min(nc, 6):
                    raise ValueError('Custom memerlukan 4–16 node dan 3–6 stasiun, tidak melebihi jumlah node.')
                if type(body.get('include_loop', True)) is not bool:
                    raise ValueError('include_loop harus boolean.')
                world = generate_custom_terrain(node_count=nc, station_count=sc, include_loop=body.get('include_loop', True),
                    name=body.get('name'), explicit_nodes=nodes, explicit_edges=edges)
            else:
                world = build_normalized_preset(preset)
            validate_terrain(world)
        except (TypeError, ValueError, KeyError, OverflowError) as exc:
            raise HTTPException(400, str(exc)) from exc
        active = self.db['maps'].find_one({'state': 'ACTIVE'})
        highest = self.db['maps'].find_one({}, sort=[('map_version', -1)]) or {}
        terrain = self.latest(source) or {}
        version = max(highest.get('map_version', 1), terrain.get('map_version', 1)) + 1
        world['map_version'] = version
        doc = {'request_id': 'T-' + uuid.uuid4().hex, 'source': source, 'status': 'REQUESTED',
               'map_id': world['map_id'], 'name': world['name'], 'start_node': world['start_node'],
               'map_version': version, 'base_map_version': active['map_version'], 'definition': world,
               'sha256': compute_canonical_map_sha256(world), 'created_at': now_ms(), 'created_by': user['username']}
        self.db['terrain_sessions'].insert_one(copy.deepcopy(doc))
        self.publish(doc)
        self.db['audit_log'].insert_one({'action': 'terrain_requested', 'username': user['username'], 'source': source,
                                         'ts': now_ms(), 'data': {'request_id': doc['request_id'], 'map_version': version}})
        return self.public(doc)

    def publish(self, doc):
        payload = {'target_source': 'sim', 'request_id': doc['request_id'], 'sha256': doc['sha256'],
                   'map_id': doc['map_id'], 'name': doc['name'], 'map_version': doc['map_version'],
                   'start_node': doc['start_node'], 'ground_truth_map': doc['definition']}
        active = self.db['maps'].find_one({'state': 'ACTIVE', 'terrain_session_id': doc['request_id']})
        if active:
            payload.update(reviewed_map=active['map'], reviewed_sha256=active['sha256'])
        return self.bridge.publish('arena/map/active', payload, qos=1, retain=True, src='backend', source='sim')

    def loaded(self, data, source):
        doc = self.latest(source)
        if not doc or source != 'sim' or data.get('request_id') != doc['request_id'] or data.get('sha256') != doc['sha256'] or data.get('map_version') != doc['map_version']:
            return
        result = data.get('result')
        if result not in ('LOADED', 'REJECTED') or doc['status'] == 'REVIEWED':
            return
        self.db['terrain_sessions'].update_one({'_id': doc['_id']}, {'$set': {'status': result, 'reason': data.get('reason'), 'loaded_at': now_ms()}})
        self.bridge.ws_hub.broadcast('terrain', dict(self.public(doc), status=result, reason=data.get('reason')))
