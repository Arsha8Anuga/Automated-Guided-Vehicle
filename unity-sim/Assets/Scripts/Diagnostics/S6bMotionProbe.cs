#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AGV.Controller;
using AGV.Core;
using AGV.Environment;
using AGV.Navigation;
using AGV.Network;
using UnityEngine;

namespace AGV.Diagnostics
{
    /// <summary>Probe S5b runtime saja; injeksi hanya lewat API publik atau salinan geometri IR.</summary>
    [DefaultExecutionOrder(300)]
    public sealed class S6bMotionProbe : MonoBehaviour
    {
        [Serializable] public sealed class PoseSample
        {
            public int tick;
            public double x, z, yaw, imuRaw, travel, posMm, omega;
            public float physicalX, physicalZ, physicalYaw;
            public double biasEstimateDps, searchDistanceM;
            public bool rfidReadable, rfidSearching, rfidConfirmed;
            public long ticksL, ticksR;
            public string state, substate, line, phase;
            public double missingM;
        }
        [Serializable] public sealed class Observation
        {
            public int tick;
            public double sinceTurnS, imuYawDeg, yawErrorToTargetDeg, posMm;
            public float physicalYawDeg;
            public bool rejectedByHeading;
            public string phase;
        }
        [Serializable] public sealed class Turn
        {
            public string node;
            public bool handoffAccepted;
            public int startTick, endTick;
            public double elapsedS, yawErrorDeg, handoffPosMm, maxPosFirst02Mm, distanceTo1Mm = -1;
            public float physicalHeadingErrorDeg;
            public double startYawDeg, targetYawDeg, postTravelM;
            public int lostFirst02, rejectedLineTicks;
            public List<Observation> observations = new List<Observation>();
        }
        [Serializable] public sealed class Node
        {
            public string node, state, substate;
            public int tick, rfidReadEvents, nodeReachedEvents, correctionCount;
            public bool physicalRfidReadable, corrected;
            public double physicalDistanceMm, yawErrorDeg, driftXmm, driftZmm, driftMm, correctionMm, headingCorrectionDeg, biasEstimateDps, passedMm;
        }
        [Serializable] public sealed class RfidEntry
        {
            public string node;
            public int tick;
            public bool readable, exitFallback;
            public double physicalDistanceMm, correctionMm, driftXmm, driftZmm, driftMm,
                yawErrorDeg, biasEstimateDps, searchDistanceM, signedPassedMm;
        }
        [Serializable] public sealed class HeadingCorrection
        {
            public string edge;
            public int tick;
            public double correctionDeg, stableDistanceM, travelM, slopeMmPer300Mm, meanPosMm, residualDeg, intervalS, biasEstimateDps;
        }
        [Serializable] public sealed class Result
        {
            public string test, outcome, route, endState, endSubstate, endMissionStatus, reason, poseDigest;
            public bool headingFromLine, legacy, diagnosticOffline, onlineThroughout = true;
            public List<AGVKinematics.ConsistencyCheck> consistency;
            public double lostEncoderM, lostPhysicalM, lostAtRecoveryM;
            public int firstLostTick = -1, recoveryTick = -1;
            public bool geometryRestored;
            public double maxLostOmega;
            public float biasDps;
            public int cprTrue, cprAssumed, ticks, poseSamples;
            public double elapsedS, initialErrorMm, finalSearchDistanceM, endBiasEstimateDps;
            public bool endPoseValid;
            public long endTicksL, endTicksR;
            public List<Turn> turns = new List<Turn>();
            public List<Node> nodes = new List<Node>();
            public List<RfidEntry> reads = new List<RfidEntry>();
            public List<HeadingCorrection> headings = new List<HeadingCorrection>();
            public List<string> states = new List<string>();
            public List<string> events = new List<string>();
            public List<string> alarms = new List<string>();
            public List<string> inputs = new List<string>();
            public List<PoseSample> poses = new List<PoseSample>();
        }

        public Result result = new Result();
        public bool Running { get; private set; }
        public bool Done { get; private set; }
        private AGVKinematics _k;
        private AGVStateMachine _sm;
        private AGVIrArray _ir;
        private AGVSensors _sensors;
        private SimpleMqttClient _mqtt;
        private ObstacleManager _obstacles;
        private string _kind, _from, _dest, _state;
        public const int PreparationTicks = 200;
        private int _preparationTicks;
        private int _tick, _headingCount, _correctionCount;
        private bool _started, _completed, _cancelled, _returned, _injected, _turnActive;
        private bool _diagnosticOffline;
        private double _requestedBias, _postStartTravel, _previousImuYaw;
        private double _lostStartTravel;
        private Vector3 _lostStartPosition;
        private bool _lostRestored;
        private int _savedTrueCpr;
        private float _previousPhysicalYaw;
        private Turn _turn, _postTurn;
        private MapLoader _originalIrMap, _cloneMap;
        private readonly Dictionary<string,int> _rfidEvents = new Dictionary<string,int>();
        private readonly Dictionary<string,int> _nodeEvents = new Dictionary<string,int>();

        private void Awake()
        {
            _k = GetComponent<AGVKinematics>(); _sm = GetComponent<AGVStateMachine>();
            _ir = GetComponent<AGVIrArray>(); _sensors = GetComponent<AGVSensors>();
            _mqtt = FindFirstObjectByType<SimpleMqttClient>();
            _obstacles = FindFirstObjectByType<ObstacleManager>();
            _sm.OnEventTriggered += Event;
            _sm.OnAlarmStateChanged += Alarm;
            _sm.OnMissionStatusUpdated += Mission;
        }

        private void OnDestroy()
        {
            RestoreGeometry();
            if (_sm == null) return;
            _sm.OnEventTriggered -= Event; _sm.OnAlarmStateChanged -= Alarm; _sm.OnMissionStatusUpdated -= Mission;
        }

        public string Arm(string test, string from = "A", string destination = "E",
            bool heading = true, float bias = 0, int assumed = 5880, bool legacy = false, int trueCpr = 5880, bool diagnosticOffline = false)
        {
            if (Running) return "BUSY";
            if (!diagnosticOffline && (_mqtt == null || !_mqtt.IsConnected)) return "REFUSED_HUD_OFFLINE";
            _diagnosticOffline = diagnosticOffline;
            if (_diagnosticOffline)
            {
                // Diagnostik Play Mode saja: siklus misi tetap identik, koneksi tidak diklaim teruji.
                GetComponent<AGVMqttBridge>().enabled = false;
                _sm.NotifyMqttConnectionState(true, 0);
            }
            RestoreGeometry();
            _kind = test; _from = from; _dest = destination;
            _k.StopMotion(true);
            _sm.ResetFaultCommand(out _);
            if (_sm.activeMission != null) _sm.CancelMissionCommand("NEAREST_NODE", out _);
            _obstacles.ClearAllObstacles();
            _sm.router.ClearAllBlockedEdges();
            if (test == "TWO_TURN" || test.StartsWith("BIAS"))
            {
                _sm.router.SetEdgeBlocked("A-D", true, "S5_PROBE");
                _sm.router.SetEdgeBlocked("B-C", true, "S5_PROBE");
            }
            _k.useLegacyEdgeMotion = legacy;
            _savedTrueCpr = _k.encoderCprTrue;
            _k.encoderCprTrue = trueCpr;
            _k.ApplyRuntimeParamsFromContract(); // Keyakinan selalu kontrak; true hanya masukan probe fisik.
            _k.headingFromLine = heading; _k.bias_dps = 0; _k.noise_dps = 0;
            _requestedBias = bias;
            _sm.currentMode = AGVMode.AUTO;
            string facing = from == "G" ? "G-H" : (from == "I" ? "I-F" : "A-B");
            if (from != "A" && from != "G" && from != "I")
            {
                var edge = _sm.mapLoader.loadedMap.edges.Find(e => e.a == from || e.b == from);
                if (edge != null) facing = from + "-" + (edge.a == from ? edge.b : edge.a);
            }
            _sm.SetPose(from, facing, "s5_probe");
            _sensors.SetBatterySoC(95); _sensors.SetPayloadWeight(800);
            result = new Result { test = test, biasDps = bias, headingFromLine = heading,
                cprTrue = _k.encoderCprTrue, cprAssumed = _k.encoderCprAssumed, initialErrorMm = _k.InitialPoseErrorMm, legacy = legacy,
                diagnosticOffline = _diagnosticOffline, onlineThroughout = !_diagnosticOffline };
            result.consistency = _k.CheckContractConsistency();
            _lostRestored = false;
            _preparationTicks = 0;
            _tick = _headingCount = _correctionCount = 0;
            _rfidEvents.Clear(); _nodeEvents.Clear();
            _started = _completed = _cancelled = _returned = _injected = _turnActive = false;
            _turn = _postTurn = null; _state = "";
            _previousImuYaw = _k.Imu.Yaw; _previousPhysicalYaw = _k.transform.eulerAngles.y;
            Done = false; Running = true;
            return "ARMED";
        }

        private void StartPreparedMotion()
        {
            if (_sm.currentState != AGVState.IDLE || !_sm.poseValid)
            { Finish("PREPARATION_NOT_READY"); return; }
            if (!_diagnosticOffline && (_mqtt == null || !_mqtt.IsConnected)) { Finish("OFFLINE"); return; }
            // Terapkan sesaat sebelum misi: pesan arena/edges dapat memperbarui blokir saat persiapan.
            if (_kind == "TWO_TURN" || _kind.StartsWith("BIAS"))
            {
                _sm.router.SetEdgeBlocked("A-D", true, "S5_PROBE");
                _sm.router.SetEdgeBlocked("B-C", true, "S5_PROBE");
            }
            _k.bias_dps = (float)_requestedBias;
            _started = true;
            var mission = new MissionAssignment { mission_id = "M-S6b-" + DateTime.UtcNow.Ticks,
                wo_id = "WO-S6b", from = _from, to = _dest, unit = 1,
                map_version = _sm.activeMapVersion, payload_max_g = 1000 };
            if (!_sm.AcceptMission(mission, out string reason)) { result.reason = reason; Finish("REJECTED"); return; }
            _sm.ConfirmLoaded(out _);
            result.inputs.Add("0:ConfirmLoaded");
        }

        private void FixedUpdate()
        {
            if (!Running) return;
            if (!_started)
            {
                // Tepat 200 langkah fisika sejak set_pose; tidak bergantung pada frame render.
                if (++_preparationTicks < PreparationTicks) return;
                StartPreparedMotion();
                return;
            }
            if (_mqtt == null || !_mqtt.IsConnected) result.onlineThroughout = false;
            string state = _sm.currentState + "/" + _sm.currentSubstate;
            if (state != _state) { result.states.Add(_tick + ":" + state); _state = state; }
            if (_sm.activeRoute.Count > 1) result.route = string.Join("-", _sm.activeRoute);

            if (_k.isTurningInPlace && !_turnActive)
            {
                _turnActive = true;
                _turn = new Turn { node = _sm.currentNode, startTick = _tick,
                    startYawDeg = _k.useLegacyEdgeMotion ? double.NaN : _previousImuYaw * 180 / Math.PI,
                    targetYawDeg = _k.useLegacyEdgeMotion ? double.NaN : _k.TurnController.TargetYaw * 180 / Math.PI };
                result.turns.Add(_turn);
                _postTurn = null;
            }
            if (_turnActive)
            {
                if (!_k.useLegacyEdgeMotion && _ir.Ready && _ir.Reading.Status == IrLineSensorModel.LineStatus.LINE)
                {
                    bool rejected = _k.TurnController.LastLineRejectedByHeading;
                    if (rejected) _turn.rejectedLineTicks++;
                    _turn.observations.Add(new Observation { tick = _tick,
                        sinceTurnS = (_tick - _turn.startTick) * Time.fixedDeltaTime,
                        imuYawDeg = _previousImuYaw * 180 / Math.PI,
                        physicalYawDeg = _previousPhysicalYaw,
                        yawErrorToTargetDeg = (_k.TurnController.TargetYaw - _previousImuYaw) * 180 / Math.PI,
                        posMm = _ir.Reading.PosMm, rejectedByHeading = rejected, phase = _k.TurnController.Phase.ToString() });
                }
                if (!_k.isTurningInPlace)
                {
                    _turn.handoffAccepted = !_k.useLegacyEdgeMotion && !_k.LineLost &&
                        _k.TurnController.Phase == NodeTurnController.TurnPhase.COMPLETE;
                    _turn.endTick = _tick;
                    _turn.elapsedS = _k.useLegacyEdgeMotion ? (_tick - _turn.startTick + 1) * (double)Time.fixedDeltaTime : _k.TurnElapsedS;
                    _turn.yawErrorDeg = _k.useLegacyEdgeMotion ? double.NaN : YawError();
                    _turn.physicalHeadingErrorDeg = _turn.handoffAccepted ? _k.TurnHandoffPhysicalHeadingErrorDeg : float.NaN;
                    _turn.handoffPosMm = _turn.handoffAccepted ? _k.TurnHandoffPosMm : double.NaN;
                    if (!_turn.handoffAccepted) _turn.maxPosFirst02Mm = double.NaN;
                    _postTurn = _turn.handoffAccepted ? _turn : null;
                    _postStartTravel = _k.EstimatedPose.TravelM;
                    _turnActive = false;
                }
            }
            if (_postTurn != null && !_k.isTurningInPlace)
            {
                double distance = Math.Max(0, _k.EstimatedPose.TravelM - _postStartTravel);
                _postTurn.postTravelM = distance;
                if (_ir.Ready && _ir.Reading.Status == IrLineSensorModel.LineStatus.LINE)
                {
                    if (distance <= 0.20) _postTurn.maxPosFirst02Mm = Math.Max(_postTurn.maxPosFirst02Mm, Math.Abs(_ir.Reading.PosMm));
                    if (_postTurn.distanceTo1Mm < 0 && Math.Abs(_ir.Reading.PosMm) <= 1) _postTurn.distanceTo1Mm = distance;
                }
                else if (distance <= 0.20 && _k.isExecutingSegment) _postTurn.lostFirst02++;
            }
            if (_k.HeadingCorrectionCount != _headingCount)
            {
                result.headings.Add(new HeadingCorrection { edge = _k.edgeNodeA + "->" + _k.edgeNodeB,
                    tick = _tick, correctionDeg = _k.LastHeadingCorrectionDeg,
                    stableDistanceM = _k.HeadingStableDistanceM, travelM = _k.EstimatedPose.TravelM,
                    slopeMmPer300Mm = _k.HeadingSlopeMmPer300Mm, meanPosMm = _k.HeadingMeanPosMm,
                    residualDeg = _k.Imu.LastResidualDeg, intervalS = _k.Imu.LastCorrectionIntervalS,
                    biasEstimateDps = _k.Imu.BiasEstimateDps });
                _headingCount = _k.HeadingCorrectionCount;
            }

            if (_kind.StartsWith("LOST_") && !_injected && _sm.currentSubstate == AGVSubstate.FOLLOW_LINE &&
                !_k.IsNodeCreep && !_k.isTurningInPlace && _k.edgeNodeA == "A" && _k.sCm >= 40)
            {
                ShiftEdgeLine();
                _injected = true;
                _lostStartTravel = _k.EstimatedPose.TravelM;
                _lostStartPosition = _k.transform.position;
                result.inputs.Add(_tick + ":geser geometri A-B +300 mm Z");
            }
            if (_kind.StartsWith("LOST_") && _injected && !_lostRestored)
            {
                if (_ir.Reading.Status == IrLineSensorModel.LineStatus.LOST)
                {
                    if (result.firstLostTick < 0) result.firstLostTick = _tick;
                    result.maxLostOmega = Math.Max(result.maxLostOmega, Math.Abs(_k.OmegaCommandRadps));
                }
                double missingTravel = _k.EstimatedPose.TravelM - _lostStartTravel;
                if (missingTravel >= (_kind == "LOST_3" ? 0.03 : 0.08))
                {
                    result.lostAtRecoveryM = missingTravel;
                    result.lostPhysicalM = Vector3.Distance(_k.transform.position, _lostStartPosition);
                    RestoreGeometry();
                    _lostRestored = true;
                    result.geometryRestored = true;
                    result.inputs.Add(_tick + ":pulihkan geometri garis");
                }
            }
            if (_kind.StartsWith("LOST_") && _lostRestored && result.recoveryTick < 0 &&
                _ir.Ready && _ir.Reading.Status == IrLineSensorModel.LineStatus.LINE)
                result.recoveryTick = _tick;

            if (_kind == "NODE_RETURN" && !_cancelled && _sm.currentNode == "B" &&
                _sm.currentSubstate == AGVSubstate.AT_NODE)
            {
                _sm.CancelMissionCommand("RETURN_ORIGIN", out _);
                _cancelled = true;
                result.inputs.Add(_tick + ":CancelMission(RETURN_ORIGIN)@B");
            }
            if (_kind == "OBSTACLE_RETURN" && !_injected && _k.edgeNodeA == "B" && _k.edgeNodeB == "C" &&
                _sm.currentSubstate == AGVSubstate.FOLLOW_LINE && _k.sCm >= 40)
            {
                _obstacles.ToggleFrontObstacle(_k.transform, 0.22f);
                _injected = true;
                result.inputs.Add(_tick + ":physical obstacle@B-C,s=" + _k.sCm.ToString("F3",System.Globalization.CultureInfo.InvariantCulture));
            }
            if (_kind == "NO_LINE" && !_injected && _k.isTurningInPlace && _sm.currentNode == "B")
            {
                ShiftTargetLine();
                _injected = true;
                result.inputs.Add(_tick + ":IR geometry B-E shifted +0.30m X");
            }
            if (_kind == "RFID_WRONG" && !_injected && _k.edgeNodeB == "B" && _k.sCm >= 70)
            {
                _sm.kinematics.arenaBuilder.NodeMarkers["B"].rfidUid = "S5B_WRONG_UID";
                _injected = true;
                result.inputs.Add(_tick + ":RFID B UID salah, geometri tetap");
            }
            if (_sm.currentSubstate == AGVSubstate.UNLOADING && !_sm.confirmUnloadedReceived)
            {
                _sensors.SetPayloadWeight(0); _sm.ConfirmUnloaded(out _);
                result.inputs.Add(_tick + ":ConfirmUnloaded");
            }
            result.poses.Add(ReadPose());
            _previousPhysicalYaw = _k.transform.eulerAngles.y;
            _previousImuYaw = _k.Imu.Yaw;
            _tick++;
            if (_completed) { Finish("COMPLETED"); return; }
            if (_kind == "NODE_RETURN" && _cancelled && _sm.currentNode == "A" && _sm.currentState == AGVState.IDLE)
            { Finish("RETURNED_A"); return; }
            if (_kind == "OBSTACLE_RETURN" && _returned) { Finish("RETURNED_B"); return; }
            if (_sm.currentState == AGVState.POSE_UNKNOWN) { Finish("POSE_UNKNOWN"); return; }
            if (_k.LineLost || _sm.currentState == AGVState.SAFE_STOP || _sm.currentState == AGVState.FAULT)
            { Finish("STOPPED"); return; }
            if (_tick >= 30000) Finish("TIMEOUT_150S");
        }

        private void ShiftTargetLine()
        {
            _originalIrMap = _ir.mapLoader;
            var go = new GameObject("S5Probe_IR_Map");
            _cloneMap = go.AddComponent<MapLoader>(); _cloneMap.enabled = false;
            _cloneMap.loadedMap = JsonUtility.FromJson<MapContract>(JsonUtility.ToJson(_originalIrMap.loadedMap));
            MapNodeData a = JsonUtility.FromJson<MapNodeData>(JsonUtility.ToJson(_originalIrMap.GetNode("B")));
            MapNodeData b = JsonUtility.FromJson<MapNodeData>(JsonUtility.ToJson(_originalIrMap.GetNode("E")));
            a.id = "S5_B_SHIFT"; b.id = "S5_E_SHIFT"; a.x += 30; b.x += 30;
            _cloneMap.loadedMap.nodes.Add(a); _cloneMap.loadedMap.nodes.Add(b);
            foreach (MapEdgeData edge in _cloneMap.loadedMap.edges)
                if (edge.id == "B-E") { edge.a = a.id; edge.b = b.id; }
            _cloneMap.RebuildLookupTables();
            _ir.mapLoader = _cloneMap;
        }

        private void ShiftEdgeLine()
        {
            _originalIrMap = _ir.mapLoader;
            var go = new GameObject("S6bProbe_IR_Map");
            _cloneMap = go.AddComponent<MapLoader>(); _cloneMap.enabled = false;
            _cloneMap.loadedMap = JsonUtility.FromJson<MapContract>(JsonUtility.ToJson(_originalIrMap.loadedMap));
            var a = JsonUtility.FromJson<MapNodeData>(JsonUtility.ToJson(_originalIrMap.GetNode("A")));
            var b = JsonUtility.FromJson<MapNodeData>(JsonUtility.ToJson(_originalIrMap.GetNode("B")));
            a.id = "S6B_A_SHIFT"; b.id = "S6B_B_SHIFT"; a.y += 30; b.y += 30;
            _cloneMap.loadedMap.nodes.Add(a); _cloneMap.loadedMap.nodes.Add(b);
            foreach (var edge in _cloneMap.loadedMap.edges)
                if (edge.id == "A-B") { edge.a = a.id; edge.b = b.id; }
            _cloneMap.RebuildLookupTables();
            _ir.mapLoader = _cloneMap;
        }

        private void RestoreGeometry()
        {
            if (_originalIrMap != null && _ir != null) _ir.mapLoader = _originalIrMap;
            if (_cloneMap != null) Destroy(_cloneMap.gameObject);
            _originalIrMap = _cloneMap = null;
        }

        private double YawError()
        {
            return Mathf.DeltaAngle(_k.transform.eulerAngles.y, (float)(_k.EstimatedPose.Yaw * 180 / Math.PI));
        }

        private PoseSample ReadPose()
        {
            return new PoseSample { tick = _tick, x = _k.EstimatedPose.X, z = _k.EstimatedPose.Z,
                yaw = _k.EstimatedPose.Yaw, imuRaw = _k.Imu.IntegratedYaw, travel = _k.EstimatedPose.TravelM,
                physicalX = _k.transform.position.x, physicalZ = _k.transform.position.z,
                physicalYaw = _k.transform.eulerAngles.y, ticksL = _k.LeftEncoder.Ticks, ticksR = _k.RightEncoder.Ticks,
                state = _sm.currentState.ToString(), substate = _sm.currentSubstate.ToString(),
                line = _ir.Reading.Status.ToString(), posMm = _ir.Reading.PosMm, omega = _k.OmegaCommandRadps,
                biasEstimateDps = _k.Imu.BiasEstimateDps, searchDistanceM = _k.RfidSearchDistanceM, missingM = _k.LineLostDistanceM,
                rfidReadable = _sensors.isAtNodeCenter, rfidSearching = _k.RfidSearching,
                rfidConfirmed = _k.RfidArrivalConfirmed,
                phase = _k.isTurningInPlace ? _k.TurnController.Phase.ToString() : _k.EdgeMotionPhase };
        }

        private void Event(string name, Dictionary<string,object> data)
        {
            if (!Running || !_started) return;
            string id = data.ContainsKey("node") ? data["node"].ToString() : "";
            result.events.Add(_tick + ":" + name + ":" + id);
            if (name == "rfid_read")
            {
                if (!_rfidEvents.ContainsKey(id)) _rfidEvents[id] = 0; _rfidEvents[id]++;
                var center = _k.mapLoader.GetNode(id).ToWorldPosition(0);
                var origin = _k.mapLoader.GetNode(_k.edgeNodeA).ToWorldPosition(0);
                var direction = (center - origin).normalized;
                double dxRead = _k.LastPreRfidDriftMm.x, dzRead = _k.LastPreRfidDriftMm.y;
                result.reads.Add(new RfidEntry { node = id, tick = _tick,
                    readable = _sensors.isAtNodeCenter && _sensors.detectedNodeId == id,
                    exitFallback = _k.RfidExitFallbackUsed,
                    physicalDistanceMm = Vector3.Distance(_k.transform.position, center) * 1000,
                    correctionMm = _k.LastRfidCorrectionMm, driftXmm = dxRead, driftZmm = dzRead,
                    driftMm = Math.Sqrt(dxRead*dxRead + dzRead*dzRead), yawErrorDeg = YawError(),
                    biasEstimateDps = _k.Imu.BiasEstimateDps, searchDistanceM = _k.RfidSearchDistanceM,
                    signedPassedMm = Vector3.Dot(_k.transform.position - center, direction) * 1000 });
            }
            if (name != "node_reached") return;
            if (!_nodeEvents.ContainsKey(id)) _nodeEvents[id] = 0; _nodeEvents[id]++;
            bool corrected = _k.RfidCorrectionCount > _correctionCount && _k.LastRfidCorrectionNode == id;
            double dx = corrected ? _k.LastPreRfidDriftMm.x : (_k.EstimatedPose.X - _k.transform.position.x) * 1000;
            double dz = corrected ? _k.LastPreRfidDriftMm.y : (_k.EstimatedPose.Z - _k.transform.position.z) * 1000;
            var target = _k.mapLoader.GetNode(id).ToWorldPosition(0);
            Vector3 err = _k.transform.position - target; err.y = 0;
            result.nodes.Add(new Node { node = id, tick = _tick, state = _sm.currentState.ToString(),
                substate = _sm.currentSubstate.ToString(), physicalDistanceMm = err.magnitude * 1000,
                yawErrorDeg = YawError(), driftXmm = dx, driftZmm = dz, driftMm = Math.Sqrt(dx*dx+dz*dz),
                corrected = corrected, correctionMm = corrected ? _k.LastRfidCorrectionMm : 0,
                correctionCount = _k.RfidCorrectionCount, physicalRfidReadable = _sensors.isAtNodeCenter && _sensors.detectedNodeId == id,
                rfidReadEvents = _rfidEvents.ContainsKey(id) ? _rfidEvents[id] : 0, nodeReachedEvents = _nodeEvents[id],
                headingCorrectionDeg = _k.LastHeadingCorrectionDeg,
                biasEstimateDps = _k.Imu.BiasEstimateDps, passedMm = _k.RfidPassedDistanceMm });
            _correctionCount = _k.RfidCorrectionCount;
            if (_kind == "OBSTACLE_RETURN" && _injected && id == "B" && result.turns.Count > 0) _returned = true;
        }

        private void Alarm(string code, string severity, string source, bool active, Dictionary<string,object> data)
        {
            if (!Running || !_started || !active) return;
            result.alarms.Add(_tick + ":" + code + ":" + (data != null && data.ContainsKey("reason") ? data["reason"] : ""));
        }

        private void Mission(string id, string status, List<string> route, string reason)
        {
            if (Running && _started && status == "COMPLETED") _completed = true;
        }

        private void Finish(string outcome)
        {
            result.outcome = outcome; result.ticks = _tick; result.elapsedS = _tick * (double)Time.fixedDeltaTime;
            result.endState = _sm.currentState.ToString(); result.endSubstate = _sm.currentSubstate.ToString();
            result.endMissionStatus = _sm.activeMissionStatus.ToString();
            result.reason = _k.LineLost ? _k.LineLostReason : result.reason;
            result.finalSearchDistanceM = _k.RfidSearchDistanceM;
            result.endBiasEstimateDps = _k.Imu.BiasEstimateDps;
            result.endPoseValid = _sm.poseValid;
            result.endTicksL = _k.LeftEncoder.Ticks; result.endTicksR = _k.RightEncoder.Ticks;
            result.poseSamples = result.poses.Count;
            var sb = new StringBuilder(); foreach (var pose in result.poses) sb.Append(JsonUtility.ToJson(pose)).Append('\n');
            using (var sha = SHA256.Create()) result.poseDigest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-","");
            if (_kind.StartsWith("LOST_") && _injected)
            {
                result.lostEncoderM = _k.LineLost ? _k.LineLostDistanceM : result.lostAtRecoveryM;
                if (_k.LineLost) result.lostPhysicalM = Vector3.Distance(_k.transform.position, _lostStartPosition);
            }
            Running = false; Done = true;
            Directory.CreateDirectory("S6bValidation");
            File.WriteAllText("S6bValidation/" + result.test + ".json", ExportJson());
            RestoreGeometry();
            _k.encoderCprTrue = _savedTrueCpr;
            if (outcome == "RETURNED_B") _sm.StopSafe(out _);
        }

        public string ExportJson() => JsonUtility.ToJson(result).Replace(":NaN",":null").Replace(":Infinity",":null");
        public string SummaryJson()
        {
            var poses = result.poses;
            result.poses = new List<PoseSample>();
            string json = ExportJson();
            result.poses = poses;
            return json;
        }
    }
}
#endif
