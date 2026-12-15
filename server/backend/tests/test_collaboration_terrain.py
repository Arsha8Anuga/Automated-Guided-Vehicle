"""Kolaborasi preset/custom, dunia terpisah, pemetaan terverifikasi dan MES dinamis."""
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
from terrain_presets import generate_custom_terrain, validate_terrain


@pytest.fixture
def env():
    db=mongomock.MongoClient()['terrain_merge'];app=create_app(db=db,mock_mqtt=True);c=TestClient(app)
    token=c.post('/api/auth/login',json={'username':'engineer1','password':'engineer123'}).json()['access_token']
    return db,app,c,{'Authorization':'Bearer '+token}


def generate(env,preset='medan_baru_cabang',**values):
    _,_,c,h=env
    return c.post('/api/map/generate?source=sim',headers=h,json={'preset':preset,**values})


def loaded(env,doc):
    bridge=env[1].state.mqtt_bridge
    bridge.handle_incoming_message('agv/1/event',{'source':'sim','event':'terrain_loaded','data':{
        'request_id':doc['request_id'],'sha256':doc['sha256'],'map_version':doc['map_version'],'result':'LOADED'}})


def observed_fixture(doc):
    # Fixture protokol; keberhasilan sensor/motor diuji terpisah pada Unity hidup.
    graph=copy.deepcopy(doc['definition']);assign={}
    for i,n in enumerate(graph['nodes']):
        old=n['id'];n['id']=f'R{i+1:03}';assign[n['id']]=old;n.update(type='junction',role=None,x=n['x']+.003)
    reverse={v:k for k,v in assign.items()}
    for e in graph['edges']:e.update(a=reverse[e['a']],b=reverse[e['b']])
    return json.dumps(graph),assign


def test_generation_is_request_not_optimistic_map_or_pose(env):
    db,app,c,h=env
    assert len(c.get('/api/map/presets',headers=h).json())==3
    before=app.state.mqtt_bridge.get_agv_snapshot('sim');doc=generate(env).json()
    assert doc['status']=='REQUESTED' and len(doc['definition']['nodes'])==7
    assert app.state.mqtt_bridge.get_agv_snapshot('sim')==before
    assert db['maps'].find_one({'state':'ACTIVE'})['map_version']==1
    assert db['edges'].count_documents({})==12
    pub=app.state.mqtt_bridge.published_messages[-1]
    assert pub['topic']=='arena/map/active' and pub['payload']['target_source']=='sim'
    assert c.post('/api/map/explore/start?source=sim',headers=h).status_code==409
    loaded(env,doc)
    assert app.state.mqtt_bridge.get_agv_snapshot('sim')['pose_valid'] is False
    assert c.get('/api/map/terrain?source=sim',headers=h).json()['status']=='LOADED'
    assert c.get('/api/map/terrain?source=real',headers=h).json() is None


def test_new_world_review_publish_ack_then_dynamic_work_order(env):
    db,app,c,h=env;doc=generate(env).json();loaded(env,doc)
    wo=c.post('/api/mes/work-orders',headers=h,json={'template':'PRODUK-STD','qty':1,'source':'sim'}).json()
    assert c.post(f"/api/mes/work-orders/{wo['wo_id']}/release",headers=h).status_code==409
    bridge=app.state.mqtt_bridge
    bridge.handle_incoming_message('agv/1/status',{'source':'sim','state':'POSE_UNKNOWN','mode':'AUTO','pose_valid':False,'map_version':doc['map_version']})
    pose=c.post('/api/agv/1/commands?source=sim',headers=h,json={'type':'set_pose','args':{'node':'N1','facing_edge':'N1-N2'}})
    assert pose.status_code==200,pose.text
    assert bridge.get_agv_snapshot('sim')['pose_valid'] is False
    bridge.handle_incoming_message('agv/1/status',{'source':'sim','state':'IDLE','mode':'SEMI_AUTO','pose_valid':True,'map_version':doc['map_version']})
    assert c.post('/api/map/explore/start?source=sim',headers=h).json()['status']=='pending'
    assert bridge.get_agv_snapshot('sim')['state']=='IDLE'
    text,assign=observed_fixture(doc)
    bridge.handle_incoming_message('agv/1/event',{'source':'sim','event':'exploration_progress','data':{'status':'COMPLETED','frontier_count':0,'graph_json':text}})
    review=c.post('/api/intelligence/exploration/draft?source=sim',headers=h,json={
        'graph_sha256':hashlib.sha256(text.encode()).hexdigest(),'base_map_version':1,'assignments':assign})
    assert review.status_code==200,review.text
    draft=review.json();assert draft['map_version']==3
    assert draft['map']['nodes'][0]['x']==40.003  # Tidak diganti posisi ground truth.
    pub=c.post(f"/api/map/drafts/{draft['draft_id']}/publish",headers=h)
    assert pub.status_code==200,pub.text
    assert db['maps'].find_one({'state':'ACTIVE'})['map_version']==1
    bridge.handle_incoming_message('agv/1/map/ack',{'source':'sim','map_version':3,'sha256':draft['sha256'],'result':'LOADED'})
    assert db['maps'].find_one({'state':'ACTIVE'})['map_version']==3
    assert db['terrain_sessions'].find_one()['status']=='REVIEWED'
    steps=db['templates'].find_one({'name':'PRODUK-STD'})['steps']
    assert [(s.get('from'),s.get('to')) for s in steps if s['type']=='transport']==[('N1','N3'),('N3','N5'),('N5','N7')]
    assert c.post(f"/api/mes/work-orders/{wo['wo_id']}/release",headers=h).status_code==200
    assert db['missions'].find_one({'source':'sim'})['from']=='N1'
    assert bridge.get_agv_snapshot('real')['map_version'] is None
    active_edges=c.get('/api/edges',headers=h).json();assert len(active_edges)==6 and all(e['a'].startswith('N') for e in active_edges)
    replay=bridge.terrain_service.publish(bridge.terrain_service.latest('sim'))
    assert replay['reviewed_map']['map_version']==3


def test_terrain_loaded_requires_matching_source_request_and_hash(env):
    db,app,_,_=env;doc=generate(env).json();bridge=app.state.mqtt_bridge
    for src,sha in [('real',doc['sha256']),('sim','wrong')]:
        bridge.handle_incoming_message('agv/1/event',{'source':src,'event':'terrain_loaded','data':{'request_id':doc['request_id'],'sha256':sha,'map_version':2,'result':'LOADED'}})
    assert db['terrain_sessions'].find_one()['status']=='REQUESTED'


def test_models_do_not_reuse_training_samples_from_previous_map(env):
    db,app,_,_=env
    db['maps'].update_one({'state':'ACTIVE'},{'$set':{'map_version':3}})
    for i in range(35):
        db['missions'].insert_one({'source':'sim','status':'COMPLETED','dispatched_at':i,'cycle_time_s':60,
                                  'prediction_input':{'baseline_s':45}})
        db['telemetry'].insert_one({'source':'sim','ts':i,'state':'MOVING','substate':'FOLLOW_LINE','training_label':'normal',
                                   'vel':{'v_mms':120+i%2},'battery':{'i_a':.2},'temp_c':{'driver':30},'line':{'pos_mm':.1}})
    model=app.state.intelligence.train('sim')
    assert model['eta']['samples']==0 and model['health']['samples']==0


def test_roles_source_and_moving_guards(env):
    _,app,c,h=env
    assert c.post('/api/map/generate?source=real',headers=h,json={'preset':'medan_baru_loop'}).status_code==400
    token=c.post('/api/auth/login',json={'username':'operator1','password':'operator123'}).json()['access_token']
    assert c.post('/api/map/generate?source=sim',headers={'Authorization':'Bearer '+token},json={}).status_code==403
    app.state.mqtt_bridge.handle_incoming_message('sim/1/status',{'state':'MOVING','source':'sim'})
    assert generate(env).status_code==409


def test_pose_initialization_does_not_deadlock_world_selection(env):
    _,app,_,_=env
    bridge=app.state.mqtt_bridge
    bridge.handle_incoming_message('sim/1/status',{'state':'POSE_UNKNOWN','source':'sim','active_alarms':['POSE_UNKNOWN']})
    response=generate(env)
    assert response.status_code==200,response.text
    assert bridge.get_agv_snapshot('sim')['pose_valid'] is False


@pytest.mark.parametrize('count,stations',[(4,3),(8,4),(10,6),(16,6)])
def test_custom_terrain_shapes(env,count,stations):
    r=generate(env,'custom',node_count=count,station_count=stations)
    assert r.status_code==200,r.text
    d=r.json()['definition'];assert len(d['nodes'])==count
    assert sum(n['type']=='station' for n in d['nodes'])==stations
    validate_terrain(d)


@pytest.mark.parametrize('fault',['duplicate','nan','disconnected','diagonal','missing_end'])
def test_explicit_bad_graphs_rejected(env,fault):
    g=generate_custom_terrain(8,4)
    if fault=='duplicate':g['nodes'][1]['id']=g['nodes'][0]['id']
    if fault=='nan':g['nodes'][0]['x']=g['nodes'][0]['x_cm']=float('nan')
    if fault=='disconnected':g['edges']=g['edges'][:1]
    if fault=='diagonal':g['edges'][0].update(a='C1',b='C5',**{'from':'C1','to':'C5'})
    if fault=='missing_end':g['edges'][0].update(a='MISSING',**{'from':'MISSING'})
    if fault == 'nan':
        _,_,c,h=env
        response=c.post('/api/map/generate?source=sim',headers={**h,'Content-Type':'application/json'},
                        content=json.dumps({'preset':'custom','nodes':g['nodes'],'edges':g['edges']}))
    else:
        response=generate(env,'custom',nodes=g['nodes'],edges=g['edges'])
    assert response.status_code==400
