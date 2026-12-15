using System;
using System.Collections.Generic;
using AGV.Core;
using AGV.Navigation;
using AGV.Network;
using UnityEngine;

namespace AGV.Controller
{
    /// <summary>Pemetaan dari IR, RFID dan odometri. Tidak membaca adjacency arena atau ID marker fisik.</summary>
    public sealed class AGVExploration : MonoBehaviour
    {
        [Serializable] public sealed class Branch { public float heading; public string neighbor; public double error=999; }
        public bool Running { get; private set; }
        public string Status { get; private set; } = "IDLE";
        public string Reason { get; private set; }
        public string Phase { get; private set; }
        public MapContract Discovered { get; private set; } = new MapContract();
        public List<string> VerifiedNodes { get; private set; } = new List<string>();
        public List<string> VerifiedEdges { get; private set; } = new List<string>();
        private readonly Dictionary<string,List<Branch>> _branches = new Dictionary<string,List<Branch>>();
        private AGVStateMachine _sm;
        private AGVKinematics _k;
        private AGVMqttBridge _bridge;
        private MapContract _priorMap;
        private MapNodeData _node, _from;
        private Branch _departure;
        private string _home, _entryUid;
        private float _lastHeading, _scanAngle, _alignHeading, _settle;
        private double _edgeStartTravel, _entryTravel, _lostStart=-1;
        private double _markerStart=-1;
        private bool _departed, _stopAtNode;
        private readonly HashSet<string> _scanned = new HashSet<string>();
        private LineFollowController _pid;
        private float Heading => Mathf.Repeat((float)(90-_k.Imu.Yaw*180/Math.PI),360);

        private void Awake()
        {
            _bridge=GetComponent<AGVMqttBridge>();
            string file=System.IO.Path.Combine(Application.persistentDataPath,"learned-map.json");
            if(!System.IO.File.Exists(file))return;
            try
            {
                var saved=JsonUtility.FromJson<MapContract>(System.IO.File.ReadAllText(file));
                if(saved==null || saved.nodes==null || saved.edges==null)return;
                Discovered=saved;Status="SAVED";
                foreach(var n in saved.nodes)VerifiedNodes.Add(n.id);
                foreach(var e in saved.edges)VerifiedEdges.Add(e.id);
            }
            catch(Exception){Debug.LogWarning("[AGVExploration] Peta tersimpan tidak dapat dibaca.");}
        }

        public bool Begin(out string reason)
        {
            reason=null; _sm=GetComponent<AGVStateMachine>(); _k=GetComponent<AGVKinematics>();
            _bridge=GetComponent<AGVMqttBridge>();
            if (Running || _sm==null || _k==null || _k.EstimatedPose==null || _k.useLegacyEdgeMotion ||
                _sm.currentMode!=AGVMode.SEMI_AUTO || _sm.currentState!=AGVState.IDLE || !_sm.poseValid ||
                _sm.activeMission!=null || _sm.semiAutoQueue.Count>0 || _sm.activeAlarms.Count>0 ||
                _sm.sensors.isPayloadPresent || _sm.sensors.batteryLevel!=BatteryLevel.OK)
            {reason="PERLU_SEMI_AUTO_IDLE_POSE_VALID_TRAY_KOSONG_TANPA_MISI";return false;}
            _sm.sensors.ScanRfidNode();
            if (!_sm.sensors.isAtNodeCenter || string.IsNullOrEmpty(_sm.sensors.lastRfidUid))
            {reason="RFID_AWAL_BELUM_TERBACA";return false;}
            var world=_sm.mapLoader.GetComponent<AGV.Environment.PhysicalArenaMap>();
            if(world==null || world.WorldMap==null) {reason="ARENA_FISIK_BELUM_DIPISAHKAN";return false;}
            _priorMap=_sm.mapLoader.loadedMap;
            Discovered=new MapContract {map_version=_sm.activeMapVersion, map_id=_priorMap.map_id, name=_priorMap.name, explored=false};
            _branches.Clear();_scanned.Clear();VerifiedNodes.Clear();VerifiedEdges.Clear();
            _node=ReadNode(_sm.sensors.lastRfidUid);_home=_node.id;
            // Peta navigasi saat eksplorasi hanya berisi hasil pengamatan.
            _sm.mapLoader.ApplyMapFromServer(Discovered,Discovered.map_version);
            _pid=new LineFollowController(_k.wheelTrackM);
            var p=_sm.mapLoader.RuntimeParams;
            _pid.Kp=p.pid_kp;_pid.Ki=p.pid_ki;_pid.Kd=p.pid_kd;_pid.WMax=p.pid_w_max;
            Running=true;Status="RUNNING";Reason=null;_stopAtNode=false;
            _sm.currentNode=_node.id;_sm.EnterState(AGVState.MOVING,AGVSubstate.TURNING);
            _sm.activeRoute.Clear();
            StartScan();Publish();return true;
        }
        private MapNodeData ReadNode(string uid)
        {
            var node=Discovered.nodes.Find(n=>n.rfid_uid==uid);
            if(node!=null) return node;
            node=new MapNodeData {id="N"+(Discovered.nodes.Count+1).ToString("D3"),rfid_uid=uid,
                x=(float)_k.EstimatedPose.X*100,y=(float)_k.EstimatedPose.Z*100,type="junction"};
            Discovered.nodes.Add(node);VerifiedNodes.Add(node.id);_branches[node.id]=new List<Branch>();return node;
        }
        private void StartScan()
        {Phase="SCAN";_scanAngle=0;_lastHeading=Heading;_settle=0;_k.SetExplorationDrive(0,0);}
        private Branch AddBranch(MapNodeData node,float heading,double error=999)
        {
            var list=_branches[node.id];
            var b=list.Find(x=>Mathf.Abs(Mathf.DeltaAngle(x.heading,heading))<25);
            if(b==null){b=new Branch {heading=heading,error=error};list.Add(b);}
            else if(error<b.error){b.heading=heading;b.error=error;}
            return b;
        }
        public bool StopAtNextNode(out string reason)
        {
            reason=null;if(!Running){reason="EKSPLORASI_TIDAK_AKTIF";return false;}
            _stopAtNode=true;
            if(Phase=="SCAN" || Phase=="ALIGN" || Phase=="CHOOSE")Finish("STOPPED","DIHENTIKAN_DI_NODE");
            else Publish();return true;
        }
        public void Tick(float dt)
        {
            if(!Running)return;
            if(_k.isEStopLatched || !_sm.poseValid || _sm.currentMode!=AGVMode.SEMI_AUTO ||
                _sm.currentState==AGVState.FAULT || _sm.currentState==AGVState.SAFE_STOP ||
                _sm.currentState==AGVState.E_STOP || _sm.sensors.isOverweight ||
                _sm.sensors.batteryLevel!=BatteryLevel.OK)
            {Finish("INTERRUPTED","INTERLOCK_ROBOT");return;}
            if(_sm.currentState==AGVState.PAUSED)return;
            if(_sm.sensors.isFrontObstacleDetected)
            {Finish("INCOMPLETE","HALANGAN_TERDETEKSI");return;}
            _sm.sensors.ScanRfidNode();
            var ir=_k.irArray;
            if(ir==null || !ir.Ready){_k.SetExplorationDrive(0,0);return;}
            if(Phase=="SCAN")
            {
                _settle+=dt;
                if(_settle<.25f){_k.SetExplorationDrive(0,0);return;}
                float h=Heading;
                _scanAngle+=Mathf.DeltaAngle(_lastHeading,h);_lastHeading=h;
                if(ir.Reading.Status==IrLineSensorModel.LineStatus.LINE && ir.Reading.Valid &&
                    Math.Abs(ir.Reading.PosMm)<3 && (ir.Reading.BlackFraction[3]+ir.Reading.BlackFraction[4])>.4)
                    AddBranch(_node,h,Math.Abs(ir.Reading.PosMm));
                if(_scanAngle>=360f)
                {_k.SetExplorationDrive(0,0);_scanned.Add(_node.id);Phase="CHOOSE";_settle=0;Publish();}
                else _k.SetExplorationDrive(0,.5f);
            }
            else if(Phase=="CHOOSE")
            {
                _k.SetExplorationDrive(0,0);_settle+=dt;if(_settle<.25f)return;
                if(_stopAtNode){Finish("STOPPED","DIHENTIKAN_DI_NODE");return;}
                Branch next=_branches[_node.id].Find(b=>string.IsNullOrEmpty(b.neighbor));
                if(next==null)
                {
                    var route=PathToFrontier();
                    if(route==null || route.Count<2)
                    {Finish("COMPLETED",null);return;}
                    next=_branches[_node.id].Find(b=>b.neighbor==route[1]);
                }
                if(next==null){Finish("INCOMPLETE","CABANG_TIDAK_DITEMUKAN");return;}
                _departure=next;_alignHeading=next.heading;Phase="ALIGN";_settle=0;
            }
            else if(Phase=="ALIGN")
            {
                float delta=Mathf.DeltaAngle(Heading,_alignHeading);
                if(Mathf.Abs(delta)<.3f && Math.Abs(_k.wMrads)<20)
                {
                    _k.SetExplorationDrive(0,0);_settle+=dt;
                    if(_settle>.2f){Phase="FOLLOW";_from=_node;_edgeStartTravel=_k.EstimatedPose.TravelM;
                        _departed=false;_entryUid=null;_lostStart=-1;_markerStart=-1;_pid.Reset();
                        _sm.EnterState(AGVState.MOVING,AGVSubstate.FOLLOW_LINE);Publish();}
                }
                else {_settle=0;_k.SetExplorationDrive(0,Mathf.Clamp(delta*Mathf.Deg2Rad*2,-.5f,.5f));}
            }
            else if(Phase=="FOLLOW")
            {
                double travel=_k.EstimatedPose.TravelM-_edgeStartTravel;
                if(!_sm.sensors.isAtNodeCenter)_departed=true;
                if(_departed && _sm.sensors.isAtNodeCenter && !string.IsNullOrEmpty(_sm.sensors.lastRfidUid))
                {_entryUid=_sm.sensors.lastRfidUid;_entryTravel=_k.EstimatedPose.TravelM;Phase="CENTER";_pid.Reset();}
                if(travel>10){Finish("INCOMPLETE","BATAS_PENCARIAN_NODE_10M");return;}
                if(_markerStart>=0 && _k.EstimatedPose.TravelM-_markerStart >
                    _k.irOffsetM+_k.nodeMarkerHalfM+_k.creepMarginM+_k.rfidSearchM)
                {Finish("INCOMPLETE","RFID_NOT_FOUND");return;}
                if(ir.Reading.Status==IrLineSensorModel.LineStatus.LOST)
                {
                    if(_lostStart<0)_lostStart=_k.EstimatedPose.TravelM;
                    if(_k.EstimatedPose.TravelM-_lostStart>.05){Finish("INCOMPLETE","LINE_LOST");return;}
                    _pid.Reset();_k.SetExplorationDrive(.04f,0);
                }
                else if(ir.Reading.Status==IrLineSensorModel.LineStatus.NODE)
                {if(_markerStart<0)_markerStart=_k.EstimatedPose.TravelM;_lostStart=-1;_pid.Reset();_k.SetExplorationDrive(.04f,0);}
                else
                {
                    _lostStart=-1;double l,r;_pid.Step(ir.Reading.PosMm,ir.Reading.Valid,.04,dt,out l,out r);
                    _k.SetExplorationDrive(.04f,(float)_pid.OmegaCommand);
                }
            }
            else if(Phase=="CENTER")
            {
                // Radius pembacaan dari keyakinan firmware, tanpa koordinat marker dunia.
                if(_k.EstimatedPose.TravelM-_entryTravel<Math.Max(0,_k.rfidReadRadiusM-.002))
                    _k.SetExplorationDrive(.04f,0);
                else {_k.SetExplorationDrive(0,0);Phase="ARRIVE";_settle=0;}
            }
            else if(Phase=="ARRIVE")
            {
                _k.SetExplorationDrive(0,0);_settle+=dt;if(_settle<.4f)return;
                _node=ReadNode(_entryUid);
                if(_node.id==_from.id){Finish("INCOMPLETE","RFID_TIDAK_BERUBAH");return;}
                _departure.neighbor=_node.id;
                AddBranch(_node,Mathf.Repeat(_alignHeading+180,360)).neighbor=_from.id;
                string eid=DijkstraRouter.CanonicalEdgeId(_from.id,_node.id);
                if(!VerifiedEdges.Contains(eid))
                {
                    VerifiedEdges.Add(eid);
                    Discovered.edges.Add(new MapEdgeData {id=eid,a=_from.id,b=_node.id,
                        length_cm=(float)(_k.EstimatedPose.TravelM-_edgeStartTravel)*100,heading_deg=_alignHeading});
                }
                _sm.currentNode=_node.id;
                _sm.mapLoader.ApplyMapFromServer(Discovered,Discovered.map_version);
                _bridge.PublishDiscreteEvent("rfid_read",new Dictionary<string,object>{{"node",_node.id},{"rfid_uid",_entryUid}});
                Publish();
                if(_scanned.Contains(_node.id)){Phase="CHOOSE";_settle=0;}else StartScan();
            }
        }
        private List<string> PathToFrontier()
        {
            var q=new Queue<List<string>>();q.Enqueue(new List<string>{_node.id});
            var seen=new HashSet<string>{_node.id};List<string> homePath=null;
            while(q.Count>0)
            {
                var p=q.Dequeue();string id=p[p.Count-1];
                if(id==_home)homePath=p;
                if(id!=_node.id && _branches[id].Exists(b=>string.IsNullOrEmpty(b.neighbor)))return p;
                foreach(var b in _branches[id])if(!string.IsNullOrEmpty(b.neighbor) && seen.Add(b.neighbor))
                {var n=new List<string>(p){b.neighbor};q.Enqueue(n);}
            }
            return _node.id==_home?null:homePath;
        }
        private void Finish(string status,string reason)
        {
            Running=false;Status=status;Reason=reason;_k.EndExplorationDrive();
            if(status=="COMPLETED")
            {
                Discovered.explored=true;
                try { System.IO.Directory.CreateDirectory(Application.persistentDataPath); System.IO.File.WriteAllText(System.IO.Path.Combine(Application.persistentDataPath,"learned-map.json"),JsonUtility.ToJson(Discovered,true)); }
                catch(Exception){Debug.LogWarning("[AGVExploration] Peta belum tersimpan ke disk; ekspor hasil dari SCADA.");}
            }
            // Hasil belajar tetap tersimpan; aktivasi peta baru memerlukan penetapan peran stasiun.
            if(_priorMap!=null)_sm.mapLoader.ApplyMapFromServer(_priorMap,_priorMap.map_version);
            if(status=="COMPLETED" || status=="STOPPED")
            {
                // ID navigasi lama hanya dipulihkan bila RFID cocok; tidak membuat pose valid baru.
                var old=_priorMap.nodes.Find(n=>n.rfid_uid==_node.rfid_uid);
                if(old!=null)_sm.currentNode=old.id;
                _sm.EnterState(AGVState.IDLE,AGVSubstate.NONE);
            }
            else if(_sm.currentState==AGVState.MOVING)
            { _sm.poseValid=false; _sm.EnterState(AGVState.SAFE_STOP,AGVSubstate.NONE); }
            else if(status!="COMPLETED" && status!="STOPPED")_sm.poseValid=false;
            Publish();
        }
        public void Publish()
        {
            if(_bridge==null)return;
            int frontier=0;foreach(var list in _branches.Values)frontier+=list.FindAll(b=>string.IsNullOrEmpty(b.neighbor)).Count;
            _bridge.PublishDiscreteEvent("exploration_progress",new Dictionary<string,object>{
                {"status",Status},{"reason",Reason},{"phase",Phase},{"mode","DISCOVER_EMPTY_MAP"},
                {"verified_nodes",VerifiedNodes},{"verified_edges",VerifiedEdges},{"total_edges",VerifiedEdges.Count},
                {"frontier_count",frontier},{"graph_json",JsonUtility.ToJson(Discovered)}
            });
        }
    }
}
