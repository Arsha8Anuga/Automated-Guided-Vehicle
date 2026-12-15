"""Evaluasi model, pemisahan sumber, data kosong, otorisasi, dan peta eksplorasi."""
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import mongomock
import pytest
from fastapi.testclient import TestClient
from main import create_app
from intelligence import capture_input
from database import now_ms

@pytest.fixture
def env():
    db=mongomock.MongoClient()['intelligence_test']
    app=create_app(db=db,mock_mqtt=True)
    return db,app,TestClient(app)

def headers(client,role='engineer'):
    r=client.post('/api/auth/login',json={'username':role+'1','password':role+'123'})
    assert r.status_code==200,r.text
    return {'Authorization':'Bearer '+r.json()['access_token']}

def test_empty_and_source_isolation(env):
    db,app,c=env;h=headers(c)
    for source in ['sim','real']:
        r=c.get('/api/intelligence?source='+source,headers=h)
        assert r.status_code==200,r.text
        assert r.json()['missions']==[]
        assert r.json()['health']['anomaly_score'] is None
    db['events'].insert_one({'source':'sim','ts':100,'event':'exploration_progress','data':{'status':'RUNNING'}})
    assert c.get('/api/intelligence?source=real',headers=h).json()['exploration'] is None
    assert c.get('/api/intelligence?source=sim',headers=h).json()['exploration']['status']=='RUNNING'
    assert c.get('/api/intelligence?source=invalid',headers=h).status_code==400

def seed_training(db,source='sim',perfect_baseline=False):
    for i in range(48):
        baseline=40+(i%5)*8
        context=capture_input({'eta_s':baseline,'route':['A','B','C'],'eta_detail':{}},{})
        db['missions'].insert_one({'source':source,'mission_id':f'{source}{i}','status':'COMPLETED',
            'dispatched_at':1000+i*1000,'prediction_input':context,
            'cycle_time_s':baseline if perfect_baseline else baseline+12})

def test_actual_training_chronological_gating(env):
    db,app,c=env;seed_training(db)
    r=c.post('/api/intelligence/train?source=sim',headers=headers(c))
    assert r.status_code==200,r.text
    model=r.json()['eta']
    assert model['active']
    assert model['train_samples']==36 and model['test_samples']==12
    assert model['mae_s'] < model['baseline_mae_s']
    assert app.state.intelligence.model('real')=={}
    assert app.state.intelligence.predict({'baseline_s':60},'real')['method']=='BASELINE'

def test_no_improvement_keeps_baseline(env):
    db,app,c=env;seed_training(db,perfect_baseline=True)
    r=c.post('/api/intelligence/train?source=sim',headers=headers(c))
    assert not r.json()['eta']['active']

def test_unfrozen_old_missions_not_training(env):
    db,app,c=env
    for i in range(40):db['missions'].insert_one({'source':'sim','status':'COMPLETED','cycle_time_s':60})
    r=c.post('/api/intelligence/train?source=sim',headers=headers(c))
    assert r.json()['eta']['samples']==0

def test_training_and_exports_require_engineer(env):
    db,app,c=env
    h=headers(c,'operator')
    assert c.post('/api/intelligence/train?source=sim',headers=h).status_code==403
    assert c.get('/api/intelligence/dataset?source=sim',headers=h).status_code==403
    assert c.get('/api/intelligence/dataset?limit=10001',headers=headers(c)).status_code==422

def test_unknown_process_duration_is_not_invented(env):
    db,app,c=env
    db['work_orders'].insert_one({'wo_id':'WO1','source':'sim','status':'IN_PROGRESS','released_at':100,'qty':1})
    db['units'].insert_one({'wo_id':'WO1','source':'sim','status':'IN_PROGRESS','unit_index':1,'steps':[
        {'type':'process','station':'C','status':'WAITING_PROCESS','started_at':100}]})
    row=app.state.intelligence.forecast_orders('sim')[0]
    assert row['remaining_s'] is None and row['estimated_finish_ts'] is None

def test_routes_avoid_blocks_and_do_not_mix_edge_samples(env):
    db,app,c=env
    db['edges'].update_one({'id':'A-B'},{'$set':{'blocked':True}})
    candidates=app.state.intelligence.routes('A','C','sim')
    assert candidates and all(p['route'][:2]!=['A','B'] for p in candidates)
    db['edges'].update_many({}, {'$set':{'sample_count':50,'ewma_time_s':999,'sim_sample_count':0}})
    assert all(e['sample_count']==0 and e['ewma_time_s'] is None for e in app.state.intelligence.edges('sim'))

def test_normal_labels_explicit_and_source_limited(env):
    db,app,c=env;t=now_ms()
    for src in ['real','sim']:
        db['telemetry'].insert_one({'source':src,'ts':t,'state':'MOVING','substate':'FOLLOW_LINE'})
    r=c.post('/api/intelligence/label-normal?source=sim',headers=headers(c),json={'from_ts':t-1000,'to_ts':t+1000})
    assert r.json()['labeled']==1
    assert db['telemetry'].find_one({'source':'real'}).get('training_label') is None

def test_health_requires_normal_training_and_stale_data_rejected(env):
    db,app,c=env;t=now_ms()
    for i in range(45):
        db['telemetry'].insert_one({'source':'sim','ts':t-45000+i*1000,'state':'MOVING','substate':'FOLLOW_LINE',
            'training_label':'normal','vel':{'v_mms':120+(i%3)},'battery':{'i_a':.2+(i%3)*.01},
            'temp_c':{'driver':30+(i%3)*.2},'line':{'pos_mm':.1+(i%3)*.1}})
    model=app.state.intelligence.train('sim')
    assert model['health']['active']
    assert app.state.intelligence.health('sim')['status']=='NORMAL'
    db['telemetry'].insert_one({'source':'sim','ts':t,'state':'MOVING','substate':'FOLLOW_LINE',
        'vel':{'v_mms':20},'battery':{'i_a':4},'temp_c':{'driver':70},'line':{'pos_mm':15}})
    assert app.state.intelligence.health('sim')['status']=='PERIKSA'
    assert app.state.intelligence.health('real')['anomaly_score'] is None

def test_exploration_permissions_and_no_optimistic_state(env):
    db,app,c=env
    bridge=app.state.mqtt_bridge
    bridge.handle_incoming_message('sim/1/status',{'source':'sim','state':'IDLE','mode':'SEMI_AUTO','pose_valid':True,'ready':False})
    h=headers(c)
    r=c.post('/api/agv/1/commands?source=sim',headers=h,json={'type':'explore_start'})
    assert r.status_code==200,r.text
    assert bridge.get_agv_snapshot('sim')['state']=='IDLE'
    assert c.post('/api/agv/1/commands?source=real',headers=h,json={'type':'explore_start'}).status_code==400

def test_models_reject_out_of_domain_and_map_change(env):
    db,app,c=env;seed_training(db)
    app.state.intelligence.train('sim')
    assert app.state.intelligence.predict({'baseline_s':999,'edges':2},'sim')['method']=='BASELINE'
    db['intelligence_models'].update_one({'source':'sim'},{'$set':{'map_version':999}})
    assert app.state.intelligence.model('sim')=={}

def test_constant_normal_data_does_not_claim_health_model(env):
    db,app,c=env;t=now_ms()
    for i in range(35):
        db['telemetry'].insert_one({'source':'sim','ts':t+i,'state':'MOVING','substate':'FOLLOW_LINE',
            'training_label':'normal','vel':{'v_mms':120},'battery':{'i_a':.2},
            'temp_c':{'driver':30},'line':{'pos_mm':0}})
    assert not app.state.intelligence.train('sim')['health']['active']

def test_dataset_source_and_export_bounds(env):
    db,app,c=env
    db['missions'].insert_many([{'source':'sim','mission_id':'s'},{'source':'real','mission_id':'r'}])
    rows=app.state.intelligence.dataset('sim','missions',1)
    assert len(rows)==1 and rows[0]['mission_id']=='s' and '_id' not in rows[0]
    assert c.get('/api/intelligence/dataset?kind=invalid',headers=headers(c)).status_code==422
