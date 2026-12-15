using System;
using System.Collections.Generic;
using UnityEngine;
using AGV.Core;
using AGV.Environment;
using AGV.Navigation;

namespace AGV.Controller
{
    /// <summary>
    /// Data penugasan mission transport dari modul MES (`agv/1/mission`).
    /// </summary>
    [Serializable]
    public class MissionAssignment
    {
        public string mission_id;
        public string wo_id;
        public int unit = 1;
        public string from = "A";
        public string to = "C";
        public float payload_max_g = 1000f; // Usulan OPEN-18 (belum final)
        public int map_version = 1;
        public List<string> route;
    }

    /// <summary>
    /// State Machine Lengkap AGV (Bagian 6 Perilaku AGV, FR-01..FR-52, SR-01..SR-30):
    /// - Mengelola seluruh mode (`AUTO`, `SEMI_AUTO`, `MANUAL`, `MAINTENANCE`)
    /// - Mengelola seluruh state resmi (`BOOT` -> `POSE_UNKNOWN` -> `VERIFY_POSE` -> `IDLE` ->
    ///   `MOVING` [`EDGE_CHECK`, `FOLLOW_LINE`, `APPROACH_NODE`, `AT_NODE`, `TURNING`, `RETURNING`, `MANUAL_DRIVE`] ->
    ///   `AT_STATION` [`LOADING`, `UNLOADING`], `WAIT_OBSTACLE`, `WAIT_DECISION`, `PAUSED`,
    ///   `SAFE_STOP`, `E_STOP`, `FAULT`, `LOW_BATTERY`)
    /// - Siklus penuh mission `AUTO` (`ACCEPTED` -> `TO_PICKUP` -> `LOADING` -> `TO_DROPOFF` -> `UNLOADING` -> `COMPLETED`)
    /// - Penanganan halangan 12 detik (`WAIT_OBSTACLE`), `edge_blocked_detected`, bumper depan/kiri/kanan (`BUMPER` + `data.side`),
    ///   putar balik 180° (`RETURNING`), dan rerouting `DijkstraRouter` / `WAIT_DECISION` (`NO_ROUTE`)
    /// - Manajemen baterai 3 tingkat (`BATTERY_WARN` <=30%, `BATTERY_LOW` <=20%, `BATTERY_CRIT` <=10%).
    /// </summary>
    [DefaultExecutionOrder(100)] // Keputusan gerak sebelum integrasi; MQTT tetap melalui Update bridge.
    public class AGVStateMachine : MonoBehaviour
    {
        [Header("Referensi Komponen Inti")]
        public MapLoader mapLoader;
        public AGVKinematics kinematics;
        public AGVSensors sensors;
        public DijkstraRouter router;

        [Header("Konfigurasi Startup")]
        public bool autoVerifyInitialPoseAtStart = true;
        public string initialNodeId = "A";
        public string initialFacingEdge = "A-B";

        [Header("State & Mode Aktif (Bagian 6 & contracts/enums/enums.json)")]
        public AGVMode currentMode = AGVMode.AUTO;
        public AGVState currentState = AGVState.BOOT;
        public AGVSubstate currentSubstate = AGVSubstate.NONE;
        public STMState stmState = STMState.INIT;
        public ESPState espState = ESPState.STARTUP;

        [Header("Status Kesiapan & Pose")]
        public bool poseValid = false;
        public bool isReady = false;
        public int activeMapVersion = 1;
        public string currentNode = "A";
        public string facingEdge = "A-B";

        [Header("Status Mission & Rute Aktif")]
        // [NonSerialized]: Unity menserialisasi field publik bertipe class [Serializable] menjadi objek
        // NON-null saat scene dimuat. Akibatnya `activeMission == null` selalu false dan `isReady`
        // tidak pernah true sebelum mission pertama selesai. Field ini murni state runtime.
        [NonSerialized] public MissionAssignment activeMission = null;
        public string activeMissionId = "";
        public string activeMissionStep = "";
        public MissionStatus activeMissionStatus = MissionStatus.CREATED;
        public List<string> activeRoute = new List<string>();
        public List<string> semiAutoQueue = new List<string>();
        public List<string> activeAlarms = new List<string>();

        [Header("Timer & Diagnostik Runtime")]
        public float obstacleWaitElapsedS = 0f;
        public float edgeTravelElapsedS = 0f;
        public bool waitingConfirmLoaded = false;
        public bool waitingConfirmUnloaded = false;
        public bool confirmLoadedReceived = false;
        public bool confirmUnloadedReceived = false;

        [Header("Demo Auto-Station (3s)")]
        public bool autoStationMode = false;
        public float autoStationDelaySeconds = 3.0f;
        public float autoStationCountdown = 0f;
        private bool _autoStationWeightApplied = false;

        // Navigasi segmen internal
        private int _routeIndex = 0;
        private string _edgeStartNode = "A";
        private string _nextHopNode = "B";
        private string _currentDestinationNode = "";
        private float _targetHeadingDeg = 0f;
        private bool _isReturningToPreviousNode = false;
        private bool _carryingPayloadInTransit = false;

        // State penyimpanan saat PAUSED /BOOT
        private AGVState _stateBeforePause = AGVState.IDLE;
        private AGVSubstate _substateBeforePause = AGVSubstate.NONE;
        private float _bootTimerS = 0f;
        private float _verifyPoseTimerS = 0f;
        private float _atNodeDwellTimerS = 0f;

        // Manual drive deadman watchdog (300 ms sesuai Bagian 6.4)
        private float _lastManualCmdTime = -10f;
        public const float MANUAL_DEADMAN_TIMEOUT_S = 0.30f;

        // Status link MQTT untuk evaluasi scada_link_timeout_s (SR-29) hanya saat AGV bergerak & terputus dari broker
        public bool isMqttLinkConnected = true;
        private float _mqttDisconnectedTimerS = 0f;
        private bool _lastReadyState = false;

        // Callback untuk MQTT Bridge
        public event Action OnStateChanged;
        public event Action<string, string, List<string>, string> OnMissionStatusUpdated;
        public event Action<string, Dictionary<string, object>> OnEventTriggered;
        public event Action<string, string, string, bool, Dictionary<string, object>> OnAlarmStateChanged;
        public event Action<bool> OnAutoStationModeChanged;

        private readonly HashSet<string> _raisedAlarms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void Awake()
        {
            if (mapLoader == null) mapLoader = FindObjectOfType<MapLoader>();
            if (kinematics == null) kinematics = GetComponent<AGVKinematics>();
            if (sensors == null) sensors = GetComponent<AGVSensors>();
            if (router == null) router = GetComponent<DijkstraRouter>();
            if (router == null) router = FindObjectOfType<DijkstraRouter>();
        }

        private void Start()
        {
            if (kinematics != null)
            {
                kinematics.stateMachineControlled = true;
            }
            if (mapLoader != null && mapLoader.loadedMap != null)
            {
                activeMapVersion = mapLoader.loadedMap.map_version;
            }

            // State mission selalu kosong saat mulai (lihat catatan [NonSerialized] pada activeMission)
            activeMission = null;
            activeMissionId = "";
            activeMissionStep = "";

            EnterState(AGVState.BOOT, AGVSubstate.NONE);
            stmState = STMState.INIT;
            espState = ESPState.NORMAL;
            _bootTimerS = 0f;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            // 1. Cek E-STOP perangkat keras (prioritas tertinggi di semua mode & state - SR-09, SR-10)
            if (kinematics != null && kinematics.isEStopLatched)
            {
                if (currentState != AGVState.E_STOP)
                {
                    HandleHardwareEStopTriggered();
                }
                UpdateReadinessAndLED();
                return;
            }

            // 2. Evaluasi Manajemen Baterai 3 Tingkat (FR-37) & Alarm Berat Berlebih (SR-18)
            EvaluateBatteryThreeTierLogic();
            EvaluatePayloadSafetyLogic();
            EvaluateBumperSafetyLogic();

            if (kinematics == null || kinematics.useLegacyEdgeMotion) StepMotionDecisions(dt);
            UpdateReadinessAndLED();
        }

        private void FixedUpdate()
        {
            var explorer = GetComponent<AGVExploration>();
            if (explorer != null && explorer.Running)
            { explorer.Tick(Time.fixedDeltaTime); UpdateReadinessAndLED(); return; }
            if (kinematics == null || kinematics.useLegacyEdgeMotion || kinematics.isEStopLatched) return;
            StepMotionDecisions(Time.fixedDeltaTime);
            UpdateReadinessAndLED();
        }

        private void StepMotionDecisions(float dt)
        {
            // 3. Keputusan state dan gerak; handler perintah dan watchdog MQTT tetap di pemanggil lama.
            switch (currentState)
            {
                case AGVState.BOOT:
                    StepBootState(dt);
                    break;

                case AGVState.POSE_UNKNOWN:
                    stmState = STMState.DISABLED;
                    break;

                case AGVState.VERIFY_POSE:
                    StepVerifyPoseState(dt);
                    break;

                case AGVState.IDLE:
                    StepIdleState(dt);
                    break;

                case AGVState.MOVING:
                    StepMovingState(dt);
                    break;

                case AGVState.AT_STATION:
                    StepAtStationState(dt);
                    break;

                case AGVState.WAIT_OBSTACLE:
                    StepWaitObstacleState(dt);
                    break;

                case AGVState.WAIT_DECISION:
                    stmState = STMState.LOCKED;
                    break;

                case AGVState.PAUSED:
                    stmState = STMState.LOCKED;
                    break;

                case AGVState.SAFE_STOP:
                    stmState = STMState.LOCKED;
                    break;

                case AGVState.E_STOP:
                    // Ketika tombol fisik E-Stop sudah dilepas (!kinematics.isEStopLatched),
                    // bersihkan alarm E_STOP aktif dan transisikan ke SAFE_STOP (stmState=LOCKED, poseValid=false)
                    // agar perintah 'reset_fault' dari SCADA diizinkan untuk memulihkan ke POSE_UNKNOWN -> set_pose -> IDLE (S8 & S9)
                    SetAlarmActive("E_STOP", "CRITICAL", "stm", false, null);
                    poseValid = false;
                    stmState = STMState.LOCKED;
                    EnterState(AGVState.SAFE_STOP, AGVSubstate.NONE);
                    break;

                case AGVState.FAULT:
                    stmState = STMState.FAULT;
                    break;

                case AGVState.LOW_BATTERY:
                    stmState = STMState.LOCKED;
                    break;
            }
        }

        /// <summary>Alarm SR-24 yang sudah ada pada kontrak v1.1; tidak membuat kode alarm baru.</summary>
        public void NotifyLineLost(string reason)
        {
            kinematics?.StopMotion(true);
            poseValid = false;
            SetAlarmActive("LINE_LOST", "CRITICAL", "stm", true, new Dictionary<string, object>
            {
                { "reason", reason },
                { "edge", new[] { _edgeStartNode, _nextHopNode } }
            });
            EnterState(AGVState.SAFE_STOP, AGVSubstate.NONE);
        }

        private bool _rfidPoseRequired;

        public void NotifyRfidRead(string node, string uid)
        {
            if (kinematics == null || kinematics.useLegacyEdgeMotion) return;
            EmitEvent("rfid_read", new Dictionary<string, object> { { "node", node }, { "rfid_uid", uid } });
        }

        public void NotifyRfidFailure(string reason, string expectedNode, string actualNode)
        {
            kinematics?.StopMotion(true);
            poseValid = false;
            _rfidPoseRequired = true;
            stmState = STMState.DISABLED;
            SetAlarmActive(reason == "RFID_MISMATCH" ? "RFID_MISMATCH" : "POSE_UNKNOWN",
                "WARNING", "hp", true, new Dictionary<string, object>
                {
                    { "reason", reason }, { "expected_node", expectedNode }, { "actual_node", actualNode }
                });
            EnterState(AGVState.POSE_UNKNOWN, AGVSubstate.NONE);
        }

        // =====================================================================
        // Logika Setiap State Utama
        // =====================================================================

        private void StepBootState(float dt)
        {
            _bootTimerS += dt;
            if (_bootTimerS < 0.15f) return;

            if (autoVerifyInitialPoseAtStart)
            {
                SetPose(initialNodeId, initialFacingEdge, "boot_auto");
            }
            else
            {
                poseValid = false;
                SetAlarmActive("POSE_UNKNOWN", "WARNING", "hp", true, new Dictionary<string, object>
                {
                    { "reason", "INITIAL_BOOT" }
                });
                EnterState(AGVState.POSE_UNKNOWN, AGVSubstate.NONE);
            }
        }

        private void StepVerifyPoseState(float dt)
        {
            _verifyPoseTimerS += dt;
            if (_verifyPoseTimerS < 0.05f) return;

            // Validasi bahwa RFID node terbaca sesuai node pose yang di-set
            poseValid = true;
            SetAlarmActive("POSE_UNKNOWN", "WARNING", "hp", false, null);

            EmitEvent("pose_set", new Dictionary<string, object>
            {
                { "node", currentNode },
                { "facing_edge", facingEdge },
                { "rfid_uid", sensors != null ? sensors.lastRfidUid : "04A10001" }
            });

            stmState = STMState.DISABLED;
            EnterState(AGVState.IDLE, AGVSubstate.NONE);
        }

        private void StepIdleState(float dt)
        {
            stmState = STMState.DISABLED;
            currentSubstate = AGVSubstate.NONE;
        }

        private void StepMovingState(float dt)
        {
            stmState = STMState.RUN;

            switch (currentSubstate)
            {
                case AGVSubstate.EDGE_CHECK:
                    StepSubstateEdgeCheck();
                    break;

                case AGVSubstate.TURNING:
                    StepSubstateTurning(dt);
                    break;

                case AGVSubstate.FOLLOW_LINE:
                case AGVSubstate.APPROACH_NODE:
                    StepSubstateFollowAndApproach(dt);
                    break;

                case AGVSubstate.RETURNING:
                    StepSubstateReturning(dt);
                    break;

                case AGVSubstate.AT_NODE:
                    StepSubstateAtNode(dt);
                    break;

                case AGVSubstate.MANUAL_DRIVE:
                    StepSubstateManualDrive(dt);
                    break;
            }
        }

        private void StepSubstateEdgeCheck()
        {
            if (activeRoute == null || _routeIndex >= activeRoute.Count - 1)
            {
                ArriveAtRouteDestination();
                return;
            }

            _edgeStartNode = activeRoute[_routeIndex];
            _nextHopNode = activeRoute[_routeIndex + 1];
            string edgeId = DijkstraRouter.CanonicalEdgeId(_edgeStartNode, _nextHopNode);

            // Periksa apakah edge di depan sudah berstatus terblokir di router (arena/edges)
            if (router != null && router.IsEdgeBlocked(edgeId))
            {
                AttemptRerouteFromNode(_edgeStartNode, "EDGE_BLOCKED_IN_MAP");
                return;
            }

            // Hitung sudut arah edge tujuan
            _targetHeadingDeg = mapLoader != null
                ? mapLoader.GetDirectedEdgeHeadingDeg(_edgeStartNode, _nextHopNode)
                : 0f;

            float currentTheta = kinematics != null ? kinematics.thetaDeg : 0f;
            float angleDiff = Mathf.Abs(Mathf.DeltaAngle(currentTheta, _targetHeadingDeg));

            if (angleDiff > 2.5f)
            {
                // Perlu Zero-Radius Turn terlebih dahulu. Area putar tidak dipindai (tidak ada radar);
                // perlindungan saat berputar adalah bumper kiri/kanan (EvaluateBumperSafetyLogic).
                _isReturningToPreviousNode = false;
                kinematics?.StartTurnToAngle(_targetHeadingDeg);
                EnterState(AGVState.MOVING, AGVSubstate.TURNING);
            }
            else
            {
                BeginFollowLineSegment(_edgeStartNode, _nextHopNode);
            }
        }

        private void StepSubstateTurning(float dt)
        {
            // Selama berputar, bumper kiri/kanan tetap aktif: kontak -> alarm BUMPER + FAULT
            // (ditangani EvaluateBumperSafetyLogic sebelum state ini dijalankan, SR-27).
            if (kinematics != null && kinematics.isSafetyPause)
            {
                kinematics.isSafetyPause = false;
            }

            if (kinematics == null || kinematics.IsTurnComplete)
            {
                if (_isReturningToPreviousNode)
                {
                    // Selesai putar 180° akibat halangan -> mulai RETURNING ke _edgeStartNode
                    edgeTravelElapsedS = 0f;
                    kinematics?.BeginStraightEdgeFollow(_nextHopNode, _edgeStartNode);
                    EnterState(AGVState.MOVING, AGVSubstate.RETURNING);
                }
                else
                {
                    // Selesai putar di node -> mulai FOLLOW_LINE menuju _nextHopNode
                    BeginFollowLineSegment(_edgeStartNode, _nextHopNode);
                }
            }
        }

        private void BeginFollowLineSegment(string fromNode, string toNode)
        {
            _edgeStartNode = fromNode;
            _nextHopNode = toNode;
            facingEdge = DijkstraRouter.CanonicalEdgeId(fromNode, toNode);
            edgeTravelElapsedS = 0f;

            // Cek halangan tepat sebelum masuk segmen
            if (sensors != null && sensors.isFrontObstacleDetected)
            {
                EnterWaitObstacle();
                return;
            }

            kinematics?.BeginStraightEdgeFollow(fromNode, toNode);
            EnterState(AGVState.MOVING, AGVSubstate.FOLLOW_LINE);
        }

        private void StepSubstateFollowAndApproach(float dt)
        {
            edgeTravelElapsedS += dt;

            // 1. Cek halangan depan ToF dalam toleransi heading ±12° (FR-17, FR-45)
            if (sensors != null && sensors.isFrontObstacleDetected)
            {
                float currentTheta = kinematics != null ? kinematics.thetaDeg : 0f;
                float headingTol = mapLoader != null && mapLoader.RuntimeParams != null
                    ? mapLoader.RuntimeParams.heading_tolerance_deg
                    : 12f;

                if (Mathf.Abs(Mathf.DeltaAngle(currentTheta, _targetHeadingDeg)) <= headingTol + 5f)
                {
                    EnterWaitObstacle();
                    return;
                }
            }

            // 2. Sinkronkan substate FOLLOW_LINE vs APPROACH_NODE (15 cm sebelum node tujuan)
            if (kinematics != null)
            {
                if (kinematics.isApproachingNode && currentSubstate != AGVSubstate.APPROACH_NODE)
                {
                    EnterState(AGVState.MOVING, AGVSubstate.APPROACH_NODE);
                }

                // 3. Cek apakah sudah tiba di pusat node tujuan (_nextHopNode)
                if (kinematics.IsSegmentComplete && (kinematics.useLegacyEdgeMotion || kinematics.RfidArrivalConfirmed))
                {
                    currentNode = _nextHopNode;
                    _atNodeDwellTimerS = 0f;

                    string rfidUid = kinematics.useLegacyEdgeMotion
                        ? (mapLoader != null ? mapLoader.GetRfidUid(currentNode) : "04A10001")
                        : kinematics.ConfirmedRfidUid;
                    if (kinematics.useLegacyEdgeMotion)
                        EmitEvent("rfid_read", new Dictionary<string, object>
                        {
                            { "node", currentNode },
                            { "rfid_uid", rfidUid }
                        });
                    // `edge` disertakan agar server tidak perlu menebak edge dari node sebelumnya
                    EmitEvent("node_reached", new Dictionary<string, object>
                    {
                        { "node", currentNode },
                        { "edge", new[] { _edgeStartNode, _nextHopNode } },
                        { "rfid_uid", rfidUid },
                        { "mission_id", string.IsNullOrEmpty(activeMissionId) ? null : activeMissionId },
                        { "elapsed_edge_s", Mathf.Round(edgeTravelElapsedS * 100f) / 100f }
                    });

                    EnterState(AGVState.MOVING, AGVSubstate.AT_NODE);
                }
            }
        }

        private void StepSubstateReturning(float dt)
        {
            edgeTravelElapsedS += dt;

            // Jika saat RETURNING ke node asal terhalang lagi di belakang
            if (sensors != null && sensors.isFrontObstacleDetected)
            {
                // Jeda dengan rem darurat TANPA membatalkan segmen. Dulu memakai StopMotion(), yang
                // menghapus segmen; begitu halangan hilang, IsSegmentComplete langsung true dan AGV
                // dianggap sudah tiba di node asal padahal masih di tengah edge (pose rusak).
                if (kinematics != null)
                {
                    kinematics.isSafetyPause = true;
                    kinematics.isEmergencyBraking = true;
                }
                SetAlarmActive("OBSTACLE", "WARNING", "stm", true, new Dictionary<string, object>
                {
                    { "edge", new[] { _nextHopNode, _edgeStartNode } },
                    { "distance_cm", Mathf.RoundToInt(sensors.frontDistanceMm * 0.1f) }
                });
                return;
            }

            if (kinematics != null && kinematics.isSafetyPause)
            {
                kinematics.isSafetyPause = false;
                kinematics.isEmergencyBraking = false;
                SetAlarmActive("OBSTACLE", "WARNING", "stm", false, null);
            }

            if (kinematics == null || (kinematics.IsSegmentComplete &&
                (kinematics.useLegacyEdgeMotion || kinematics.RfidArrivalConfirmed)))
            {
                // Telah kembali di _edgeStartNode!
                currentNode = _edgeStartNode;
                _isReturningToPreviousNode = false;

                string rfidUid = kinematics != null && !kinematics.useLegacyEdgeMotion
                    ? kinematics.ConfirmedRfidUid
                    : (mapLoader != null ? mapLoader.GetRfidUid(currentNode) : "04A10001");
                EmitEvent("node_reached", new Dictionary<string, object>
                {
                    { "node", currentNode },
                    { "rfid_uid", rfidUid },
                    { "mission_id", string.IsNullOrEmpty(activeMissionId) ? null : activeMissionId },
                    { "elapsed_edge_s", Mathf.Round(edgeTravelElapsedS * 100f) / 100f }
                });

                // Hitung ulang rute dari _edgeStartNode ke _currentDestinationNode via DijkstraRouter
                AttemptRerouteFromNode(currentNode, "OBSTACLE_RETURNED");
            }
        }

        private void StepSubstateAtNode(float dt)
        {
            _atNodeDwellTimerS += dt;
            if (_atNodeDwellTimerS < 0.08f) return;

            // Evaluasi baterai rendah (<= 20%) saat berada di node (FR-37)
            if (sensors != null && sensors.batteryLevel == BatteryLevel.LOW && activeMission != null)
            {
                // Bila rute diganti (kembali ke asal), rute baru dimulai dari node ini dengan indeks 0.
                // Dulu indeks tetap dinaikkan sehingga hop pertama rute baru terlewati dan AGV
                // memotong diagonal keluar garis menuju node kedua.
                if (EvaluateLowBatteryAtNodeDecision())
                {
                    EnterState(AGVState.MOVING, AGVSubstate.EDGE_CHECK);
                    return;
                }
            }

            // Majukan indeks rute
            _routeIndex++;
            if (activeRoute == null || _routeIndex >= activeRoute.Count - 1)
            {
                ArriveAtRouteDestination();
            }
            else
            {
                EnterState(AGVState.MOVING, AGVSubstate.EDGE_CHECK);
            }
        }

        private void StepSubstateManualDrive(float dt)
        {
            // Deadman watchdog 300 ms untuk manual_vel (Bagian 6.4):
            // Hanya menghentikan motor (v = 0, w = 0) dan kembali ke IDLE tanpa memicu SAFE_STOP atau mereset poseValid
            if (Time.time - _lastManualCmdTime > MANUAL_DEADMAN_TIMEOUT_S)
            {
                kinematics?.SetManualVelocity(0f, 0f);
                if (sensors != null && sensors.isAtNodeCenter && !string.IsNullOrEmpty(sensors.detectedNodeId))
                {
                    currentNode = sensors.detectedNodeId;
                }
                EnterState(AGVState.IDLE, AGVSubstate.NONE);
            }
        }

        private void StepAtStationState(float dt)
        {
            stmState = STMState.LOCKED;

            if (currentSubstate == AGVSubstate.LOADING)
            {
                waitingConfirmLoaded = true;
                StepAutoStationCountdown(dt, isLoading: true);

                bool payloadOk = sensors != null &&
                                 sensors.isPayloadPresent &&
                                 sensors.isWeightStable &&
                                 !sensors.isOverweight &&
                                 (activeMission == null || sensors.payloadWeightG <= activeMission.payload_max_g);

                if (confirmLoadedReceived && payloadOk)
                {
                    confirmLoadedReceived = false;
                    waitingConfirmLoaded = false;
                    autoStationCountdown = 0f;
                    _autoStationWeightApplied = false;
                    _carryingPayloadInTransit = true;

                    // Mulai tahap TO_DROPOFF menuju node tujuan mission
                    string destNode = activeMission != null ? activeMission.to : "C";
                    _currentDestinationNode = destNode;

                    RouteResult routeRes = router != null
                        ? router.ComputeRoute(currentNode, destNode)
                        : null;

                    if (routeRes == null || !routeRes.found || routeRes.nodes.Count == 0)
                    {
                        EnterWaitDecisionNoRoute(currentNode, destNode);
                        return;
                    }

                    activeRoute = ValidatedMissionRoute(destNode, routeRes.nodes);
                    _routeIndex = 0;
                    activeMissionStep = "TO_DROPOFF";
                    UpdateMissionStatus(MissionStatus.TO_DROPOFF, activeRoute, null);
                    EnterState(AGVState.MOVING, AGVSubstate.EDGE_CHECK);
                }
            }
            else if (currentSubstate == AGVSubstate.UNLOADING)
            {
                waitingConfirmUnloaded = true;
                StepAutoStationCountdown(dt, isLoading: false);

                bool payloadRemoved = sensors == null || !sensors.isPayloadPresent;

                if (confirmUnloadedReceived && payloadRemoved)
                {
                    confirmUnloadedReceived = false;
                    waitingConfirmUnloaded = false;
                    autoStationCountdown = 0f;
                    _autoStationWeightApplied = false;
                    _carryingPayloadInTransit = false;

                    // Mission selesai (COMPLETED)
                    UpdateMissionStatus(MissionStatus.COMPLETED, new List<string> { currentNode }, null);
                    ClearActiveMission();
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                }
            }
        }

        private void StepAutoStationCountdown(float dt, bool isLoading)
        {
            if (!autoStationMode)
            {
                autoStationCountdown = 0f;
                _autoStationWeightApplied = false;
                return;
            }

            bool alreadyConfirmed = isLoading ? confirmLoadedReceived : confirmUnloadedReceived;
            if (alreadyConfirmed) return;

            if (autoStationCountdown <= 0f && !_autoStationWeightApplied)
            {
                autoStationCountdown = Mathf.Max(0.5f, autoStationDelaySeconds);
            }

            autoStationCountdown = Mathf.Max(0f, autoStationCountdown - dt);
            float halfPointS = Mathf.Max(0.25f, autoStationDelaySeconds * 0.5f);

            if (!_autoStationWeightApplied && autoStationCountdown <= halfPointS)
            {
                _autoStationWeightApplied = true;
                float limitG = activeMission != null && activeMission.payload_max_g > 0f
                    ? activeMission.payload_max_g
                    : (sensors != null ? sensors.maxPayloadWeightG : 1000f);
                // Target simulasi 1500 g, otomatis dibatasi 80% dari max_payload_g (800 g saat batas 1000 g)
                // agar ConfirmLoaded() tidak ditolak oleh proteksi OVERWEIGHT pada sensor Load Cell.
                float autoWeightG = Mathf.Min(1500f, limitG * 0.8f);
                sensors?.SetPayloadWeight(isLoading ? autoWeightG : 0f);
            }

            if (autoStationCountdown <= 0f)
            {
                if (isLoading)
                {
                    ConfirmLoaded(out _);
                }
                else
                {
                    ConfirmUnloaded(out _);
                }
            }
        }

        public void SetAutoStationMode(bool enabled, bool notifyMqttSync = true)
        {
            bool changed = autoStationMode != enabled;
            autoStationMode = enabled;

            if (enabled &&
                currentState == AGVState.AT_STATION &&
                (currentSubstate == AGVSubstate.LOADING || currentSubstate == AGVSubstate.UNLOADING))
            {
                if (autoStationCountdown <= 0f && !_autoStationWeightApplied)
                {
                    autoStationCountdown = Mathf.Max(0.5f, autoStationDelaySeconds);
                }
            }
            else if (!enabled)
            {
                autoStationCountdown = 0f;
                _autoStationWeightApplied = false;
            }

            if (changed)
            {
                Debug.Log($"[AGVStateMachine] Auto-Station Mode -> {(enabled ? "ON (3s)" : "OFF")}");
                OnStateChanged?.Invoke();
                if (notifyMqttSync)
                {
                    OnAutoStationModeChanged?.Invoke(enabled);
                }
            }
        }

        private void StepWaitObstacleState(float dt)
        {
            stmState = STMState.LOCKED;
            obstacleWaitElapsedS += dt;

            // 1. Jika halangan hilang sebelum waktu tunggu habis -> lanjutkan perjalanan (FR-18)
            if (sensors == null || !sensors.isFrontObstacleDetected)
            {
                SetAlarmActive("OBSTACLE", "WARNING", "stm", false, null);
                obstacleWaitElapsedS = 0f;

                kinematics?.BeginStraightEdgeFollow(_edgeStartNode, _nextHopNode);
                EnterState(AGVState.MOVING, AGVSubstate.FOLLOW_LINE);
                return;
            }

            // 2. Cek apakah waktu tunggu obstacle_wait_s (default 12 detik) telah tercapai (FR-19)
            float waitLimitS = (mapLoader != null && mapLoader.RuntimeParams != null)
                ? mapLoader.RuntimeParams.obstacle_wait_s
                : 12f;

            if (obstacleWaitElapsedS < waitLimitS)
            {
                return;
            }

            // 3. Waktu tunggu 12 detik habis: tandai edge terblokir & kirim event edge_blocked_detected
            string blockedEdgeId = DijkstraRouter.CanonicalEdgeId(_edgeStartNode, _nextHopNode);
            if (router != null && !router.IsEdgeBlocked(blockedEdgeId))
            {
                router.SetEdgeBlocked(blockedEdgeId, true, "DETECTED");
            }

            EmitEvent("edge_blocked_detected", new Dictionary<string, object>
            {
                { "edge", new[] { _edgeStartNode, _nextHopNode } },
                { "edge_id", blockedEdgeId },
                { "mission_id", string.IsNullOrEmpty(activeMissionId) ? null : activeMissionId },
                { "wait_s", Mathf.Round(obstacleWaitElapsedS * 10f) / 10f }
            });

            // 4. Area putar tidak dipindai sebelum putar balik (tidak ada radar, OPEN-07);
            //    bumper kiri/kanan tetap aktif selama berputar (FR-50, SR-27).
            SetAlarmActive("OBSTACLE", "WARNING", "stm", false, null);

            // 5. Putar balik 180° di tempat (Zero-Radius Turn) menghadap kembali ke _edgeStartNode
            float returnHeadingDeg = mapLoader != null
                ? mapLoader.GetDirectedEdgeHeadingDeg(_nextHopNode, _edgeStartNode)
                : Mathf.Repeat(_targetHeadingDeg + 180f, 360f);

            _targetHeadingDeg = returnHeadingDeg;
            _isReturningToPreviousNode = true;
            obstacleWaitElapsedS = 0f;

            kinematics?.StartTurnToAngle(returnHeadingDeg);
            EnterState(AGVState.MOVING, AGVSubstate.TURNING);
        }

        // =====================================================================
        // Penanganan Halangan, Rerouting, dan Tujuan Rute
        // =====================================================================

        private void EnterWaitObstacle()
        {
            kinematics?.StopMotion(true);
            obstacleWaitElapsedS = 0f;
            int distCm = sensors != null ? Mathf.RoundToInt(sensors.frontDistanceMm * 0.1f) : 25;

            SetAlarmActive("OBSTACLE", "WARNING", "stm", true, new Dictionary<string, object>
            {
                { "edge", new[] { _edgeStartNode, _nextHopNode } },
                { "distance_cm", distCm }
            });

            EnterState(AGVState.WAIT_OBSTACLE, AGVSubstate.NONE);
        }

        private void AttemptRerouteFromNode(string fromNode, string reason)
        {
            if (string.IsNullOrEmpty(_currentDestinationNode))
            {
                EnterState(AGVState.IDLE, AGVSubstate.NONE);
                return;
            }

            RouteResult newRoute = router != null
                ? router.ComputeRoute(fromNode, _currentDestinationNode)
                : null;

            if (newRoute != null && newRoute.found && newRoute.nodes.Count > 0)
            {
                activeRoute = newRoute.nodes;
                _routeIndex = 0;

                EmitEvent("reroute", new Dictionary<string, object>
                {
                    { "from", fromNode },
                    { "to", _currentDestinationNode },
                    { "route", activeRoute },
                    { "reason", reason },
                    { "mission_id", string.IsNullOrEmpty(activeMissionId) ? null : activeMissionId }
                });

                if (activeMission != null)
                {
                    UpdateMissionStatus(activeMissionStatus, activeRoute, null);
                }

                EnterState(AGVState.MOVING, AGVSubstate.EDGE_CHECK);
            }
            else
            {
                EnterWaitDecisionNoRoute(fromNode, _currentDestinationNode);
            }
        }

        private void EnterWaitDecisionNoRoute(string fromNode, string toNode)
        {
            kinematics?.StopMotion(false);
            stmState = STMState.LOCKED;

            SetAlarmActive("NO_ROUTE", "WARNING", "hp", true, new Dictionary<string, object>
            {
                { "from", fromNode },
                { "to", toNode },
                { "mission_id", string.IsNullOrEmpty(activeMissionId) ? null : activeMissionId }
            });

            if (activeMission != null)
            {
                UpdateMissionStatus(MissionStatus.WAIT_DECISION, new List<string> { currentNode }, "NO_ROUTE");
            }

            EnterState(AGVState.WAIT_DECISION, AGVSubstate.NONE);
        }

        private void ArriveAtRouteDestination()
        {
            kinematics?.StopMotion(false);
            if (activeRoute != null && activeRoute.Count > 0)
            {
                currentNode = activeRoute[activeRoute.Count - 1];
            }

            // Jika sedang menjalankan Mission di mode AUTO
            if (activeMission != null)
            {
                if (activeMissionStep == "TO_PICKUP" && currentNode == activeMission.from)
                {
                    activeMissionStep = "LOADING";
                    waitingConfirmLoaded = true;
                    confirmLoadedReceived = false;
                    UpdateMissionStatus(MissionStatus.LOADING, new List<string> { currentNode }, null);
                    EnterState(AGVState.AT_STATION, AGVSubstate.LOADING);
                    return;
                }

                if (activeMissionStep == "TO_DROPOFF" && currentNode == activeMission.to)
                {
                    activeMissionStep = "UNLOADING";
                    waitingConfirmUnloaded = true;
                    confirmUnloadedReceived = false;
                    UpdateMissionStatus(MissionStatus.UNLOADING, new List<string> { currentNode }, null);
                    EnterState(AGVState.AT_STATION, AGVSubstate.UNLOADING);
                    return;
                }

                if (activeMissionStep == "RETURNING_ORIGIN" && currentNode == activeMission.from)
                {
                    UpdateMissionStatus(MissionStatus.CANCELLED, new List<string> { currentNode }, "RETURNED_TO_ORIGIN");
                    ClearActiveMission();
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                    return;
                }
            }

            // Jika di mode SEMI_AUTO dan masih ada target di antrean
            if (currentMode == AGVMode.SEMI_AUTO && semiAutoQueue.Count > 0)
            {
                string nextTarget = semiAutoQueue[0];
                semiAutoQueue.RemoveAt(0);
                StartPointToPointNavigation(nextTarget);
                return;
            }

            activeRoute = new List<string>();
            EnterState(AGVState.IDLE, AGVSubstate.NONE);
        }

        // =====================================================================
        // Manajemen Baterai 3 Tingkat (FR-37) & Keamanan Payload (FR-04a, SR-18)
        // =====================================================================

        private void EvaluateBatteryThreeTierLogic()
        {
            if (sensors == null) return;

            BatteryLevel level = sensors.batteryLevel;

            // 1. Tingkat Kritis (<= 10% atau < 12.0V -> BATTERY_CRIT -> LOW_BATTERY)
            if (level == BatteryLevel.CRITICAL)
            {
                SetAlarmActive("BATTERY_CRIT", "CRITICAL", "stm", true, new Dictionary<string, object>
                {
                    { "soc", Mathf.Round(sensors.socPercent * 10f) / 1000f },
                    { "v", sensors.voltageV }
                });

                if (currentState != AGVState.LOW_BATTERY && currentState != AGVState.E_STOP)
                {
                    kinematics?.StopMotion(true);
                    stmState = STMState.LOCKED;
                    EnterState(AGVState.LOW_BATTERY, AGVSubstate.NONE);
                }
                return;
            }
            else
            {
                SetAlarmActive("BATTERY_CRIT", "CRITICAL", "stm", false, null);
            }

            // 2. Tingkat Rendah (<= 20% -> BATTERY_LOW)
            if (level == BatteryLevel.LOW)
            {
                SetAlarmActive("BATTERY_LOW", "WARNING", "stm", true, new Dictionary<string, object>
                {
                    { "soc", Mathf.Round(sensors.socPercent * 10f) / 1000f },
                    { "v", sensors.voltageV }
                });
                SetAlarmActive("BATTERY_WARN", "WARNING", "stm", true, null);
                return;
            }
            else
            {
                SetAlarmActive("BATTERY_LOW", "WARNING", "stm", false, null);
            }

            // 3. Tingkat Peringatan (<= 30% -> BATTERY_WARN)
            if (level == BatteryLevel.WARNING)
            {
                SetAlarmActive("BATTERY_WARN", "WARNING", "stm", true, new Dictionary<string, object>
                {
                    { "soc", Mathf.Round(sensors.socPercent * 10f) / 1000f },
                    { "v", sensors.voltageV }
                });
            }
            else
            {
                SetAlarmActive("BATTERY_WARN", "WARNING", "stm", false, null);
            }
        }

        /// <summary>
        /// Saat baterai berada di tingkat Rendah (<= 20%), bandingkan sisa energi di atas batas kritis
        /// terhadap energi yang dibutuhkan untuk menyelesaikan mission vs kembali ke stasiun asal (FR-37).
        /// </summary>
        private bool EvaluateLowBatteryAtNodeDecision()
        {
            if (sensors == null || router == null || activeMission == null) return false;

            float critPct = (mapLoader != null && mapLoader.RuntimeParams != null)
                ? mapLoader.RuntimeParams.battery_crit_pct
                : 10f;
            float availableEnergyPct = Mathf.Max(0f, sensors.socPercent - critPct);

            RouteResult toDest = router.ComputeRoute(currentNode, _currentDestinationNode);
            RouteResult toOrigin = router.ComputeRoute(currentNode, activeMission.from);

            float costToDest = toDest != null && toDest.found ? toDest.estimatedSocCostPct : 999f;
            float costToOrigin = toOrigin != null && toOrigin.found ? toOrigin.estimatedSocCostPct : 999f;

            // Jika energi tidak cukup mencapai tujuan namun masih cukup untuk kembali ke asal
            if (availableEnergyPct < costToDest && availableEnergyPct >= costToOrigin && currentNode != activeMission.from)
            {
                _currentDestinationNode = activeMission.from;
                activeMissionStep = "RETURNING_ORIGIN";
                activeRoute = toOrigin.nodes;
                _routeIndex = 0;
                EmitEvent("reroute", new Dictionary<string, object>
                {
                    { "from", currentNode },
                    { "to", activeMission.from },
                    { "route", activeRoute },
                    { "reason", "BATTERY_LOW_RETURN_ORIGIN" }
                });
                return true;
            }
            return false;
        }

        private void EvaluatePayloadSafetyLogic()
        {
            if (sensors == null) return;

            // 1. Deteksi Overweight (> 1000 g, usulan OPEN-18 - SR-18)
            if (sensors.isOverweight)
            {
                SetAlarmActive("OVERWEIGHT", "WARNING", "stm", true, new Dictionary<string, object>
                {
                    { "weight_g", Mathf.RoundToInt(sensors.payloadWeightG) },
                    { "max_g", Mathf.RoundToInt(sensors.maxPayloadWeightG) }
                });
            }
            else
            {
                SetAlarmActive("OVERWEIGHT", "WARNING", "stm", false, null);
            }

            // 2. Deteksi kehilangan muatan di tengah jalan saat TO_DROPOFF (FR-04a)
            if (_carryingPayloadInTransit &&
                activeMission != null &&
                activeMissionStep == "TO_DROPOFF" &&
                (currentState == AGVState.MOVING || currentState == AGVState.WAIT_OBSTACLE) &&
                !sensors.isPayloadPresent)
            {
                _carryingPayloadInTransit = false;
                kinematics?.StopMotion(true);

                EmitEvent("payload_removed", new Dictionary<string, object>
                {
                    { "mission_id", activeMissionId },
                    { "node", currentNode }
                });

                SetAlarmActive("PAYLOAD_LOST", "CRITICAL", "stm", true, new Dictionary<string, object>
                {
                    { "mission_id", activeMissionId },
                    { "edge", new[] { _edgeStartNode, _nextHopNode } }
                });

                EnterState(AGVState.FAULT, AGVSubstate.NONE);
            }
        }

        /// <summary>
        /// Bumper micro switch depan / kiri / kanan (SR-16, SR-27): kontak memutus motor dan AGV masuk FAULT
        /// dengan alarm `BUMPER` yang membawa `data.side` (FRONT | LEFT | RIGHT | UNKNOWN). Reset oleh operator.
        /// </summary>
        private void EvaluateBumperSafetyLogic()
        {
            if (sensors == null || !sensors.isBumperPressed) return;
            if (currentState == AGVState.FAULT || currentState == AGVState.E_STOP) return;

            kinematics?.StopMotion(true);
            stmState = STMState.FAULT;

            SetAlarmActive("BUMPER", "CRITICAL", "stm", true, new Dictionary<string, object>
            {
                { "side", string.IsNullOrEmpty(sensors.bumperSide) ? "UNKNOWN" : sensors.bumperSide },
                { "node", currentNode }
            });

            EnterState(AGVState.FAULT, AGVSubstate.NONE);
        }

        private void HandleHardwareEStopTriggered()
        {
            kinematics?.StopMotion(true);
            stmState = STMState.ESTOP;
            poseValid = false;
            // Gerak yang sedang berjalan gugur; tidak ada yang dilanjutkan otomatis setelah E-Stop
            _stateBeforePause = AGVState.IDLE;
            _substateBeforePause = AGVSubstate.NONE;

            SetAlarmActive("E_STOP", "CRITICAL", "stm", true, new Dictionary<string, object>
            {
                { "node", currentNode }
            });

            EnterState(AGVState.E_STOP, AGVSubstate.NONE);
        }

        // =====================================================================
        // Eksekusi Mission & Perintah Operator / SCADA (Bagian 7 & 8)
        // =====================================================================

        /// <summary>
        /// Menerima dan memulai mission baru dari `agv/1/mission`.
        /// </summary>
        public bool AcceptMission(MissionAssignment mission, out string rejectReason)
        {
            rejectReason = null;
            if (AGV.Environment.AGVTerrainManager.Instance != null && AGV.Environment.AGVTerrainManager.Instance.RequiresReview)
            { rejectReason = "TERRAIN_REVIEW_REQUIRED"; return false; }
            if (mission == null || string.IsNullOrEmpty(mission.mission_id))
            {
                rejectReason = "INVALID_MISSION_PAYLOAD";
                return false;
            }

            if (currentMode != AGVMode.AUTO)
            {
                rejectReason = $"MODE_NOT_AUTO ({currentMode})";
                UpdateMissionStatusForId(mission.mission_id, MissionStatus.FAILED, null, rejectReason);
                return false;
            }

            if (currentState != AGVState.IDLE || !poseValid)
            {
                rejectReason = $"AGV_NOT_IDLE_OR_POSE_INVALID ({currentState})";
                UpdateMissionStatusForId(mission.mission_id, MissionStatus.FAILED, null, rejectReason);
                return false;
            }

            if (mission.map_version > 0 && mission.map_version != activeMapVersion)
            {
                rejectReason = $"MAP_MISMATCH (agv={activeMapVersion}, mission={mission.map_version})";
                SetAlarmActive("MAP_MISMATCH", "WARNING", "hp", true, new Dictionary<string, object>
                {
                    { "agv_map_version", activeMapVersion },
                    { "mission_map_version", mission.map_version }
                });
                UpdateMissionStatusForId(mission.mission_id, MissionStatus.FAILED, null, rejectReason);
                return false;
            }

            SetAlarmActive("MAP_MISMATCH", "WARNING", "hp", false, null);

            if (sensors != null && sensors.batteryLevel != BatteryLevel.OK)
            {
                rejectReason = $"BATTERY_NOT_OK ({sensors.batteryLevel})";
                UpdateMissionStatusForId(mission.mission_id, MissionStatus.FAILED, null, rejectReason);
                return false;
            }

            // Cek rute menuju stasiun penjemputan (from) dan pengantaran (to)
            RouteResult toPickupRoute = router != null ? router.ComputeRoute(currentNode, mission.from) : null;
            RouteResult toDropoffPreview = router != null ? router.ComputeRoute(mission.from, mission.to) : null;

            if (toPickupRoute == null || !toPickupRoute.found || toDropoffPreview == null || !toDropoffPreview.found)
            {
                rejectReason = "NO_ROUTE";
                SetAlarmActive("NO_ROUTE", "WARNING", "hp", true, new Dictionary<string, object>
                {
                    { "from", mission.from },
                    { "to", mission.to }
                });
                UpdateMissionStatusForId(mission.mission_id, MissionStatus.FAILED, null, rejectReason);
                return false;
            }

            activeMission = mission;
            activeMissionId = mission.mission_id;
            waitingConfirmLoaded = false;
            waitingConfirmUnloaded = false;
            confirmLoadedReceived = false;
            confirmUnloadedReceived = false;
            _carryingPayloadInTransit = false;

            // Publikasikan ACCEPTED beserta rute awal
            List<string> acceptedRoute = currentNode == mission.from ? toDropoffPreview.nodes : toPickupRoute.nodes;
            UpdateMissionStatus(MissionStatus.ACCEPTED, acceptedRoute, null);

            // Jika AGV sudah berada di stasiun penjemputan (mis. Node A), langsung masuk LOADING
            if (currentNode == mission.from)
            {
                activeRoute = new List<string> { currentNode };
                activeMissionStep = "LOADING";
                waitingConfirmLoaded = true;
                UpdateMissionStatus(MissionStatus.LOADING, activeRoute, null);
                EnterState(AGVState.AT_STATION, AGVSubstate.LOADING);
            }
            else
            {
                // Jalankan TO_PICKUP menuju node asal mission
                activeRoute = toPickupRoute.nodes;
                _routeIndex = 0;
                _currentDestinationNode = mission.from;
                activeMissionStep = "TO_PICKUP";
                UpdateMissionStatus(MissionStatus.TO_PICKUP, activeRoute, null);
                EnterState(AGVState.MOVING, AGVSubstate.EDGE_CHECK);
            }

            return true;
        }

        public bool ConfirmLoaded(out string reason)
        {
            reason = null;
            if (currentState != AGVState.AT_STATION || currentSubstate != AGVSubstate.LOADING)
            {
                reason = "NOT_IN_LOADING_STATE";
                return false;
            }

            // Dalam pengujian simulasi, jika pengguna belum menekan tombol Taruh Payload,
            // otomatis simulasikan peletakan muatan 800 g agar alur SCADA mulus jika belum ada beban.
            // (Dulu 1500 g: dengan batas payload 1000 g itu langsung OVERWEIGHT dan confirm_loaded selalu ditolak.)
            if (sensors != null && !sensors.isPayloadPresent)
            {
                float autoWeightG = 800f;
                float limitG = sensors.maxPayloadWeightG;
                if (activeMission != null && activeMission.payload_max_g > 0f)
                {
                    limitG = Mathf.Min(limitG, activeMission.payload_max_g);
                }
                sensors.SetPayloadWeight(Mathf.Min(autoWeightG, limitG * 0.8f));
            }

            if (sensors != null && sensors.isOverweight)
            {
                reason = "PAYLOAD_OVERWEIGHT";
                return false;
            }

            confirmLoadedReceived = true;
            return true;
        }

        public bool ConfirmUnloaded(out string reason)
        {
            reason = null;
            if (currentState != AGVState.AT_STATION || currentSubstate != AGVSubstate.UNLOADING)
            {
                reason = "NOT_IN_UNLOADING_STATE";
                return false;
            }

            // Jika muatan masih ada di atas tray saat confirm_unloaded dikirim dari SCADA,
            // otomatis angkat muatan (0g)
            if (sensors != null && sensors.isPayloadPresent)
            {
                sensors.SetPayloadWeight(0f);
            }

            confirmUnloadedReceived = true;
            return true;
        }

        /// <summary>
        /// Dipanggil oleh AGVMqttBridge setiap frame untuk memantau scada_link_timeout_s (SR-29):
        /// - TIDAK memicu SAFE_STOP atau menghapus poseValid saat AGV sedang standby (IDLE/AT_STATION/dll.) menunggu perintah web.
        /// - Hanya memicu SAFE_STOP apabila koneksi socket broker MQTT terputus (!connected) selama >= scada_link_timeout_s
        ///   SAAT AGV sedang bergerak menjalankan misi otonom/semi-otonom, tanpa menghapus poseValid.
        /// </summary>
        public void NotifyMqttConnectionState(bool connected, float dt)
        {
            isMqttLinkConnected = connected;
            if (connected)
            {
                _mqttDisconnectedTimerS = 0f;
                return;
            }

            bool isAutonomousMoving = (currentState == AGVState.MOVING) &&
                                      (currentSubstate != AGVSubstate.MANUAL_DRIVE);
            if (!isAutonomousMoving)
            {
                _mqttDisconnectedTimerS = 0f;
                return;
            }

            _mqttDisconnectedTimerS += Mathf.Max(0f, dt);
            float linkTimeoutS = (mapLoader != null && mapLoader.RuntimeParams != null)
                ? Mathf.Max(2f, mapLoader.RuntimeParams.scada_link_timeout_s)
                : 5.0f;

            if (_mqttDisconnectedTimerS >= linkTimeoutS)
            {
                _mqttDisconnectedTimerS = 0f;
                _stateBeforePause = currentState;
                _substateBeforePause = currentSubstate;
                kinematics?.StopMotion(true);
                EnterState(AGVState.SAFE_STOP, AGVSubstate.NONE);
            }
        }

        /// <summary>
        /// Menangani perintah `start` dari SCADA:
        /// - Pada mode AUTO: memastikan AGV berada di IDLE dengan poseValid = true & isReady = true agar siap auto-dispatch.
        /// - Pada mode SEMI_AUTO: mengeksekusi node berikutnya pada antrean `semiAutoQueue`.
        /// </summary>
        public bool StartCommand(out string reason)
        {
            reason = null;
            if (kinematics != null && kinematics.isEStopLatched)
            {
                reason = "PHYSICAL_ESTOP_STILL_LATCHED";
                return false;
            }

            if (currentMode == AGVMode.SEMI_AUTO)
            {
                if (currentState == AGVState.PAUSED || currentState == AGVState.SAFE_STOP)
                {
                    if (_stateBeforePause == AGVState.MOVING)
                    {
                        return ResumeAGV(out reason);
                    }
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                }

                if (semiAutoQueue.Count > 0)
                {
                    string nextTarget = semiAutoQueue[0];
                    semiAutoQueue.RemoveAt(0);
                    bool navOk = StartPointToPointNavigation(nextTarget);
                    if (!navOk) reason = "NO_ROUTE";
                    return navOk;
                }

                RefreshReadiness();
                OnStateChanged?.Invoke();
                return true;
            }

            // Mode AUTO (atau mode lainnya)
            if (currentState == AGVState.E_STOP || currentState == AGVState.FAULT || currentState == AGVState.LOW_BATTERY)
            {
                reason = $"CANNOT_START_IN_{currentState}";
                return false;
            }

            // `start` TIDAK boleh membuat pose menjadi valid. Dulu POSE_UNKNOWN / SAFE_STOP pasca E-Stop
            // langsung menjadi IDLE + poseValid = true tanpa set_pose (melanggar FR-32, FR-34).
            if (!poseValid)
            {
                reason = "POSE_INVALID_SET_POSE_REQUIRED";
                return false;
            }

            if (currentState == AGVState.PAUSED || currentState == AGVState.SAFE_STOP)
            {
                // Lanjutkan pekerjaan yang dijeda (termasuk mission yang sedang LOADING/UNLOADING),
                // jangan dibuang ke IDLE dengan mission masih menggantung.
                if (_stateBeforePause != AGVState.IDLE || activeMission != null)
                {
                    return ResumeAGV(out reason);
                }
                EnterState(AGVState.IDLE, AGVSubstate.NONE);
            }

            if (currentState == AGVState.IDLE)
            {
                SetAlarmActive("NO_ROUTE", "WARNING", "hp", false, null);
                SetAlarmActive("OBSTACLE", "WARNING", "stm", false, null);
            }

            RefreshReadiness();
            OnStateChanged?.Invoke();
            return true;
        }

        public bool PauseAGV(out string reason)
        {
            reason = null;
            if (currentState == AGVState.E_STOP || currentState == AGVState.FAULT)
            {
                reason = $"CANNOT_PAUSE_IN_{currentState}";
                return false;
            }
            if (currentState == AGVState.PAUSED) return true;

            _stateBeforePause = currentState;
            _substateBeforePause = currentSubstate;
            kinematics?.StopMotion(false);
            EnterState(AGVState.PAUSED, AGVSubstate.NONE);
            return true;
        }

        public bool ResumeAGV(out string reason)
        {
            reason = null;
            if (currentState != AGVState.PAUSED && currentState != AGVState.SAFE_STOP)
            {
                reason = $"NOT_PAUSED ({currentState})";
                return false;
            }

            if (_stateBeforePause == AGVState.MOVING)
            {
                // StopMotion() saat jeda membatalkan segmen/putaran di kinematika, jadi harus dimulai lagi.
                if (_substateBeforePause == AGVSubstate.FOLLOW_LINE || _substateBeforePause == AGVSubstate.APPROACH_NODE)
                {
                    kinematics?.BeginStraightEdgeFollow(_edgeStartNode, _nextHopNode);
                }
                else if (_substateBeforePause == AGVSubstate.RETURNING)
                {
                    // Dulu tidak dimulai lagi: AGV langsung dianggap tiba di node asal padahal di tengah edge
                    kinematics?.BeginStraightEdgeFollow(_nextHopNode, _edgeStartNode);
                }
                else if (_substateBeforePause == AGVSubstate.TURNING)
                {
                    // Dulu putaran dianggap selesai dan AGV maju dengan arah hadap yang salah
                    kinematics?.StartTurnToAngle(_targetHeadingDeg);
                }
                else if (_substateBeforePause == AGVSubstate.MANUAL_DRIVE)
                {
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                    return true;
                }
                EnterState(AGVState.MOVING, _substateBeforePause);
            }
            else
            {
                EnterState(_stateBeforePause, _substateBeforePause);
            }
            return true;
        }

        public bool StopSafe(out string reason)
        {
            reason = null;
            if (currentState == AGVState.E_STOP || currentState == AGVState.FAULT)
            {
                // Sudah berhenti di state yang lebih ketat; jangan diturunkan menjadi SAFE_STOP
                kinematics?.StopMotion(true);
                return true;
            }
            // Simpan pekerjaan yang sedang berjalan supaya `resume`/`start` bisa melanjutkannya dan
            // `cancel_mission` bisa membatalkannya dengan benar. Dulu state sebelumnya dipaksa IDLE:
            // mission tetap menggantung (AGV tidak pernah `ready` lagi) dan AGV bisa menjadi IDLE di tengah edge.
            if (currentState != AGVState.SAFE_STOP && currentState != AGVState.PAUSED)
            {
                _stateBeforePause = currentState;
                _substateBeforePause = currentSubstate;
            }
            kinematics?.StopMotion(true);
            EnterState(AGVState.SAFE_STOP, AGVSubstate.NONE);
            return true;
        }

        public bool ResetFaultCommand(out string reason)
        {
            reason = null;
            if (kinematics != null && kinematics.isEStopLatched)
            {
                reason = "PHYSICAL_ESTOP_STILL_LATCHED";
                return false;
            }
            if (sensors != null && sensors.isBumperPressed)
            {
                // Bumper masih tertekan: singkirkan benda / geser AGV dulu sebelum reset
                reason = "BUMPER_STILL_PRESSED";
                return false;
            }

            if (_rfidPoseRequired && kinematics != null && !kinematics.useLegacyEdgeMotion)
            {
                reason = "POSE_INVALID_SET_POSE_REQUIRED";
                return false;
            }
            bool wasEStopOrFault = (currentState == AGVState.E_STOP || currentState == AGVState.FAULT || currentState == AGVState.SAFE_STOP);
            kinematics?.ResetFault();

            SetAlarmActive("E_STOP", "CRITICAL", "stm", false, null);
            SetAlarmActive("PAYLOAD_LOST", "CRITICAL", "stm", false, null);
            SetAlarmActive("NO_ROUTE", "WARNING", "hp", false, null);
            SetAlarmActive("OBSTACLE", "WARNING", "stm", false, null);
            SetAlarmActive("BUMPER", "CRITICAL", "stm", false, null);
            SetAlarmActive("LINE_LOST", "CRITICAL", "stm", false, null);

            if (wasEStopOrFault && (sensors == null || !sensors.isAtNodeCenter))
            {
                // Pasca E-Stop / Fault di luar titik node: wajib inisialisasi pose ulang (FR-32, FR-34)
                poseValid = false;
                SetAlarmActive("POSE_UNKNOWN", "WARNING", "hp", true, new Dictionary<string, object>
                {
                    { "reason", "POST_FAULT_RESET" }
                });
                EnterState(AGVState.POSE_UNKNOWN, AGVSubstate.NONE);
            }
            else
            {
                poseValid = true;
                SetAlarmActive("POSE_UNKNOWN", "WARNING", "hp", false, null);
                EnterState(AGVState.IDLE, AGVSubstate.NONE);
            }
            return true;
        }

        public bool SetMode(string modeStr, out string reason)
        {
            reason = null;
            if (!Enum.TryParse(modeStr, true, out AGVMode parsedMode))
            {
                reason = $"UNKNOWN_MODE ({modeStr})";
                return false;
            }

            if (parsedMode == currentMode)
            {
                RefreshReadiness();
                OnStateChanged?.Invoke();
                return true;
            }

            // FR-40: pindah mode hanya saat AGV diam. Dulu AGV yang sedang bergerak dihentikan dan
            // dijadikan IDLE di tengah edge (node saat ini tidak lagi sesuai posisi fisik).
            if (currentState == AGVState.MOVING)
            {
                reason = "AGV_MOVING (FR-40)";
                return false;
            }
            if (currentState == AGVState.E_STOP)
            {
                reason = "CANNOT_CHANGE_MODE_IN_E_STOP";
                return false;
            }
            // FR-40: AUTO / SEMI_AUTO mensyaratkan pose valid. Dulu pose langsung dianggap valid di sini.
            if ((parsedMode == AGVMode.AUTO || parsedMode == AGVMode.SEMI_AUTO) && !poseValid)
            {
                reason = "POSE_INVALID_SET_POSE_REQUIRED (FR-40)";
                return false;
            }

            if ((currentState == AGVState.SAFE_STOP || currentState == AGVState.PAUSED) &&
                activeMission == null && _stateBeforePause == AGVState.IDLE && poseValid)
            {
                EnterState(AGVState.IDLE, AGVSubstate.NONE);
            }

            currentMode = parsedMode;
            RefreshReadiness();
            OnStateChanged?.Invoke();
            return true;
        }

        /// <summary>
        /// Mengatur pose awal AGV (`set_pose`: `node` & `facing_edge`) sesuai FR-32..FR-34.
        /// </summary>
        public bool SetPose(string nodeId, string facingEdgeStr, string bySource = "operator")
        {
            if (string.IsNullOrEmpty(nodeId)) nodeId = "A";
            nodeId = nodeId.Trim().ToUpperInvariant();

            // set_pose hanya saat AGV diam dan tidak dalam E-Stop/FAULT (reset_fault dulu), dan hanya ke
            // node yang ada di peta. Dulu tanpa pemeriksaan: AGV bisa "diteleportasi" saat bergerak,
            // dan node tak dikenal membuat pose dinyatakan valid di posisi lama.
            if (currentState == AGVState.MOVING || currentState == AGVState.E_STOP || currentState == AGVState.FAULT)
            {
                return false;
            }
            if (mapLoader != null && mapLoader.GetNode(nodeId) == null)
            {
                return false;
            }

            // Mission yang masih menggantung (mis. setelah FAULT/E-Stop di tengah mission) tidak bisa
            // dilanjutkan dari pose baru: laporkan FAILED supaya MES tahu dan AGV bisa `ready` lagi.
            // Dulu mission dibiarkan aktif selamanya sehingga AGV tidak pernah siap menerima mission baru.
            if (activeMission != null || !string.IsNullOrEmpty(activeMissionId))
            {
                UpdateMissionStatus(MissionStatus.FAILED, new List<string> { currentNode }, "POSE_RESET_AFTER_FAULT");
                ClearActiveMission();
            }

            if (string.IsNullOrEmpty(facingEdgeStr))
            {
                facingEdgeStr = nodeId == "A" ? "A-B" : $"{nodeId}-E";
            }

            float targetTheta = 0f;
            if (mapLoader != null)
            {
                string[] parts = facingEdgeStr.Split('-');
                if (parts.Length == 2)
                {
                    string otherNode = parts[0].Equals(nodeId, StringComparison.OrdinalIgnoreCase) ? parts[1] : parts[0];
                    targetTheta = mapLoader.GetDirectedEdgeHeadingDeg(nodeId, otherNode);
                }
            }

            currentNode = nodeId;
            facingEdge = DijkstraRouter.CanonicalEdgeId(facingEdgeStr);
            kinematics?.SnapToNode(nodeId, targetTheta);
            sensors?.ScanRfidNode();

            _rfidPoseRequired = false;
            SetAlarmActive("RFID_MISMATCH", "WARNING", "hp", false, null);
            poseValid = true;
            SetAlarmActive("POSE_UNKNOWN", "WARNING", "hp", false, null);
            EmitEvent("pose_set", new Dictionary<string, object>
            {
                { "node", currentNode },
                { "facing_edge", facingEdge },
                { "rfid_uid", sensors != null ? sensors.lastRfidUid : "04A10001" }
            });

            stmState = STMState.DISABLED;
            _verifyPoseTimerS = 0f;
            EnterState(AGVState.IDLE, AGVSubstate.NONE);
            RefreshReadiness();
            OnStateChanged?.Invoke();
            return true;
        }

        public bool ApplyOperatorDecision(string choice, out string reason)
        {
            reason = null;
            if (currentState != AGVState.WAIT_DECISION)
            {
                reason = "NOT_IN_WAIT_DECISION";
                return false;
            }

            SetAlarmActive("NO_ROUTE", "WARNING", "hp", false, null);
            string norm = (choice ?? "WAIT").Trim().ToUpperInvariant();

            switch (norm)
            {
                case "WAIT":
                    // Tetap di WAIT_DECISION atau coba hitung ulang rute jika edge sudah dibuka
                    AttemptRerouteFromNode(currentNode, "DECISION_WAIT_RETRY");
                    return true;

                case "RETURN_ORIGIN":
                    if (activeMission != null)
                    {
                        _currentDestinationNode = activeMission.from;
                        activeMissionStep = "RETURNING_ORIGIN";
                        AttemptRerouteFromNode(currentNode, "DECISION_RETURN_ORIGIN");
                    }
                    else
                    {
                        StartPointToPointNavigation("A");
                    }
                    return true;

                case "CANCEL_STAY":
                    if (activeMission != null)
                    {
                        UpdateMissionStatus(MissionStatus.CANCELLED, new List<string> { currentNode }, "OPERATOR_CANCEL_STAY");
                        ClearActiveMission();
                    }
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                    return true;

                case "MANUAL":
                    currentMode = AGVMode.MANUAL;
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                    return true;

                default:
                    reason = $"INVALID_DECISION ({choice})";
                    return false;
            }
        }

        public bool CancelMissionCommand(string followUp, out string reason)
        {
            reason = null;
            if (activeMission == null)
            {
                // Tidak ada mission yang dibatalkan: state TIDAK diubah. Dulu selalu masuk IDLE,
                // sehingga cancel_mission bisa mengeluarkan AGV dari FAULT / E_STOP tanpa reset_fault.
                return true;
            }

            string norm = (followUp ?? "NEAREST_NODE").Trim().ToUpperInvariant();
            UpdateMissionStatus(MissionStatus.CANCELLED, new List<string> { currentNode }, $"CANCELLED ({norm})");

            string originNode = activeMission.from;
            bool returnOrigin = norm == "RETURN_ORIGIN";

            // Posisi AGV saat pembatalan: di node, atau di tengah edge (termasuk saat dijeda / menunggu halangan)
            AGVState effState = (currentState == AGVState.PAUSED || currentState == AGVState.SAFE_STOP)
                ? _stateBeforePause
                : currentState;
            AGVSubstate effSub = (currentState == AGVState.PAUSED || currentState == AGVState.SAFE_STOP)
                ? _substateBeforePause
                : currentSubstate;
            bool headingBack = effState == AGVState.MOVING &&
                               (effSub == AGVSubstate.RETURNING ||
                                (effSub == AGVSubstate.TURNING && _isReturningToPreviousNode));
            bool onEdgeForward = (effState == AGVState.MOVING &&
                                  (effSub == AGVSubstate.FOLLOW_LINE || effSub == AGVSubstate.APPROACH_NODE)) ||
                                 effState == AGVState.WAIT_OBSTACLE;

            ClearActiveMission();

            // Di tengah edge AGV TIDAK boleh langsung IDLE: `currentNode` masih node sebelumnya sehingga
            // pose salah. AGV menyelesaikan edge ini dulu sampai node terdekat di depannya (FR-38),
            // lalu berhenti (atau lanjut pulang ke asal bila RETURN_ORIGIN).
            if (headingBack)
            {
                _currentDestinationNode = returnOrigin ? originNode : _edgeStartNode;
                if (currentState == AGVState.PAUSED || currentState == AGVState.SAFE_STOP)
                {
                    return ResumeAGV(out reason);
                }
                return true;
            }

            if (onEdgeForward)
            {
                var finishRoute = new List<string> { _edgeStartNode, _nextHopNode };
                _currentDestinationNode = _nextHopNode;
                if (returnOrigin && router != null)
                {
                    RouteResult back = router.ComputeRoute(_nextHopNode, originNode);
                    if (back != null && back.found && back.nodes.Count > 1)
                    {
                        for (int i = 1; i < back.nodes.Count; i++) finishRoute.Add(back.nodes[i]);
                        _currentDestinationNode = originNode;
                    }
                }
                activeRoute = finishRoute;
                _routeIndex = 0;
                if (currentState == AGVState.PAUSED || currentState == AGVState.SAFE_STOP)
                {
                    return ResumeAGV(out reason);
                }
                return true; // FOLLOW_LINE / APPROACH_NODE / WAIT_OBSTACLE berlanjut sampai node
            }

            kinematics?.StopMotion(false);
            _stateBeforePause = AGVState.IDLE;
            _substateBeforePause = AGVSubstate.NONE;

            // Membatalkan mission tidak boleh mengeluarkan AGV dari state keselamatan atau membuat pose valid.
            // Dulu cancel_mission selalu berakhir di IDLE, termasuk dari FAULT / E_STOP / POSE_UNKNOWN.
            if (currentState == AGVState.E_STOP || currentState == AGVState.FAULT ||
                currentState == AGVState.LOW_BATTERY || currentState == AGVState.POSE_UNKNOWN)
            {
                RefreshReadiness();
                OnStateChanged?.Invoke();
                return true;
            }
            if (!poseValid)
            {
                EnterState(AGVState.POSE_UNKNOWN, AGVSubstate.NONE);
                return true;
            }

            if (returnOrigin && currentNode != originNode)
            {
                StartPointToPointNavigation(originNode);
            }
            else
            {
                EnterState(AGVState.IDLE, AGVSubstate.NONE);
            }
            return true;
        }

        /// <summary>
        /// Dipanggil AGVMqttBridge setelah peta dari `arena/map` dimuat: versi peta diperbarui dan alarm
        /// MAP_MISMATCH dipulihkan. Dulu alarm ini tidak pernah dibersihkan, sehingga `isReady` (yang
        /// mensyaratkan tanpa alarm aktif) tetap false selamanya setelah satu kali mission ditolak.
        /// </summary>
        public void NotifyMapLoaded(int mapVersion)
        {
            activeMapVersion = mapVersion;
            SetAlarmActive("MAP_MISMATCH", "WARNING", "hp", false, null);
            RefreshReadiness();
            OnStateChanged?.Invoke();
        }

        private List<string> ValidatedMissionRoute(string targetNodeId, List<string> fallback)
        {
            if (activeMission == null || targetNodeId != activeMission.to || currentNode != activeMission.from ||
                activeMission.route == null || activeMission.route.Count < 2 || activeMission.route[0] != currentNode ||
                activeMission.route[activeMission.route.Count-1] != targetNodeId) return fallback;
            var seen = new HashSet<string>();
            foreach (var node in activeMission.route) if (!seen.Add(node)) return fallback;
            for (int i=1;i<activeMission.route.Count;i++)
                if (mapLoader.GetEdgeBetween(activeMission.route[i-1],activeMission.route[i]) == null ||
                    router.IsEdgeBlockedBetween(activeMission.route[i-1],activeMission.route[i])) return fallback;
            return new List<string>(activeMission.route);
        }

        public bool StartPointToPointNavigation(string targetNodeId)
        {
            if (AGV.Environment.AGVTerrainManager.Instance != null && AGV.Environment.AGVTerrainManager.Instance.RequiresReview) return false;
            if (string.IsNullOrEmpty(targetNodeId)) return false;
            RouteResult res = router != null ? router.ComputeRoute(currentNode, targetNodeId) : null;
            if (res == null || !res.found || res.nodes.Count == 0)
            {
                EnterWaitDecisionNoRoute(currentNode, targetNodeId);
                return false;
            }

            activeRoute = ValidatedMissionRoute(targetNodeId, res.nodes);
            _routeIndex = 0;
            _currentDestinationNode = targetNodeId;
            EnterState(AGVState.MOVING, AGVSubstate.EDGE_CHECK);
            return true;
        }

        public bool ApplyManualVelocityCommand(float vMps, float wRadps, out string reason)
        {
            reason = null;
            if (currentMode != AGVMode.MANUAL && currentMode != AGVMode.MAINTENANCE)
            {
                reason = $"MANUAL_VEL_REQUIRES_MANUAL_MODE (current={currentMode})";
                return false;
            }
            if (currentState == AGVState.E_STOP || currentState == AGVState.FAULT)
            {
                reason = $"CANNOT_DRIVE_IN_{currentState}";
                return false;
            }

            _lastManualCmdTime = Time.time;
            kinematics?.SetManualVelocity(vMps, wRadps);

            // Jika kecepatan linear & angular keduanya nol (tombol D-Pad/keyboard dilepas),
            // hentikan motor di state IDLE tanpa mereset poseValid dan tanpa memicu SAFE_STOP
            if (Mathf.Abs(vMps) < 0.0001f && Mathf.Abs(wRadps) < 0.0001f)
            {
                if (sensors != null && sensors.isAtNodeCenter && !string.IsNullOrEmpty(sensors.detectedNodeId))
                {
                    currentNode = sensors.detectedNodeId;
                }
                if (currentState != AGVState.IDLE || currentSubstate != AGVSubstate.NONE)
                {
                    EnterState(AGVState.IDLE, AGVSubstate.NONE);
                }
                return true;
            }

            if (currentState != AGVState.MOVING || currentSubstate != AGVSubstate.MANUAL_DRIVE)
            {
                EnterState(AGVState.MOVING, AGVSubstate.MANUAL_DRIVE);
            }
            return true;
        }

        public bool ApplyRuntimeParameter(string key, float value, out string reason)
        {
            reason = null;
            if (string.IsNullOrEmpty(key) || mapLoader == null || mapLoader.RuntimeParams == null)
            {
                reason = "INVALID_PARAM_TARGET";
                return false;
            }

            AGVRuntimeParams p = mapLoader.RuntimeParams;
            switch (key.Trim())
            {
                case "obstacle_wait_s":
                    p.obstacle_wait_s = Mathf.Max(3f, value);
                    break;
                case "edge_reopen_base_s":
                    p.edge_reopen_base_s = Mathf.Max(10f, value);
                    break;
                case "edge_reopen_max_s":
                    p.edge_reopen_max_s = Mathf.Max(30f, value);
                    break;
                case "edge_block_repeat_limit":
                    p.edge_block_repeat_limit = Mathf.Max(1, Mathf.RoundToInt(value));
                    break;
                case "heading_tolerance_deg":
                    p.heading_tolerance_deg = Mathf.Max(5f, value);
                    break;
                case "approach_distance_cm":
                    p.approach_distance_cm = Mathf.Max(10f, value);
                    break;
                case "v_edge":
                    p.v_edge = Mathf.Clamp(value, 0.02f, p.v_max);
                    break;
                case "v_approach":
                    p.v_approach = Mathf.Clamp(value, 0.02f, p.v_edge);
                    break;
                case "v_max":
                    p.v_max = Mathf.Max(0.05f, value);
                    break;
                case "v_manual_max":
                    p.v_manual_max = Mathf.Clamp(value, 0.02f, p.v_max);
                    break;
                case "obstacle_zone_cm":
                    p.obstacle_zone_cm = Mathf.Max(20f, value);
                    break;
                case "line_lost_cm":
                    p.line_lost_cm = Mathf.Max(2f, value);
                    break;
                case "scada_link_timeout_s":
                    p.scada_link_timeout_s = Mathf.Max(1f, value);
                    break;
                default:
                    // Parameter kelas A atau parameter lain diterima
                    break;
            }

            kinematics?.ApplyRuntimeParamsFromContract();
            sensors?.ApplyParamsFromContract();
            return true;
        }

        // =====================================================================
        // Helper Transisi State, Alarm, Event, dan LED Status (IF-32)
        // =====================================================================

        public void EnterState(AGVState nextState, AGVSubstate nextSubstate)
        {
            bool changed = (currentState != nextState) || (currentSubstate != nextSubstate);
            currentState = nextState;
            currentSubstate = nextSubstate;

            if (nextState == AGVState.AT_STATION &&
                (nextSubstate == AGVSubstate.LOADING || nextSubstate == AGVSubstate.UNLOADING))
            {
                autoStationCountdown = autoStationMode ? Mathf.Max(0.5f, autoStationDelaySeconds) : 0f;
                _autoStationWeightApplied = false;
            }
            else if (nextState != AGVState.AT_STATION)
            {
                autoStationCountdown = 0f;
                _autoStationWeightApplied = false;
            }

            UpdateReadinessAndLED();

            if (changed)
            {
                OnStateChanged?.Invoke();
            }
        }

        public void RefreshReadiness()
        {
            UpdateReadinessAndLED();
        }

        private void UpdateReadinessAndLED()
        {
            bool batteryOkForNewMission = sensors == null || sensors.batteryLevel == BatteryLevel.OK;
            bool noActiveAlarms = activeAlarms == null || activeAlarms.Count == 0;

            // Catatan penting: stmState == STMState.DISABLED saat standby di IDLE adalah normal
            // dan TIDAK boleh menahan isReady menjadi false.
            isReady = (AGV.Environment.AGVTerrainManager.Instance == null || !AGV.Environment.AGVTerrainManager.Instance.RequiresReview) &&
                      (currentState == AGVState.IDLE) &&
                      (currentMode == AGVMode.AUTO) &&
                      poseValid &&
                      batteryOkForNewMission &&
                      noActiveAlarms &&
                      activeMission == null &&
                      string.IsNullOrEmpty(activeMissionId);

            if (isReady != _lastReadyState)
            {
                _lastReadyState = isReady;
                OnStateChanged?.Invoke();
            }

            if (kinematics == null) return;

            // Aturan warna lampu LED status keliling (IF-32)
            if (currentState == AGVState.E_STOP ||
                currentState == AGVState.FAULT ||
                currentState == AGVState.LOW_BATTERY)
            {
                kinematics.SetStatusLED(LEDStatusColor.RED);
            }
            else if (currentState == AGVState.AT_STATION ||
                     currentState == AGVState.WAIT_OBSTACLE ||
                     currentState == AGVState.WAIT_DECISION ||
                     currentState == AGVState.PAUSED ||
                     currentState == AGVState.SAFE_STOP ||
                     currentState == AGVState.POSE_UNKNOWN ||
                     currentState == AGVState.VERIFY_POSE ||
                     (sensors != null && (sensors.batteryLevel != BatteryLevel.OK || sensors.isOverweight)))
            {
                kinematics.SetStatusLED(LEDStatusColor.YELLOW);
            }
            else
            {
                kinematics.SetStatusLED(LEDStatusColor.GREEN);
            }
        }

        private void UpdateMissionStatus(MissionStatus newStatus, List<string> route, string reason)
        {
            activeMissionStatus = newStatus;
            if (!string.IsNullOrEmpty(activeMissionId))
            {
                OnMissionStatusUpdated?.Invoke(activeMissionId, newStatus.ToString(), route, reason);
            }
        }

        private void UpdateMissionStatusForId(string missionId, MissionStatus newStatus, List<string> route, string reason)
        {
            if (!string.IsNullOrEmpty(missionId))
            {
                OnMissionStatusUpdated?.Invoke(missionId, newStatus.ToString(), route, reason);
            }
        }

        private void ClearActiveMission()
        {
            activeMission = null;
            activeMissionId = "";
            activeMissionStep = "";
            // Daftar baru (bukan Clear): daftar lama bisa masih dipegang RouteResult / pemanggil lain
            activeRoute = new List<string>();
            waitingConfirmLoaded = false;
            waitingConfirmUnloaded = false;
            confirmLoadedReceived = false;
            confirmUnloadedReceived = false;
            autoStationCountdown = 0f;
            _autoStationWeightApplied = false;
            _carryingPayloadInTransit = false;
        }

        private void EmitEvent(string eventName, Dictionary<string, object> data)
        {
            OnEventTriggered?.Invoke(eventName, data);
        }

        private void SetAlarmActive(string code, string severity, string source, bool active, Dictionary<string, object> data)
        {
            bool currentlyActive = _raisedAlarms.Contains(code);
            if (active && !currentlyActive)
            {
                _raisedAlarms.Add(code);
                if (!activeAlarms.Contains(code)) activeAlarms.Add(code);
                OnAlarmStateChanged?.Invoke(code, severity, source, true, data);
                OnStateChanged?.Invoke();
            }
            else if (!active && currentlyActive)
            {
                _raisedAlarms.Remove(code);
                activeAlarms.Remove(code);
                OnAlarmStateChanged?.Invoke(code, severity, source, false, data);
                OnStateChanged?.Invoke();
            }
        }
    }
}
