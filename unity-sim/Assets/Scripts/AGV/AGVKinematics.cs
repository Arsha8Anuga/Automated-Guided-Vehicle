using System;
using System.Collections.Generic;
using UnityEngine;
using AGV.Core;
using AGV.Environment;

namespace AGV.Controller
{
    /// <summary>
    /// Kinematika differential drive untuk AGV 30 x 20 x 30 cm (CON-03, Bagian 4 Performa):
    /// - 2 roda penggerak tengah (diameter 60 mm, motor N20 6 V 71 rpm) + 4 ball caster sudut
    /// - Kecepatan dibaca dari `default_params.json` v1.1 saat Start: v_edge = 0.12 m/s,
    ///   v_approach = 0.06 m/s (15 cm sebelum node), v_max = 0.15 m/s, v_manual_max = 0.10 m/s
    ///   (edge 100 cm = 8,33 s teori). Nilai di Inspector hanya cadangan bila kontrak gagal dimuat.
    /// - Akselerasi/deselerasi normal = 0.5 m/s², deselerasi darurat = 1.0 m/s²
    /// - Zero-radius turn = 0.5 rad/s (poros tengah, FR-50), mundur maksimal = 5 cm (FR-51)
    /// - Simulator adalah acuan teoretis: TIDAK ada noise buatan pada gerak maupun odometri
    /// - Perhitungan odometri & interpolasi pose p = p_A + (s / l_AB) * (p_B - p_A) sesuai Bagian 7 & IF-23
    /// - Kontrol strip LED status keliling (IF-32: Hijau / Kuning / Merah)
    /// </summary>
    [DefaultExecutionOrder(200)] // IR (0) -> keputusan gerak (100) -> motor dan integrasi (200).
    public class AGVKinematics : MonoBehaviour
    {
        [Header("Referensi Arena & Sensor")]
        public MapLoader mapLoader;
        public ArenaBuilder arenaBuilder;
        public AGVSensors sensors;

        [Header("Referensi Visual Roda & LED")]
        public Transform leftWheelVisual;
        public Transform rightWheelVisual;
        public Renderer[] statusLedRenderers;

        [Header("Dimensi Fisik AGV (CON-03, CON-08)")]
        public float bodyWidthM = 0.30f;
        public float bodyHeightM = 0.20f;
        public float bodyLengthM = 0.30f;
        public float wheelDiameterM = 0.060f; // Roda Ø60 mm (keputusan 13 Nov)
        // Lebar sumbu roda (pusat ke pusat) dari penempatan 16 Nov: roda di luar plat, y ±103–113 mm -> ±0.108 m.
        // TODO: ganti dengan hasil ukur sasis setelah motor terpasang.
        public float wheelTrackM = 0.216f;

        [Header("Parameter Kecepatan & Akselerasi (Bagian 4 Performa)")]
        // Cadangan saja: nilai sebenarnya ditimpa dari default_params.json (ApplyRuntimeParamsFromContract)
        public float vEdgeMps = 0.12f;
        public float vApproachMps = 0.06f;
        public float vMaxMps = 0.15f;
        public float vManualMaxMps = 0.10f;
        public float approachDistanceM = 0.15f; // 15 cm sebelum node tujuan (FR-43, PR-02)
        public float normalAccelMps2 = 0.50f;
        public float normalDecelMps2 = 0.50f;
        public float emergencyDecelMps2 = 1.00f;
        public float turnSpeedRadps = 0.50f; // FR-50: 0,5 rad/s (t_90 = 3,1 s; t_180 = 6,3 s)
        public float maxReverseDistanceM = 0.05f; // 5 cm (FR-51, PR-05)

        [Header("Status Odometri & Pose Real-Time (IF-23)")]
        public string currentNodeId = "A";
        public string facingEdgeId = "A-B";
        public string edgeNodeA = "A";
        public string edgeNodeB = "B";
        public float activeEdgeLengthCm = 100f;
        public float sCm = 0f;
        public float xCm = 40f;
        public float yCm = 40f;
        public float thetaDeg = 0f; // 0° = +X, 90° = +Z, CCW positif
        public int vMms = 0;
        public int wMrads = 0;

        [Header("Status Keamanan & Kontrol")]
        public bool stateMachineControlled = false;
        public bool isEStopLatched = false;
        public bool isEmergencyBraking = false;
        public bool isSafetyPause = false;
        public bool isApproachingNode = false;
        public bool isTurningInPlace = false;
        public bool isExecutingSegment = false;
        public LEDStatusColor currentLedColor = LEDStatusColor.GREEN;

        [Header("Kendali IR S3 (parameter lokal sampai S5)")]
        public bool useLegacyEdgeMotion = false;
        public AGVIrArray irArray;
        public float pidKp = 0.020f;
        public float pidKi = 0f;
        public float pidKd = 0.001f;
        public float pidWMax = 0.50f;
        public float irOffsetM = 0.100f; // Dari kontrak ir_offset_cm (10 cm sejak 17 Nov)
        public float creepMarginM = 0.02f;
        // Keyakinan firmware terpisah dari ukuran penanda dunia di AGVIrArray.
        public float nodeMarkerHalfM = 0.06f;
        public float lineLostLimitM = 0.05f;
        public double LineLostDistanceM { get; private set; }
        private bool _lineMissing;
        private double _lineMissingStartTravelM;
        public float NodeCreepBudgetM => irOffsetM + nodeMarkerHalfM + creepMarginM;

        public bool LineLost { get; private set; }
        public string LineLostReason { get; private set; } = "";
        public bool IsNodeCreep => _nodeCreep;
        public string EdgeMotionPhase => _nodeCreep ? "NODE_CREEP" : "LINE";
        public double OmegaCommandRadps => _lineController == null ? 0 : _lineController.OmegaCommand;
        public double ActualOmegaRadps => _currentAngularSpeedRadps;
        public double LeftWheelSpeedMps => _leftMotor.SpeedMps;
        public double RightWheelSpeedMps => _rightMotor.SpeedMps;
        public float FirstNodeDistanceMm { get; private set; } = float.NaN;
        public float NodeArrivalErrorMm { get; private set; } = float.NaN;
        public float NodeArrivalHeadingErrorDeg { get; private set; } = float.NaN;
        public float NodeCreepDistanceM { get; private set; }
        private LineFollowController _lineController;
        private readonly MotorModel _leftMotor = new MotorModel();
        private readonly MotorModel _rightMotor = new MotorModel();
        private bool _nodeCreep;
        private bool _unexpectedNodeWarned;

        [Header("Encoder S4 (parameter lokal sampai S6)")]
        [UnityEngine.Serialization.FormerlySerializedAs("encoderCpr")]
        public int encoderCprTrue = EncoderModel.DefaultCpr; // TODO: konfirmasi PPR × rasio gearbox × 4 dari datasheet atau ukur
        public int encoderCprAssumed = EncoderModel.DefaultCpr;
        // Kompatibilitas probe S4; kendali S5 memakai kedua parameter terpisah.
        public int encoderCpr { get => encoderCprTrue; set { encoderCprTrue = value; encoderCprAssumed = value; } }
        public float bias_dps = 0;
        public float noise_dps = 0;
        public bool headingFromLine = true;
        public float gyroBiasGain = 0.5f;
        public float psiAlignMaxDeg = 0.05f;
        public double HeadingMeanAbsOmegaRadps => _headingCorrector.MeanAbsOmegaRadps;
        public double LastHeadingOmegaAlignMaxRadps { get; private set; }
        public double LastHeadingPhysicalYawErrorDeg { get; private set; }
        public double HeadingSlopeMmPer300Mm => _headingCorrector.SlopeMmPer300Mm;
        public double HeadingMeanPosMm => _headingCorrector.MeanPosMm;
        public ImuModel Imu { get; private set; }
        public NodeTurnController TurnController { get; } = new NodeTurnController();
        public double TurnElapsedS { get; private set; }
        public float TurnHandoffPhysicalHeadingErrorDeg { get; private set; }
        public double TurnHandoffPosMm { get; private set; }
        public int HeadingCorrectionCount { get; private set; }
        public double LastHeadingCorrectionDeg { get; private set; }
        public double HeadingStableDistanceM => _headingCorrector.StableDistanceM;
        private readonly LineHeadingCorrector _headingCorrector = new LineHeadingCorrector();
        private AGVStateMachine _headingState;
        private bool _headingEdgeActive;
        private string _headingEdgeKey = "";
        public EncoderModel LeftEncoder { get; private set; }
        public EncoderModel RightEncoder { get; private set; }
        public Odometry EstimatedPose { get; private set; }
        public double InitialPoseErrorMm { get; private set; }
        public float LastTurnSnapDeg { get; private set; }
        public double LastTurnSnapWheelArcMm => Math.Abs(LastTurnSnapDeg) * Math.PI / 180 * wheelTrackM * 0.5 * 1000;
        public string LastRfidCorrectionNode { get; private set; } = "";
        public double LastRfidCorrectionMm { get; private set; }
        public Vector2 LastRfidCorrectionVectorMm { get; private set; }
        public Vector2 LastPreRfidDriftMm { get; private set; }
        public int RfidCorrectionCount { get; private set; }
        [Header("Konfirmasi RFID S5b (parameter lokal)")]
        public float rfidReadRadiusM = 0.02f; // TODO: ukur jarak baca RC522 nyata
        public float rfidSearchM = 0.08f;
        public bool RfidArrivalConfirmed { get; private set; }
        public bool RfidSearching { get; private set; }
        public double RfidSearchDistanceM { get; private set; }
        public string ConfirmedRfidUid { get; private set; } = "";
        public bool RfidExitFallbackUsed { get; private set; }
        public double RfidEntryPhysicalDistanceMm { get; private set; }
        public double RfidPassedDistanceMm { get; private set; }
        private double _rfidSearchStartM;
        private bool _sourceTagDeparted;
        private bool _rfidCorrectedThisVisit;
        private double _creepStartTravelM;
        private Vector3 MotionPosition => useLegacyEdgeMotion || EstimatedPose == null ? transform.position :
            new Vector3((float)EstimatedPose.X, 0f, (float)EstimatedPose.Z);
        private Vector3 EstimatedForward => new Vector3((float)Math.Sin(EstimatedPose.Yaw), 0f, (float)Math.Cos(EstimatedPose.Yaw));

        // Target kontrol internal
        private float _currentLinearSpeedMps = 0f;
        private float _currentAngularSpeedRadps = 0f;
        private float _targetLinearSpeedMps = 0f;
        private float _targetAngularSpeedRadps = 0f;

        // Eksekusi segmen edge / rotasi otomatis
        private Vector3 _segmentStartWorld;
        private Vector3 _segmentTargetWorld;
        private float _segmentTotalDistM = 1.0f;
        // Jarak dari node A edge ke titik mulai segmen (> 0 bila segmen dimulai di tengah edge,
        // mis. setelah jeda, WAIT_OBSTACLE, atau putar balik)
        private float _segmentStartOffsetM = 0f;
        private bool _ledApplied = false;
        private float _targetTurnThetaDeg;
        private bool _hasTargetTurn;
        private float _reverseAccumulatedM = 0f;

        // Antrean rute multi-node (untuk pengujian lokal jika tidak dikendalikan StateMachine)
        private readonly Queue<string> _routeQueue = new Queue<string>();

        public bool IsTurnComplete => !_hasTargetTurn && !isTurningInPlace;
        public bool IsSegmentComplete => !isExecutingSegment && !_hasTargetTurn;

        // Warna material LED (IF-32)
        private static readonly Color LedGreenColor = new Color(0.10f, 0.92f, 0.28f, 1f);
        private static readonly Color LedYellowColor = new Color(0.98f, 0.78f, 0.08f, 1f);
        private static readonly Color LedRedColor = new Color(0.96f, 0.16f, 0.16f, 1f);

        private void Awake()
        {
            if (mapLoader == null) mapLoader = FindObjectOfType<MapLoader>();
            if (arenaBuilder == null) arenaBuilder = FindObjectOfType<ArenaBuilder>();
            if (sensors == null) sensors = GetComponent<AGVSensors>();
            if (irArray == null) irArray = GetComponent<AGVIrArray>();
            _lineController = new LineFollowController(wheelTrackM);
            _headingState = GetComponent<AGVStateMachine>();
        }


        private void Start()
        {
            ApplyRuntimeParamsFromContract();
            CheckContractConsistency();
            if (EstimatedPose == null)
            {
                float heading = mapLoader != null ? mapLoader.GetDirectedEdgeHeadingDeg(edgeNodeA, edgeNodeB) : 0f;
                ResetEstimatedPose(currentNodeId, heading);
            }
            UpdateReportedPose();
            SetStatusLED(LEDStatusColor.GREEN);
        }

        /// <summary>
        /// Memuat nilai parameter dari `MapLoader.RuntimeParams`.
        /// </summary>
        public void ApplyRuntimeParamsFromContract()
        {
            if (mapLoader != null && mapLoader.RuntimeParams != null)
            {
                AGVRuntimeParams p = mapLoader.RuntimeParams;
                vMaxMps = Mathf.Max(0.05f, p.v_max);
                vManualMaxMps = Mathf.Clamp(p.v_manual_max, 0.02f, vMaxMps);
                vEdgeMps = Mathf.Clamp(p.v_edge, 0.02f, vMaxMps);
                vApproachMps = Mathf.Clamp(p.v_approach, 0.02f, vEdgeMps);
                turnSpeedRadps = Mathf.Max(0.1f, p.omega_turn_rads);
                approachDistanceM = Mathf.Max(0.05f, p.approach_distance_cm * 0.01f);
                emergencyDecelMps2 = Mathf.Max(0.5f, p.decel_emergency);
                maxReverseDistanceM = Mathf.Max(0.01f, p.reverse_max_cm * 0.01f);
                irOffsetM = p.ir_offset_cm * 0.01f;
                nodeMarkerHalfM = p.node_marker_cm * 0.005f;
                creepMarginM = p.node_creep_margin_cm * 0.01f;
                pidKp = p.pid_kp;
                pidKi = p.pid_ki;
                pidKd = p.pid_kd;
                pidWMax = p.pid_w_max;
                encoderCprAssumed = p.encoder_cpr;
                rfidReadRadiusM = p.rfid_read_radius_mm * 0.001f;
                rfidSearchM = p.rfid_search_mm * 0.001f;
                psiAlignMaxDeg = p.psi_align_max_deg;
                gyroBiasGain = p.gyro_bias_gain;
                TurnController.HeadingToleranceDeg = p.heading_tolerance_deg;
                lineLostLimitM = p.line_lost_cm * 0.01f;
            }
        }

        [Serializable]
        public sealed class ConsistencyCheck
        {
            public string parameter, component, unit;
            public double world, belief, tolerance;
            public bool matches;
        }

        public List<ConsistencyCheck> CheckContractConsistency(bool logWarnings = true)
        {
            var checks = new List<ConsistencyCheck>();
            AddConsistency(checks, "encoder_cpr", "EncoderModel / Odometry", "count/rev", encoderCprTrue, encoderCprAssumed, 1, logWarnings);
            AddConsistency(checks, "rfid_read_radius_mm", "AGVSensors / AGVKinematics", "mm", sensors == null ? double.NaN : sensors.rfidToleranceM * 1000.0, rfidReadRadiusM * 1000.0, 0.5, logWarnings);
            for (int i = 0; i < 8; i++)
            {
                var channel = irArray != null && irArray.channels != null && i < irArray.channels.Length ? irArray.channels[i] : null;
                double offsetMm = channel == null ? double.NaN : transform.InverseTransformPoint(channel.position).z * 1000.0;
                AddConsistency(checks, "ir_offset_cm", "IR channel " + i + " / AGVKinematics", "mm", offsetMm, irOffsetM * 1000.0, 0.5, logWarnings);
            }
            AddConsistency(checks, "node_marker_cm", "AGVIrArray / AGVKinematics", "mm", irArray == null ? double.NaN : irArray.nodeMarkerSizeM * 1000.0, nodeMarkerHalfM * 2000.0, 0.5, logWarnings);
            var p = mapLoader != null ? mapLoader.RuntimeParams : null;
            AddConsistency(checks, "ir_spot_d_mm", "IrLineSensorModel / kontrak", "mm", IrLineSensorModel.SpotDiameterMm, p == null ? 6 : p.ir_spot_d_mm, 0.5, logWarnings);
            return checks;
        }

        private static void AddConsistency(List<ConsistencyCheck> checks, string parameter, string component, string unit, double world, double belief, double tolerance, bool logWarnings)
        {
            bool matches = !double.IsNaN(world) && !double.IsInfinity(world) && Math.Abs(world - belief) <= tolerance;
            checks.Add(new ConsistencyCheck { parameter = parameter, component = component, unit = unit, world = world, belief = belief, tolerance = tolerance, matches = matches });
            if (!matches && logWarnings)
                Debug.LogWarning(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[S6b Consistency] {0} ({1}): dunia={2:F3} {3}, keyakinan={4:F3} {3}, toleransi={5:F3} {3}.", parameter, component, world, unit, belief, tolerance));
        }

        private void ResetLineMissing()
        {
            _lineMissing = false;
            LineLostDistanceM = 0;
        }

        private void Update()
        {
            if (useLegacyEdgeMotion) TickMotion(Time.deltaTime);
        }

        private void FixedUpdate()
        {
            if (!useLegacyEdgeMotion) TickMotion(Time.fixedDeltaTime);
        }

        private void TickMotion(float dt)
        {
            if (dt <= 0f) return;

            // 1. Cek E-Stop perangkat keras (latching): langsung putus daya motor (SR-09)
            if (isEStopLatched)
            {
                _targetLinearSpeedMps = 0f;
                _targetAngularSpeedRadps = 0f;
                _currentLinearSpeedMps = Mathf.MoveTowards(_currentLinearSpeedMps, 0f, emergencyDecelMps2 * 2f * dt);
                _currentAngularSpeedRadps = 0f;
                isExecutingSegment = false;
                _hasTargetTurn = false;
                isTurningInPlace = false;
                _routeQueue.Clear();
                SetStatusLED(LEDStatusColor.RED);
                ApplyWheelAndTransformMotion(dt);
                UpdateReportedPose();
                return;
            }

            // 2. Jika tidak dikendalikan penuh oleh AGVStateMachine, gunakan interlock sensor dasar
            if (!stateMachineControlled)
            {
                EvaluateSensorSafetyInterlocks();
            }
            else if (sensors != null)
            {
                sensors.isApproachingTargetNode = isApproachingNode;
            }

            if (_explorationDrive)
            {
                bool fresh = Time.fixedTime - _explorationCommandTime < 0.05f;
                double v = fresh ? _explorationV : 0, w = fresh ? _explorationW : 0;
                double l = _leftMotor.Step(v-w*wheelTrackM*.5,dt);
                double r = _rightMotor.Step(v+w*wheelTrackM*.5,dt);
                _currentLinearSpeedMps=(float)((l+r)*.5);
                _currentAngularSpeedRadps=(float)((r-l)/wheelTrackM);
                ApplyWheelAndTransformMotion(dt); UpdateReportedPose(); return;
            }

            if (!useLegacyEdgeMotion && _hasTargetTurn)
            {
                StepWheelTurn(dt);
                UpdateReportedPose();
                if (!stateMachineControlled) UpdateAutomaticLEDColor();
                return;
            }

            if (!useLegacyEdgeMotion && isExecutingSegment && !_hasTargetTurn)
            {
                StepIrEdge(dt);
                UpdateReportedPose();
                if (!stateMachineControlled) UpdateAutomaticLEDColor();
                return;
            }

            // 3. Jika sedang mengeksekusi rotasi di tempat (Zero-Radius Turn)
            if (_hasTargetTurn)
            {
                StepTurnInPlace(dt);
            }
            // 4. Jika sedang mengeksekusi segmen edge lurus
            else if (isExecutingSegment)
            {
                StepEdgeSegment(dt);
            }

            // 5. Terapkan profil akselerasi & deselerasi ke kecepatan aktual
            UpdateVelocityProfile(dt);

            // 6. Gerakkan transform & animasi roda
            ApplyWheelAndTransformMotion(dt);

            // 7. Hitung odometri (x_cm, y_cm, s_cm, theta_deg)
            UpdateReportedPose();

            if (!stateMachineControlled)
            {
                UpdateAutomaticLEDColor();
            }
        }

        private void EvaluateSensorSafetyInterlocks()
        {
            if (sensors == null) return;
            sensors.isApproachingTargetNode = isApproachingNode;

            // Bumper depan / kiri / kanan tertekan: hentikan semua gerak (SR-16, SR-27)
            if (sensors.isBumperPressed)
            {
                isSafetyPause = true;
                isEmergencyBraking = true;
                return;
            }

            if ((isExecutingSegment || _targetLinearSpeedMps > 0.001f) && sensors.isFrontObstacleDetected)
            {
                isSafetyPause = true;
                isEmergencyBraking = true;
                return;
            }

            if (sensors.isOverweight)
            {
                isSafetyPause = true;
                return;
            }

            if (isSafetyPause && !sensors.isFrontObstacleDetected && !sensors.isBumperPressed && !sensors.isOverweight)
            {
                isSafetyPause = false;
                isEmergencyBraking = false;
            }
        }


        private void StepWheelTurn(float dt)
        {
            TurnElapsedS += dt;
            bool line = irArray != null && irArray.Ready && irArray.Reading.Valid &&
                irArray.Reading.Status == IrLineSensorModel.LineStatus.LINE;
            bool stopped = Math.Abs(_leftMotor.SpeedMps) <= 0.000001 && Math.Abs(_rightMotor.SpeedMps) <= 0.000001;
            TurnController.Step(Imu.Yaw, line, line ? irArray.Reading.PosMm : double.NaN, stopped, turnSpeedRadps);
            if (TurnController.Phase == NodeTurnController.TurnPhase.NO_LINE)
            {
                StopForLineLost("TURN_NO_LINE");
                return;
            }
            if (TurnController.Phase == NodeTurnController.TurnPhase.COMPLETE)
            {
                TurnHandoffPhysicalHeadingErrorDeg = Mathf.DeltaAngle(_targetTurnThetaDeg,
                    MapLoader.DirectionToArenaThetaDeg(transform.forward));
                TurnHandoffPosMm = irArray.Reading.PosMm;
                _targetLinearSpeedMps = _targetAngularSpeedRadps = 0;
                _currentLinearSpeedMps = _currentAngularSpeedRadps = 0;
                _hasTargetTurn = false;
                isTurningInPlace = false;
                return;
            }
            double omega = isSafetyPause ? 0 : -TurnController.YawRateCommand;
            double left = _leftMotor.Step(-omega * wheelTrackM * 0.5, dt);
            double right = _rightMotor.Step(omega * wheelTrackM * 0.5, dt);
            _currentLinearSpeedMps = (float)((left + right) * 0.5);
            _currentAngularSpeedRadps = (float)((right - left) / wheelTrackM);
            _targetLinearSpeedMps = 0;
            _targetAngularSpeedRadps = (float)omega;
            ApplyWheelAndTransformMotion(dt);
        }

        private void PrepareHeadingEdge()
        {
            if (useLegacyEdgeMotion) return;
            string key = edgeNodeA + "->" + edgeNodeB;
            if (!_headingEdgeActive || key != _headingEdgeKey)
            {
                _headingCorrector.ResetEdge();
                LastHeadingCorrectionDeg = 0;
                _headingEdgeKey = key;
                _headingEdgeActive = true;
            }
        }

        private void UpdateHeadingFromLine(double deltaEncoderM)
        {
            // Pemetaan belum memiliki arah edge acuan; jangan memakai peta lama untuk koreksi yaw.
            if (_explorationDrive) return;
            bool follow = _headingState != null && _headingState.currentSubstate == AGVSubstate.FOLLOW_LINE;
            bool line = irArray != null && irArray.Ready && irArray.Reading.Valid &&
                irArray.Reading.Status == IrLineSensorModel.LineStatus.LINE;
            double omegaAlignMax = psiAlignMaxDeg * Math.PI / 180 * Math.Abs(_targetLinearSpeedMps) / irOffsetM;
            if (!_headingCorrector.Step(headingFromLine, follow, _nodeCreep, isTurningInPlace,
                line, line ? irArray.Reading.PosMm : double.NaN, OmegaCommandRadps, deltaEncoderM, omegaAlignMax)) return;
            LastHeadingOmegaAlignMaxRadps = omegaAlignMax;
            double targetYaw = (90 - mapLoader.GetDirectedEdgeHeadingDeg(edgeNodeA, edgeNodeB)) * Math.PI / 180;
            // Transform hanya untuk diagnostik; tidak masuk syarat atau nilai koreksi heading.
            LastHeadingPhysicalYawErrorDeg = Mathf.DeltaAngle((float)(targetYaw * 180 / Math.PI), transform.eulerAngles.y);
            Imu.BiasGain = gyroBiasGain;
            LastHeadingCorrectionDeg = Imu.CorrectHeading(targetYaw) * 180 / Math.PI;
            EstimatedPose.SetHeading(Imu.Yaw);
            HeadingCorrectionCount++;
        }

        private void StepTurnInPlace(float dt)
        {
            isTurningInPlace = true;
            _targetLinearSpeedMps = 0f;

            if (isSafetyPause)
            {
                _targetAngularSpeedRadps = 0f;
                return;
            }

            float currentTheta = MapLoader.DirectionToArenaThetaDeg(transform.forward);
            float deltaDeg = Mathf.DeltaAngle(currentTheta, _targetTurnThetaDeg);

            if (Mathf.Abs(deltaDeg) <= 0.8f)
            {
                // S5: snap lama dipertahankan; bukan gerak roda dan TIDAK masuk encoder.
                LastTurnSnapDeg = Mathf.DeltaAngle(transform.eulerAngles.y, 90f - _targetTurnThetaDeg);
                transform.rotation = MapLoader.ArenaThetaDegToRotation(_targetTurnThetaDeg);
                _currentAngularSpeedRadps = 0f;
                _targetAngularSpeedRadps = 0f;
                _hasTargetTurn = false;
                isTurningInPlace = false;
                return;
            }

            float maxTurnSpeedDeg = turnSpeedRadps * Mathf.Rad2Deg; // 0.5 rad/s ≈ 28.6 deg/s
            float desiredSpeedDeg = Mathf.Clamp(Mathf.Abs(deltaDeg) * 3.0f, Mathf.Min(12f, maxTurnSpeedDeg), maxTurnSpeedDeg);
            float sign = Mathf.Sign(deltaDeg);
            _targetAngularSpeedRadps = sign * (desiredSpeedDeg * Mathf.Deg2Rad);
        }

        private void StepEdgeSegment(float dt)
        {
            if (isSafetyPause)
            {
                _targetLinearSpeedMps = 0f;
                _targetAngularSpeedRadps = 0f;
                return;
            }

            Vector3 currentPos = transform.position;
            Vector3 toTarget = _segmentTargetWorld - currentPos;
            toTarget.y = 0f;
            float distRemainingM = toTarget.magnitude;

            // Cek apakah sudah sampai di pusat node tujuan (toleransi ±1.5 cm sesuai PR-11)
            if (distRemainingM <= 0.015f)
            {
                transform.position = new Vector3(_segmentTargetWorld.x, transform.position.y, _segmentTargetWorld.z);
                _currentLinearSpeedMps = 0f;
                _targetLinearSpeedMps = 0f;
                _currentAngularSpeedRadps = 0f;
                _targetAngularSpeedRadps = 0f;
                isApproachingNode = false;
                isExecutingSegment = false;

                currentNodeId = edgeNodeB;
                sCm = activeEdgeLengthCm;

                if (!stateMachineControlled && _routeQueue.Count > 0)
                {
                    string nextNode = _routeQueue.Dequeue();
                    StartMoveToAdjacentNode(nextNode);
                }
                return;
            }

            // Cek apakah masuk jarak 15 cm sebelum node tujuan -> APPROACH_NODE (v_approach, v1.1: 0.06 m/s)
            isApproachingNode = distRemainingM <= approachDistanceM;
            _targetLinearSpeedMps = isApproachingNode ? vApproachMps : vEdgeMps;

            if (toTarget.sqrMagnitude > 0.0001f)
            {
                float desiredTheta = MapLoader.DirectionToArenaThetaDeg(toTarget.normalized);
                float currentTheta = MapLoader.DirectionToArenaThetaDeg(transform.forward);
                float headingErrDeg = Mathf.DeltaAngle(currentTheta, desiredTheta);
                _targetAngularSpeedRadps = Mathf.Clamp(headingErrDeg * 0.08f, -0.5f, 0.5f);
            }
        }

        // Keputusan gerak S4 hanya dari estimasi; Transform dipakai sensor dan validasi.
        private void StepIrEdge(float dt)
        {
            MapNodeData from = mapLoader != null ? mapLoader.GetNode(edgeNodeA) : null;
            Vector3 origin = from != null ? from.ToWorldPosition(0f) : _segmentStartWorld;
            Vector3 direction = _segmentTargetWorld - origin;
            direction.y = 0f;
            float length = direction.magnitude;
            direction /= Mathf.Max(length, 0.000001f);
            float projection = Vector3.Dot(MotionPosition - origin, direction);
            float remaining = length - projection;
            float creepBudgetM = NodeCreepBudgetM;

            if (!CheckRfidArrival(origin, direction, length)) return;
            remaining = length - Vector3.Dot(MotionPosition - origin, direction);
            bool rfidPhase = RfidSearching || _rfidCorrectedThisVisit;
            if (_nodeCreep && !rfidPhase)
            {
                NodeCreepDistanceM = (float)Math.Max(0, EstimatedPose.TravelM - _creepStartTravelM);
                if (NodeCreepDistanceM >= creepBudgetM)
                {
                    StopForLineLost("NODE_CREEP_LIMIT");
                    return;
                }
            }

            if (!_nodeCreep && !rfidPhase)
            {
                bool missing = irArray == null || !irArray.Ready || !irArray.Reading.Valid ||
                    irArray.Reading.Status == IrLineSensorModel.LineStatus.LOST;
                if (missing)
                {
                    if (!_lineMissing)
                    {
                        _lineMissing = true;
                        _lineMissingStartTravelM = EstimatedPose.TravelM;
                        _lineController.Reset();
                    }
                    LineLostDistanceM = Math.Max(0, EstimatedPose.TravelM - _lineMissingStartTravelM);
                    if (LineLostDistanceM >= lineLostLimitM) { StopForLineLost("IR_LOST"); return; }
                }
                else if (_lineMissing)
                {
                    _lineController.Reset();
                    ResetLineMissing();
                }
                bool node = !missing && irArray.Reading.Status == IrLineSensorModel.LineStatus.NODE;
                if (node && remaining <= creepBudgetM)
                {
                    _nodeCreep = true;
                    _creepStartTravelM = EstimatedPose.TravelM;
                    NodeCreepDistanceM = 0f;
                    FirstNodeDistanceMm = Vector3.Distance(MotionPosition, _segmentTargetWorld) * 1000f;
                    _lineController.Reset();
                }
                else if (node && !_unexpectedNodeWarned)
                {
                    Debug.LogWarning($"[S3] NODE di luar zona tujuan {edgeNodeB}: sisa={remaining * 1000f:F3} mm; diabaikan.");
                    _unexpectedNodeWarned = true;
                }
                else if (!node) _unexpectedNodeWarned = false;
            }

            isApproachingNode = rfidPhase || _nodeCreep || remaining <= approachDistanceM;
            double vTarget = isSafetyPause ? 0 : (isApproachingNode ? vApproachMps : vEdgeMps);
            double vLeft, vRight;
            bool lineValid = irArray != null && irArray.Ready && irArray.Reading.Valid &&
                             irArray.Reading.Status == IrLineSensorModel.LineStatus.LINE;
            if (!lineValid)
            {
                // NODE/LOST saat creep: lurus; LINE memakai PID lagi tanpa mengulang anggaran jarak.
                // NODE di luar zona tetap diabaikan untuk koreksi arah dan kedatangan.
                _lineController.Reset();
                vLeft = vRight = vTarget;
            }
            else
            {
                _lineController.Kp = pidKp;
                _lineController.Ki = pidKi;
                _lineController.Kd = pidKd;
                _lineController.WMax = pidWMax;
                _lineController.TrackM = wheelTrackM;
                _lineController.Step(irArray.Reading.PosMm, true, vTarget, dt, out vLeft, out vRight);
            }

            double actualLeft = _leftMotor.Step(vLeft, dt);
            double actualRight = _rightMotor.Step(vRight, dt);
            _currentLinearSpeedMps = (float)((actualLeft + actualRight) / 2);
            _currentAngularSpeedRadps = (float)((actualRight - actualLeft) / wheelTrackM);
            _targetLinearSpeedMps = (float)vTarget;
            _targetAngularSpeedRadps = (float)_lineController.OmegaCommand;
            // yaw Unity positif ke kanan, omega differential drive positif ke kiri.
            float motionDt = dt;
            if (_nodeCreep && !rfidPhase)
            {
                float projectedSpeed = _currentLinearSpeedMps;
                if (projectedSpeed > 0f)
                    motionDt = Mathf.Clamp((creepBudgetM - NodeCreepDistanceM) / projectedSpeed, 0f, dt);
            }
            ApplyWheelAndTransformMotion(motionDt);

            float after = Vector3.Dot(MotionPosition - origin, direction);
            if (_nodeCreep) NodeCreepDistanceM = (float)Math.Max(0, EstimatedPose.TravelM - _creepStartTravelM);
            if (_lineMissing && !_nodeCreep && !rfidPhase)
            {
                LineLostDistanceM = Math.Max(0, EstimatedPose.TravelM - _lineMissingStartTravelM);
                if (LineLostDistanceM >= lineLostLimitM) { StopForLineLost("IR_LOST"); return; }
            }
            if (!CheckRfidArrival(origin, direction, length)) return;
            if (!_rfidCorrectedThisVisit && !RfidSearching && _nodeCreep &&
                NodeCreepDistanceM >= creepBudgetM - 0.000001f) StopForLineLost("NODE_CREEP_LIMIT");
        }

        private void FinishIrEdge(Vector3 direction)
        {
            // Ukur galat fisik sebelum koreksi RFID; tidak memindahkan Transform.
            Vector3 error = transform.position - _segmentTargetWorld;
            error.y = 0f;
            NodeArrivalErrorMm = error.magnitude * 1000f;
            NodeArrivalHeadingErrorDeg = Mathf.Abs(Mathf.DeltaAngle(
                MapLoader.DirectionToArenaThetaDeg(transform.forward), MapLoader.DirectionToArenaThetaDeg(direction)));
            if (NodeArrivalErrorMm > 10f || NodeArrivalHeadingErrorDeg > 3f)
                Debug.LogWarning($"[S3] Galat tiba node {edgeNodeB}: posisi={NodeArrivalErrorMm:F3} mm; heading={NodeArrivalHeadingErrorDeg:F3} deg.");
            // Posisi sudah dikoreksi di tepi masuk RFID; tidak dikoreksi ulang saat berhenti.
            RfidArrivalConfirmed = true;
            ResetDrive();
            isExecutingSegment = false;
            isApproachingNode = false;
            _nodeCreep = false;
            currentNodeId = edgeNodeB;
            sCm = activeEdgeLengthCm;
            _headingEdgeActive = false;
            if (!stateMachineControlled && _routeQueue.Count > 0) StartMoveToAdjacentNode(_routeQueue.Dequeue());
        }

        private void StopForLineLost(string reason)
        {
            LineLost = true;
            LineLostReason = reason;
            StopMotion(true);
            ResetDrive();
            AGVStateMachine state = GetComponent<AGVStateMachine>();
            if (state != null) state.NotifyLineLost(reason);
        }

        private void ResetDrive()
        {
            _leftMotor.Reset();
            _rightMotor.Reset();
            _lineController?.Reset();
            _currentLinearSpeedMps = _currentAngularSpeedRadps = 0f;
            _targetLinearSpeedMps = _targetAngularSpeedRadps = 0f;
        }

        private void ResetIrSegment(bool keepCreep = false)
        {
            if (!useLegacyEdgeMotion) ResetDrive();
            ResetLineMissing();
            _unexpectedNodeWarned = false;
            if (keepCreep) return;
            _nodeCreep = false;
            NodeCreepDistanceM = 0f;
            FirstNodeDistanceMm = NodeArrivalErrorMm = NodeArrivalHeadingErrorDeg = float.NaN;
        }

        private void UpdateVelocityProfile(float dt)
        {
            float targetV = isSafetyPause ? 0f : Mathf.Clamp(_targetLinearSpeedMps, -vManualMaxMps, vMaxMps);

            // Batasi mundur maksimal 5 cm (FR-51, PR-05)
            if (targetV < 0f && _reverseAccumulatedM >= maxReverseDistanceM)
            {
                targetV = 0f;
                _targetLinearSpeedMps = 0f;
            }

            float accelRate;
            if (isEmergencyBraking || (isSafetyPause && Mathf.Abs(_currentLinearSpeedMps) > 0.001f))
            {
                accelRate = emergencyDecelMps2; // 1.0 m/s² (PR-04)
            }
            else if (Mathf.Abs(targetV) < Mathf.Abs(_currentLinearSpeedMps))
            {
                accelRate = normalDecelMps2; // 0.5 m/s² (PR-03)
            }
            else
            {
                accelRate = normalAccelMps2; // 0.5 m/s² (PR-03)
            }

            _currentLinearSpeedMps = Mathf.MoveTowards(_currentLinearSpeedMps, targetV, accelRate * dt);

            float targetW = isSafetyPause ? 0f : Mathf.Clamp(_targetAngularSpeedRadps, -turnSpeedRadps, turnSpeedRadps);
            _currentAngularSpeedRadps = Mathf.MoveTowards(_currentAngularSpeedRadps, targetW, turnSpeedRadps * 4f * dt);
        }

        private void ApplyWheelAndTransformMotion(float dt)
        {
            float physicalYawBefore = transform.eulerAngles.y;
            if (Mathf.Abs(_currentAngularSpeedRadps) > 0.0001f)
            {
                float yawDeltaDeg = -_currentAngularSpeedRadps * Mathf.Rad2Deg * dt;
                transform.Rotate(0f, yawDeltaDeg, 0f, Space.Self);
            }

            if (Mathf.Abs(_currentLinearSpeedMps) > 0.0001f)
            {
                Vector3 deltaMove = transform.forward * (_currentLinearSpeedMps * dt);
                transform.position += deltaMove;

                if (_currentLinearSpeedMps < 0f)
                {
                    _reverseAccumulatedM += Mathf.Abs(_currentLinearSpeedMps * dt);
                }
                else
                {
                    _reverseAccumulatedM = 0f;
                }
            }

            if (EstimatedPose != null)
            {
                // Hanya gerak yang benar-benar diterapkan di atas; snap tidak melewati jalur ini.
                double appliedV = Mathf.Abs(_currentLinearSpeedMps) > 0.0001f ? _currentLinearSpeedMps : 0;
                double appliedW = Mathf.Abs(_currentAngularSpeedRadps) > 0.0001f ? _currentAngularSpeedRadps : 0;
                long dl = LeftEncoder.Step((appliedV - appliedW * wheelTrackM * 0.5) * dt, wheelDiameterM);
                long dr = RightEncoder.Step((appliedV + appliedW * wheelTrackM * 0.5) * dt, wheelDiameterM);
                if (useLegacyEdgeMotion) EstimatedPose.Step(dl, dr);
                else
                {
                    // Laju sensor dari perubahan orientasi fisik, bukan dari setpoint atau encoder.
                    double measuredYawDelta = Mathf.DeltaAngle(physicalYawBefore, transform.eulerAngles.y) * Math.PI / 180;
                    if (dt > 0)
                    {
                        Imu.bias_dps = bias_dps;
                        Imu.noise_dps = noise_dps;
                        Imu.Step(measuredYawDelta / dt, dt);
                    }
                    double beforeTravel = EstimatedPose.TravelM;
                    EstimatedPose.Step(dl, dr, Imu.Yaw);
                    UpdateHeadingFromLine(EstimatedPose.TravelM - beforeTravel);
                }
            }

            float wheelRadiusM = Mathf.Max(0.01f, wheelDiameterM * 0.5f);
            float vLeft = _currentLinearSpeedMps - (_currentAngularSpeedRadps * wheelTrackM * 0.5f);
            float vRight = _currentLinearSpeedMps + (_currentAngularSpeedRadps * wheelTrackM * 0.5f);

            if (leftWheelVisual != null)
            {
                float degLeft = (vLeft / wheelRadiusM) * Mathf.Rad2Deg * dt;
                leftWheelVisual.Rotate(degLeft, 0f, 0f, Space.Self);
            }
            if (rightWheelVisual != null)
            {
                float degRight = (vRight / wheelRadiusM) * Mathf.Rad2Deg * dt;
                rightWheelVisual.Rotate(degRight, 0f, 0f, Space.Self);
            }
        }

        /// <summary>
        /// Menghitung odometri real-time (s_cm, x_cm, y_cm, theta_deg) termasuk interpolasi
        /// p = p_A + (s / l_AB) * (p_B - p_A) sesuai Bagian 7 Kontrak Protokol & IF-23.
        /// </summary>
        public void UpdateOdometryFromTransform()
        {
            thetaDeg = Mathf.Round(MapLoader.DirectionToArenaThetaDeg(transform.forward) * 10f) / 10f;
            vMms = Mathf.RoundToInt(_currentLinearSpeedMps * 1000f);
            wMrads = Mathf.RoundToInt(_currentAngularSpeedRadps * 1000f);

            if (isExecutingSegment && mapLoader != null)
            {
                MapNodeData nodeA = mapLoader.GetNode(edgeNodeA);
                MapNodeData nodeB = mapLoader.GetNode(edgeNodeB);
                if (nodeA != null && nodeB != null)
                {
                    float distFromStartM = Vector3.Distance(
                        new Vector3(_segmentStartWorld.x, 0f, _segmentStartWorld.z),
                        new Vector3(transform.position.x, 0f, transform.position.z));
                    if (!useLegacyEdgeMotion)
                    {
                        Vector3 direction = (nodeB.ToWorldPosition(0f) - nodeA.ToWorldPosition(0f)).normalized;
                        distFromStartM = Vector3.Dot(transform.position - nodeA.ToWorldPosition(0f), direction) - _segmentStartOffsetM;
                    }
                    sCm = Mathf.Clamp(Mathf.Round((_segmentStartOffsetM + distFromStartM) * 1000f) / 10f, 0f, activeEdgeLengthCm);

                    // Rumus interpolasi posisi Bagian 7: p = p_A + (s / l_AB) * (p_B - p_A)
                    float ratio = activeEdgeLengthCm > 0.01f ? Mathf.Clamp01(sCm / activeEdgeLengthCm) : 0f;
                    Vector2 pA = new Vector2(nodeA.x, nodeA.y);
                    Vector2 pB = new Vector2(nodeB.x, nodeB.y);
                    Vector2 interp = pA + ratio * (pB - pA);
                    xCm = Mathf.Round(interp.x * 10f) / 10f;
                    yCm = Mathf.Round(interp.y * 10f) / 10f;
                    return;
                }
            }

            Vector2 arenaCm = MapLoader.WorldMetersToArenaCm(transform.position);
            xCm = Mathf.Round(arenaCm.x * 10f) / 10f;
            yCm = Mathf.Round(arenaCm.y * 10f) / 10f;

            if (sensors != null && sensors.isAtNodeCenter && !string.IsNullOrEmpty(sensors.detectedNodeId))
            {
                currentNodeId = sensors.detectedNodeId;
            }
        }


        /// <summary>Set pose dari koordinat node perintah, tidak menyalin Transform.</summary>
        private void ResetEstimatedPose(string nodeId, float? arenaHeadingDeg)
        {
            MapNodeData node = mapLoader != null ? mapLoader.GetNode(nodeId) : null;
            if (node == null) return;
            double yaw = arenaHeadingDeg.HasValue ? (90.0 - arenaHeadingDeg.Value) * Math.PI / 180 :
                (EstimatedPose != null ? EstimatedPose.Yaw : 0);
            Vector3 commanded = node.ToWorldPosition(0f);
            LeftEncoder = new EncoderModel(encoderCprTrue);
            RightEncoder = new EncoderModel(encoderCprTrue);
            EstimatedPose = new Odometry(wheelDiameterM, wheelTrackM, encoderCprAssumed);
            Imu = new ImuModel();
            Imu.Reset(yaw);
            _headingCorrector.ResetPose();
            _headingEdgeActive = false;
            _headingEdgeKey = "";
            HeadingCorrectionCount = 0;
            LastHeadingCorrectionDeg = 0;
            EstimatedPose.SetPose(commanded.x, commanded.z, yaw);
            ResetRfidVisit();
            RfidCorrectionCount = 0;
            LastRfidCorrectionNode = "";
            LastRfidCorrectionMm = 0;
            LastRfidCorrectionVectorMm = LastPreRfidDriftMm = Vector2.zero;
            LastTurnSnapDeg = 0;
        }

        private void ResetRfidVisit()
        {
            _rfidCorrectedThisVisit = false;
            _sourceTagDeparted = false;
            RfidArrivalConfirmed = RfidSearching = RfidExitFallbackUsed = false;
            RfidSearchDistanceM = RfidPassedDistanceMm = 0;
            RfidEntryPhysicalDistanceMm = double.NaN;
            ConfirmedRfidUid = "";
        }

        // Selalu memakai pembacaan sensor fisik, bukan posisi estimasi sebagai bukti tag.
        private bool CheckRfidArrival(Vector3 origin, Vector3 direction, float length)
        {
            // Sampel sah dari loop sensor sebelumnya dapat membuktikan tag bila tepi masuk
            // terlewat sebelum langkah kendali ini. Jangan mengarang pembacaan dari odometri.
            bool priorExpected = sensors != null && sensors.isAtNodeCenter &&
                sensors.detectedNodeId == edgeNodeB && sensors.lastRfidUid == mapLoader.GetRfidUid(edgeNodeB);
            string priorUid = priorExpected ? sensors.lastRfidUid : "";
            sensors?.ScanRfidNode();
            bool readable = sensors != null && sensors.isAtNodeCenter;
            if (!readable || sensors.detectedNodeId != edgeNodeA) _sourceTagDeparted = true;
            bool departingSource = readable && !_sourceTagDeparted && sensors.detectedNodeId == edgeNodeA;
            if (readable && !departingSource && (sensors.detectedNodeId != edgeNodeB ||
                sensors.lastRfidUid != mapLoader.GetRfidUid(edgeNodeB)))
            {
                StopForRfid("RFID_MISMATCH");
                return false;
            }
            if (readable && !departingSource && !_rfidCorrectedThisVisit)
                CorrectEstimatedPoseFromRfid(edgeNodeB);
            else if (!readable && priorExpected && !_rfidCorrectedThisVisit)
                ApplyRfidPosition(edgeNodeB, priorUid, true);
            float projection = Vector3.Dot(MotionPosition - origin, direction);
            if (_rfidCorrectedThisVisit)
            {
                // Jarak fisik hanya diagnostik; keputusan berhenti memakai proyeksi odometri.
                RfidPassedDistanceMm = Math.Max(0, Vector3.Dot(transform.position - _segmentTargetWorld, direction) * 1000);
                if (projection >= length)
                {
                    FinishIrEdge(direction);
                    return false;
                }
                return true;
            }
            if (!RfidSearching && projection >= length)
            {
                RfidSearching = true;
                _rfidSearchStartM = EstimatedPose.TravelM;
            }
            if (RfidSearching)
            {
                RfidSearchDistanceM = Math.Max(0, EstimatedPose.TravelM - _rfidSearchStartM);
                if (RfidSearchDistanceM >= rfidSearchM)
                {
                    StopForRfid("RFID_NOT_FOUND");
                    return false;
                }
            }
            return true;
        }

        private void StopForRfid(string reason)
        {
            StopMotion(true);
            RfidArrivalConfirmed = false;
            GetComponent<AGVStateMachine>()?.NotifyRfidFailure(reason, edgeNodeB,
                sensors != null && sensors.isAtNodeCenter ? sensors.detectedNodeId : null);
        }

        /// <summary>Koreksi posisi tepi masuk satu kali per kunjungan; yaw dan encoder tetap.</summary>
        public bool CorrectEstimatedPoseFromRfid(string expectedNode)
        {
            if (useLegacyEdgeMotion || EstimatedPose == null || sensors == null || !sensors.isAtNodeCenter) return false;
            if (sensors.detectedNodeId != expectedNode || sensors.lastRfidUid != mapLoader.GetRfidUid(expectedNode)) return false;
            return ApplyRfidPosition(expectedNode, sensors.lastRfidUid, false);
        }

        private bool ApplyRfidPosition(string expectedNode, string uid, bool exitFallback)
        {
            if (_rfidCorrectedThisVisit) return false;
            MapNodeData node = mapLoader.GetNode(expectedNode), from = mapLoader.GetNode(edgeNodeA);
            if (node == null || from == null) return false;
            Vector3 center = node.ToWorldPosition(0f);
            Vector3 direction = (center - from.ToWorldPosition(0f)).normalized;
            Vector3 target = center + direction * (exitFallback ? rfidReadRadiusM : -rfidReadRadiusM);
            LastPreRfidDriftMm = new Vector2((float)((EstimatedPose.X - transform.position.x) * 1000),
                (float)((EstimatedPose.Z - transform.position.z) * 1000));
            LastRfidCorrectionVectorMm = new Vector2((float)((target.x - EstimatedPose.X) * 1000),
                (float)((target.z - EstimatedPose.Z) * 1000));
            LastRfidCorrectionMm = EstimatedPose.CorrectPosition(target.x, target.z) * 1000;
            LastRfidCorrectionNode = expectedNode;
            RfidEntryPhysicalDistanceMm = Vector3.Distance(transform.position, center) * 1000;
            ConfirmedRfidUid = uid;
            RfidExitFallbackUsed = exitFallback;
            RfidCorrectionCount++;
            _rfidCorrectedThisVisit = true;
            // Event tepat pada pembacaan pertama yang sah, sebelum melanjutkan ke pusat estimasi.
            GetComponent<AGVStateMachine>()?.NotifyRfidRead(expectedNode, ConfirmedRfidUid);
            return true;
        }

        private void UpdateReportedPose()
        {
            if (useLegacyEdgeMotion)
            {
                UpdateOdometryFromTransform();
                return;
            }
            if (EstimatedPose == null) return;
            xCm = (float)(EstimatedPose.X * 100);
            yCm = (float)(EstimatedPose.Z * 100);
            thetaDeg = Mathf.DeltaAngle(0f, (float)(90 - EstimatedPose.Yaw * 180 / Math.PI));
            vMms = Mathf.RoundToInt(_currentLinearSpeedMps * 1000);
            wMrads = Mathf.RoundToInt(_currentAngularSpeedRadps * 1000);
            MapNodeData a = mapLoader != null ? mapLoader.GetNode(edgeNodeA) : null;
            MapNodeData b = mapLoader != null ? mapLoader.GetNode(edgeNodeB) : null;
            if (a != null && b != null && a != b)
            {
                Vector3 origin = a.ToWorldPosition(0f);
                Vector3 direction = (b.ToWorldPosition(0f) - origin).normalized;
                sCm = Mathf.Clamp(Vector3.Dot(MotionPosition - origin, direction) * 100, 0, activeEdgeLengthCm);
            }
        }

        private void UpdateAutomaticLEDColor()
        {
            if (isEStopLatched || (sensors != null && sensors.batteryLevel == BatteryLevel.CRITICAL))
            {
                SetStatusLED(LEDStatusColor.RED);
            }
            else if (isSafetyPause || isApproachingNode ||
                     (sensors != null && (sensors.batteryLevel == BatteryLevel.WARNING ||
                                          sensors.batteryLevel == BatteryLevel.LOW ||
                                          sensors.isOverweight)))
            {
                SetStatusLED(LEDStatusColor.YELLOW);
            }
            else
            {
                SetStatusLED(LEDStatusColor.GREEN);
            }
        }

        // =====================================================================
        // API Publik untuk Kontrol Pergerakan, E-Stop, Pose, dan Strip LED
        // =====================================================================

        public void SetEStop(bool latched)
        {
            isEStopLatched = latched;
            if (latched)
            {
                isEmergencyBraking = true;
                _targetLinearSpeedMps = 0f;
                _targetAngularSpeedRadps = 0f;
                isExecutingSegment = false;
                _hasTargetTurn = false;
                isTurningInPlace = false;
                _routeQueue.Clear();
                SetStatusLED(LEDStatusColor.RED);
            }
            else
            {
                isEmergencyBraking = false;
            }
        }

        public void ResetFault()
        {
            if (isEStopLatched) return;
            isEmergencyBraking = false;
            isSafetyPause = false;
            LineLost = false;
            LineLostReason = "";
            ResetIrSegment();
            SetStatusLED(LEDStatusColor.GREEN);
        }

        public void SetStatusLED(LEDStatusColor ledColor)
        {
            // Dipanggil setiap frame oleh state machine: lewati bila warna tidak berubah
            if (_ledApplied && ledColor == currentLedColor) return;
            _ledApplied = true;
            currentLedColor = ledColor;
            Color targetColor = LedGreenColor;
            switch (ledColor)
            {
                case LEDStatusColor.GREEN:
                    targetColor = LedGreenColor;
                    break;
                case LEDStatusColor.YELLOW:
                    targetColor = LedYellowColor;
                    break;
                case LEDStatusColor.RED:
                    targetColor = LedRedColor;
                    break;
            }

            if (statusLedRenderers == null) return;
            foreach (Renderer r in statusLedRenderers)
            {
                if (r == null || r.sharedMaterial == null) continue;
                Material mat = Application.isPlaying ? r.material : r.sharedMaterial;
                mat.color = targetColor;
                if (mat.HasProperty("_EmissionColor"))
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.SetColor("_EmissionColor", targetColor * 1.6f);
                }
            }
        }

        /// <summary>
        /// Memindahkan (snap) posisi dan orientasi AGV tepat ke pusat node tertentu.
        /// </summary>
        public void SnapToNode(string nodeId, float? arenaHeadingDeg = null)
        {
            if (mapLoader == null) return;
            MapNodeData node = mapLoader.GetNode(nodeId);
            if (node == null) return;

            ResetIrSegment();
            LineLost = false;
            LineLostReason = "";
            Vector3 worldPos = node.ToWorldPosition(0f);
            ResetEstimatedPose(nodeId, arenaHeadingDeg);
            transform.position = worldPos;
            if (arenaHeadingDeg.HasValue)
            {
                transform.rotation = MapLoader.ArenaThetaDegToRotation(arenaHeadingDeg.Value);
            }

            currentNodeId = node.id;
            edgeNodeA = node.id;
            edgeNodeB = node.id;
            sCm = 0f;
            _currentLinearSpeedMps = 0f;
            _currentAngularSpeedRadps = 0f;
            _targetLinearSpeedMps = 0f;
            _targetAngularSpeedRadps = 0f;
            isExecutingSegment = false;
            _hasTargetTurn = false;
            isTurningInPlace = false;
            isApproachingNode = false;
            _routeQueue.Clear();
            InitialPoseErrorMm = Vector3.Distance(MotionPosition, transform.position) * 1000.0;

            UpdateReportedPose();
        }

        /// <summary>
        /// Memulai rotasi di tempat (Zero-Radius Turn, turnSpeedRadps = 0.5 rad/s) menuju sudut arena target (derajat).
        /// </summary>
        public void StartTurnToAngle(float targetArenaThetaDeg)
        {
            if (isEStopLatched) return;
            ResetIrSegment();
            LastTurnSnapDeg = 0f;
            _targetTurnThetaDeg = Mathf.Repeat(targetArenaThetaDeg, 360f);
            if (!useLegacyEdgeMotion)
            {
                TurnController.Start(Imu.Yaw, (90 - _targetTurnThetaDeg) * Math.PI / 180);
                TurnElapsedS = 0;
                _headingCorrector.Step(false, false, false, true, false, 0, 0, 0, 0);
            }
            _hasTargetTurn = true;
            isTurningInPlace = true;
        }

        /// <summary>
        /// Memulai pergerakan lurus sepanjang segmen menuju `targetNodeId` tanpa otomatis berputar
        /// (digunakan oleh StateMachine setelah fase `TURNING` selesai).
        /// </summary>
        public bool BeginStraightEdgeFollow(string fromNodeId, string targetNodeId)
        {
            if (isEStopLatched || LineLost || mapLoader == null) return false;
            bool sameVisit = edgeNodeA == fromNodeId && edgeNodeB == targetNodeId;
            if (!sameVisit && !useLegacyEdgeMotion) ResetRfidVisit();
            else if (!sameVisit) _rfidCorrectedThisVisit = false;
            bool keepCreep = _nodeCreep && sameVisit;
            ResetIrSegment(keepCreep);
            MapNodeData targetNode = mapLoader.GetNode(targetNodeId);
            if (targetNode == null) return false;

            Vector3 startPos = new Vector3(MotionPosition.x, 0f, MotionPosition.z);
            Vector3 targetPos = targetNode.ToWorldPosition(0f);
            float distM = Vector3.Distance(startPos, targetPos);

            edgeNodeA = string.IsNullOrEmpty(fromNodeId) ? currentNodeId : fromNodeId;
            edgeNodeB = targetNodeId;
            facingEdgeId = $"{edgeNodeA}-{edgeNodeB}";
            PrepareHeadingEdge();
            _segmentStartWorld = startPos;
            _segmentTargetWorld = targetPos;
            _segmentTotalDistM = Mathf.Max(0.01f, distM);

            // s_cm dan interpolasi pose dihitung terhadap edge PENUH (node A -> node B). Dulu panjang edge
            // dianggap = sisa jarak dan s_cm mulai dari 0, sehingga saat segmen dimulai di tengah edge
            // (lanjut setelah jeda / halangan, atau putar balik) pose telemetry melompat kembali ke node A.
            float fullLenM = _segmentTotalDistM;
            _segmentStartOffsetM = 0f;
            MapNodeData fromNode = mapLoader.GetNode(edgeNodeA);
            if (fromNode != null)
            {
                float edgeLenM = Vector3.Distance(fromNode.ToWorldPosition(0f), targetPos);
                if (edgeLenM > 0.01f)
                {
                    fullLenM = edgeLenM;
                    _segmentStartOffsetM = Mathf.Clamp(edgeLenM - distM, 0f, edgeLenM);
                }
            }
            activeEdgeLengthCm = Mathf.Round(fullLenM * 100f);
            sCm = Mathf.Round(_segmentStartOffsetM * 1000f) / 10f;
            _hasTargetTurn = false;
            isTurningInPlace = false;
            isSafetyPause = false;
            isEmergencyBraking = false;
            isExecutingSegment = true;
            return true;
        }

        /// <summary>
        /// Memulai pergerakan satu edge dari posisi saat ini menuju node tetangga (`targetNodeId`).
        /// Otomatis berputar di tempat terlebih dahulu jika arah hadap belum sesuai.
        /// </summary>
        public bool StartMoveToAdjacentNode(string targetNodeId)
        {
            if (isEStopLatched || LineLost || mapLoader == null) return false;
            ResetIrSegment();

            MapNodeData targetNode = mapLoader.GetNode(targetNodeId);
            if (targetNode == null) return false;

            Vector3 startPos = new Vector3(MotionPosition.x, 0f, MotionPosition.z);
            Vector3 targetPos = targetNode.ToWorldPosition(0f);
            Vector3 delta = targetPos - startPos;
            delta.y = 0f;

            if (delta.magnitude < 0.01f)
            {
                currentNodeId = targetNodeId;
                return true;
            }

            edgeNodeA = string.IsNullOrEmpty(currentNodeId) ? "A" : currentNodeId;
            edgeNodeB = targetNodeId;
            facingEdgeId = $"{edgeNodeA}-{edgeNodeB}";
            PrepareHeadingEdge();
            _segmentStartWorld = startPos;
            _segmentTargetWorld = targetPos;
            _segmentTotalDistM = delta.magnitude;
            _segmentStartOffsetM = 0f;
            activeEdgeLengthCm = Mathf.Round(_segmentTotalDistM * 100f);
            sCm = 0f;
            isExecutingSegment = true;

            if (!useLegacyEdgeMotion) ResetRfidVisit();
            else _rfidCorrectedThisVisit = false;
            float desiredTheta = MapLoader.DirectionToArenaThetaDeg(delta.normalized);
            float currentTheta = useLegacyEdgeMotion ? MapLoader.DirectionToArenaThetaDeg(transform.forward) : thetaDeg;
            if (Mathf.Abs(Mathf.DeltaAngle(currentTheta, desiredTheta)) > 3.0f)
            {
                if (useLegacyEdgeMotion)
                {
                    _targetTurnThetaDeg = desiredTheta;
                    _hasTargetTurn = true;
                    isTurningInPlace = true;
                }
                else StartTurnToAngle(desiredTheta);
            }

            return true;
        }

        /// <summary>
        /// Menjalankan rute multi-node menggunakan pencarian jalur terpendek dari node saat ini.
        /// </summary>
        public bool StartRouteToNode(string destinationNodeId)
        {
            if (isEStopLatched || mapLoader == null) return false;
            string startNode = string.IsNullOrEmpty(currentNodeId) ? "A" : currentNodeId;
            List<string> path = mapLoader.FindShortestNodePath(startNode, destinationNodeId);
            if (path == null || path.Count == 0) return false;

            _routeQueue.Clear();
            for (int i = 0; i < path.Count; i++)
            {
                if (i == 0 && path[i] == startNode && Vector3.Distance(MotionPosition, mapLoader.GetNode(startNode).ToWorldPosition(0f)) < 0.05f)
                {
                    continue;
                }
                _routeQueue.Enqueue(path[i]);
            }

            if (_routeQueue.Count > 0)
            {
                string firstHop = _routeQueue.Dequeue();
                return StartMoveToAdjacentNode(firstHop);
            }
            return true;
        }

        /// <summary>
        /// Menghentikan seluruh gerakan secara terukur (normal decel) atau darurat.
        /// </summary>
        public void StopMotion(bool emergency = false)
        {
            _explorationDrive = false;
            if (!useLegacyEdgeMotion && emergency) ResetDrive();
            _targetLinearSpeedMps = 0f;
            _targetAngularSpeedRadps = 0f;
            isExecutingSegment = false;
            _hasTargetTurn = false;
            isTurningInPlace = false;
            isApproachingNode = false;
            _routeQueue.Clear();
            isEmergencyBraking = emergency;
            isSafetyPause = emergency;
        }

        /// <summary>
        /// Mengatur kecepatan manual (jogging) dengan batas v_manual_max (v1.1: 0.10 m/s) (PR-01, FR-20).
        /// </summary>
        public void SetManualVelocity(float linearMps, float angularRadps)
        {
            if (isEStopLatched) return;
            isExecutingSegment = false;
            _hasTargetTurn = false;
            isTurningInPlace = false;
            _routeQueue.Clear();
            isSafetyPause = false;
            isEmergencyBraking = false;
            _targetLinearSpeedMps = Mathf.Clamp(linearMps, -vManualMaxMps, vManualMaxMps);
            _targetAngularSpeedRadps = Mathf.Clamp(angularRadps, -turnSpeedRadps, turnSpeedRadps);
        }

        private bool _explorationDrive;
        private float _explorationV, _explorationW, _explorationCommandTime;
        public void SetExplorationDrive(float v,float w)
        {
            if(isEStopLatched)return;
            _explorationDrive=true;_explorationCommandTime=Time.fixedTime;
            _explorationV=Mathf.Clamp(v,0,vManualMaxMps);_explorationW=Mathf.Clamp(w,-turnSpeedRadps,turnSpeedRadps);
            _headingEdgeActive=false;isExecutingSegment=false;_hasTargetTurn=false;
        }
        public void EndExplorationDrive()
        { _explorationDrive=false; StopMotion(true); }
    }
}
