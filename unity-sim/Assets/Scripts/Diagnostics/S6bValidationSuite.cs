#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using AGV.Controller;
using AGV.Core;
using AGV.Network;
using UnityEngine;

namespace AGV.Diagnostics
{
    /// <summary>Uji S6b eksplisit di Play Mode; komponen ini tidak disimpan ke scene.</summary>
    [DefaultExecutionOrder(400)]
    public sealed class S6bValidationSuite : MonoBehaviour
    {
        [Serializable] public sealed class RuntimeSnapshot
        {
            public AGVRuntimeParams parameters;
            public string contractVersion;
            public float fixedDeltaTime, telemetryHz;
            public int encoderCprTrue, encoderCprAssumed, leftModelCpr, rightModelCpr, odometryCpr;
            public float irOffsetM, nodeMarkerHalfM, creepMarginM, creepBudgetM, lineLostLimitM;
            public float rfidBeliefRadiusM, rfidPhysicalRadiusM, rfidSearchM;
            public float irMarkerPhysicalM;
            public double irSpotPhysicalMm, turnToleranceDeg;
            public int adcWhite, adcBlack;
            public float pidKp, pidKi, pidKd, pidWMax, psiAlignMaxDeg, gyroBiasGain;
            public List<AGVKinematics.ConsistencyCheck> consistency;
        }
        [Serializable] public sealed class LogEntry
        {
            public string test, type, message, stack;
        }
        private AGVKinematics _k;
        private AGVStateMachine _sm;
        private AGVMqttBridge _bridge;
        private SimpleMqttClient _mqtt;
        private SimpleMqttClient _telemetryReader;
        private S6bMotionProbe _probe;
        private readonly string[] _cases = { "C_BASE", "E1", "E2", "NODE_RETURN", "LOST_3", "LOST_8", "CPR_TRUE_5600" };
        private readonly List<string> _summaries = new List<string>();
        private int _index;
        private bool _armed, _snapshot, _legacyStage;
        private int _startupTicks, _legacyTicks;
        public bool Done { get; private set; }
        public string CurrentTest => _index < _cases.Length ? _cases[_index] : "LEGACY_TELEMETRY";
        public int TelemetryReceived { get; private set; }

        private void Awake()
        {
            _k = GetComponent<AGVKinematics>();
            _sm = GetComponent<AGVStateMachine>();
            _probe = GetComponent<S6bMotionProbe>();
            if (_probe == null) _probe = gameObject.AddComponent<S6bMotionProbe>();
            _bridge = FindFirstObjectByType<AGVMqttBridge>();
            _mqtt = FindFirstObjectByType<SimpleMqttClient>();
            Directory.CreateDirectory("S6bValidation");
            File.WriteAllText("S6bValidation/telemetry.ndjson", "");
            File.WriteAllText("S6bValidation/runtime-console.ndjson", "");
            Application.logMessageReceived += Log;
        }

        private void OnDestroy()
        {
            Application.logMessageReceived -= Log;
            if (_telemetryReader != null) _telemetryReader.OnMessageReceived -= Message;
        }

        public void AttachTelemetryReader(SimpleMqttClient reader)
        {
            if (_telemetryReader != null) _telemetryReader.OnMessageReceived -= Message;
            _telemetryReader = reader;
            _telemetryReader.OnMessageReceived += Message;
            _telemetryReader.Subscribe(_bridge.topicPrefix.TrimEnd('/') + "/telemetry", 0);
        }

        private void FixedUpdate()
        {
            if (Done || !_mqtt.IsConnected) return;
            if (!_snapshot)
            {
                SaveRuntimeSnapshot();
                _snapshot = true;
            }
            if (_index >= _cases.Length)
            {
                if (!_legacyStage)
                {
                    _legacyStage = true;
                    _legacyTicks = 0;
                    _k.useLegacyEdgeMotion = true;
                }
                if (++_legacyTicks >= 300)
                {
                    _k.useLegacyEdgeMotion = false;
                    _k.encoderCprTrue = 5880;
                    _k.ApplyRuntimeParamsFromContract();
                    _sm.SetPose("A", "A-B", "s6b_restore");
                    _k.CheckContractConsistency();
                    File.WriteAllText("S6bValidation/summaries.json", "[" + string.Join(",", _summaries) + "]");
                    Done = true;
                    Debug.Log("[S6b] Seluruh skenario selesai; parameter dunia dipulihkan.");
                }
                return;
            }
            if (_armed)
            {
                if (!_probe.Done) return;
                _summaries.Add(_probe.SummaryJson());
                _armed = false;
                _index++;
                return;
            }
            if (_startupTicks < 600) { _startupTicks++; return; }
            string destination = CurrentTest == "E1" || CurrentTest == "E2" ? "E" : "C";
            string result = _probe.Arm(CurrentTest, "A", destination, true, 0, 5880, false,
                CurrentTest == "CPR_TRUE_5600" ? 5600 : 5880);
            _armed = result == "ARMED";
            if (!_armed) Debug.LogWarning("[S6b] Probe belum siap: " + result);
        }

        private void SaveRuntimeSnapshot()
        {
            var ir = _k.irArray;
            var snapshot = new RuntimeSnapshot
            {
                parameters = _k.mapLoader.RuntimeParams,
                contractVersion = _k.mapLoader.loadedDefaultParams.contract_version,
                fixedDeltaTime = Time.fixedDeltaTime, telemetryHz = _bridge.telemetryHz,
                encoderCprTrue = _k.encoderCprTrue, encoderCprAssumed = _k.encoderCprAssumed,
                leftModelCpr = _k.LeftEncoder.EncoderCpr, rightModelCpr = _k.RightEncoder.EncoderCpr,
                odometryCpr = _k.EstimatedPose.EncoderCpr,
                irOffsetM = _k.irOffsetM, nodeMarkerHalfM = _k.nodeMarkerHalfM,
                creepMarginM = _k.creepMarginM, creepBudgetM = _k.NodeCreepBudgetM,
                lineLostLimitM = _k.lineLostLimitM,
                rfidBeliefRadiusM = _k.rfidReadRadiusM, rfidPhysicalRadiusM = _k.sensors.rfidToleranceM,
                rfidSearchM = _k.rfidSearchM, irMarkerPhysicalM = ir.nodeMarkerSizeM,
                irSpotPhysicalMm = IrLineSensorModel.SpotDiameterMm,
                turnToleranceDeg = _k.TurnController.HeadingToleranceDeg,
                adcWhite = ir.adcWhite, adcBlack = ir.adcBlack,
                pidKp = _k.pidKp, pidKi = _k.pidKi, pidKd = _k.pidKd, pidWMax = _k.pidWMax,
                psiAlignMaxDeg = _k.psiAlignMaxDeg, gyroBiasGain = _k.gyroBiasGain,
                consistency = _k.CheckContractConsistency(false)
            };
            File.WriteAllText("S6bValidation/runtime-parameters.json", JsonUtility.ToJson(snapshot, true));
        }

        private void Message(MqttIncomingMessage message)
        {
            if (message.Topic != _bridge.topicPrefix.TrimEnd('/') + "/telemetry") return;
            TelemetryReceived++;
            File.AppendAllText("S6bValidation/telemetry.ndjson", message.Payload + "\n");
            string name = null;
            if (_legacyStage) name = "telemetry-legacy.json";
            else if (message.Payload.Contains("\"status\":\"LOST\"")) name = "telemetry-lost.json";
            else if (message.Payload.Contains("\"state\":\"MOVING\"") &&
                message.Payload.Contains("\"status\":\"LINE\"")) name = "telemetry-moving.json";
            if (name != null && !File.Exists("S6bValidation/" + name))
                File.WriteAllText("S6bValidation/" + name, message.Payload);
        }

        private void Log(string message, string stack, LogType type)
        {
            if (type == LogType.Log) return;
            File.AppendAllText("S6bValidation/runtime-console.ndjson", JsonUtility.ToJson(new LogEntry
                { test = CurrentTest, type = type.ToString(), message = message, stack = stack }) + "\n");
        }
    }
}
#endif
