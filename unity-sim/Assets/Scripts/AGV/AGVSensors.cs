using System.Collections.Generic;
using UnityEngine;
using AGV.Core;
using AGV.Environment;

namespace AGV.Controller
{
    /// <summary>
    /// Simulasi sensor fisika pada AGV (Bagian 4 Performa, Bagian 5.3, Bagian 7 IF-05):
    /// 1. ToF Depan (VL53L0X x3): Physics.BoxCast lebar 20 cm sepanjang obstacle_zone_cm
    ///    (35 cm default, otomatis menyusut ke 20 cm saat APPROACH_NODE sesuai PR-16 & FR-44).
    /// 2. Bumper micro switch depan / kiri / kanan (SR-16, SR-27): Physics.OverlapBox tipis di sisi bodi.
    ///    Bumper hanya bereaksi setelah KONTAK; tidak ada radar sapuan putar (dihapus pada revisi 13 Nov).
    /// 3. RFID Reader (RC522): Deteksi node saat pusat poros AGV berada dalam radius ±0.02 m (PR-11).
    /// 4. Load Cell (HX711) & Baterai (INA226): Simulasi berat payload (weight_g, OVERWEIGHT > 1000 g, usulan OPEN-18)
    ///    serta penurunan SoC baterai (%), tegangan 4S LiFePO4 (V), dan arus (A).
    /// Simulator adalah acuan teoretis: TIDAK ada noise buatan pada bacaan sensor mana pun.
    /// </summary>
    public class AGVSensors : MonoBehaviour
    {
        [Header("Referensi Arena & Visual Muatan")]
        public MapLoader mapLoader;
        public ArenaBuilder arenaBuilder;
        public AGVKinematics kinematics;
        public GameObject payloadVisualObject;
        public Renderer payloadRenderer;
        public LayerMask sensorLayerMask = ~0;


        [Header("1. Sensor ToF Depan (VL53L0X x3 - PR-15, PR-16, FR-44)")]
        public float tofWidthM = 0.20f; // 20 cm selebar bodi AGV
        public float tofHeightM = 0.16f; // Mencakup tinggi 8-20 cm dari lantai (PR-17)
        public float normalObstacleZoneCm = 35f; // 35 cm zona proteksi normal (PR-15)
        public float approachObstacleZoneCm = 20f; // 20 cm saat mendekati node stasiun (PR-16, FR-44)
        public float headingToleranceDeg = 12f; // Toleransi heading deteksi (FR-45)
        public bool isApproachingTargetNode = false;
        public float activeObstacleZoneCm = 35f;
        public bool isFrontObstacleDetected = false;
        public int frontDistanceMm = 1200;
        public string detectedObstacleEdgeId = "";

        [Header("2. Bumper Micro Switch Depan / Kiri / Kanan (SR-16, SR-27)")]
        public float bumperBodyLengthM = 0.30f; // Panjang bodi (sumbu maju); disamakan dengan AGVKinematics saat Start
        public float bumperBodyWidthM = 0.252f; // Lebar terluar batang bumper (sumbu samping): bar kiri/kanan di y ±118–126 mm, di luar roda (penempatan 16 Nov)
        public float bumperTravelM = 0.01f;     // Tebal zona kontak di luar permukaan bodi (1 cm)
        public float bumperHeightM = 0.12f;     // Tinggi zona kontak
        public bool isBumperPressed = false;
        public string bumperSide = "";          // "FRONT" | "LEFT" | "RIGHT" (tidak ada bumper belakang)
        public string bumperBlockerName = "";

        [Header("3. RFID Reader (RC522 - PR-11) & Line Sensor")]
        public float rfidToleranceM = 0.02f; // ±0.02 m (2 cm) dari titik pusat node
        public bool isAtNodeCenter = false;
        public string detectedNodeId = "A";
        public string lastRfidUid = "04A10001";
        public string lastStationId = "A";
        public float lineLateralErrorMm = 0f;

        [Header("4. Load Cell (HX711 - PR-12, SR-18)")]
        public float maxPayloadWeightG = 1000f; // Usulan OPEN-18 (belum final): OVERWEIGHT bila > 1000 g
        public float payloadPresentThresholdG = 100f;
        public float payloadWeightG = 0f;
        public bool isPayloadPresent = false;
        public bool isWeightStable = true;
        public bool isOverweight = false;
        private float _weightChangeTimestamp = -10f;

        [Header("5. Baterai 4S LiFePO4 & Suhu (INA226 - OPEN-02, FR-37)")]
        [Range(0f, 100f)]
        public float socPercent = 96f;
        public float voltageV = 13.3f;
        public float currentA = 1.2f;
        public float batteryDrainPerMinuteMoving = 1.5f;
        public float batteryDrainPerMinuteIdle = 0.25f;
        public float tempDriverC = 39.2f;
        public float tempBatteryC = 33.4f;
        public BatteryLevel batteryLevel = BatteryLevel.OK;

        // Buffer alokasi tetap untuk Physics query
        private readonly RaycastHit[] _boxHits = new RaycastHit[16];
        private readonly Collider[] _overlapHits = new Collider[16];

        private void Awake()
        {
            int decorLayer = LayerMask.NameToLayer("Decor");
            if (decorLayer >= 0)
                sensorLayerMask &= ~(1 << decorLayer);

            if (mapLoader == null)
            {
                mapLoader = FindObjectOfType<MapLoader>();
            }
            if (arenaBuilder == null)
            {
                arenaBuilder = FindObjectOfType<ArenaBuilder>();
            }
            if (kinematics == null)
            {
                kinematics = GetComponent<AGVKinematics>();
            }
        }

        private void Start()
        {
            ApplyParamsFromContract();
            UpdatePayloadState();
            UpdateBatteryTelemetry(0f);
            ScanRfidNode();
        }

        public void ApplyParamsFromContract()
        {
            if (mapLoader != null && mapLoader.RuntimeParams != null)
            {
                AGVRuntimeParams p = mapLoader.RuntimeParams;
                normalObstacleZoneCm = p.obstacle_zone_cm;
                approachObstacleZoneCm = p.obstacle_zone_approach_cm;
                headingToleranceDeg = p.heading_tolerance_deg;
                maxPayloadWeightG = p.max_payload_g;
            }
            if (kinematics != null)
            {
                bumperBodyLengthM = kinematics.bodyLengthM;
                // Lebar bumper TIDAK diambil dari bodyWidthM: batang bumper samping berada di luar roda,
                // lebih lebar dari plat 200 mm. Nilainya diatur di bumperBodyWidthM.
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            ScanFrontToF();
            ScanBumpers();
            ScanRfidNode();
            UpdatePayloadState();
            UpdateBatteryTelemetry(dt);
        }

        private void FixedUpdate()
        {
            // Keputusan LOADING dibaca StateMachine pada tick fisika yang sama.
            UpdatePayloadState(false);
        }

        /// <summary>
        /// 1. Simulasi ToF Depan (VL53L0X x3): Physics.BoxCast persegi panjang selebar 20 cm
        /// sepanjang obstacle_zone_cm (35 cm default, menyusut ke 20 cm saat APPROACH_NODE).
        /// </summary>
        public void ScanFrontToF()
        {
            activeObstacleZoneCm = isApproachingTargetNode ? approachObstacleZoneCm : normalObstacleZoneCm;
            float zoneLengthM = Mathf.Max(0.05f, activeObstacleZoneCm * 0.01f);

            // Titik awal BoxCast berada di muka depan bumper AGV (+0.15 m dari pusat poros)
            float frontBumperOffsetM = 0.15f;
            Vector3 castOrigin = transform.position + new Vector3(0f, 0.10f, 0f) + transform.forward * frontBumperOffsetM;
            Vector3 halfExtents = new Vector3(tofWidthM * 0.5f, tofHeightM * 0.5f, 0.01f);

            int hitCount = Physics.BoxCastNonAlloc(
                castOrigin,
                halfExtents,
                transform.forward,
                _boxHits,
                transform.rotation,
                zoneLengthM,
                sensorLayerMask,
                QueryTriggerInteraction.Ignore);

            isFrontObstacleDetected = false;
            frontDistanceMm = 1200;
            detectedObstacleEdgeId = "";

            float closestDistM = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _boxHits[i].collider;
                if (col == null || IsSelfCollider(col)) continue;

                // Hanya deteksi objek yang memiliki DynamicObstacleTag atau berada di atas permukaan lantai
                DynamicObstacleTag obstacleTag = col.GetComponentInParent<DynamicObstacleTag>();
                if (obstacleTag == null && col.bounds.max.y < 0.04f) continue;

                float hitDistM = Mathf.Max(0.01f, _boxHits[i].distance);
                if (hitDistM < closestDistM)
                {
                    closestDistM = hitDistM;
                    isFrontObstacleDetected = true;
                    frontDistanceMm = Mathf.RoundToInt(hitDistM * 1000f);
                    if (obstacleTag != null)
                    {
                        detectedObstacleEdgeId = obstacleTag.edgeId;
                    }
                }
            }
        }

        /// <summary>
        /// 2. Simulasi bumper micro switch (SR-16, SR-27): tiga zona kontak tipis di sisi DEPAN, KIRI,
        /// dan KANAN bodi. Urutan pemeriksaan mengikuti rantai NC seri depan -> kiri -> kanan,
        /// sehingga bila dua sisi tertekan bersamaan, sisi yang dilaporkan sama dengan firmware.
        /// </summary>
        public void ScanBumpers()
        {
            float halfLen = Mathf.Max(0.02f, bumperBodyLengthM * 0.5f);
            float halfWid = Mathf.Max(0.02f, bumperBodyWidthM * 0.5f);
            float halfTravel = Mathf.Max(0.001f, bumperTravelM * 0.5f);
            float halfHeight = Mathf.Max(0.01f, bumperHeightM * 0.5f);
            Vector3 basePos = transform.position + new Vector3(0f, 0.10f, 0f);

            isBumperPressed = false;
            bumperSide = "";
            bumperBlockerName = "";

            // Zona samping dipendekkan 1 cm di tiap ujung agar sudut bodi tidak terhitung dua kali
            if (CheckBumperZone(
                    basePos + transform.forward * (halfLen + halfTravel),
                    new Vector3(Mathf.Max(0.01f, halfWid - 0.01f), halfHeight, halfTravel)))
            {
                bumperSide = "FRONT";
            }
            else if (CheckBumperZone(
                    basePos - transform.right * (halfWid + halfTravel),
                    new Vector3(halfTravel, halfHeight, Mathf.Max(0.01f, halfLen - 0.01f))))
            {
                bumperSide = "LEFT";
            }
            else if (CheckBumperZone(
                    basePos + transform.right * (halfWid + halfTravel),
                    new Vector3(halfTravel, halfHeight, Mathf.Max(0.01f, halfLen - 0.01f))))
            {
                bumperSide = "RIGHT";
            }

            isBumperPressed = bumperSide.Length > 0;
        }

        private bool CheckBumperZone(Vector3 center, Vector3 halfExtents)
        {
            int count = Physics.OverlapBoxNonAlloc(
                center,
                halfExtents,
                _overlapHits,
                transform.rotation,
                sensorLayerMask,
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                Collider col = _overlapHits[i];
                if (col == null || IsSelfCollider(col)) continue;

                // Abaikan lantai / marka datar: hanya objek halangan atau benda yang menonjol dari lantai
                DynamicObstacleTag obstacleTag = col.GetComponentInParent<DynamicObstacleTag>();
                if (obstacleTag == null && col.bounds.max.y < 0.04f) continue;

                bumperBlockerName = col.name;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 3. Simulasi RFID Reader (RC522): Deteksi node saat pusat poros AGV berada dalam radius ±0.02 m (2 cm).
        /// </summary>
        public void ScanRfidNode()
        {
            isAtNodeCenter = false;
            Vector3 agvFlat = new Vector3(transform.position.x, 0f, transform.position.z);

            if (arenaBuilder != null && arenaBuilder.NodeMarkers.Count > 0)
            {
                foreach (KeyValuePair<string, NodeMarker> kv in arenaBuilder.NodeMarkers)
                {
                    NodeMarker marker = kv.Value;
                    if (marker == null) continue;
                    Vector3 nodeFlat = new Vector3(marker.worldPosition.x, 0f, marker.worldPosition.z);
                    float distM = Vector3.Distance(agvFlat, nodeFlat);

                    if (distM <= rfidToleranceM)
                    {
                        isAtNodeCenter = true;
                        lastRfidUid = marker.rfidUid;
                        var known = mapLoader != null && mapLoader.loadedMap != null
                            ? mapLoader.loadedMap.nodes.Find(n => n.rfid_uid == lastRfidUid) : null;
                        detectedNodeId = known != null ? known.id : null;
                        if (known != null && known.IsStation)
                        {
                            lastStationId = known.id;
                        }
                        lineLateralErrorMm = Mathf.Round((distM * 1000f) * 10f) / 10f;
                        return;
                    }
                }
            }
            else if (mapLoader != null)
            {
                var world = mapLoader.GetComponent<AGV.Environment.PhysicalArenaMap>();
                var physicalMap = world != null && world.WorldMap != null ? world.WorldMap : mapLoader.loadedMap;
                if (physicalMap == null || physicalMap.nodes == null) return;
                foreach (MapNodeData node in physicalMap.nodes)
                {
                    Vector3 nodeFlat = node.ToWorldPosition(0f);
                    float distM = Vector3.Distance(agvFlat, nodeFlat);
                    if (distM <= rfidToleranceM)
                    {
                        isAtNodeCenter = true;
                        lastRfidUid = node.rfid_uid;
                        var known = mapLoader.loadedMap != null
                            ? mapLoader.loadedMap.nodes.Find(n => n.rfid_uid == lastRfidUid) : null;
                        detectedNodeId = known != null ? known.id : null;
                        if (known != null && known.IsStation)
                        {
                            lastStationId = known.id;
                        }
                        lineLateralErrorMm = Mathf.Round((distM * 1000f) * 10f) / 10f;
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// 4. Simulasi Load Cell (HX711): deteksi keberadaan muatan, kestabilan bacaan, dan OVERWEIGHT (> 1000 g, usulan OPEN-18).
        /// </summary>
        public void SetPayloadWeight(float weightGrams)
        {
            float clamped = Mathf.Max(0f, weightGrams);
            if (Mathf.Abs(clamped - payloadWeightG) > 1f)
            {
                _weightChangeTimestamp = Time.fixedTime;
            }
            payloadWeightG = clamped;
            UpdatePayloadState();
        }

        private void UpdatePayloadState(bool updateVisual = true)
        {
            isPayloadPresent = payloadWeightG >= payloadPresentThresholdG;
            isOverweight = payloadWeightG > maxPayloadWeightG;
            // Bacaan dianggap stabil setelah 0.3 detik sejak perubahan beban terakhir
            isWeightStable = (Time.fixedTime - _weightChangeTimestamp) >= 0.3f;

            if (updateVisual && payloadVisualObject != null)
            {
                payloadVisualObject.SetActive(isPayloadPresent);
                if (payloadRenderer != null && payloadRenderer.sharedMaterial != null)
                {
                    Material mat = Application.isPlaying ? payloadRenderer.material : payloadRenderer.sharedMaterial;
                    mat.color = isOverweight
                        ? new Color(0.92f, 0.18f, 0.18f, 1f) // Merah jika Overweight
                        : new Color(0.20f, 0.58f, 0.92f, 1f); // Biru kontainer industri normal
                }
            }
        }

        /// <summary>
        /// 5. Simulasi Baterai 4S LiFePO4 (INA226): penurunan SoC (%), tegangan V, arus A, dan klasifikasi level.
        /// </summary>
        public void SetBatterySoC(float newSocPercent)
        {
            socPercent = Mathf.Clamp(newSocPercent, 0f, 100f);
            UpdateBatteryTelemetry(0f);
        }

        private void UpdateBatteryTelemetry(float dt)
        {
            bool isMoving = kinematics != null && (Mathf.Abs(kinematics.vMms) > 5 || Mathf.Abs(kinematics.wMrads) > 10);

            if (dt > 0f)
            {
                float drainRatePerSec = (isMoving ? batteryDrainPerMinuteMoving : batteryDrainPerMinuteIdle) / 60f;
                socPercent = Mathf.Clamp(socPercent - (drainRatePerSec * dt), 0f, 100f);
            }

            // Kurva tegangan 4S LiFePO4: 100% -> 13.40 V, 30% -> 12.60 V, 10% -> 12.00 V, 0% -> 11.60 V
            if (socPercent >= 30f)
            {
                voltageV = Mathf.Lerp(12.60f, 13.40f, (socPercent - 30f) / 70f);
            }
            else if (socPercent >= 10f)
            {
                voltageV = Mathf.Lerp(12.00f, 12.60f, (socPercent - 10f) / 20f);
            }
            else
            {
                voltageV = Mathf.Lerp(11.60f, 12.00f, socPercent / 10f);
            }
            voltageV = Mathf.Round(voltageV * 100f) / 100f;

            // Arus beban (A): idle ~0.8 A, jalan ~2.4 A + ekstra beban payload
            // TODO(revisi 13 Nov): angka arus ini model lama (sebelum motor N20) dan BUKAN data terukur;
            // ganti setelah arus nyata N20 diukur. Jangan dipakai sebagai acuan teoretis arus.
            float payloadFactorA = (payloadWeightG / 2000f) * 0.6f;
            currentA = isMoving ? (2.2f + payloadFactorA) : 0.8f;
            currentA = Mathf.Round(currentA * 100f) / 100f;

            // Klasifikasi status baterai sesuai OPEN-02 & FR-37
            float warnThreshold = 30f;
            float lowThreshold = 20f;
            float critThreshold = 10f;
            if (mapLoader != null && mapLoader.RuntimeParams != null)
            {
                warnThreshold = mapLoader.RuntimeParams.battery_warn_pct;
                lowThreshold = mapLoader.RuntimeParams.battery_low_pct;
                critThreshold = mapLoader.RuntimeParams.battery_crit_pct;
            }

            if (socPercent <= critThreshold || voltageV < 12.0f)
            {
                batteryLevel = BatteryLevel.CRITICAL;
            }
            else if (socPercent <= lowThreshold)
            {
                batteryLevel = BatteryLevel.LOW;
            }
            else if (socPercent <= warnThreshold)
            {
                batteryLevel = BatteryLevel.WARNING;
            }
            else
            {
                batteryLevel = BatteryLevel.OK;
            }
        }

        private bool IsSelfCollider(Collider col)
        {
            if (col == null) return true;
            return col.transform == transform || col.transform.IsChildOf(transform);
        }

        private void OnDrawGizmos()
        {
            // Visualisasi Gizmo Zona ToF Depan (20 cm x 35/20 cm)
            float zoneLengthM = (isApproachingTargetNode ? approachObstacleZoneCm : normalObstacleZoneCm) * 0.01f;
            Vector3 frontBumper = transform.position + new Vector3(0f, 0.10f, 0f) + transform.forward * 0.15f;
            Vector3 boxCenter = frontBumper + transform.forward * (zoneLengthM * 0.5f);

            Gizmos.color = isFrontObstacleDetected
                ? new Color(1f, 0.15f, 0.15f, 0.55f)
                : new Color(0.15f, 0.90f, 0.35f, 0.35f);

            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(boxCenter, transform.rotation, new Vector3(tofWidthM, tofHeightM, zoneLengthM));
            Gizmos.DrawWireCube(Vector3.zero, Vector3.one);
            Gizmos.matrix = oldMat;

            // Visualisasi Gizmo zona kontak bumper depan / kiri / kanan
            float halfLen = bumperBodyLengthM * 0.5f;
            float halfWid = bumperBodyWidthM * 0.5f;
            Vector3 basePos = transform.position + new Vector3(0f, 0.10f, 0f);
            DrawBumperGizmo(
                "FRONT",
                basePos + transform.forward * (halfLen + bumperTravelM * 0.5f),
                new Vector3(bumperBodyWidthM - 0.02f, bumperHeightM, bumperTravelM));
            DrawBumperGizmo(
                "LEFT",
                basePos - transform.right * (halfWid + bumperTravelM * 0.5f),
                new Vector3(bumperTravelM, bumperHeightM, bumperBodyLengthM - 0.02f));
            DrawBumperGizmo(
                "RIGHT",
                basePos + transform.right * (halfWid + bumperTravelM * 0.5f),
                new Vector3(bumperTravelM, bumperHeightM, bumperBodyLengthM - 0.02f));
        }

        private void DrawBumperGizmo(string side, Vector3 center, Vector3 size)
        {
            Gizmos.color = (isBumperPressed && bumperSide == side)
                ? new Color(1f, 0.3f, 0.1f, 0.8f)
                : new Color(0.2f, 0.7f, 1f, 0.35f);
            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(center, transform.rotation, size);
            Gizmos.DrawWireCube(Vector3.zero, Vector3.one);
            Gizmos.matrix = oldMat;
        }
    }
}
