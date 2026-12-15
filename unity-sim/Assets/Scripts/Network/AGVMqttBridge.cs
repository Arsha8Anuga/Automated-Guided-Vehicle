using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using AGV.Core;
using AGV.Controller;
using AGV.Navigation;

namespace AGV.Network
{
    /// <summary>
    /// Bridge Komunikasi MQTT AGV (Bagian 7, 9b, 12 Kontrak Protokol, IF-14..IF-23):
    /// - Mem-publish:
    ///   * `agv/1/telemetry` (5-10 Hz, QoS 0) lengkap dengan posisi terinterpolasi p = p_A + (s / l_AB) * (p_B - p_A)
    ///   * `agv/1/status` (retained, QoS 1, 1 Hz + saat state/mode berubah)
    ///   * `agv/1/supervisor` (QoS 1, 1 Hz)
    ///   * `agv/1/event`, `agv/1/alarm`, `agv/1/mission/status`, `agv/1/cmd/ack`, `agv/1/map/ack` (QoS 1)
    /// - Men-subscribe & mengeksekusi:
    ///   * `agv/1/mission`
    ///   * `agv/1/cmd` (seluruh 18 jenis perintah dengan idempotensi `cmd_id` sesuai IF-22)
    ///   * `arena/edges`
    ///   * `arena/map`
    /// </summary>
    public class AGVMqttBridge : MonoBehaviour
    {
        [Header("Referensi Komponen")]
        public SimpleMqttClient mqttClient;
        public AGVStateMachine stateMachine;
        public AGVKinematics kinematics;
        public AGVSensors sensors;
        public DijkstraRouter router;
        public MapLoader mapLoader;

        [Header("Identitas Simulator (Kontrak v1.1 bagian 7)")]
        // Prefix topik: "agv/1" = simulator MENGGANTIKAN AGV fisik yang belum ada;
        //               "sim/1" = simulator berjalan BERDAMPINGAN dengan AGV fisik.
        public string topicPrefix = "agv/1";
        // Setiap payload membawa "source": "sim" supaya backend tidak mencampurnya dengan data AGV nyata.
        public string dataSource = "sim";

        [Header("Kredensial Broker MQTT (IF-15: Akun Simulator)")]
        // PERHATIAN ACL: akun `sim` hanya boleh membaca/menulis di bawah sim/#.
        // Akun `sim` hanya untuk prefix "sim/1". Dengan prefix "agv/1" dan akun bawaan,
        // Awake() otomatis memakai akun `hp` (simulator menggantikan AGV fisik).
        public string mqttUsername = "sim";
        public string mqttPassword = "sim123";

        [Header("Frekuensi Publikasi (Bagian 7 Kontrak Protokol)")]
        [Range(5f, 10f)]
        public float telemetryHz = 8f; // 5-10 Hz (default 8 Hz)
        public float statusHz = 1f;    // 1 Hz + saat berubah
        public float supervisorHz = 1f; // 1 Hz

        [Header("Versi Firmware Digital Twin")]
        public string fwStm = "0.4.1";
        public string fwEsp = "0.3.0";
        public string fwHp = "0.5.2";

        // Counter sekuens monotonik per topik (envelope.seq)
        private readonly Dictionary<string, int> _seqCounters = new Dictionary<string, int>();
        private int _alarmCounter = 1;
        private readonly Dictionary<string, string> _activeAlarmIdsByCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Cache idempotensi perintah cmd_id -> (result, reason) sesuai IF-22
        private readonly Dictionary<string, (string result, string reason)> _processedCommands =
            new Dictionary<string, (string result, string reason)>();
        // Urutan cmd_id untuk membatasi ukuran cache: `manual_vel` datang 10 Hz dengan cmd_id unik,
        // sehingga tanpa batas cache ini tumbuh terus selama simulator berjalan.
        private readonly Queue<string> _processedCommandOrder = new Queue<string>();
        private const int MAX_PROCESSED_COMMANDS = 512;

        private float _telemetryTimer = 0f;
        private float _statusTimer = 0f;
        private float _supervisorTimer = 0f;
        private bool _hasPendingAutoStationPublish = false;
        private bool _pendingAutoStationValue = false;

        private void Awake()
        {
            if (mqttClient == null) mqttClient = GetComponent<SimpleMqttClient>();
            if (mqttClient == null) mqttClient = FindObjectOfType<SimpleMqttClient>();
            topicPrefix = NormalizeTopicPrefix(topicPrefix);
            if (string.IsNullOrEmpty(dataSource)) dataSource = "sim";
            // Akun bawaan 'sim' hanya diizinkan ACL di bawah sim/#. Bila prefix bukan sim/
            // (simulator menggantikan AGV fisik di agv/1) dan akun masih bawaan, pakai akun 'hp'
            // supaya publish tidak ditolak broker secara diam-diam.
            if (mqttUsername == "sim" && mqttPassword == "sim123" && !topicPrefix.StartsWith("sim/"))
            {
                Debug.Log($"[AGVMqttBridge] topicPrefix '{topicPrefix}' bukan sim/: akun broker otomatis diganti ke 'hp' (mode pengganti AGV).");
                mqttUsername = "hp";
                mqttPassword = "hp123";
            }
            if (mqttClient != null)
            {
                if (!string.IsNullOrEmpty(mqttUsername)) mqttClient.username = mqttUsername;
                if (!string.IsNullOrEmpty(mqttPassword)) mqttClient.password = mqttPassword;

                // Topik & payload koneksi (LWT) mengikuti prefix dan source simulator
                mqttClient.lwtTopic = AgvTopic("conn/hp");
                mqttClient.espConnTopic = AgvTopic("conn/esp");
                mqttClient.lwtOfflinePayload = BuildConnPayload("hp", "offline", 0);
                mqttClient.onlinePayload = BuildConnPayload("hp", "online", 1);
                mqttClient.espOnlinePayload = BuildConnPayload("esp", "online", 1);
            }
            if (mqttUsername == "sim" && !topicPrefix.StartsWith("sim/"))
            {
                Debug.LogWarning(
                    $"[AGVMqttBridge] Akun broker 'sim' dipakai dengan topicPrefix '{topicPrefix}'. " +
                    "ACL Mosquitto hanya mengizinkan akun 'sim' di bawah sim/#, jadi pesan akan ditolak broker. " +
                    "Pakai topicPrefix 'sim/1', atau akun 'hp' bila simulator menggantikan AGV fisik di 'agv/1'.");
            }
            if (stateMachine == null) stateMachine = GetComponent<AGVStateMachine>();
            if (stateMachine == null) stateMachine = FindObjectOfType<AGVStateMachine>();
            if (kinematics == null) kinematics = GetComponent<AGVKinematics>();
            if (sensors == null) sensors = GetComponent<AGVSensors>();
            if (router == null) router = GetComponent<DijkstraRouter>();
            if (mapLoader == null) mapLoader = FindObjectOfType<MapLoader>();
        }

        private void OnEnable()
        {
            if (mqttClient != null)
            {
                mqttClient.OnConnected += HandleMqttConnected;
                mqttClient.OnMessageReceived += HandleMqttMessageReceived;
            }

            if (stateMachine != null)
            {
                stateMachine.OnStateChanged += PublishStatusNow;
                stateMachine.OnMissionStatusUpdated += PublishMissionStatus;
                stateMachine.OnEventTriggered += PublishDiscreteEvent;
                stateMachine.OnAlarmStateChanged += PublishAlarmNotification;
                stateMachine.OnAutoStationModeChanged += PublishAutoStationMode;
            }
        }

        private void OnDisable()
        {
            if (mqttClient != null)
            {
                mqttClient.OnConnected -= HandleMqttConnected;
                mqttClient.OnMessageReceived -= HandleMqttMessageReceived;
            }

            if (stateMachine != null)
            {
                stateMachine.OnStateChanged -= PublishStatusNow;
                stateMachine.OnMissionStatusUpdated -= PublishMissionStatus;
                stateMachine.OnEventTriggered -= PublishDiscreteEvent;
                stateMachine.OnAlarmStateChanged -= PublishAlarmNotification;
                stateMachine.OnAutoStationModeChanged -= PublishAutoStationMode;
            }
        }

        private void Start()
        {
            if (GetComponent<AGVExploration>() == null) gameObject.AddComponent<AGVExploration>();
            RegisterSubscriptions();
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            bool connected = mqttClient != null && mqttClient.IsConnected;
            if (stateMachine != null)
            {
                stateMachine.NotifyMqttConnectionState(connected, dt);
            }

            if (!connected) return;

            _telemetryTimer += dt;
            _statusTimer += dt;
            _supervisorTimer += dt;

            float telemetryInterval = 1f / Mathf.Clamp(telemetryHz, 5f, 10f);
            if (_telemetryTimer >= telemetryInterval)
            {
                _telemetryTimer = 0f;
                PublishTelemetry();
            }

            if (_statusTimer >= (1f / Mathf.Max(0.2f, statusHz)))
            {
                _statusTimer = 0f;
                PublishStatusNow();
            }

            if (_supervisorTimer >= (1f / Mathf.Max(0.2f, supervisorHz)))
            {
                _supervisorTimer = 0f;
                PublishSupervisorStatus();
            }
        }

        private void RegisterSubscriptions()
        {
            if (mqttClient == null) return;
            mqttClient.SubscribeMultiple(new[]
            {
                new KeyValuePair<string, byte>(AgvTopic("mission"), 1),
                new KeyValuePair<string, byte>(AgvTopic("cmd"), 1),
                new KeyValuePair<string, byte>("arena/edges", 1),
                new KeyValuePair<string, byte>("arena/map", 1),
                new KeyValuePair<string, byte>("arena/map/active", 1),
                new KeyValuePair<string, byte>("arena/demo/auto_station", 1)
            });
        }

        private void HandleMqttConnected()
        {
            var exploration = GetComponent<AGVExploration>();
            if (exploration != null && exploration.Status != "IDLE") exploration.Publish();
            RegisterSubscriptions();
            PublishStatusNow();
            PublishSupervisorStatus();

            if (_hasPendingAutoStationPublish)
            {
                _hasPendingAutoStationPublish = false;
                PublishAutoStationMode(_pendingAutoStationValue);
            }
        }

        // =====================================================================
        // Prefix Topik & Penanda Sumber Data (Kontrak v1.1)
        // =====================================================================

        private static string NormalizeTopicPrefix(string prefix)
        {
            string p = string.IsNullOrEmpty(prefix) ? "agv/1" : prefix.Trim();
            p = p.Trim('/');
            return p.Length == 0 ? "agv/1" : p;
        }

        /// <summary>Topik AGV lengkap, mis. `AgvTopic("telemetry")` -> `agv/1/telemetry` atau `sim/1/telemetry`.</summary>
        private string AgvTopic(string suffix)
        {
            return topicPrefix + "/" + suffix;
        }

        private string BuildConnPayload(string src, string status, int seq)
        {
            return $"{{\"v\":1,\"ts\":0,\"seq\":{seq},\"src\":\"{src}\",\"source\":\"{EscapeJson(dataSource)}\",\"status\":\"{status}\"}}";
        }

        /// <summary>
        /// Mem-publish ke `<topicPrefix>/<suffix>` dan menyisipkan `"source":"sim"` di awal objek JSON,
        /// sehingga SETIAP payload simulator membawa penanda sumber data.
        /// </summary>
        private void PublishToAgv(string suffix, string json, byte qos, bool retain)
        {
            if (mqttClient == null || string.IsNullOrEmpty(json)) return;
            string tagged = json.StartsWith("{")
                ? "{\"source\":\"" + EscapeJson(dataSource) + "\"," + json.Substring(1)
                : json;
            mqttClient.Publish(AgvTopic(suffix), tagged, qos, retain);
        }

        // =====================================================================
        // Publikasi Pesan AGV -> Server (Bagian 7 Kontrak Protokol)
        // =====================================================================

        /// <summary>
        /// Mem-publish `agv/1/telemetry` (QoS 0, retain=false, 5-10 Hz).
        /// </summary>
        public void PublishTelemetry()
        {
            if (mqttClient == null || !mqttClient.IsConnected || stateMachine == null || kinematics == null || sensors == null)
            {
                return;
            }

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/telemetry");

            string stateStr = stateMachine.currentState.ToString();
            string substateJson = stateMachine.currentSubstate == AGVSubstate.NONE
                ? "null"
                : $"\"{stateMachine.currentSubstate}\"";
            string stmStateStr = stateMachine.stmState.ToString();
            string modeStr = stateMachine.currentMode.ToString();
            string missionIdJson = string.IsNullOrEmpty(stateMachine.activeMissionId)
                ? "null"
                : $"\"{EscapeJson(stateMachine.activeMissionId)}\"";
            string stepJson = string.IsNullOrEmpty(stateMachine.activeMissionStep)
                ? "null"
                : $"\"{EscapeJson(stateMachine.activeMissionStep)}\"";

            // Pose: jika sedang berjalan di atas edge, node=null & edge=["A","B"] beserta interpolasi p = p_A + (s / l_AB)*(p_B - p_A)
            bool onEdge = stateMachine.currentState == AGVState.MOVING &&
                          (stateMachine.currentSubstate == AGVSubstate.FOLLOW_LINE ||
                           stateMachine.currentSubstate == AGVSubstate.APPROACH_NODE ||
                           stateMachine.currentSubstate == AGVSubstate.RETURNING) ||
                          stateMachine.currentState == AGVState.WAIT_OBSTACLE;

            string poseNodeJson = onEdge ? "null" : $"\"{EscapeJson(stateMachine.currentNode)}\"";
            string poseEdgeJson = onEdge
                ? $"[\"{EscapeJson(kinematics.edgeNodeA)}\",\"{EscapeJson(kinematics.edgeNodeB)}\"]"
                : "null";

            var explorer = GetComponent<AGVExploration>();
            if (explorer != null && explorer.Running)
            {
                // Tujuan belum diketahui ketika sedang mencari RFID berikutnya.
                poseEdgeJson = "null";
                if (explorer.Phase == "FOLLOW" || explorer.Phase == "CENTER" || explorer.Phase == "ARRIVE")
                    poseNodeJson = "null";
            }

            float socFraction = Mathf.Clamp01(sensors.socPercent / 100f);
            string routeJson = FormatStringArrayJson(stateMachine.activeRoute);

            var sb = new StringBuilder(512);
            sb.Append('{');
            sb.Append($"\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\",");
            sb.Append($"\"state\":\"{stateStr}\",\"substate\":{substateJson},\"stm_state\":\"{stmStateStr}\",\"mode\":\"{modeStr}\",");
            sb.Append($"\"mission_id\":{missionIdJson},\"step\":{stepJson},");
            sb.Append("\"pose\":{");
            sb.Append($"\"node\":{poseNodeJson},\"edge\":{poseEdgeJson},");
            sb.Append($"\"s_cm\":{F1(kinematics.sCm)},\"x_cm\":{F1(kinematics.xCm)},\"y_cm\":{F1(kinematics.yCm)},\"theta_deg\":{F1(kinematics.thetaDeg)}");
            sb.Append("},");
            sb.Append($"\"vel\":{{\"v_mms\":{kinematics.vMms},\"w_mrads\":{kinematics.wMrads}}},");
            sb.Append($"\"battery\":{{\"soc\":{F2(socFraction)},\"v\":{F2(sensors.voltageV)},\"i_a\":{F2(sensors.currentA)},\"level\":\"{sensors.batteryLevel}\"}},");
            sb.Append($"\"payload\":{{\"present\":{BoolJson(sensors.isPayloadPresent)},\"weight_g\":{Mathf.RoundToInt(sensors.payloadWeightG)}}},");
            sb.Append($"\"temp_c\":{{\"driver\":{F1(sensors.tempDriverC)},\"battery\":{F1(sensors.tempBatteryC)}}},");
            // Kontrak v1.2: model fisik tidak tersedia pada mode gerak legacy.
            var ir = kinematics.irArray;
            bool positionValid = ir != null && ir.Ready && ir.Reading.Valid &&
                !double.IsNaN(ir.Reading.PosMm) && !double.IsInfinity(ir.Reading.PosMm);
            string lineStatus = ir != null && ir.Ready ? ir.Reading.Status.ToString() : "LOST";
            string positionJson = positionValid ? ir.Reading.PosMm.ToString("R", CultureInfo.InvariantCulture) : "null";
            sb.Append($"\"line\":{{\"status\":\"{lineStatus}\",\"pos_mm\":{positionJson}}},");
            if (!kinematics.useLegacyEdgeMotion)
            {
                sb.Append($"\"enc\":{{\"ticks_l\":{kinematics.LeftEncoder.Ticks},\"ticks_r\":{kinematics.RightEncoder.Ticks},\"cpr\":{kinematics.EstimatedPose.EncoderCpr}}},");
                sb.Append($"\"imu\":{{\"yaw_deg\":{Mathf.DeltaAngle(0f, (float)(90 - kinematics.Imu.Yaw * 180 / Math.PI)).ToString("R", CultureInfo.InvariantCulture)},\"bias_est_dps\":{(-kinematics.Imu.BiasEstimateDps).ToString("R", CultureInfo.InvariantCulture)}}},");
                sb.Append("\"ml\":{\"anomaly_score\":null},");
            }
            sb.Append($"\"route\":{routeJson},\"rssi_dbm\":-56");
            sb.Append('}');

            PublishToAgv("telemetry", sb.ToString(), 0, false);
        }

        /// <summary>
        /// Mem-publish `agv/1/status` (QoS 1, retain=true, 1 Hz + saat berubah).
        /// </summary>
        public void PublishStatusNow()
        {
            if (mqttClient == null || !mqttClient.IsConnected || stateMachine == null) return;

            stateMachine.RefreshReadiness();
            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/status");
            string alarmsJson = FormatStringArrayJson(stateMachine.activeAlarms);

            var sb = new StringBuilder(320);
            sb.Append('{');
            sb.Append($"\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\",");
            sb.Append($"\"state\":\"{stateMachine.currentState}\",");
            sb.Append($"\"mode\":\"{stateMachine.currentMode}\",");
            sb.Append($"\"ready\":{BoolJson(stateMachine.isReady)},");
            sb.Append($"\"pose_valid\":{BoolJson(stateMachine.poseValid)},");
            sb.Append($"\"map_version\":{stateMachine.activeMapVersion},");
            sb.Append($"\"active_alarms\":{alarmsJson},");
            sb.Append($"\"fw\":{{\"stm\":\"{EscapeJson(fwStm)}\",\"esp\":\"{EscapeJson(fwEsp)}\",\"hp\":\"{EscapeJson(fwHp)}\"}}");
            sb.Append('}');

            PublishToAgv("status", sb.ToString(), 1, true);
        }

        /// <summary>
        /// Mem-publish `agv/1/supervisor` (QoS 1, retain=false, 1 Hz).
        /// </summary>
        public void PublishSupervisorStatus()
        {
            if (mqttClient == null || !mqttClient.IsConnected || stateMachine == null) return;

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/supervisor");
            float vBat = sensors != null ? sensors.voltageV : 13.2f;
            bool safeOk = stateMachine.currentState != AGVState.E_STOP &&
                          stateMachine.currentState != AGVState.FAULT &&
                          stateMachine.currentState != AGVState.LOW_BATTERY;

            string json =
                $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"esp\"," +
                $"\"esp_state\":\"{stateMachine.espState}\",\"hp_alive\":true,\"stm_alive\":true," +
                $"\"safe_ok\":{BoolJson(safeOk)},\"v_baterai\":{F2(vBat)}}}";

            PublishToAgv("supervisor", json, 1, false);
        }

        /// <summary>
        /// Mem-publish `agv/1/mission/status` (QoS 1, retain=false).
        /// </summary>
        public void PublishMissionStatus(string missionId, string status, List<string> route, string reason)
        {
            if (mqttClient == null || !mqttClient.IsConnected || string.IsNullOrEmpty(missionId)) return;

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/mission/status");
            string routeJson = FormatStringArrayJson(route);
            string reasonJson = string.IsNullOrEmpty(reason) ? "null" : $"\"{EscapeJson(reason)}\"";

            string json =
                $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\"," +
                $"\"mission_id\":\"{EscapeJson(missionId)}\",\"status\":\"{EscapeJson(status)}\"," +
                $"\"route\":{routeJson},\"reason\":{reasonJson}}}";

            PublishToAgv("mission/status", json, 1, false);
        }

        /// <summary>
        /// Mem-publish `agv/1/event` (QoS 1, retain=false).
        /// </summary>
        public void PublishDiscreteEvent(string eventType, Dictionary<string, object> data)
        {
            if (mqttClient == null || !mqttClient.IsConnected || string.IsNullOrEmpty(eventType)) return;

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/event");
            string dataJson = SerializeDictionaryJson(data);

            string json =
                $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\"," +
                $"\"event\":\"{EscapeJson(eventType)}\",\"data\":{dataJson}}}";

            PublishToAgv("event", json, 1, false);
        }

        /// <summary>
        /// Mem-publish `agv/1/alarm` (QoS 1, retain=false).
        /// </summary>
        public void PublishAlarmNotification(string code, string severity, string source, bool active, Dictionary<string, object> data)
        {
            if (mqttClient == null || !mqttClient.IsConnected || string.IsNullOrEmpty(code)) return;

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/alarm");
            string alarmId;
            if (active)
            {
                if (!_activeAlarmIdsByCode.TryGetValue(code, out alarmId))
                {
                    alarmId = $"A-{_alarmCounter++:D6}";
                    _activeAlarmIdsByCode[code] = alarmId;
                }
            }
            else
            {
                if (_activeAlarmIdsByCode.TryGetValue(code, out string existingId))
                {
                    alarmId = existingId;
                    _activeAlarmIdsByCode.Remove(code);
                }
                else
                {
                    alarmId = $"A-{_alarmCounter++:D6}";
                }
            }

            string src = string.IsNullOrEmpty(source) ? "stm" : source.ToLowerInvariant();
            string dataJson = SerializeDictionaryJson(data);

            string json =
                $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"{EscapeJson(src)}\"," +
                $"\"alarm_id\":\"{alarmId}\",\"code\":\"{EscapeJson(code)}\"," +
                $"\"severity\":\"{EscapeJson(severity)}\",\"active\":{BoolJson(active)},\"data\":{dataJson}}}";

            PublishToAgv("alarm", json, 1, false);
        }

        /// <summary>
        /// Mem-publish `agv/1/cmd/ack` (QoS 1, retain=false).
        /// </summary>
        public void PublishCommandAck(string cmdId, string result, string reason)
        {
            if (mqttClient == null || !mqttClient.IsConnected || string.IsNullOrEmpty(cmdId)) return;

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/cmd/ack");
            string reasonJson = string.IsNullOrEmpty(reason) ? "null" : $"\"{EscapeJson(reason)}\"";

            string json =
                $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\"," +
                $"\"cmd_id\":\"{EscapeJson(cmdId)}\",\"result\":\"{EscapeJson(result)}\",\"reason\":{reasonJson}}}";

            PublishToAgv("cmd/ack", json, 1, false);
        }

        /// <summary>
        /// Mem-publish `agv/1/map/ack` (QoS 1, retain=false).
        /// </summary>
        public void PublishMapAck(int mapVersion, string sha256, string result, string reason)
        {
            if (mqttClient == null || !mqttClient.IsConnected) return;

            long ts = EpochMsUtc();
            int seq = NextSeq("agv/1/map/ack");
            string reasonJson = string.IsNullOrEmpty(reason) ? "null" : $"\"{EscapeJson(reason)}\"";

            string json =
                $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\"," +
                $"\"map_version\":{mapVersion},\"sha256\":\"{EscapeJson(sha256 ?? string.Empty)}\"," +
                $"\"result\":\"{EscapeJson(result)}\",\"reason\":{reasonJson}}}";

            PublishToAgv("map/ack", json, 1, false);
        }

        // =====================================================================
        // Pemrosesan Pesan Masuk Server -> AGV
        // =====================================================================

        private void HandleMqttMessageReceived(MqttIncomingMessage msg)
        {
            if (string.IsNullOrEmpty(msg.Topic) || string.IsNullOrEmpty(msg.Payload)) return;

            // Topik mission/cmd mengikuti topicPrefix (agv/1 atau sim/1); arena/* dipakai bersama
            if (msg.Topic == AgvTopic("mission"))
            {
                HandleIncomingMission(msg.Payload);
            }
            else if (msg.Topic == AgvTopic("cmd"))
            {
                HandleIncomingCommand(msg.Payload);
            }
            else if (msg.Topic == "arena/edges")
            {
                HandleIncomingArenaEdges(msg.Payload);
            }
            else if (msg.Topic == "arena/map/active")
            {
                HandleIncomingTerrain(msg.Payload);
            }
            else if (msg.Topic == "arena/map")
            {
                HandleIncomingArenaMap(msg.Payload);
            }
            else if (msg.Topic == "arena/demo/auto_station")
            {
                HandleIncomingAutoStation(msg.Payload);
            }
        }

        private void HandleIncomingMission(string json)
        {
            if (stateMachine == null) return;
            var mission = JsonUtility.FromJson<MissionAssignment>(json);
            if (mission == null || string.IsNullOrEmpty(mission.mission_id)) return;

            stateMachine.AcceptMission(mission, out _);
        }

        [Serializable]
        private class CommandEnvelopeDto
        {
            public string cmd_id;
            public string type;
            public string by;
            public CommandArgsDto args;
        }

        [Serializable]
        private class CommandArgsDto
        {
            public string mode;
            public string node;
            public string facing_edge;
            public string choice;
            public string follow_up;
            public string key;
            public float value;
            public float v;
            public float w;
            public float v_mms;
            public float w_mrads;
            public List<string> nodes;
        }

        private void HandleIncomingCommand(string json)
        {
            if (stateMachine == null) return;

            CommandEnvelopeDto cmd = JsonUtility.FromJson<CommandEnvelopeDto>(json);
            if (cmd == null || string.IsNullOrEmpty(cmd.type)) return;

            string cmdId = string.IsNullOrEmpty(cmd.cmd_id) ? $"C-{Guid.NewGuid().ToString("N").Substring(0, 6)}" : cmd.cmd_id;

            // Idempotensi cmd_id sesuai IF-22: jika cmd_id sudah pernah diproses, balas ack yang sama tanpa eksekusi ulang
            if (_processedCommands.TryGetValue(cmdId, out var prevAck))
            {
                PublishCommandAck(cmdId, prevAck.result, prevAck.reason);
                return;
            }

            CommandArgsDto args = cmd.args ?? new CommandArgsDto();
            bool ok = true;
            string reason = null;
            string ackResult = "done";

            switch (cmd.type.Trim().ToLowerInvariant())
            {
                case "explore_start":
                    ok = GetComponent<AGVExploration>().Begin(out reason);
                    ackResult = ok ? "accepted" : "rejected";
                    break;
                case "explore_stop":
                    ok = GetComponent<AGVExploration>().StopAtNextNode(out reason);
                    break;
                case "start":
                    ok = stateMachine.StartCommand(out reason);
                    ackResult = ok ? "accepted" : "rejected";
                    break;

                case "pause":
                    ok = stateMachine.PauseAGV(out reason);
                    break;

                case "resume":
                    ok = stateMachine.ResumeAGV(out reason);
                    break;

                case "stop":
                    ok = stateMachine.StopSafe(out reason);
                    break;

                case "reset_fault":
                    ok = stateMachine.ResetFaultCommand(out reason);
                    break;

                case "set_mode":
                    ok = stateMachine.SetMode(args.mode, out reason);
                    break;

                case "set_pose":
                    ok = stateMachine.SetPose(args.node, args.facing_edge, cmd.by);
                    if (!ok) reason = "SET_POSE_REJECTED (AGV bergerak / FAULT / mission aktif / node tidak dikenal)";
                    break;

                case "confirm_loaded":
                    ok = stateMachine.ConfirmLoaded(out reason);
                    break;

                case "confirm_unloaded":
                    ok = stateMachine.ConfirmUnloaded(out reason);
                    break;

                case "decision":
                    ok = stateMachine.ApplyOperatorDecision(args.choice, out reason);
                    break;

                case "cancel_mission":
                    ok = stateMachine.CancelMissionCommand(args.follow_up, out reason);
                    break;

                case "queue_set":
                    stateMachine.semiAutoQueue.Clear();
                    if (args.nodes != null) stateMachine.semiAutoQueue.AddRange(args.nodes);
                    break;

                case "queue_append":
                    if (args.nodes != null) stateMachine.semiAutoQueue.AddRange(args.nodes);
                    else if (!string.IsNullOrEmpty(args.node)) stateMachine.semiAutoQueue.Add(args.node);
                    break;

                case "queue_clear":
                    stateMachine.semiAutoQueue.Clear();
                    break;

                case "manual_vel":
                    float vMps = Mathf.Abs(args.v) > 0.0001f ? args.v : (args.v_mms / 1000f);
                    float wRads = Mathf.Abs(args.w) > 0.0001f ? args.w : (args.w_mrads / 1000f);
                    ok = stateMachine.ApplyManualVelocityCommand(vMps, wRads, out reason);
                    break;

                case "learn_node":
                    string learnedNode = string.IsNullOrEmpty(args.node) ? stateMachine.currentNode : args.node;
                    string uid = sensors != null ? sensors.lastRfidUid : "04A10001";
                    PublishDiscreteEvent("node_learned", new Dictionary<string, object>
                    {
                        { "node", learnedNode },
                        { "rfid_uid", uid }
                    });
                    break;

                case "set_param":
                    ok = stateMachine.ApplyRuntimeParameter(args.key, args.value, out reason);
                    break;

                case "shutdown_hp":
                    ok = stateMachine.StopSafe(out reason);
                    break;

                default:
                    ok = false;
                    reason = $"UNSUPPORTED_CMD_TYPE ({cmd.type})";
                    break;
            }

            if (!ok)
            {
                ackResult = "rejected";
            }

            if (!_processedCommands.ContainsKey(cmdId))
            {
                _processedCommandOrder.Enqueue(cmdId);
                while (_processedCommandOrder.Count > MAX_PROCESSED_COMMANDS)
                {
                    _processedCommands.Remove(_processedCommandOrder.Dequeue());
                }
            }
            _processedCommands[cmdId] = (ackResult, reason);
            PublishCommandAck(cmdId, ackResult, reason);
            PublishStatusNow();
            PublishTelemetry();
        }

        [Serializable]
        private class ArenaEdgesEnvelopeDto
        {
            public int map_version = 1;
            public List<MapEdgeData> edges = new List<MapEdgeData>();
        }

        private void HandleIncomingArenaEdges(string json)
        {
            if (router == null) return;
            var payload = JsonUtility.FromJson<ArenaEdgesEnvelopeDto>(json);
            if (payload == null || payload.edges == null) return;

            foreach (MapEdgeData edge in payload.edges)
            {
                if (edge == null || string.IsNullOrEmpty(edge.id)) continue;
                router.SetEdgeBlocked(edge.id, edge.blocked, edge.source, edge.urgent, edge.repeat_count, edge.reopen_at_ts);
            }
        }

        [Serializable]
        private class ArenaMapEnvelopeDto
        {
            public int map_version = 1;
            public string sha256;
            public string state;
            public MapContract map;
        }

        [Serializable]
        private class TerrainEnvelopeDto
        {
            public string target_source, request_id, sha256, map_id, name, start_node;
            public int map_version;
            public MapContract ground_truth_map, reviewed_map;
            public string reviewed_sha256;
        }

        private void HandleIncomingTerrain(string json)
        {
            var payload = JsonUtility.FromJson<TerrainEnvelopeDto>(json);
            if (payload == null || payload.target_source != "sim" || dataSource != "sim" || payload.ground_truth_map == null) return;
            if (string.IsNullOrEmpty(payload.request_id) || string.IsNullOrEmpty(payload.sha256) || payload.map_version < 1) return;
            string result = "LOADED", reason = null;
            try
            {
                var terrain = AGV.Environment.AGVTerrainManager.EnsureInstance();
                if (terrain.LastRequestId != payload.request_id)
                {
                    terrain.ApplyRemoteTerrain(payload.map_id, payload.name, payload.map_version,
                        payload.start_node, false, payload.ground_truth_map, null);
                    terrain.LastRequestId = payload.request_id;
                }
                if (payload.reviewed_map != null && payload.reviewed_map.map_version > payload.map_version)
                    HandleIncomingArenaMap(JsonUtility.ToJson(new ArenaMapEnvelopeDto {
                        map_version = payload.reviewed_map.map_version, sha256 = payload.reviewed_sha256,
                        state = "ACTIVE", map = payload.reviewed_map }));
            }
            catch (Exception ex) { result = "REJECTED"; reason = ex.Message; }
            PublishDiscreteEvent("terrain_loaded", new Dictionary<string, object> {
                {"request_id",payload.request_id},{"sha256",payload.sha256},{"result",result},{"reason",reason},
                {"map_version",payload.map_version},{"map_id",payload.map_id} });
            PublishStatusNow();
        }

        private void HandleIncomingArenaMap(string json)
        {
            var payload = JsonUtility.FromJson<ArenaMapEnvelopeDto>(json);
            if (payload == null || payload.map == null) return;
            var terrain = AGV.Environment.AGVTerrainManager.Instance;
            if (terrain != null && terrain.RequiresReview && payload.map_version <= terrain.ActiveMapVersion)
            { PublishMapAck(payload.map_version, payload.sha256, "REJECTED", "TERRAIN_REVIEW_REQUIRED"); return; }

            // Peta versi ini sudah dimuat (pesan retained `arena/map` datang lagi setiap kali tersambung):
            // cukup ack ulang LOADED. Dulu, bila AGV sedang menjalankan mission, pesan ulang ini dibalas
            // REJECTED (AGV_BUSY) sehingga peta yang SEDANG AKTIF bisa ditandai ditolak di server.
            bool sameMapAlreadyLoaded = stateMachine != null &&
                                        mapLoader != null && mapLoader.loadedMap != null &&
                                        mapLoader.loadedMap.map_version == payload.map_version &&
                                        stateMachine.activeMapVersion == payload.map_version;
            if (sameMapAlreadyLoaded)
            {
                PublishMapAck(payload.map_version, payload.sha256, "LOADED", null);
                return;
            }

            if (stateMachine != null &&
                stateMachine.currentState != AGVState.IDLE &&
                stateMachine.currentState != AGVState.BOOT &&
                stateMachine.currentState != AGVState.POSE_UNKNOWN &&
                stateMachine.currentState != AGVState.VERIFY_POSE)
            {
                PublishMapAck(payload.map_version, payload.sha256, "REJECTED", "AGV_BUSY");
                return;
            }

            if (mapLoader != null && !mapLoader.ApplyMapFromServer(payload.map, payload.map_version))
            {
                PublishMapAck(payload.map_version, payload.sha256, "REJECTED", "MAP_EMPTY");
                return;
            }

            if (stateMachine != null)
            {
                if (terrain != null) terrain.MarkReviewed(payload.map_version);
                stateMachine.NotifyMapLoaded(payload.map_version);
            }

            PublishMapAck(payload.map_version, payload.sha256, "LOADED", null);
            PublishStatusNow();
        }

        [Serializable]
        private class AutoStationDto
        {
            public string src;
            public bool enabled;
        }

        public void PublishAutoStationMode(bool enabled)
        {
            if (mqttClient == null || !mqttClient.IsConnected)
            {
                _hasPendingAutoStationPublish = true;
                _pendingAutoStationValue = enabled;
                return;
            }

            const string topic = "arena/demo/auto_station";
            long ts = EpochMsUtc();
            int seq = NextSeq(topic);

            string json = $"{{\"v\":1,\"ts\":{ts},\"seq\":{seq},\"src\":\"hp\",\"enabled\":{BoolJson(enabled)}}}";
            mqttClient.Publish(topic, json, qos: 1, retain: true);
        }

        private void HandleIncomingAutoStation(string json)
        {
            if (stateMachine == null || string.IsNullOrWhiteSpace(json)) return;

            bool? enabled = null;
            string trimmed = json.Trim();
            if (trimmed.StartsWith("{"))
            {
                if (trimmed.IndexOf("\"enabled\"", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var dto = JsonUtility.FromJson<AutoStationDto>(trimmed);
                    if (dto != null)
                    {
                        if (string.Equals(dto.src, "hp", StringComparison.OrdinalIgnoreCase) &&
                            stateMachine.autoStationMode == dto.enabled)
                        {
                            // Abaikan gema pesan sendiri dari broker untuk mencegah loop
                            return;
                        }
                        enabled = dto.enabled;
                    }
                }
            }
            else if (bool.TryParse(trimmed, out bool parsedBool))
            {
                enabled = parsedBool;
            }

            if (enabled.HasValue)
            {
                _hasPendingAutoStationPublish = false;
                stateMachine.SetAutoStationMode(enabled.Value, notifyMqttSync: false);
            }
        }

        // =====================================================================
        // Utilitas Serialisasi JSON Ringan & Format Angka Invariant
        // =====================================================================

        private int NextSeq(string topic)
        {
            if (!_seqCounters.TryGetValue(topic, out int cur)) cur = 0;
            cur++;
            _seqCounters[topic] = cur;
            return cur;
        }

        private static long EpochMsUtc()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private static string F1(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string F2(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        private static string BoolJson(bool b) => b ? "true" : "false";

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string FormatStringArrayJson(IList<string> items)
        {
            if (items == null || items.Count == 0) return "[]";
            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(EscapeJson(items[i])).Append('"');
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string SerializeDictionaryJson(Dictionary<string, object> dict)
        {
            if (dict == null || dict.Count == 0) return "{}";
            var sb = new StringBuilder();
            sb.Append('{');
            bool first = true;
            foreach (var kv in dict)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(EscapeJson(kv.Key)).Append("\":");
                sb.Append(SerializeValueJson(kv.Value));
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static string SerializeValueJson(object val)
        {
            if (val == null) return "null";
            if (val is bool b) return BoolJson(b);
            if (val is int i) return i.ToString(CultureInfo.InvariantCulture);
            if (val is long l) return l.ToString(CultureInfo.InvariantCulture);
            if (val is float f) return f.ToString("0.##", CultureInfo.InvariantCulture);
            if (val is double d) return d.ToString("0.##", CultureInfo.InvariantCulture);
            if (val is IList<string> strList) return FormatStringArrayJson(strList);
            if (val is string[] strArr) return FormatStringArrayJson(strArr);
            return $"\"{EscapeJson(val.ToString())}\"";
        }
    }
}
