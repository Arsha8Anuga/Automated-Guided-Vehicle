"""Tinjau hasil nyata probe → draf → publish → ack, tanpa layanan eksternal."""
import copy
import hashlib
import json
import sys
from pathlib import Path

import mongomock
import pytest
from fastapi.testclient import TestClient

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from main import create_app
from exploration_maps import reviewed_map


@pytest.fixture
def env():
    db = mongomock.MongoClient()['review_test']
    app = create_app(db=db, mock_mqtt=True)
    client = TestClient(app)
    graph = json.loads((Path(__file__).resolve().parents[3] / 'validation/learned-map-example.json').read_text())
    text = json.dumps(graph)
    db['events'].insert_one({'source': 'sim', 'ts': 100, 'event': 'exploration_progress',
                             'data': {'status': 'COMPLETED', 'frontier_count': 0, 'graph_json': text}})
    assignments = dict(zip(['N001','N002','N003','N004','N005','N006','N007','N008','N009'],
                           ['A','B','C','F','I','H','G','D','E']))
    body = {'graph_sha256': hashlib.sha256(text.encode()).hexdigest(), 'base_map_version': 1, 'assignments': assignments}
    auth = client.post('/api/auth/login', json={'username': 'engineer1', 'password': 'engineer123'}).json()
    return db, app, client, {'Authorization': 'Bearer ' + auth['access_token']}, body, graph


def save(env, body=None):
    _, _, client, headers, default, _ = env
    return client.post('/api/intelligence/exploration/draft?source=sim', headers=headers, json=body or default)


def test_review_preserves_roles_and_waits_for_ack(env):
    db, app, client, headers, body, graph = env
    before = len(app.state.mqtt_bridge.published_messages)
    r = save(env)
    assert r.status_code == 200, r.text
    draft = r.json()
    assert draft['state'] == 'DRAFT' and draft['origin_source'] == 'sim'
    assert len(app.state.mqtt_bridge.published_messages) == before
    assert db['maps'].find_one({'state': 'ACTIVE'})['map_version'] == 1
    assert len(draft['map']['nodes']) == 9 and len(draft['map']['edges']) == 12
    nodes = {n['id']: n for n in draft['map']['nodes']}
    assert nodes['A']['rfid_uid'] == '04A10001' and nodes['A']['role'] == 'gudang_bahan'
    assert nodes['G']['rfid_uid'] == '04A10007' and nodes['G']['role'] == 'proses_2'
    assert client.post(f"/api/map/drafts/{draft['draft_id']}/publish", headers=headers).status_code == 409

    bridge = app.state.mqtt_bridge
    bridge.handle_incoming_message('agv/1/status', {'source': 'sim', 'state': 'IDLE', 'mode': 'SEMI_AUTO', 'pose_valid': True})
    publish = client.post(f"/api/map/drafts/{draft['draft_id']}/publish", headers=headers)
    assert publish.status_code == 200, publish.text
    assert publish.json()['state'] == 'PENDING'
    assert db['maps'].find_one({'state': 'ACTIVE'})['map_version'] == 1
    ack = bridge.handle_incoming_message('agv/1/map/ack', {'source': 'sim', 'map_version': 2,
                       'sha256': draft['sha256'], 'result': 'LOADED'})
    assert ack['applied']
    assert db['maps'].find_one({'state': 'ACTIVE'})['map_version'] == 2
    assert bridge.get_agv_snapshot('real')['map_version'] is None
    assert {e['id'] for e in db['edges'].find({'map_version': 2})} == {e['id'] for e in draft['map']['edges']}


@pytest.mark.parametrize('field,value', [('graph_sha256', 'stale'), ('base_map_version', 99)])
def test_stale_review_rejected(env, field, value):
    body = copy.deepcopy(env[4]); body[field] = value
    assert save(env, body).status_code == 409
    assert env[0]['maps'].count_documents({'state': 'DRAFT'}) == 0


def test_review_requires_complete_unique_assignments(env):
    body = copy.deepcopy(env[4]); body['assignments']['N002'] = 'A'
    assert save(env, body).status_code == 400
    del body['assignments']['N002']
    assert save(env, body).status_code == 400


def test_partial_report_and_overwriting_draft_rejected(env):
    db = env[0]
    db['events'].update_one({'source': 'sim'}, {'$set': {'data.status': 'INCOMPLETE'}})
    assert save(env).status_code == 409
    db['events'].update_one({'source': 'sim'}, {'$set': {'data.status': 'COMPLETED'}})
    assert save(env).status_code == 200
    assert save(env).status_code == 409


def test_review_is_engineer_and_sim_only(env):
    _, _, client, headers, body, _ = env
    assert client.post('/api/intelligence/exploration/draft?source=real', headers=headers, json=body).status_code == 400
    auth = client.post('/api/auth/login', json={'username': 'operator1', 'password': 'operator123'}).json()
    assert client.post('/api/intelligence/exploration/draft?source=sim', headers={'Authorization': 'Bearer ' + auth['access_token']}, json=body).status_code == 403


@pytest.mark.parametrize('fault', ['uid_duplicate', 'dangling', 'nonfinite', 'disconnected'])
def test_invalid_observations_cannot_become_production_map(env, fault):
    _, _, client, headers, body, graph = env
    active = client.get('/api/map', headers=headers).json()['map']
    if fault == 'uid_duplicate': graph['nodes'][1]['rfid_uid'] = graph['nodes'][0]['rfid_uid']
    if fault == 'dangling': graph['edges'][0]['b'] = 'missing'
    if fault == 'nonfinite': graph['nodes'][0]['x'] = float('nan')
    if fault == 'disconnected': graph['edges'] = [e for e in graph['edges'] if 'N001' not in (e['a'], e['b'])]
    with pytest.raises(ValueError): reviewed_map(json.dumps(graph), active, body['assignments'])


def test_sim_map_cannot_replace_online_real_robot(env):
    db, app, client, headers, _, _ = env
    draft = save(env).json(); bridge = app.state.mqtt_bridge
    bridge.handle_incoming_message('agv/1/status', {'source': 'sim', 'state': 'IDLE'})
    bridge.handle_incoming_message('agv/1/conn/hp', {'source': 'real', 'status': 'online'})
    r = client.post(f"/api/map/drafts/{draft['draft_id']}/publish", headers=headers)
    assert r.status_code == 409
    assert db['maps'].find_one({'state': 'ACTIVE'})['map_version'] == 1


def test_publishing_waits_for_robot_to_stop(env):
    _, app, client, headers, _, _ = env
    draft = save(env).json()
    app.state.mqtt_bridge.handle_incoming_message('agv/1/status', {'source': 'sim', 'state': 'MOVING'})
    assert client.post(f"/api/map/drafts/{draft['draft_id']}/publish", headers=headers).status_code == 409


def test_retired_edges_never_reappear_in_routes_or_live_updates(env):
    db, app, client, headers, body, graph = env
    graph['edges'] = [e for e in graph['edges'] if e['id'] != 'N001-N002']
    text = json.dumps(graph)
    db['events'].update_one({'source': 'sim'}, {'$set': {'data.graph_json': text}})
    body['graph_sha256'] = hashlib.sha256(text.encode()).hexdigest()
    draft = save(env).json(); bridge = app.state.mqtt_bridge
    bridge.handle_incoming_message('agv/1/status', {'source': 'sim', 'state': 'IDLE'})
    assert client.post(f"/api/map/drafts/{draft['draft_id']}/publish", headers=headers).status_code == 200
    bridge.handle_incoming_message('agv/1/map/ack', {'source': 'sim', 'map_version': 2,
                                    'sha256': draft['sha256'], 'result': 'LOADED'})
    assert db['edges'].find_one({'id': 'A-B'})  # Riwayat tetap tersedia.
    assert 'A-B' not in {e['id'] for e in client.get('/api/edges', headers=headers).json()}
    assert 'A-B' not in {e['id'] for e in bridge.publish_arena_edges()['edges']}
    for candidate in app.state.intelligence.routes('A', 'C', 'sim'):
        assert all(set((a,b)) != {'A','B'} for a,b in zip(candidate['route'], candidate['route'][1:]))
