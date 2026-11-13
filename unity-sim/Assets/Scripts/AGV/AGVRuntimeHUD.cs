using System.Collections.Generic;
using UnityEngine;
using AGV.Core;
using AGV.Environment;
using AGV.Navigation;
using AGV.Network;

namespace AGV.Controller
{
    /// <summary>
    /// UI Overlay layar saat Play Mode untuk kontrol pengujian lokal & inspeksi state machine/MQTT AGV:
    /// - Menampilkan status koneksi broker MQTT, State/Substate aktif, Mode, Mission ID, dan Rute aktif
    /// - Tombol cepat `Set Pose A (A-B)`, `Confirm Loaded`, `Confirm Unloaded`, dan uji mission offline
    /// - Tombol E-STOP merah (latching toggle yang langsung memutus daya motor) + Reset Fault
    /// - Dropdown + tombol Toggle Halangan di depan AGV, di area sapuan putar, atau di edge tertentu
    /// - Tombol Taruh Payload (1500g), Taruh Overweight (2500g), dan Ambil Payload (0g)
    /// - Slider Level Baterai (%) untuk menguji transisi tingkat baterai (OK / Warning / Low / Critical).
    /// </summary>
    public class AGVRuntimeHUD : MonoBehaviour
    {
        [Header("Referensi Komponen Simulasi")]
        public AGVKinematics kinematics;
        public AGVSensors sensors;
        public AGVStateMachine stateMachine;
        public DijkstraRouter router;
        public SimpleMqttClient mqttClient;
        public AGVMqttBridge mqttBridge;
        public ObstacleManager obstacleManager;
        public MapLoader mapLoader;
        public AGVIrArray irArray;

        [Header("Pengaturan Tampilan HUD")]
        public bool showHud = true;
        public int selectedEdgeIndex = 0;
        private bool _isDropdownOpen = false;
        private Vector2 _dropdownScroll = Vector2.zero;
        private int _localMissionSeq = 1;

        private GUIStyle _panelStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _eStopActiveStyle;
        private GUIStyle _eStopNormalStyle;

        private void Awake()
        {
            if (kinematics == null) kinematics = FindObjectOfType<AGVKinematics>();
            if (sensors == null) sensors = FindObjectOfType<AGVSensors>();
            if (stateMachine == null) stateMachine = FindObjectOfType<AGVStateMachine>();
            if (router == null) router = FindObjectOfType<DijkstraRouter>();
            if (mqttClient == null) mqttClient = FindObjectOfType<SimpleMqttClient>();
            if (mqttBridge == null) mqttBridge = FindObjectOfType<AGVMqttBridge>();
            if (obstacleManager == null) obstacleManager = FindObjectOfType<ObstacleManager>();
            if (mapLoader == null) mapLoader = FindObjectOfType<MapLoader>();
            if (irArray == null) irArray = FindFirstObjectByType<AGVIrArray>();
        }

        private void EnsureStyles()
        {
            if (_panelStyle != null) return;

            _panelStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 10, 10)
            };

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.95f, 0.97f, 1.0f) }
            };

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                richText = true,
                normal = { textColor = new Color(0.88f, 0.92f, 0.96f) }
            };

            _eStopNormalStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.white }
            };

            _eStopActiveStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.yellow }
            };
        }

        private void OnGUI()
        {
            if (!showHud) return;
            EnsureStyles();

            float panelWidth = 385f;
            float panelHeight = 730f;
            Rect panelRect = new Rect(12f, 12f, panelWidth, panelHeight);

            GUI.color = new Color(0.08f, 0.11f, 0.16f, 0.93f);
            GUI.Box(panelRect, GUIContent.none, _panelStyle);
            GUI.color = Color.white;

            GUILayout.BeginArea(new Rect(panelRect.x + 12f, panelRect.y + 10f, panelWidth - 24f, panelHeight - 20f));

            GUILayout.Label("AGV DIGITAL TWIN — RUNTIME DEBUG HUD", _headerStyle);
            GUILayout.Space(3f);

            DrawMqttAndStateSection();
            GUILayout.Space(5f);

            DrawTelemetrySection();
            DrawIrSection();
            GUILayout.Space(5f);

            DrawEStopAndPoseSection();
            GUILayout.Space(5f);

            DrawObstacleSection();
            GUILayout.Space(5f);

            DrawPayloadAndStationSection();
            GUILayout.Space(5f);

            DrawBatterySection();
            GUILayout.Space(5f);

            DrawLocalNavigationAndMissionSection();

            GUILayout.EndArea();
        }

        private void DrawMqttAndStateSection()
        {
            bool mqttConnected = mqttClient != null && mqttClient.IsConnected;
            string mqttColor = mqttConnected ? "#33e655" : "#ff6655";
            string mqttText = mqttConnected
                ? $"ONLINE ({mqttClient.brokerHost}:{mqttClient.brokerPort}) [TX:{mqttClient.publishedMessageCount} RX:{mqttClient.receivedMessageCount}]"
                : $"OFFLINE ({(mqttClient != null ? mqttClient.lastStatusMessage : "No Client")})";

            string stateStr = stateMachine != null ? stateMachine.currentState.ToString() : "N/A";
            string substateStr = stateMachine != null ? stateMachine.currentSubstate.ToString() : "NONE";
            string modeStr = stateMachine != null ? stateMachine.currentMode.ToString() : "AUTO";
            string stmStr = stateMachine != null ? stateMachine.stmState.ToString() : "IDLE";

            string missionStr = (stateMachine != null && !string.IsNullOrEmpty(stateMachine.activeMissionId))
                ? $"{stateMachine.activeMissionId} ({stateMachine.activeMissionStep})"
                : "-";
            string routeStr = (stateMachine != null && stateMachine.activeRoute != null && stateMachine.activeRoute.Count > 0)
                ? string.Join(" -> ", stateMachine.activeRoute)
                : "-";

            GUILayout.Label(
                $"<b>MQTT Broker:</b> <color={mqttColor}><b>{mqttText}</b></color>\n" +
                $"<b>Mode:</b> <b>{modeStr}</b> | <b>State:</b> <color=#66d9ff><b>{stateStr}</b></color> / <b>{substateStr}</b> (STM: {stmStr})\n" +
                $"<b>Mission ID:</b> <b>{missionStr}</b> | <b>Rute:</b> <color=#ffd966>{routeStr}</color>",
                _labelStyle);
        }

        private void DrawTelemetrySection()
        {
            if (kinematics == null || sensors == null)
            {
                GUILayout.Label("<color=#ff8888>Komponen AGV belum terhubung.</color>", _labelStyle);
                return;
            }

            string ledHex = kinematics.currentLedColor == LEDStatusColor.GREEN
                ? "#33e655"
                : (kinematics.currentLedColor == LEDStatusColor.YELLOW ? "#ffcc22" : "#ff4444");

            string nodeStr = stateMachine != null ? stateMachine.currentNode : kinematics.currentNodeId;
            bool poseValid = stateMachine == null || stateMachine.poseValid;

            GUILayout.Label(
                $"<b>Pose:</b> Node <b>{nodeStr}</b> (Valid={poseValid}) | Edge <b>{kinematics.edgeNodeA}->{kinematics.edgeNodeB}</b> (s={kinematics.sCm:F1} cm)\n" +
                $"<b>Koordinat:</b> ({kinematics.xCm:F1}, {kinematics.yCm:F1}) cm | θ={kinematics.thetaDeg:F1}° | v={kinematics.vMms} mm/s\n" +
                $"<b>RFID:</b> UID={sensors.lastRfidUid} (AtNode={sensors.isAtNodeCenter}) | <b>LED:</b> <color={ledHex}>{kinematics.currentLedColor}</color>\n" +
                $"<b>ToF Depan:</b> {sensors.frontDistanceMm} mm (Zona {sensors.activeObstacleZoneCm:F0} cm, Blocked={sensors.isFrontObstacleDetected}) | <b>Bumper:</b> {(sensors.isBumperPressed ? sensors.bumperSide : "-")}",
                _labelStyle);
        }


        private void DrawIrSection()
        {
            if (irArray == null || !irArray.Ready)
            {
                GUILayout.Label("IR: belum siap", _labelStyle);
                return;
            }
            var reading = irArray.Reading;
            string pos = reading.Valid ? reading.PosMm.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "—";
            GUILayout.Label(
                "<b>IR ADC (1–8):</b> " + string.Join(" / ", reading.Adc) + "\n" +
                "<b>pos_mm:</b> " + pos + " | <b>Status:</b> " + reading.Status,
                _labelStyle);
        }

        private void DrawEStopAndPoseSection()
        {
            GUILayout.Label("<b>1. E-STOP Perangkat Keras & Inisialisasi Pose</b>", _labelStyle);
            GUILayout.BeginHorizontal();

            bool eStopLatched = kinematics != null && kinematics.isEStopLatched;
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = eStopLatched ? new Color(0.95f, 0.15f, 0.15f) : new Color(0.75f, 0.18f, 0.18f);

            string btnText = eStopLatched ? "E-STOP AKTIF (LEPAS)" : "TEKAN E-STOP";
            if (GUILayout.Button(btnText, eStopLatched ? _eStopActiveStyle : _eStopNormalStyle, GUILayout.Height(28f)))
            {
                if (kinematics != null)
                {
                    kinematics.SetEStop(!eStopLatched);
                }
            }

            GUI.backgroundColor = new Color(0.25f, 0.65f, 0.35f);
            if (GUILayout.Button("Reset Fault", GUILayout.Width(82f), GUILayout.Height(28f)))
            {
                if (stateMachine != null) stateMachine.ResetFaultCommand(out _);
                else if (kinematics != null) kinematics.ResetFault();
            }

            GUI.backgroundColor = new Color(0.22f, 0.55f, 0.88f);
            if (GUILayout.Button("Set Pose A (A-B)", GUILayout.Width(115f), GUILayout.Height(28f)))
            {
                if (stateMachine != null)
                {
                    stateMachine.SetPose("A", "A-B", "hud_offline");
                }
                else if (kinematics != null)
                {
                    kinematics.SnapToNode("A", 0f);
                }
            }

            GUI.backgroundColor = prevBg;
            GUILayout.EndHorizontal();
        }

        private void DrawObstacleSection()
        {
            GUILayout.Label("<b>2. Kontrol Halangan Dinamis (Obstacle Collider & Reroute)</b>", _labelStyle);

            string[] edges = ObstacleManager.ALL_EDGE_IDS;
            selectedEdgeIndex = Mathf.Clamp(selectedEdgeIndex, 0, edges.Length - 1);
            string selectedEdgeId = edges[selectedEdgeIndex];
            bool isSelectedBlocked = obstacleManager != null && obstacleManager.IsEdgeObstacleActive(selectedEdgeId);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button($"Edge: {selectedEdgeId} ▼", GUILayout.Width(110f), GUILayout.Height(24f)))
            {
                _isDropdownOpen = !_isDropdownOpen;
            }

            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = isSelectedBlocked ? new Color(0.95f, 0.45f, 0.15f) : new Color(0.25f, 0.55f, 0.85f);
            if (GUILayout.Button(isSelectedBlocked ? $"Hapus di {selectedEdgeId}" : $"Toggle Halangan ({selectedEdgeId})", GUILayout.Height(24f)))
            {
                if (obstacleManager != null)
                {
                    bool nowBlocked = obstacleManager.ToggleEdgeObstacle(selectedEdgeId);
                    if (!nowBlocked && router != null)
                    {
                        router.SetEdgeBlocked(selectedEdgeId, false);
                    }
                }
            }
            GUI.backgroundColor = prevBg;
            GUILayout.EndHorizontal();

            if (_isDropdownOpen)
            {
                _dropdownScroll = GUILayout.BeginScrollView(_dropdownScroll, GUILayout.Height(80f));
                for (int i = 0; i < edges.Length; i++)
                {
                    bool blocked = obstacleManager != null && obstacleManager.IsEdgeObstacleActive(edges[i]);
                    string label = blocked ? $"{edges[i]} [TERHALANG]" : edges[i];
                    if (GUILayout.Button(label, GUILayout.Height(20f)))
                    {
                        selectedEdgeIndex = i;
                        _isDropdownOpen = false;
                    }
                }
                GUILayout.EndScrollView();
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Toggle Halangan Depan", GUILayout.Height(24f)))
            {
                if (obstacleManager != null && kinematics != null)
                {
                    obstacleManager.ToggleObstacleInFrontOfAGV(kinematics.transform, 0.22f);
                }
            }
            if (GUILayout.Button("Toggle Samping", GUILayout.Width(115f), GUILayout.Height(24f)))
            {
                if (obstacleManager != null && kinematics != null)
                {
                    obstacleManager.ToggleSideObstacle(kinematics.transform);
                }
            }
            if (GUILayout.Button("Clear", GUILayout.Width(52f), GUILayout.Height(24f)))
            {
                if (obstacleManager != null) obstacleManager.ClearAllObstacles();
                if (router != null) router.ClearAllBlockedEdges();
            }
            GUILayout.EndHorizontal();
        }

        private void DrawPayloadAndStationSection()
        {
            float currentWeight = sensors != null ? sensors.payloadWeightG : 0f;
            bool overweight = sensors != null && sensors.isOverweight;
            string statusText = overweight
                ? $"<color=#ff4444>{currentWeight:F0} g (OVERWEIGHT!)</color>"
                : $"{currentWeight:F0} g (Maks {(sensors != null ? sensors.maxPayloadWeightG : 1000f):F0} g)";

            GUILayout.Label($"<b>3. Load Cell Tray (HX711) & Konfirmasi Stasiun:</b> {statusText}", _labelStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Taruh Payload (800g)", GUILayout.Height(24f)))
            {
                if (sensors != null) sensors.SetPayloadWeight(800f);
            }
            if (GUILayout.Button("Overweight (1500g)", GUILayout.Height(24f)))
            {
                if (sensors != null) sensors.SetPayloadWeight(1500f);
            }
            if (GUILayout.Button("Ambil (0g)", GUILayout.Width(76f), GUILayout.Height(24f)))
            {
                if (sensors != null) sensors.SetPayloadWeight(0f);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Confirm Loaded (Mulai Antar)", GUILayout.Height(24f)))
            {
                if (stateMachine != null) stateMachine.ConfirmLoaded(out _);
            }
            if (GUILayout.Button("Confirm Unloaded (Selesai)", GUILayout.Height(24f)))
            {
                if (stateMachine != null) stateMachine.ConfirmUnloaded(out _);
            }
            GUILayout.EndHorizontal();
        }

        private void DrawBatterySection()
        {
            if (sensors == null) return;

            string levelColor = "#33e655";
            if (sensors.batteryLevel == BatteryLevel.WARNING) levelColor = "#ffcc22";
            else if (sensors.batteryLevel == BatteryLevel.LOW) levelColor = "#ff8822";
            else if (sensors.batteryLevel == BatteryLevel.CRITICAL) levelColor = "#ff3333";

            GUILayout.Label(
                $"<b>4. Level Baterai:</b> {sensors.socPercent:F1}% ({sensors.voltageV:F2} V, {sensors.currentA:F1} A) — <color={levelColor}><b>{sensors.batteryLevel}</b></color>",
                _labelStyle);

            float newSoc = GUILayout.HorizontalSlider(sensors.socPercent, 0f, 100f);
            if (Mathf.Abs(newSoc - sensors.socPercent) > 0.05f)
            {
                sensors.SetBatterySoC(newSoc);
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("OK (95%)", GUILayout.Height(20f))) sensors.SetBatterySoC(95f);
            if (GUILayout.Button("Warn (28%)", GUILayout.Height(20f))) sensors.SetBatterySoC(28f);
            if (GUILayout.Button("Low (18%)", GUILayout.Height(20f))) sensors.SetBatterySoC(18f);
            if (GUILayout.Button("Crit (8%)", GUILayout.Height(20f))) sensors.SetBatterySoC(8f);
            GUILayout.EndHorizontal();
        }

        private void DrawLocalNavigationAndMissionSection()
        {
            GUILayout.Label("<b>5. Uji Mission Offline & Navigasi Stasiun</b>", _labelStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Mission A->C", GUILayout.Height(24f))) TriggerLocalMission("A", "C");
            if (GUILayout.Button("Mission C->G", GUILayout.Height(24f))) TriggerLocalMission("C", "G");
            if (GUILayout.Button("Mission G->I", GUILayout.Height(24f))) TriggerLocalMission("G", "I");
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Ke A", GUILayout.Height(24f))) NavigateToNode("A");
            if (GUILayout.Button("Ke C", GUILayout.Height(24f))) NavigateToNode("C");
            if (GUILayout.Button("Ke E", GUILayout.Height(24f))) NavigateToNode("E");
            if (GUILayout.Button("Ke G", GUILayout.Height(24f))) NavigateToNode("G");
            if (GUILayout.Button("Ke I", GUILayout.Height(24f))) NavigateToNode("I");
            if (GUILayout.Button("Pause", GUILayout.Width(52f), GUILayout.Height(24f)))
            {
                if (stateMachine != null) stateMachine.PauseAGV(out _);
            }
            if (GUILayout.Button("Resume", GUILayout.Width(58f), GUILayout.Height(24f)))
            {
                if (stateMachine != null) stateMachine.ResumeAGV(out _);
            }
            GUILayout.EndHorizontal();
        }

        private void TriggerLocalMission(string fromNode, string toNode)
        {
            if (stateMachine == null) return;
            var mission = new MissionAssignment
            {
                mission_id = $"M-LOCAL-{_localMissionSeq++:D3}",
                wo_id = "WO-LOCAL",
                unit = 1,
                from = fromNode,
                to = toNode,
                payload_max_g = sensors != null ? sensors.maxPayloadWeightG : 1000f,
                map_version = stateMachine.activeMapVersion
            };
            stateMachine.AcceptMission(mission, out _);
        }

        private void NavigateToNode(string targetNode)
        {
            if (stateMachine != null)
            {
                stateMachine.StartPointToPointNavigation(targetNode);
            }
            else if (kinematics != null)
            {
                kinematics.StartRouteToNode(targetNode);
            }
        }
    }
}
