using System.Collections.Generic;
using UnityEngine;
using AGV.Core;
using AGV.Environment;
using AGV.Navigation;
using AGV.Network;

namespace AGV.Controller
{
    /// <summary>
    /// Dashboard Overlay SCADA &amp; Digital Twin modern bergaya dark-mode (#0F172A / #1E293B):
    /// - Murni menggambar overlay 2D (<c>OnGUI</c>) tanpa memodifikasi objek 3D maupun kamera scene asli (<c>Coba.unity</c>)
    /// - Responsif terhadap resolusi layar (Windowed maupun Fullscreen via GUI.matrix relatif 1080p)
    /// - Tombol Minimize/Expand "[—] Sembunyikan UI (H)" beserta pintasan keyboard 'H'
    /// - Header status badges (MQTT ONLINE/OFFLINE, READY/BUSY, MODE)
    /// - Kartu Telemetri 2 kolom (State/Substate, Pose/ToF/Bumper/IR/RFID, Baterai + Progress Bar, Load Cell)
    /// - Kartu pemilihan KAMERA VIEW (1-4) untuk sudut Overview, Top-Down, Follow AGV, dan Sensor POV
    /// - Kartu Demo Auto-Station (3s) lengkap dengan progress bar hitung mundur
    /// - Kartu Aksi Cepat &amp; Keamanan (E-STOP, Reset Fault, Set Pose A, Halangan Dinamis, Misi Cepat).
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
        private Vector2 _hudScroll = Vector2.zero;
        private int _localMissionSeq = 1;

        // Palet Dark-Mode Web SCADA
        private static readonly Color32 ColSlate900 = new Color32(15, 23, 42, 235);     // #0F172A @ 92%
        private static readonly Color32 ColSlate950 = new Color32(10, 15, 28, 255);     // #0A0F1C
        private static readonly Color32 ColSlate800 = new Color32(30, 41, 59, 255);     // #1E293B
        private static readonly Color32 ColSlate700 = new Color32(51, 65, 85, 255);     // #334155
        private static readonly Color32 ColSlate600 = new Color32(71, 85, 105, 255);    // #475569
        private static readonly Color32 ColEmerald = new Color32(16, 185, 129, 255);    // #10B981
        private static readonly Color32 ColEmeraldDark = new Color32(6, 78, 59, 245);   // #064E3B
        private static readonly Color32 ColBlue = new Color32(59, 130, 246, 255);       // #3B82F6
        private static readonly Color32 ColBlueDark = new Color32(30, 58, 138, 245);    // #1E3A8A
        private static readonly Color32 ColCyan = new Color32(6, 182, 212, 255);        // #06B6D4
        private static readonly Color32 ColCyanDark = new Color32(8, 118, 152, 255);    // #087698
        private static readonly Color32 ColAmber = new Color32(245, 158, 11, 255);      // #F59E0B
        private static readonly Color32 ColAmberDark = new Color32(120, 53, 15, 245);   // #78350F
        private static readonly Color32 ColRed = new Color32(239, 68, 68, 255);         // #EF4444
        private static readonly Color32 ColRedDark = new Color32(127, 29, 29, 245);     // #7F1D1D

        private readonly List<Texture2D> _createdTextures = new List<Texture2D>();
        private Texture2D _texTrackDark;
        private Texture2D _texWhite;

        private bool _stylesReady = false;
        private GUIStyle _panelStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _headerTitleStyle;
        private GUIStyle _subTitleStyle;
        private GUIStyle _sectionTitleStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _metricValueStyle;
        private GUIStyle _smallMutedStyle;
        private GUIStyle _badgeStyle;
        private GUIStyle _progressTextStyle;

        private GUIStyle _btnSlateStyle;
        private GUIStyle _btnBlueStyle;
        private GUIStyle _btnCyanActiveStyle;
        private GUIStyle _btnEmeraldStyle;
        private GUIStyle _btnEmeraldGlowStyle;
        private GUIStyle _btnAmberStyle;
        private GUIStyle _btnRedStyle;
        private GUIStyle _btnRedLatchedStyle;
        private GUIStyle _pillRestoreStyle;

        private void Awake()
        {
            if (kinematics == null) kinematics = FindFirstObjectByType<AGVKinematics>();
            if (sensors == null) sensors = FindFirstObjectByType<AGVSensors>();
            if (stateMachine == null) stateMachine = FindFirstObjectByType<AGVStateMachine>();
            if (router == null) router = FindFirstObjectByType<DijkstraRouter>();
            if (mqttClient == null) mqttClient = FindFirstObjectByType<SimpleMqttClient>();
            if (mqttBridge == null) mqttBridge = FindFirstObjectByType<AGVMqttBridge>();
            if (obstacleManager == null) obstacleManager = FindFirstObjectByType<ObstacleManager>();
            if (mapLoader == null) mapLoader = FindFirstObjectByType<MapLoader>();
            if (irArray == null) irArray = FindFirstObjectByType<AGVIrArray>();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.H))
            {
                showHud = !showHud;
            }
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _createdTextures.Count; i++)
            {
                if (_createdTextures[i] != null)
                {
                    Destroy(_createdTextures[i]);
                }
            }
            _createdTextures.Clear();
            _badgeCache.Clear();
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;

            _texTrackDark = MakeBorderedTexture(ColSlate950, ColSlate700);
            _texWhite = MakeSolidTexture(Color.white);

            Texture2D texPanelBg = MakeBorderedTexture(ColSlate900, ColSlate700);
            Texture2D texCardBg = MakeBorderedTexture(ColSlate800, ColSlate700);

            _panelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = texPanelBg },
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(10, 10, 10, 10)
            };

            _cardStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = texCardBg },
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(9, 9, 8, 8)
            };

            _headerTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = new Color(0.97f, 0.98f, 1.0f) }
            };

            _subTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                richText = true,
                normal = { textColor = new Color(0.58f, 0.64f, 0.72f) }
            };

            _sectionTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = new Color(0.58f, 0.72f, 0.90f) }
            };

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                richText = true,
                wordWrap = true,
                normal = { textColor = new Color(0.89f, 0.93f, 0.98f) }
            };

            _metricValueStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = Color.white }
            };

            _smallMutedStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                richText = true,
                wordWrap = true,
                normal = { textColor = new Color(0.65f, 0.73f, 0.84f) }
            };

            _badgeStyle = new GUIStyle(GUI.skin.box)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                richText = true,
                alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(8, 8, 3, 3)
            };

            _progressTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = Color.white }
            };

            _btnSlateStyle = CreateButtonStyle(ColSlate700, ColSlate600, Color.white);
            _btnBlueStyle = CreateButtonStyle(ColBlue, ColSlate600, Color.white);
            _btnCyanActiveStyle = CreateButtonStyle(ColCyanDark, ColCyan, Color.white);
            _btnEmeraldStyle = CreateButtonStyle(new Color32(5, 150, 105, 255), ColEmerald, Color.white);
            _btnEmeraldGlowStyle = CreateButtonStyle(ColEmerald, new Color32(167, 243, 208, 255), new Color(0.02f, 0.14f, 0.09f));
            _btnAmberStyle = CreateButtonStyle(new Color32(217, 119, 6, 255), ColAmber, Color.white);
            _btnRedStyle = CreateButtonStyle(new Color32(185, 28, 28, 255), ColRed, Color.white);
            _btnRedLatchedStyle = CreateButtonStyle(ColRed, new Color32(254, 202, 202, 255), new Color(1f, 0.98f, 0.75f));

            Texture2D texPill = MakeBorderedTexture(ColSlate900, ColEmerald);
            Texture2D texPillHover = MakeBorderedTexture(ColSlate800, ColEmerald);
            _pillRestoreStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(10, 10, 5, 5),
                normal = { background = texPill, textColor = Color.white },
                hover = { background = texPillHover, textColor = new Color(0.65f, 0.98f, 0.82f) },
                active = { background = texPillHover, textColor = Color.white }
            };

            _stylesReady = true;
        }

        private GUIStyle CreateButtonStyle(Color32 fill, Color32 border, Color textColor)
        {
            Color32 hoverFill = new Color32(
                (byte)Mathf.Min(255, fill.r + 22),
                (byte)Mathf.Min(255, fill.g + 22),
                (byte)Mathf.Min(255, fill.b + 22),
                fill.a);
            Color32 activeFill = new Color32(
                (byte)Mathf.Max(0, fill.r - 18),
                (byte)Mathf.Max(0, fill.g - 18),
                (byte)Mathf.Max(0, fill.b - 18),
                fill.a);

            Texture2D texNormal = MakeBorderedTexture(fill, border);
            Texture2D texHover = MakeBorderedTexture(hoverFill, border);
            Texture2D texActive = MakeBorderedTexture(activeFill, border);

            return new GUIStyle(GUI.skin.button)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(6, 6, 4, 4),
                normal = { background = texNormal, textColor = textColor },
                hover = { background = texHover, textColor = textColor },
                active = { background = texActive, textColor = textColor }
            };
        }

        private Texture2D MakeSolidTexture(Color32 color)
        {
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            Color32[] pixels = new Color32[4];
            for (int i = 0; i < 4; i++) pixels[i] = color;
            tex.SetPixels32(pixels);
            tex.Apply();
            _createdTextures.Add(tex);
            return tex;
        }

        private Texture2D MakeBorderedTexture(Color32 fill, Color32 border)
        {
            const int size = 16;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool isBorder = (x == 0 || y == 0 || x == size - 1 || y == size - 1);
                    pixels[y * size + x] = isBorder ? border : fill;
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply();
            _createdTextures.Add(tex);
            return tex;
        }

        private void OnGUI()
        {
            EnsureStyles();

            float scale = Mathf.Clamp(Screen.height / 1080f, 0.72f, 1.35f);
            Matrix4x4 prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

            float virtualW = Screen.width / scale;
            float virtualH = Screen.height / scale;

            if (!showHud)
            {
                DrawMinimizedPill();
                GUI.matrix = prevMatrix;
                return;
            }

            float panelWidth = Mathf.Min(452f, Mathf.Max(340f, virtualW - 24f));
            float panelHeight = Mathf.Min(980f, Mathf.Max(280f, virtualH - 24f));
            Rect panelRect = new Rect(12f, 12f, panelWidth, panelHeight);

            GUI.Box(panelRect, GUIContent.none, _panelStyle);

            Rect areaRect = new Rect(panelRect.x + 12f, panelRect.y + 10f, panelWidth - 24f, panelHeight - 20f);
            float colWidth = Mathf.Floor((areaRect.width - 24f) * 0.5f);

            GUILayout.BeginArea(areaRect);
            DrawDashboardHeader();
            GUILayout.Space(8f);

            _hudScroll = GUILayout.BeginScrollView(_hudScroll);

            DrawTelemetryGridCard(colWidth);
            GUILayout.Space(8f);

            DrawCameraViewCard();
            GUILayout.Space(8f);

            DrawAutoStationDemoCard();
            GUILayout.Space(8f);

            DrawSafetyAndQuickActionsCard();

            GUILayout.EndScrollView();
            GUILayout.EndArea();

            GUI.matrix = prevMatrix;
        }

        private void DrawMinimizedPill()
        {
            bool mqttConnected = mqttClient != null && mqttClient.IsConnected;
            string dotHex = mqttConnected ? "#10B981" : "#EF4444";
            string stateStr = stateMachine != null ? stateMachine.currentState.ToString() : "IDLE";

            GUILayout.BeginArea(new Rect(12f, 12f, 310f, 38f));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("[+] Tampilkan UI (H)", _pillRestoreStyle, GUILayout.Width(175f), GUILayout.Height(30f)))
            {
                showHud = true;
            }
            GUILayout.Space(6f);
            DrawBadge($"<color={dotHex}>●</color> {stateStr}", ColSlate900, ColSlate700, Color.white, 118f);
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawDashboardHeader()
        {
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.Label("AGV-1 DIGITAL TWIN", _headerTitleStyle);
            GUILayout.Label("SCADA & MES Telemetry Dashboard · Dark Mode", _subTitleStyle);
            GUILayout.EndVertical();

            GUILayout.FlexibleSpace();
            if (GUILayout.Button("[—] Sembunyikan UI (H)", _btnSlateStyle, GUILayout.Width(156f), GUILayout.Height(26f)))
            {
                showHud = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            bool mqttConnected = mqttClient != null && mqttClient.IsConnected;
            bool isReady = stateMachine != null && stateMachine.isReady;
            string modeStr = stateMachine != null ? stateMachine.currentMode.ToString() : "AUTO";

            GUILayout.BeginHorizontal();
            if (mqttConnected)
            {
                DrawBadge("● MQTT: ONLINE", ColEmeraldDark, ColEmerald, new Color(0.75f, 1.0f, 0.88f), 124f);
            }
            else
            {
                DrawBadge("● MQTT: OFFLINE", ColRedDark, ColRed, new Color(1.0f, 0.80f, 0.80f), 124f);
            }

            GUILayout.Space(6f);
            if (isReady)
            {
                DrawBadge("READY", ColEmeraldDark, ColEmerald, new Color(0.75f, 1.0f, 0.88f), 84f);
            }
            else
            {
                DrawBadge("BUSY", ColAmberDark, ColAmber, new Color(1.0f, 0.90f, 0.65f), 84f);
            }

            GUILayout.Space(6f);
            DrawBadge($"MODE: {modeStr}", ColBlueDark, ColBlue, new Color(0.80f, 0.90f, 1.0f), 130f);

            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            if (mqttClient != null)
            {
                string brokerInfo = mqttConnected
                    ? $"Broker {mqttClient.brokerHost}:{mqttClient.brokerPort} · TX {mqttClient.publishedMessageCount} / RX {mqttClient.receivedMessageCount}"
                    : $"Broker {mqttClient.brokerHost}:{mqttClient.brokerPort} · {mqttClient.lastStatusMessage}";
                GUILayout.Label(brokerInfo, _smallMutedStyle);
            }
        }

        private void DrawTelemetryGridCard(float colWidth)
        {
            GUILayout.Label("TELEMETRI REAL-TIME (2 KOLOM)", _sectionTitleStyle);

            string stateStr = stateMachine != null ? stateMachine.currentState.ToString() : "N/A";
            string substateStr = stateMachine != null ? stateMachine.currentSubstate.ToString() : "NONE";
            string stmStr = stateMachine != null ? stateMachine.stmState.ToString() : "IDLE";
            string missionStr = (stateMachine != null && !string.IsNullOrEmpty(stateMachine.activeMissionId))
                ? $"{stateMachine.activeMissionId} ({stateMachine.activeMissionStep})"
                : "Standby (No Mission)";
            string routeStr = (stateMachine != null && stateMachine.activeRoute != null && stateMachine.activeRoute.Count > 0)
                ? string.Join(" → ", stateMachine.activeRoute)
                : "-";

            string nodeStr = stateMachine != null
                ? stateMachine.currentNode
                : (kinematics != null ? kinematics.currentNodeId : "-");
            bool poseValid = stateMachine == null || stateMachine.poseValid;
            string edgeStr = kinematics != null ? $"{kinematics.edgeNodeA}→{kinematics.edgeNodeB}" : "-";
            float xCm = kinematics != null ? kinematics.xCm : 40f;
            float yCm = kinematics != null ? kinematics.yCm : 40f;
            float thetaDeg = kinematics != null ? kinematics.thetaDeg : 0f;
            float vMms = kinematics != null ? kinematics.vMms : 0f;
            string ledHex = kinematics == null
                ? "#94A3B8"
                : (kinematics.currentLedColor == LEDStatusColor.GREEN
                    ? "#10B981"
                    : (kinematics.currentLedColor == LEDStatusColor.YELLOW ? "#F59E0B" : "#EF4444"));

            // Baris 1: State & Substate | Pose & Koordinat
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(_cardStyle, GUILayout.Width(colWidth), GUILayout.MinHeight(110f));
            GUILayout.Label("STATE & SUBSTATE", _smallMutedStyle);
            GUILayout.Label($"<color=#38BDF8>{stateStr}</color>", _metricValueStyle);
            GUILayout.Label($"Sub: <b>{substateStr}</b>\nSTM: <b>{stmStr}</b>", _labelStyle);
            GUILayout.Label($"Mission: <color=#FCD34D>{missionStr}</color>\nRute: {routeStr}", _smallMutedStyle);
            GUILayout.EndVertical();

            GUILayout.Space(8f);

            GUILayout.BeginVertical(_cardStyle, GUILayout.Width(colWidth), GUILayout.MinHeight(110f));
            GUILayout.Label("POSE & KOORDINAT", _smallMutedStyle);
            GUILayout.Label($"Node <b>{nodeStr}</b> <color={(poseValid ? "#10B981" : "#EF4444")}>({(poseValid ? "VALID" : "UNKNOWN")})</color>", _metricValueStyle);
            GUILayout.Label($"({xCm:F1}, {yCm:F1}) cm · <b>{thetaDeg:F0}°</b>\nEdge: <b>{edgeStr}</b> · v: {vMms:F0} mm/s", _labelStyle);
            string bumperTag = sensors != null && sensors.isBumperPressed
                ? $"<color=#EF4444>{sensors.bumperSide}</color>"
                : "-";
            string irTag = (irArray != null && irArray.Ready)
                ? $" · IR: {(irArray.Reading.Valid ? irArray.Reading.PosMm.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "mm" : irArray.Reading.Status.ToString())}"
                : "";
            string tofSummary = sensors != null
                ? $"ToF: {sensors.frontDistanceMm:F0}mm · Bumper: {bumperTag}{irTag} · <color={ledHex}>● {kinematics?.currentLedColor}</color>"
                : "Sensor N/A";
            GUILayout.Label(tofSummary, _smallMutedStyle);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Baris 2: Baterai Progress Bar | Load Cell (g)
            GUILayout.BeginHorizontal();

            // Kolom Kiri: Baterai
            GUILayout.BeginVertical(_cardStyle, GUILayout.Width(colWidth), GUILayout.MinHeight(124f));
            GUILayout.Label("BATERAI (4S LiFePO4)", _smallMutedStyle);
            if (sensors != null)
            {
                Color barColor = ColEmerald;
                string lvlHex = "#10B981";
                if (sensors.batteryLevel == BatteryLevel.WARNING) { barColor = ColAmber; lvlHex = "#F59E0B"; }
                else if (sensors.batteryLevel == BatteryLevel.LOW) { barColor = new Color(0.98f, 0.45f, 0.09f); lvlHex = "#FB923C"; }
                else if (sensors.batteryLevel == BatteryLevel.CRITICAL) { barColor = ColRed; lvlHex = "#EF4444"; }

                GUILayout.Label($"{sensors.socPercent:F1}%  <color={lvlHex}>[{sensors.batteryLevel}]</color>", _metricValueStyle);
                DrawProgressBar(sensors.socPercent / 100f, barColor, $"{sensors.voltageV:F2} V · {sensors.currentA:F1} A");

                float newSoc = GUILayout.HorizontalSlider(sensors.socPercent, 0f, 100f);
                if (Mathf.Abs(newSoc - sensors.socPercent) > 0.05f)
                {
                    sensors.SetBatterySoC(newSoc);
                }

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("95%", _btnSlateStyle, GUILayout.Height(20f))) sensors.SetBatterySoC(95f);
                if (GUILayout.Button("28%", _btnSlateStyle, GUILayout.Height(20f))) sensors.SetBatterySoC(28f);
                if (GUILayout.Button("18%", _btnSlateStyle, GUILayout.Height(20f))) sensors.SetBatterySoC(18f);
                if (GUILayout.Button("8%", _btnRedStyle, GUILayout.Height(20f))) sensors.SetBatterySoC(8f);
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Label("Sensor baterai tidak tersedia.", _labelStyle);
            }
            GUILayout.EndVertical();

            GUILayout.Space(8f);

            // Kolom Kanan: Load Cell & Konfirmasi Stasiun
            GUILayout.BeginVertical(_cardStyle, GUILayout.Width(colWidth), GUILayout.MinHeight(124f));
            GUILayout.Label("LOAD CELL (HX711)", _smallMutedStyle);
            float currentWeight = sensors != null ? sensors.payloadWeightG : 0f;
            float maxLoadG = sensors != null ? Mathf.Max(100f, sensors.maxPayloadWeightG) : 1000f;
            bool overweight = sensors != null && sensors.isOverweight;
            bool payloadPresent = sensors != null && sensors.isPayloadPresent;

            string loadTag = overweight
                ? "<color=#EF4444>OVERWEIGHT</color>"
                : (payloadPresent ? "<color=#38BDF8>ADA MUATAN</color>" : "<color=#94A3B8>KOSONG</color>");
            GUILayout.Label($"{currentWeight:F0} g · {loadTag}", _metricValueStyle);
            DrawProgressBar(Mathf.Clamp01(currentWeight / (maxLoadG * 1.5f)), overweight ? ColRed : (payloadPresent ? ColBlue : ColSlate600), $"{currentWeight:F0} / {maxLoadG:F0} g");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("0g", _btnSlateStyle, GUILayout.Height(20f)) && sensors != null) sensors.SetPayloadWeight(0f);
            if (GUILayout.Button("800g", _btnBlueStyle, GUILayout.Height(20f)) && sensors != null) sensors.SetPayloadWeight(800f);
            if (GUILayout.Button("1500g", _btnAmberStyle, GUILayout.Height(20f)) && sensors != null) sensors.SetPayloadWeight(1500f);
            GUILayout.EndHorizontal();

            GUILayout.Space(3f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Loaded", _btnEmeraldStyle, GUILayout.Height(21f)) && stateMachine != null) stateMachine.ConfirmLoaded(out _);
            if (GUILayout.Button("Unloaded", _btnEmeraldStyle, GUILayout.Height(21f)) && stateMachine != null) stateMachine.ConfirmUnloaded(out _);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();
        }

        private AGVCameraController ResolveCameraController()
        {
            return AGVCameraController.Instance != null
                ? AGVCameraController.Instance
                : FindFirstObjectByType<AGVCameraController>();
        }

        private void DrawCameraViewCard()
        {
            AGVCameraController camCtrl = ResolveCameraController();
            string activeLabel = "Belum Siap";
            if (camCtrl != null)
            {
                switch (camCtrl.viewMode)
                {
                    case CameraViewMode.Overview:
                        activeLabel = "1: Overview";
                        break;
                    case CameraViewMode.TopDown:
                        activeLabel = "2: Top-Down";
                        break;
                    case CameraViewMode.FollowAgv:
                        activeLabel = "3: Follow";
                        break;
                    case CameraViewMode.SensorPov:
                        activeLabel = "4: POV";
                        break;
                }
            }

            GUILayout.BeginVertical(_cardStyle);
            GUILayout.Label($"KAMERA VIEW (1-4)  <color=#22D3EE>({activeLabel})</color>", _sectionTitleStyle);

            GUILayout.BeginHorizontal();
            DrawCameraModeButton(camCtrl, "1: Overview", CameraViewMode.Overview);
            DrawCameraModeButton(camCtrl, "2: Top-Down", CameraViewMode.TopDown);
            DrawCameraModeButton(camCtrl, "3: Follow", CameraViewMode.FollowAgv);
            DrawCameraModeButton(camCtrl, "4: POV", CameraViewMode.SensorPov);
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
        }

        private void DrawCameraModeButton(AGVCameraController camCtrl, string label, CameraViewMode mode)
        {
            bool isActive = camCtrl != null && camCtrl.viewMode == mode;
            if (GUILayout.Button(label, isActive ? _btnCyanActiveStyle : _btnSlateStyle, GUILayout.Height(26f)))
            {
                camCtrl?.SetViewMode(mode);
            }
        }

        private void DrawAutoStationDemoCard()
        {
            GUILayout.BeginVertical(_cardStyle);

            GUILayout.Label("MODE DEMO AUTO-STATION (3s)", _sectionTitleStyle);

            bool autoStationOn = stateMachine != null && stateMachine.autoStationMode;
            string toggleLabel = autoStationOn
                ? "AUTO-STATION DEMO (3s): ON"
                : "AUTO-STATION DEMO (3s): OFF";

            if (GUILayout.Button(toggleLabel, autoStationOn ? _btnEmeraldGlowStyle : _btnSlateStyle, GUILayout.Height(32f)))
            {
                if (stateMachine != null)
                {
                    stateMachine.SetAutoStationMode(!autoStationOn, notifyMqttSync: true);
                }
            }

            if (stateMachine != null && autoStationOn)
            {
                bool atStationStep = stateMachine.currentState == AGVState.AT_STATION &&
                                     (stateMachine.currentSubstate == AGVSubstate.LOADING ||
                                      stateMachine.currentSubstate == AGVSubstate.UNLOADING);
                if (atStationStep)
                {
                    float totalDelay = Mathf.Max(0.5f, stateMachine.autoStationDelaySeconds);
                    float remaining = Mathf.Clamp(stateMachine.autoStationCountdown, 0f, totalDelay);
                    float elapsedFrac = Mathf.Clamp01(1f - (remaining / totalDelay));
                    string actionName = stateMachine.currentSubstate == AGVSubstate.LOADING ? "AUTO LOADING" : "AUTO UNLOADING";
                    float limitG = stateMachine.activeMission != null && stateMachine.activeMission.payload_max_g > 0f
                        ? stateMachine.activeMission.payload_max_g
                        : (sensors != null ? sensors.maxPayloadWeightG : 1000f);
                    int targetLoadG = Mathf.RoundToInt(Mathf.Min(1500f, limitG * 0.8f));
                    string weightHint = stateMachine.currentSubstate == AGVSubstate.LOADING ? $"{targetLoadG}g" : "0g";
                    DrawProgressBar(elapsedFrac, ColEmerald, $"{actionName}: {remaining:F1}s (Load Cell {weightHint} @ 1.5s)");
                }
                else
                {
                    GUILayout.Label("Status Auto-Station aktif — akan memproses muatan otomatis 3 detik di stasiun.", _smallMutedStyle);
                }
            }
            else
            {
                GUILayout.Label("Mode manual — operator menekan tombol Loaded/Unloaded atau konfirmasi lewat Web SCADA/MES.", _smallMutedStyle);
            }

            GUILayout.EndVertical();
        }

        private void DrawSafetyAndQuickActionsCard()
        {
            GUILayout.BeginVertical(_cardStyle);
            GUILayout.Label("AKSI CEPAT & KEAMANAN", _sectionTitleStyle);

            // E-Stop + Reset Fault + Set Pose A
            bool eStopLatched = kinematics != null && kinematics.isEStopLatched;
            GUILayout.BeginHorizontal();
            string eStopText = eStopLatched ? "E-STOP AKTIF (LEPAS)" : "E-STOP";
            if (GUILayout.Button(eStopText, eStopLatched ? _btnRedLatchedStyle : _btnRedStyle, GUILayout.Height(30f)))
            {
                if (kinematics != null) kinematics.SetEStop(!eStopLatched);
            }
            if (GUILayout.Button("Reset Fault", _btnEmeraldStyle, GUILayout.Width(92f), GUILayout.Height(30f)))
            {
                if (stateMachine != null) stateMachine.ResetFaultCommand(out _);
                else if (kinematics != null) kinematics.ResetFault();
            }
            if (GUILayout.Button("Set Pose A", _btnBlueStyle, GUILayout.Width(96f), GUILayout.Height(30f)))
            {
                if (stateMachine != null) stateMachine.SetPose("A", "A-B", "hud_offline");
                else if (kinematics != null) kinematics.SnapToNode("A", 0f);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Kontrol Halangan Dinamis
            string[] edges = ObstacleManager.ALL_EDGE_IDS;
            selectedEdgeIndex = Mathf.Clamp(selectedEdgeIndex, 0, edges.Length - 1);
            string selectedEdgeId = edges[selectedEdgeIndex];
            bool isSelectedBlocked = obstacleManager != null && obstacleManager.IsEdgeObstacleActive(selectedEdgeId);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button($"Edge: {selectedEdgeId} ▼", _btnSlateStyle, GUILayout.Width(104f), GUILayout.Height(25f)))
            {
                _isDropdownOpen = !_isDropdownOpen;
            }
            if (GUILayout.Button(
                isSelectedBlocked ? $"Buka {selectedEdgeId}" : $"Toggle Edge ({selectedEdgeId})",
                isSelectedBlocked ? _btnAmberStyle : _btnBlueStyle,
                GUILayout.Height(25f)))
            {
                if (obstacleManager != null)
                {
                    bool nowBlocked = obstacleManager.ToggleEdgeObstacle(selectedEdgeId);
                    if (!nowBlocked && router != null) router.SetEdgeBlocked(selectedEdgeId, false);
                }
            }
            GUILayout.EndHorizontal();

            if (_isDropdownOpen)
            {
                _dropdownScroll = GUILayout.BeginScrollView(_dropdownScroll, GUILayout.Height(82f));
                for (int i = 0; i < edges.Length; i++)
                {
                    bool blocked = obstacleManager != null && obstacleManager.IsEdgeObstacleActive(edges[i]);
                    string label = blocked ? $"{edges[i]} [TERHALANG]" : edges[i];
                    if (GUILayout.Button(label, blocked ? _btnAmberStyle : _btnSlateStyle, GUILayout.Height(21f)))
                    {
                        selectedEdgeIndex = i;
                        _isDropdownOpen = false;
                    }
                }
                GUILayout.EndScrollView();
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Halangan Depan", _btnAmberStyle, GUILayout.Height(24f)))
            {
                if (obstacleManager != null && kinematics != null)
                {
                    obstacleManager.ToggleObstacleInFrontOfAGV(kinematics.transform, 0.22f);
                }
            }
            if (GUILayout.Button("Bumper Samping", _btnSlateStyle, GUILayout.Width(104f), GUILayout.Height(24f)))
            {
                if (obstacleManager != null && kinematics != null)
                {
                    obstacleManager.ToggleSideObstacle(kinematics.transform);
                }
            }
            if (GUILayout.Button("Clear", _btnEmeraldStyle, GUILayout.Width(60f), GUILayout.Height(24f)))
            {
                if (obstacleManager != null) obstacleManager.ClearAllObstacles();
                if (router != null) router.ClearAllBlockedEdges();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Misi Cepat & Kontrol Lokal
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Misi A→C", _btnBlueStyle, GUILayout.Height(25f))) TriggerLocalMission("A", "C");
            if (GUILayout.Button("Misi C→G", _btnBlueStyle, GUILayout.Height(25f))) TriggerLocalMission("C", "G");
            if (GUILayout.Button("Misi G→I", _btnBlueStyle, GUILayout.Height(25f))) TriggerLocalMission("G", "I");
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Ke A", _btnSlateStyle, GUILayout.Height(23f))) NavigateToNode("A");
            if (GUILayout.Button("Ke C", _btnSlateStyle, GUILayout.Height(23f))) NavigateToNode("C");
            if (GUILayout.Button("Ke E", _btnSlateStyle, GUILayout.Height(23f))) NavigateToNode("E");
            if (GUILayout.Button("Ke G", _btnSlateStyle, GUILayout.Height(23f))) NavigateToNode("G");
            if (GUILayout.Button("Ke I", _btnSlateStyle, GUILayout.Height(23f))) NavigateToNode("I");
            if (GUILayout.Button("Pause", _btnAmberStyle, GUILayout.Width(54f), GUILayout.Height(23f)) && stateMachine != null)
            {
                stateMachine.PauseAGV(out _);
            }
            if (GUILayout.Button("Resume", _btnEmeraldStyle, GUILayout.Width(60f), GUILayout.Height(23f)) && stateMachine != null)
            {
                stateMachine.ResumeAGV(out _);
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
        }

        private void DrawBadge(string text, Color32 bgFill, Color32 border, Color textColor, float width)
        {
            Texture2D tex = MakeBorderedTextureOnce(bgFill, border);
            _badgeStyle.normal.background = tex;
            _badgeStyle.normal.textColor = textColor;
            GUILayout.Box(text, _badgeStyle, GUILayout.Width(width), GUILayout.Height(22f));
        }

        private readonly Dictionary<uint, Texture2D> _badgeCache = new Dictionary<uint, Texture2D>();

        private Texture2D MakeBorderedTextureOnce(Color32 fill, Color32 border)
        {
            uint key = ((uint)fill.r << 24) | ((uint)fill.g << 16) | ((uint)fill.b << 8) | border.g;
            if (_badgeCache.TryGetValue(key, out Texture2D cached) && cached != null)
            {
                return cached;
            }
            Texture2D created = MakeBorderedTexture(fill, border);
            _badgeCache[key] = created;
            return created;
        }

        private void DrawProgressBar(float fraction, Color fillColor, string overlayText)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, 18f, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(rect, _texTrackDark);

            float clamped = Mathf.Clamp01(fraction);
            if (clamped > 0.005f)
            {
                Rect fillRect = new Rect(rect.x + 1f, rect.y + 1f, Mathf.Max(2f, (rect.width - 2f) * clamped), rect.height - 2f);
                Color prevColor = GUI.color;
                GUI.color = fillColor;
                GUI.DrawTexture(fillRect, _texWhite);
                GUI.color = prevColor;
            }

            GUI.Label(rect, overlayText, _progressTextStyle);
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
