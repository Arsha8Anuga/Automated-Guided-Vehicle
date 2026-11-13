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
        // TODO: lebar sumbu roda HARUS diukur dari sasis jadi; 0.26 m hanya nilai sementara, bukan hasil ukur.
        public float wheelTrackM = 0.26f;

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
        }

        private void Start()
        {
            ApplyRuntimeParamsFromContract();
            UpdateOdometryFromTransform();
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
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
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
                UpdateOdometryFromTransform();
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
            UpdateOdometryFromTransform();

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

            Vector3 worldPos = node.ToWorldPosition(0f);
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

            UpdateOdometryFromTransform();
        }

        /// <summary>
        /// Memulai rotasi di tempat (Zero-Radius Turn, turnSpeedRadps = 0.5 rad/s) menuju sudut arena target (derajat).
        /// </summary>
        public void StartTurnToAngle(float targetArenaThetaDeg)
        {
            if (isEStopLatched) return;
            _targetTurnThetaDeg = Mathf.Repeat(targetArenaThetaDeg, 360f);
            _hasTargetTurn = true;
            isTurningInPlace = true;
        }

        /// <summary>
        /// Memulai pergerakan lurus sepanjang segmen menuju `targetNodeId` tanpa otomatis berputar
        /// (digunakan oleh StateMachine setelah fase `TURNING` selesai).
        /// </summary>
        public bool BeginStraightEdgeFollow(string fromNodeId, string targetNodeId)
        {
            if (isEStopLatched || mapLoader == null) return false;
            MapNodeData targetNode = mapLoader.GetNode(targetNodeId);
            if (targetNode == null) return false;

            Vector3 startPos = new Vector3(transform.position.x, 0f, transform.position.z);
            Vector3 targetPos = targetNode.ToWorldPosition(0f);
            float distM = Vector3.Distance(startPos, targetPos);

            edgeNodeA = string.IsNullOrEmpty(fromNodeId) ? currentNodeId : fromNodeId;
            edgeNodeB = targetNodeId;
            facingEdgeId = $"{edgeNodeA}-{edgeNodeB}";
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
            if (isEStopLatched || mapLoader == null) return false;

            MapNodeData targetNode = mapLoader.GetNode(targetNodeId);
            if (targetNode == null) return false;

            Vector3 startPos = new Vector3(transform.position.x, 0f, transform.position.z);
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
            _segmentStartWorld = startPos;
            _segmentTargetWorld = targetPos;
            _segmentTotalDistM = delta.magnitude;
            _segmentStartOffsetM = 0f;
            activeEdgeLengthCm = Mathf.Round(_segmentTotalDistM * 100f);
            sCm = 0f;
            isExecutingSegment = true;

            float desiredTheta = MapLoader.DirectionToArenaThetaDeg(delta.normalized);
            float currentTheta = MapLoader.DirectionToArenaThetaDeg(transform.forward);
            if (Mathf.Abs(Mathf.DeltaAngle(currentTheta, desiredTheta)) > 3.0f)
            {
                _targetTurnThetaDeg = desiredTheta;
                _hasTargetTurn = true;
                isTurningInPlace = true;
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
                if (i == 0 && path[i] == startNode && Vector3.Distance(transform.position, mapLoader.GetNode(startNode).ToWorldPosition(0f)) < 0.05f)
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
    }
}
