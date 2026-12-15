"""Prediksi operasional: data dan model terpisah per sumber, tanpa kendali keselamatan."""
from __future__ import annotations

import math
import hashlib
import statistics
from typing import Any

try:
    from .database import now_ms, strip_mongo_ids
    from .kpi_calculator import (source_query, find_shortest_route, calculate_mission_eta,
                                 fixed_reference_params, canonical_edge_id)
except ImportError:
    from database import now_ms, strip_mongo_ids
    from kpi_calculator import (source_query, find_shortest_route, calculate_mission_eta,
                                fixed_reference_params, canonical_edge_id)


def number(value, default=None):
    try:
        v = float(value)
        return v if math.isfinite(v) else default
    except (TypeError, ValueError):
        return default


def capture_input(mission: dict, snapshot: dict) -> dict:
    """Bekukan fitur yang SUDAH diketahui saat dispatch; jangan gunakan hasil akhir misi."""
    d = mission.get('eta_detail') or {}
    b = snapshot.get('battery') or {}
    p = snapshot.get('payload') or {}
    return {
        'baseline_s': number(mission.get('eta_s'), 0),
        'edges': max(0, len(mission.get('route') or []) - 1),
        'turns': number(d.get('n_90'), 0) + 2 * number(d.get('n_180'), 0),
        'soc': number(b.get('soc'), 0),
        'soc_missing': number(b.get('soc')) is None,
        'payload_g': number(p.get('weight_g'), 0),
        'payload_missing': number(p.get('weight_g')) is None,
    }


FEATURES = ['baseline_s', 'edges', 'turns', 'soc', 'soc_missing', 'payload_g', 'payload_missing']
HEALTH_FEATURES = ['kecepatan_mm_s', 'arus_baterai_a', 'suhu_driver_c', 'galat_ir_mm']


def health_features(t: dict):
    raw = [(t.get('vel') or {}).get('v_mms'), (t.get('battery') or {}).get('i_a'),
           (t.get('temp_c') or {}).get('driver'), (t.get('line') or {}).get('pos_mm')]
    vals = [number(v) for v in raw]
    return [abs(v) for v in vals] if all(v is not None for v in vals) else None


class IntelligenceService:
    def __init__(self, db, mes):
        self.db, self.mes = db, mes

    def model(self, source):
        doc = self.db['intelligence_models'].find_one({'source': source}) or {}
        if doc and doc.get('map_version') != self.mes._get_active_map_version():
            return {}
        return doc

    def edges(self, source):
        edges = self.mes._get_edges_list()
        if source == 'sim':
            for e in edges:
                e['sample_count'] = e.get('sim_sample_count', 0)
                e['ewma_time_s'] = e.get('sim_avg_time_s')
        return edges

    def routes(self, start, goal, source):
        edges = self.edges(source)
        adjacency = {}
        for e in edges:
            if not e.get('blocked'):
                adjacency.setdefault(e['a'], []).append(e['b'])
                adjacency.setdefault(e['b'], []).append(e['a'])
        paths, todo, expanded = [], [[start]], 0
        while todo and len(paths) < 200 and expanded < 5000:
            expanded += 1
            path = todo.pop(0)
            if path[-1] == goal:
                base = calculate_mission_eta(path, edges, fixed_reference_params())
                c = capture_input({'route': path, 'eta_s': base['eta_s'], 'eta_detail': base},
                                  self.mes.get_agv_state(source))
                paths.append(dict(route=path, **self.predict(c, source)))
            else:
                todo.extend(path+[v] for v in sorted(adjacency.get(path[-1],[])) if v not in path)
        paths.sort(key=lambda p:(p['eta_s'],len(p['route']),'-'.join(p['route'])))
        return paths[:3]

    def best_route(self, start, goal, source):
        if self.model(source).get('eta',{}).get('active'):
            candidates = self.routes(start,goal,source)
            if candidates:
                return candidates[0]['route']
        return find_shortest_route(start, goal, self.edges(source))

    def predict(self, context: dict, source: str):
        baseline = max(0, number(context.get('baseline_s'), 0))
        model = self.model(source).get('eta') or {}
        enabled = model.get('active', False)
        bounds = model.get('bounds')
        if bounds and any(not lo <= float(context.get(k, 0)) <= hi for k,(lo,hi) in bounds.items()):
            enabled = False
        estimate = baseline
        if enabled:
            estimate += model['intercept'] + sum(a * float(context.get(k, 0))
                                                 for k, a in zip(FEATURES, model['coef']))
        radius = model.get('absolute_error_p90_s') if enabled else None
        return {'eta_s': round(max(0, estimate), 2), 'baseline_s': round(baseline, 2),
                'method': 'RIDGE' if enabled else 'BASELINE',
                'range_s': [round(max(0, estimate - radius), 2), round(estimate + radius, 2)]
                           if radius is not None else None,
                'range_note': 'Galat historis p90; cakupan masa depan belum dijamin' if radius is not None else None}

    def train(self, source: str):
        """Uji kronologis dahulu. Aktifkan regresi hanya bila MAE lebih kecil dari baseline."""
        try:
            import numpy as np
            from sklearn.linear_model import Ridge
            from sklearn.preprocessing import StandardScaler
        except ImportError as exc:
            raise ValueError('Pasang requirements.txt backend (scikit-learn diperlukan untuk melatih).') from exc
        rows = list(self.db['missions'].find({'status': 'COMPLETED', **source_query(source)})
                    .sort('dispatched_at', 1))
        rows = [r for r in rows if isinstance(r.get('prediction_input'), dict)
                and number(r.get('cycle_time_s')) is not None and r['cycle_time_s'] > 0
                and r.get('map_version', 1) == self.mes._get_active_map_version()
                and not r.get('reroute_count') and not r.get('test_only')]
        eta = {'active': False, 'samples': len(rows), 'reason': 'Minimal 30 misi lengkap dengan fitur dispatch.'}
        if len(rows) >= 30:
            # Sesi dispatch yang sama tidak dibelah antara train dan evaluasi.
            cut = int(len(rows) * .75)
            boundary = rows[cut]['dispatched_at']
            train = [r for r in rows if r['dispatched_at'] < boundary]
            test = [r for r in rows if r['dispatched_at'] >= boundary]
            if len(train) >= 20 and len(test) >= 8:
                x = np.array([[float(r['prediction_input'].get(k, 0)) for k in FEATURES] for r in train])
                y = np.array([r['cycle_time_s'] - r['prediction_input']['baseline_s'] for r in train])
                scaler = StandardScaler().fit(x)
                reg = Ridge(alpha=10).fit(scaler.transform(x), y)
                coef = reg.coef_ / scaler.scale_
                intercept = float(reg.intercept_ - np.dot(coef, scaler.mean_))
                err, base_err = [], []
                for r in test:
                    c = r['prediction_input']
                    pred = max(0, c['baseline_s'] + intercept + sum(float(c.get(k, 0))*a for k,a in zip(FEATURES,coef)))
                    err.append(abs(r['cycle_time_s'] - pred))
                    base_err.append(abs(r['cycle_time_s'] - c['baseline_s']))
                mae, baseline_mae = float(np.mean(err)), float(np.mean(base_err))
                eta = {'active': mae < baseline_mae, 'samples': len(rows), 'train_samples': len(train),
                       'test_samples': len(test), 'train_before_ts': boundary,
                       'coef': coef.tolist(), 'intercept': intercept,
                       'bounds': {k:[float(np.min(x[:,i]))-1e-6,float(np.max(x[:,i]))+1e-6] for i,k in enumerate(FEATURES)},
                       'mae_s': round(mae, 3), 'baseline_mae_s': round(baseline_mae, 3),
                       'absolute_error_p90_s': float(np.quantile(err, .9)),
                       'reason': 'Evaluasi kronologis; model aktif hanya jika lebih akurat.'}
        health = self._train_health(source)
        doc = {'source': source, 'trained_at': now_ms(), 'eta': eta, 'health': health,
               'map_version': self.mes._get_active_map_version(),
               'scope': 'HANYA SIMULASI' if source == 'sim' else 'AGV FISIK'}
        self.db['intelligence_models'].replace_one({'source': source}, doc, upsert=True)
        return {k:v for k,v in doc.items() if k != '_id'}

    def _train_health(self, source):
        # Hanya sampel yang ditandai normal secara eksplisit oleh engineer/dataset.
        rows = list(self.db['telemetry'].find({**source_query(source), 'training_label': 'normal',
                                              'state': 'MOVING', 'substate': 'FOLLOW_LINE'})
                    .sort('ts', 1).limit(10000))
        rows = [t for t in rows if t.get('map_version', 1) == self.mes._get_active_map_version()]
        xs = [health_features(t) for t in rows]
        xs = [x for x in xs if x is not None]
        if len(xs) < 30:
            return {'active': False, 'samples': len(xs), 'reason': 'Perlu 30 sampel gerak berlabel normal.'}
        from sklearn.covariance import LedoitWolf
        import numpy as np
        if float(np.max(np.ptp(xs, axis=0))) < 1e-6:
            return {'active': False, 'samples': len(xs), 'reason': 'Data normal konstan; belum cukup variasi untuk model kondisi.'}
        cut = int(len(xs) * .75)
        estimator = LedoitWolf().fit(xs[:cut])
        distances = estimator.mahalanobis(xs[cut:])
        threshold = max(1.0, float(np.quantile(distances, .99)))
        return {'active': True, 'samples': len(xs), 'location': estimator.location_.tolist(),
                'precision': estimator.precision_.tolist(), 'threshold': threshold,
                'feature_std': np.maximum(np.std(xs[:cut],axis=0),1e-6).tolist(),
                'method': 'MAHALANOBIS_SHRINKAGE', 'reason': 'Peringatan penyimpangan, bukan diagnosis kerusakan.'}

    def health(self, source):
        sample = self.db['telemetry'].find_one(source_query(source), sort=[('ts', -1)])
        model_doc = self.model(source)
        model = model_doc.get('health') or {}
        result = {'source': source, 'anomaly_score': None, 'reasons': [], 'status': 'BELUM_TERLATIH',
                  'ts': sample.get('ts') if sample else None, 'method': model.get('method')}
        if not sample or now_ms() - sample.get('ts', 0) > 10000:
            result['status'] = 'DATA_TIDAK_TERSEDIA'
            return result
        if not model.get('active'):
            return result
        if sample.get('map_version', 1) != model_doc.get('map_version'):
            result['status'] = 'MODEL_PETA_BERBEDA'
            return result
        x = health_features(sample)
        if x is None or sample.get('state') != 'MOVING' or sample.get('substate') != 'FOLLOW_LINE':
            result['status'] = 'DI_LUAR_KONDISI_MODEL'
            return result
        delta = [a-b for a,b in zip(x, model['location'])]
        distance = sum(delta[i]*p*delta[j] for i,row in enumerate(model['precision']) for j,p in enumerate(row))
        ratio = max(0, distance) / model['threshold']
        result.update(anomaly_score=round(ratio,3), status='PERIKSA' if ratio > 1 else 'NORMAL')
        result['reasons'] = [HEALTH_FEATURES[i] for i in range(len(delta))
                             if abs(delta[i]) > 3 * model['feature_std'][i]]
        return result

    def snapshot(self, source):
        missions = list(self.db['missions'].find({**source_query(source),
                          'status': {'$nin': ['COMPLETED','FAILED','CANCELLED']}}).sort('created_at',1))
        forecasts = []
        for m in missions:
            c = m.get('prediction_input') or capture_input(m, self.mes.get_agv_state(source))
            f = self.predict(c, source)
            f.update(mission_id=m['mission_id'], status=m['status'])
            forecasts.append(f)
        model = self.model(source)
        return {'source': source, 'ts': now_ms(), 'model': {k:v for k,v in model.items() if k!='_id'},
                'missions': forecasts, 'work_orders': self.forecast_orders(source),
                'health': self.health(source), 'exploration': self.exploration(source),
                'notice': 'Prediksi terpisah dari acuan KPI. Data sim dan real tidak dicampur.'}

    def forecast_orders(self, source):
        """Penjadwalan maju satu AGV; proses stasiun dapat berjalan paralel antarstasiun."""
        orders = self.mes.list_work_orders(source=source)
        units = [(wo,u) for wo in orders if wo['status'] in ['RELEASED','IN_PROGRESS']
                 for u in wo.get('units',[]) if u['status'] not in ['COMPLETED','CANCELLED']]
        done = list(self.db['units'].find({**source_query(source), 'status':'COMPLETED'}).limit(2000))
        samples = {}
        for u in done:
            for s in u.get('steps',[]):
                if s.get('type') == 'process' and s.get('started_at') and s.get('completed_at'):
                    samples.setdefault(s['station'],[]).append(max(0,(s['completed_at']-s['started_at'])/1000))
        edges = self.edges(source)
        station_free, agv_free, result, unknown = {}, 0.0, {}, set()
        agv = self.mes.get_agv_state(source)
        agv_node = (agv.get('pose') or {}).get('node')
        online = any(v == 'online' for v in (agv.get('conn') or {}).values())
        available = online and agv.get('state') not in ['UNKNOWN','FAULT','E_STOP','SAFE_STOP','LOW_BATTERY','PAUSED','WAIT_DECISION']
        # Cadangkan waktu untuk pengiriman ad-hoc yang sudah masuk antrean.
        for m in self.db['missions'].find({**source_query(source), 'wo_id':None,
                       'status':{'$nin':['COMPLETED','FAILED','CANCELLED']}}).sort('queued_at',1):
            duration=self.predict(m.get('prediction_input') or capture_input(m,agv),source)['eta_s']
            if m.get('dispatched_at'): duration=max(0,duration-(now_ms()-m['dispatched_at'])/1000)
            agv_free+=duration;agv_node=m.get('to',agv_node)
        # Antrean pekerjaan dipilih menurut ketersediaan tahap, lalu FIFO release/unit.
        pending = []
        for wo,u in units:
            steps=[s for s in u.get('steps',[]) if s['status'] not in ['COMPLETED','CANCELLED']]
            active = steps and steps[0].get('status') in ['DISPATCHED','ACCEPTED','TO_PICKUP','LOADING','TO_DROPOFF','UNLOADING']
            pending.append([-1.0 if active else 0.0,wo.get('released_at') or 0,u.get('unit_index',0),wo['wo_id'],steps])
        while pending:
            pending.sort(key=lambda x:(x[0],x[1],x[2]))
            ready,release,index,wo_id,steps=pending.pop(0)
            if not steps: continue
            s=steps[0]
            if s['type']=='process':
                vals=samples.get(s['station'],[])
                duration=3.0 if self.mes.auto_station_mode else statistics.median(vals) if vals else None
                if duration is None:
                    unknown.add(wo_id);continue
                if s.get('started_at') and s['status'] in ['WAITING_PROCESS','IN_PROGRESS']:
                    duration=max(0,duration-(now_ms()-s['started_at'])/1000)
                finish=max(ready,station_free.get(s['station'],0))+duration
                station_free[s['station']]=finish
            else:
                route=find_shortest_route(s['from'],s['to'],edges)
                if not route: unknown.add(wo_id);continue
                m=self.db['missions'].find_one({'mission_id':s.get('mission_id'),**source_query(source)}) or {}
                base=calculate_mission_eta(route,edges,fixed_reference_params())['eta_s']
                c=m.get('prediction_input') or capture_input(dict(m,eta_s=base,route=route),{})
                duration=self.predict(c,source)['eta_s']
                if m.get('dispatched_at') and m.get('status') not in ['QUEUED','CREATED']:
                    duration=max(0,duration-(now_ms()-m['dispatched_at'])/1000)
                elif agv_node and agv_node != s['from']:
                    reposition=find_shortest_route(agv_node,s['from'],edges)
                    if not reposition: unknown.add(wo_id);continue
                    duration+=calculate_mission_eta(reposition,edges,fixed_reference_params(),t_load_s=0,t_unload_s=0)['eta_s']
                finish=max(ready,agv_free)+duration;agv_free=finish
                agv_node=s['to']
            result[wo_id]=max(result.get(wo_id,0),finish)
            if len(steps)>1: pending.append([finish,release,index,wo_id,steps[1:]])
        return [{'wo_id':wo['wo_id'], 'remaining_s':None if wo['wo_id'] in unknown else round(result.get(wo['wo_id'],0),2),
                 'estimated_finish_ts':None if wo['wo_id'] in unknown or not available else now_ms()+round(result.get(wo['wo_id'],0)*1000),
                 'method':'PROYEKSI_ANTREAN', 'reason':'Durasi proses stasiun belum tersedia' if wo['wo_id'] in unknown else 'Menunggu AGV online dan siap melanjutkan' if not available else 'Asumsi satu AGV, antrean dan reposisi, tanpa gangguan baru.'}
                for wo in orders if wo['status'] in ['RELEASED','IN_PROGRESS']]

    def exploration(self, source):
        e=self.db['events'].find_one({**source_query(source), 'event':'exploration_progress'},sort=[('ts',-1)])
        if not e:
            return None
        report = dict(e.get('data') or {})
        report['event_ts'] = e.get('ts')
        if isinstance(report.get('graph_json'), str):
            report['graph_sha256'] = hashlib.sha256(report['graph_json'].encode()).hexdigest()
        session = self.db['terrain_sessions'].find_one({'source': source}, sort=[('created_at', -1), ('map_version', -1)])
        if session:
            report['review_targets'] = session['definition']['nodes']
        return report

    def dataset(self, source, kind, limit=1000):
        collection = 'missions' if kind=='missions' else 'telemetry'
        sort = 'dispatched_at' if kind=='missions' else 'ts'
        return strip_mongo_ids(list(self.db[collection].find(source_query(source)).sort(sort,-1).limit(limit)))
