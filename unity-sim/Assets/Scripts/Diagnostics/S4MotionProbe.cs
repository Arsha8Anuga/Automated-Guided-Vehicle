#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using AGV.Controller;
using AGV.Core;
using AGV.Network;
using UnityEngine;

namespace AGV.Diagnostics
{
    /// <summary>Probe uji runtime saja; tidak dipasang oleh builder dan tidak disimpan pada scene.</summary>
    [DefaultExecutionOrder(300)]
    public sealed class S4MotionProbe : MonoBehaviour
    {
        [Serializable] public sealed class Sample
        {
            public int tick;
            public long ticksL, ticksR;
            public double estX, estZ, estYaw;
            public float t, x, z, yaw;
            public double posMm, omegaCommand, omegaActual;
            public string line, phase, state, substate;
        }
        [Serializable] public sealed class NodeMeasurement
        {
            public string node;
            public int tick;
            public float positionErrorMm, headingErrorDeg, firstNodeDistanceMm, creepDistanceM;
            public double correctionMm;
            public Vector2 correctionVectorMm, preRfidDriftMm;
            public int correctionCount;
        }
        [Serializable] public sealed class EdgeMeasurement
        {
            public string edge;
            public long deltaL, deltaR;
            public double physicalM, encoderM, errorMm, errorTicks;
        }
        [Serializable] public sealed class Result
        {
            public string test, outcome, startHud, endState, endSubstate, endMissionStatus, stopReason, route;
            public double initialErrorMm, initialYawErrorDeg, endEstimatedErrorMm, yawAfterTurnDeg, snapWheelArcMm;
            public float snapDeg;
            public long endTicksL, endTicksR;
            public string poseDigest;
            public List<EdgeMeasurement> edges = new List<EdgeMeasurement>();
            public bool legacy, onlineThroughout = true;
            public float elapsedS, travelledM, endDistanceMm, endHeadingDeg, maxAbsPosAfter03Mm;
            public float firstWithin2DistanceM = -1, settledWithin2DistanceM = -1, firstNodeDistanceMm = -1, nodeCreepDistanceM;
            public float firstLineAfterTurnMm, maxPhysicalOvershootMm;
            public double maxOmegaFirstHalfSecond, maxActualOmegaFirstHalfSecond;
            public int crossings, lineTicks, nodeTicks, lostTicks, lostTicksDuringTurn, lineLostAlarmsDuringTurn;
            public string firstStatusAfterTurn;
            public List<NodeMeasurement> nodes = new List<NodeMeasurement>();
            public List<string> alarms = new List<string>();
            public List<string> testInputs = new List<string>();
            public List<Sample> poses = new List<Sample>();
            public List<string> states = new List<string>();
            public List<string> missionStatuses = new List<string>();
            public List<string> events = new List<string>();
        }

        public Result result = new Result();
        public bool Running { get; private set; }
        public bool Done { get; private set; }
        private AGVKinematics _k;
        private AGVStateMachine _sm;
        private AGVIrArray _ir;
        private AGVSensors _sensors;
        private SimpleMqttClient _mqtt;
        private string _kind, _dest;
        private bool _started, _turnSeen, _turnMeasuring, _completed, _injected;
        private int _tick, _turnTicks, _lastOutside2Tick;
        public const int PreparationTicks = 200;
        private int _preparationTicks;
        private float _originalApproach, _lastOutside2Distance;
        private Vector3 _start, _target, _initialRight;
        private string _lastState;
        private int _previousSign;
        private bool _edgeActive, _previousTurning;
        private long _previousL, _previousR, _edgeL, _edgeR;
        private double _edgePhysicalM;
        private string _measuredEdge;
        private Vector3 _previousPhysical;

        private void Awake()
        {
            _k = GetComponent<AGVKinematics>();
            _sm = GetComponent<AGVStateMachine>();
            _ir = GetComponent<AGVIrArray>();
            _sensors = GetComponent<AGVSensors>();
            _mqtt = UnityEngine.Object.FindFirstObjectByType<SimpleMqttClient>();
            _sm.OnMissionStatusUpdated += MissionStatus;
            _sm.OnEventTriggered += Event;
            _sm.OnAlarmStateChanged += Alarm;
        }

        private void OnDestroy()
        {
            if (_sm != null)
            {
                _sm.OnMissionStatusUpdated -= MissionStatus;
                _sm.OnEventTriggered -= Event;
                _sm.OnAlarmStateChanged -= Alarm;
                _sm.enabled = true;
            }
            if (_k != null && _originalApproach > 0) _k.vApproachMps = _originalApproach;
        }

        public string Arm(string kind, bool legacy = false, string destination = "C")
        {
            if (Running) return "BUSY";
            bool online = _mqtt != null && _mqtt.IsConnected;
            if (kind == "MISSION" && !online) return "REFUSED_HUD_OFFLINE";
            _kind = kind;
            _dest = destination;
            result = new Result { test = kind + "-" + destination, legacy = legacy,
                startHud = online ? "ONLINE (" + _mqtt.brokerHost + ":" + _mqtt.brokerPort + ")" : "OFFLINE" };
            _originalApproach = _k.vApproachMps;
            _k.StopMotion(true);
            _sm.enabled = true;
            _sm.ResetFaultCommand(out _);
            if (_sm.activeMission != null) _sm.CancelMissionCommand("NEAREST_NODE", out _);
            _sm.currentMode = AGVMode.AUTO;
            _k.useLegacyEdgeMotion = legacy;
            _sm.SetPose(kind == "TURN" ? "B" : "A", kind == "TURN" ? "B-C" : "A-B", "s4_probe");
            result.initialErrorMm = _k.InitialPoseErrorMm;
            result.initialYawErrorDeg = Mathf.Abs(Mathf.DeltaAngle((float)(_k.EstimatedPose.Yaw * 180 / Math.PI), _k.transform.eulerAngles.y));
            _previousPhysical = _k.transform.position;
            _previousL = _k.LeftEncoder.Ticks;
            _previousR = _k.RightEncoder.Ticks;
            _edgeActive = _previousTurning = false;
            _sensors.SetBatterySoC(95f);
            _sensors.SetPayloadWeight(800f);
            _preparationTicks = 0;
            _started = _turnSeen = _turnMeasuring = _completed = _injected = false;
            _tick = _turnTicks = _lastOutside2Tick = _previousSign = 0;
            _lastOutside2Distance = 0;
            _lastState = "";
            Done = false;
            Running = true;
            return "ARMED";
        }

        private void StartPreparedMotion()
        {
            if (!Running) return;
            if (!_started)
            {
                if (_sm.currentState != AGVState.IDLE || !_sm.poseValid)
                { Finish("PREPARATION_NOT_READY"); return; }
                if (_kind == "MISSION" && (_mqtt == null || !_mqtt.IsConnected)) { Finish("HUD_OFFLINE_BEFORE_START"); return; }
                _start = _k.transform.position;
                _initialRight = _k.transform.right;
                _target = _k.mapLoader.GetNode(_kind == "TURN" ? "E" : (_kind == "MISSION" ? _dest : "B")).ToWorldPosition(0f);
                _started = true;
                _tick = 0;
                if (_kind == "MISSION")
                {
                    var mission = new MissionAssignment { mission_id = "M-S4-" + (_k.useLegacyEdgeMotion ? "LEGACY-" : "IR-") + _dest + "-" + DateTime.UtcNow.Ticks,
                        wo_id = "WO-S4", from = "A", to = _dest, unit = 1, map_version = _sm.activeMapVersion, payload_max_g = 1000f };
                    if (!_sm.AcceptMission(mission, out string reason)) { result.stopReason = reason; Finish("MISSION_REJECTED"); return; }
                    _sm.ConfirmLoaded(out _);
                    result.testInputs.Add("0:ConfirmLoaded");
                }
                else
                {
                    _sm.enabled = false;
                    _k.stateMachineControlled = false;
                    if (_kind == "TURN") _k.StartMoveToAdjacentNode("E");
                    else
                    {
                        if (_kind == "OFFSET") _k.transform.position += _k.transform.right * 0.010f;
                        if (_kind == "EARLY") _k.transform.position -= _k.transform.forward * _k.irOffsetM;
                        if (_kind == "LOST") _k.transform.position += _k.transform.right * 0.100f;
                        if (_kind == "CREEP_LOST") _k.transform.position += _k.transform.forward * 0.825f;
                        if (_kind == "EDGE") _k.vApproachMps = _k.vEdgeMps;
                        _k.BeginStraightEdgeFollow("A", "B");
                    }
                }
                return;
            }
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
            bool online = _mqtt != null && _mqtt.IsConnected;
            if (!online) result.onlineThroughout = false;
            if (!_edgeActive && _k.isExecutingSegment && !_k.isTurningInPlace)
            {
                _edgeActive = true;
                _edgeL = _previousL; _edgeR = _previousR;
                _edgePhysicalM = 0;
                _measuredEdge = _k.edgeNodeA + "->" + _k.edgeNodeB;
            }
            if (_edgeActive)
            {
                Vector3 step = _k.transform.position - _previousPhysical; step.y = 0;
                _edgePhysicalM += step.magnitude;
                if (!_k.isExecutingSegment && !_k.isTurningInPlace)
                {
                    long dl = _k.LeftEncoder.Ticks - _edgeL, dr = _k.RightEncoder.Ticks - _edgeR;
                    double tickM = Math.PI * _k.wheelDiameterM / _k.encoderCpr;
                    double encoderM = (dl + dr) * 0.5 * tickM;
                    result.edges.Add(new EdgeMeasurement { edge = _measuredEdge, deltaL = dl, deltaR = dr,
                        physicalM = _edgePhysicalM, encoderM = encoderM, errorMm = (encoderM - _edgePhysicalM) * 1000,
                        errorTicks = (encoderM - _edgePhysicalM) / tickM });
                    _edgeActive = false;
                }
            }
            if (_previousTurning && !_k.isTurningInPlace)
            {
                result.snapDeg = _k.LastTurnSnapDeg;
                result.snapWheelArcMm = _k.LastTurnSnapWheelArcMm;
                result.yawAfterTurnDeg = Mathf.DeltaAngle(_k.transform.eulerAngles.y, (float)(_k.EstimatedPose.Yaw * 180 / Math.PI));
            }
            _previousTurning = _k.isTurningInPlace;
            _previousPhysical = _k.transform.position;
            _previousL = _k.LeftEncoder.Ticks; _previousR = _k.RightEncoder.Ticks;
            string state = _sm.currentState + "/" + _sm.currentSubstate;
            if (state != _lastState) { result.states.Add(_tick + ":" + state); _lastState = state; }
            if (_sm.activeRoute.Count > 1) result.route = string.Join("-", _sm.activeRoute);
            Vector3 delta = _k.transform.position - _start;
            delta.y = 0;
            result.travelledM = Vector3.Dot(delta, (_target - _start).normalized);
            if (_kind == "OFFSET") result.maxPhysicalOvershootMm = Mathf.Max(result.maxPhysicalOvershootMm, -Vector3.Dot(delta, _initialRight) * 1000f);
            result.poses.Add(ReadSample());
            if (_ir.Ready)
            {
                if (_ir.Reading.Status == IrLineSensorModel.LineStatus.LINE)
                {
                    result.lineTicks++;
                    double abs = Math.Abs(_ir.Reading.PosMm);
                    if (result.travelledM >= 0.3f) result.maxAbsPosAfter03Mm = Mathf.Max(result.maxAbsPosAfter03Mm, (float)abs);
                    if (abs <= 2 && result.firstWithin2DistanceM < 0) result.firstWithin2DistanceM = result.travelledM;
                    if (abs > 2) { _lastOutside2Distance = result.travelledM; _lastOutside2Tick = _tick; }
                    if (abs >= 0.1)
                    {
                        int sign = Math.Sign(_ir.Reading.PosMm);
                        if (_previousSign != 0 && sign != _previousSign) result.crossings++;
                        _previousSign = sign;
                    }
                }
                else if (_ir.Reading.Status == IrLineSensorModel.LineStatus.NODE) result.nodeTicks++;
                else result.lostTicks++;
            }
            if (!float.IsNaN(_k.FirstNodeDistanceMm) && result.firstNodeDistanceMm < 0) result.firstNodeDistanceMm = _k.FirstNodeDistanceMm;
            result.nodeCreepDistanceM = _k.NodeCreepDistanceM;
            if (_kind == "CREEP_LOST" && _k.IsNodeCreep && !_injected)
            {
                // Injeksi deterministik khusus uji LOST; tidak mengubah model sensor atau arena.
                _k.transform.position += _initialRight * 0.100f;
                _injected = true;
            }

            if (_k.isTurningInPlace)
            {
                _turnSeen = true;
                if (_ir.Ready && _ir.Reading.Status == IrLineSensorModel.LineStatus.LOST) result.lostTicksDuringTurn++;
            }
            if (_turnSeen && !_k.isTurningInPlace && _k.isExecutingSegment && !_turnMeasuring)
            {
                _turnMeasuring = true;
                _turnTicks = 0;
                result.firstLineAfterTurnMm = (float)_ir.Reading.PosMm;
                result.firstStatusAfterTurn = _ir.Reading.Status.ToString();
                result.events.Add("AFTER_TURN:" + _ir.Reading.Status);
            }
            if (_turnMeasuring && _turnTicks < 100)
            {
                result.maxOmegaFirstHalfSecond = Math.Max(result.maxOmegaFirstHalfSecond, Math.Abs(_k.OmegaCommandRadps));
                result.maxActualOmegaFirstHalfSecond = Math.Max(result.maxActualOmegaFirstHalfSecond, Math.Abs(_k.ActualOmegaRadps));
                _turnTicks++;
            }
            if (_kind == "MISSION" && _sm.currentSubstate == AGVSubstate.UNLOADING && !_sm.confirmUnloadedReceived)
            {
                // Input diagnostik pada tick yang sama di setiap ulangan; handler MQTT tidak dipindah.
                _sensors.SetPayloadWeight(0);
                _sm.ConfirmUnloaded(out _);
                result.testInputs.Add(_tick + ":ConfirmUnloaded");
            }
            _tick++;
            if (_completed) { Finish("COMPLETED"); return; }
            if (_kind == "EARLY" && _tick >= 20) { Finish("NODE_OUTSIDE_IGNORED"); return; }
            if (_kind == "TURN" && _turnMeasuring && _turnTicks >= 100) { Finish("TURN_WINDOW_RECORDED"); return; }
            if (_k.LineLost || _sm.currentState == AGVState.SAFE_STOP || _sm.currentState == AGVState.FAULT)
            { Finish("STOPPED"); return; }
            if (_kind != "MISSION" && _kind != "TURN" && _k.IsSegmentComplete) { Finish("EDGE_COMPLETED"); return; }
            if (_tick >= 24000) Finish("TIMEOUT_120S");
        }

        private Sample ReadSample()
        {
            return new Sample { tick = _tick, t = _tick * Time.fixedDeltaTime,
                ticksL = _k.LeftEncoder.Ticks, ticksR = _k.RightEncoder.Ticks,
                estX = _k.EstimatedPose.X, estZ = _k.EstimatedPose.Z, estYaw = _k.EstimatedPose.Yaw,
                x = _k.transform.position.x, z = _k.transform.position.z, yaw = _k.transform.eulerAngles.y,
                posMm = _ir.Reading.PosMm, omegaCommand = _k.OmegaCommandRadps, omegaActual = _k.ActualOmegaRadps,
                line = _ir.Reading.Status.ToString(), phase = _k.EdgeMotionPhase, state = _sm.currentState.ToString(), substate = _sm.currentSubstate.ToString() };
        }

        private void Finish(string outcome)
        {
            result.outcome = outcome;
            result.elapsedS = _tick * Time.fixedDeltaTime;
            result.endState = _sm.currentState.ToString();
            result.endSubstate = _sm.currentSubstate.ToString();
            result.endMissionStatus = _sm.activeMissionStatus.ToString();
            result.stopReason = _k.LineLost ? _k.LineLostReason : string.Join(",", _sm.activeAlarms);
            Vector3 error = _k.transform.position - _target; error.y = 0;
            result.endDistanceMm = error.magnitude * 1000;
            result.endHeadingDeg = Mathf.Abs(Mathf.DeltaAngle(_k.thetaDeg,
                _kind == "TURN" ? 90f : (_kind == "MISSION" && _dest == "E" ? 90f : 0f)));
            result.settledWithin2DistanceM = _tick - _lastOutside2Tick >= 100 ? _lastOutside2Distance : -1;
            result.poses.Add(ReadSample());
            result.endTicksL = _k.LeftEncoder.Ticks; result.endTicksR = _k.RightEncoder.Ticks;
            result.endEstimatedErrorMm = Math.Sqrt(Math.Pow(_k.EstimatedPose.X - _target.x, 2) + Math.Pow(_k.EstimatedPose.Z - _target.z, 2)) * 1000;
            var digestText = new System.Text.StringBuilder();
            foreach (Sample sample in result.poses) digestText.Append(JsonUtility.ToJson(sample)).Append('\n');
            using (var sha = System.Security.Cryptography.SHA256.Create())
                result.poseDigest = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(digestText.ToString()))).Replace("-", "");
            Running = false;
            Done = true;
            if (_kind != "MISSION")
            {
                _k.StopMotion(true);
                _k.vApproachMps = _originalApproach;
                _k.stateMachineControlled = true;
                _sm.enabled = true;
            }
        }

        private void MissionStatus(string id, string status, List<string> route, string reason)
        {
            if (!Running) return;
            result.missionStatuses.Add(_tick + ":" + status + ":" + reason);
            if (status == "COMPLETED") _completed = true;
        }

        private void Event(string name, Dictionary<string, object> data)
        {
            if (!Running) return;
            result.events.Add(_tick + ":" + name + ":" + (data.ContainsKey("node") ? data["node"] : ""));
            if (name == "node_reached") result.nodes.Add(new NodeMeasurement
            {
                node = data.ContainsKey("node") ? data["node"].ToString() : "",
                tick = _tick,
                positionErrorMm = _k.NodeArrivalErrorMm,
                headingErrorDeg = _k.NodeArrivalHeadingErrorDeg,
                firstNodeDistanceMm = _k.FirstNodeDistanceMm,
                creepDistanceM = _k.NodeCreepDistanceM,
                correctionMm = _k.LastRfidCorrectionMm, correctionVectorMm = _k.LastRfidCorrectionVectorMm,
                preRfidDriftMm = _k.LastPreRfidDriftMm, correctionCount = _k.RfidCorrectionCount
            });
        }

        private void Alarm(string code, string severity, string source, bool active, Dictionary<string, object> data)
        {
            if (!Running || !active) return;
            result.alarms.Add(_tick + ":" + code);
            if (code == "LINE_LOST" && _k.isTurningInPlace) result.lineLostAlarmsDuringTurn++;
        }

        public string ExportJson() => JsonUtility.ToJson(result);
    }
}
#endif

