using System;
using System.Collections.Generic;
using AGV.Controller;
using AGV.Core;
using AGV.Navigation;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AGV.Environment
{
    /// <summary>
    /// Pengelola Medan Runtime Non-Destruktif (<c>AGVTerrainManager</c>):
    /// - Mempertahankan 100% isi file scene <c>Assets/Coba.unity</c> tanpa perubahan.
    /// - Saat memilih <c>default_3x3</c>, menampilkan kembali arena asli <c>Coba.unity</c>.
    /// - Saat memilih Medan Baru (<c>medan_baru_cabang</c>, <c>medan_baru_loop</c>, atau medan custom dari MQTT),
    ///   menyembunyikan sementara visual jalur 3x3 lama (<c>SetActive(false)</c>) dan membangun lantai, lakban 19 mm,
    ///   bantalan node 12 cm + tag RFID virtual, serta rak stasiun secara prosedural saat runtime.
    /// - Memisahkan <see cref="GroundTruthMap"/> (fisik dunia 3D yang dibaca sensor IR &amp; RFID) dan
    ///   <see cref="DiscoveredMap"/> (graph navigasi yang baru dipahami AGV pada <see cref="MapLoader"/>).
    /// </summary>
    public class AGVTerrainManager : MonoBehaviour
    {
        public static AGVTerrainManager Instance { get; private set; }
        private static bool _sceneHookRegistered = false;

        public static readonly string[] PRESET_IDS =
        {
            "default_3x3",
            "medan_baru_cabang",
            "medan_baru_loop"
        };

        public static readonly string[] PRESET_LABELS =
        {
            "Default 3×3 (9N)",
            "Cabang L (7N)",
            "Loop Industri (10N)"
        };

        [Header("Referensi Komponen Runtime")]
        public ArenaBuilder arenaBuilder;
        public MapLoader mapLoader;
        public DijkstraRouter router;
        public AGVStateMachine stateMachine;
        public AGVKinematics kinematics;
        public AGVSensors sensors;
        public AGVIrArray irArray;
        public ObstacleManager obstacleManager;

        [Header("Status Medan Aktif")]
        public string ActiveMapId = "default_3x3";
        public string ActiveMapName = "Arena Default 3×3";
        public int ActiveMapVersion = 1;
        public string StartNodeId = "A";
        public bool IsDefaultSceneVisualActive = true;
        public int SelectedPresetIndex = 0;

        public bool RequiresReview { get; private set; }
        public string LastRequestId;
        public void MarkReviewed(int version) { if (version > ActiveMapVersion) RequiresReview = false; }
        public MapContract GroundTruthMap { get; private set; }
        public MapContract DiscoveredMap { get; private set; }

        private bool _originalSceneCached = false;
        private readonly List<GameObject> _originalArenaObjects = new List<GameObject>();
        private readonly List<NodeMarker> _originalNodeMarkers = new List<NodeMarker>();
        private readonly List<EdgeMarker> _originalEdgeMarkers = new List<EdgeMarker>();

        private GameObject _runtimeTerrainRoot;
        private readonly List<NodeMarker> _runtimeNodeMarkers = new List<NodeMarker>();
        private readonly List<EdgeMarker> _runtimeEdgeMarkers = new List<EdgeMarker>();
        private readonly Dictionary<string, Renderer> _runtimeNodeDiscRenderers = new Dictionary<string, Renderer>();
        private readonly Dictionary<string, bool> _runtimeNodeIsStation = new Dictionary<string, bool>();

        private Material _matStationDisc;
        private Material _matTeeDisc;
        private Material _matCrossDisc;
        private Material _matUndiscoveredDisc;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void BootstrapRuntimeTerrainManager()
        {
            if (!_sceneHookRegistered)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                _sceneHookRegistered = true;
            }
            EnsureInstance();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            EnsureInstance();
        }

        public static AGVTerrainManager EnsureInstance()
        {
            if (Instance != null) return Instance;
            AGVTerrainManager existing = FindFirstObjectByType<AGVTerrainManager>();
            if (existing != null)
            {
                Instance = existing;
                return existing;
            }

            ArenaBuilder builder = FindFirstObjectByType<ArenaBuilder>();
            GameObject host = builder != null ? builder.gameObject : new GameObject("AGV_RuntimeTerrainHost");
            Instance = host.AddComponent<AGVTerrainManager>();
            return Instance;
        }

        private void Awake()
        {
            Instance = this;
            ResolveReferences();
            CacheOriginalSceneState();
            if (GroundTruthMap == null)
            {
                GroundTruthMap = mapLoader != null && mapLoader.loadedMap != null ? CloneMap(mapLoader.loadedMap) : BuildPresetMap("default_3x3", 1);
                DiscoveredMap = CloneMap(GroundTruthMap);
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        public void ResolveReferences()
        {
            if (arenaBuilder == null) arenaBuilder = FindFirstObjectByType<ArenaBuilder>();
            if (mapLoader == null) mapLoader = FindFirstObjectByType<MapLoader>();
            if (router == null) router = FindFirstObjectByType<DijkstraRouter>();
            if (stateMachine == null) stateMachine = FindFirstObjectByType<AGVStateMachine>();
            if (kinematics == null) kinematics = FindFirstObjectByType<AGVKinematics>();
            if (sensors == null) sensors = FindFirstObjectByType<AGVSensors>();
            if (irArray == null) irArray = FindFirstObjectByType<AGVIrArray>();
            if (obstacleManager == null) obstacleManager = FindFirstObjectByType<ObstacleManager>();
        }

        private void CacheOriginalSceneState()
        {
            if (_originalSceneCached) return;
            ResolveReferences();

            _originalArenaObjects.Clear();
            GameObject arenaGrid = GameObject.Find("Arena_Grid_3x3");
            if (arenaGrid != null)
            {
                for (int i = 0; i < arenaGrid.transform.childCount; i++)
                {
                    GameObject child = arenaGrid.transform.GetChild(i).gameObject;
                    if (child != null && child.activeSelf)
                    {
                        _originalArenaObjects.Add(child);
                    }
                }
            }

            GameObject envFactory = GameObject.Find("Env_Factory");
            if (envFactory != null && envFactory.activeSelf)
            {
                _originalArenaObjects.Add(envFactory);
            }

            _originalNodeMarkers.Clear();
            _originalEdgeMarkers.Clear();
            if (arenaBuilder != null)
            {
                if (arenaBuilder.nodeMarkers != null) _originalNodeMarkers.AddRange(arenaBuilder.nodeMarkers);
                if (arenaBuilder.edgeMarkers != null) _originalEdgeMarkers.AddRange(arenaBuilder.edgeMarkers);
            }

            _originalSceneCached = true;
        }

        public string CycleNextPreset(bool applyImmediately = true)
        {
            SelectedPresetIndex = (SelectedPresetIndex + 1) % PRESET_IDS.Length;
            string nextId = PRESET_IDS[SelectedPresetIndex];
            if (applyImmediately)
            {
                bool unexplored = !string.Equals(nextId, "default_3x3", StringComparison.OrdinalIgnoreCase);
                ApplyTerrainPreset(nextId, unexplored: unexplored);
            }
            return nextId;
        }

        public void ApplyTerrainPreset(string presetId, bool unexplored = true, int mapVersionOverride = -1)
        {
            ResolveReferences();
            CacheOriginalSceneState();

            string normId = string.IsNullOrEmpty(presetId) ? "default_3x3" : presetId.Trim();
            for (int i = 0; i < PRESET_IDS.Length; i++)
            {
                if (string.Equals(PRESET_IDS[i], normId, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedPresetIndex = i;
                    normId = PRESET_IDS[i];
                    break;
                }
            }

            int nextVer = mapVersionOverride > 0
                ? mapVersionOverride
                : Mathf.Max(1, (stateMachine != null ? stateMachine.activeMapVersion : ActiveMapVersion) + (normId == ActiveMapId ? 0 : 1));

            MapContract gt = BuildPresetMap(normId, nextVer);
            string startNode = GetDefaultStartNode(normId, gt);
            MapContract disc;
            if (!unexplored)
            {
                disc = CloneMap(gt);
                disc.explored = true;
            }
            else
            {
                disc = BuildInitialDiscoveredGraph(gt, startNode, nextVer);
            }

            ApplyTerrainInternal(normId, gt.name, nextVer, startNode, !unexplored, gt, disc);
        }

        public void ApplyRemoteTerrain(
            string mapId,
            string mapName,
            int mapVersion,
            string startNodeId,
            bool explored,
            MapContract groundTruth,
            MapContract discovered)
        {
            ResolveReferences();
            CacheOriginalSceneState();

            if (groundTruth == null || groundTruth.nodes == null || groundTruth.nodes.Count == 0)
            {
                groundTruth = BuildPresetMap(mapId, mapVersion > 0 ? mapVersion : 1);
            }
            groundTruth.NormalizeV2();
            groundTruth.map_id = string.IsNullOrEmpty(mapId) ? "default_3x3" : mapId;
            groundTruth.name = string.IsNullOrEmpty(mapName) ? groundTruth.map_id : mapName;
            groundTruth.map_version = mapVersion > 0 ? mapVersion : 1;

            string startNode = !string.IsNullOrEmpty(startNodeId)
                ? startNodeId
                : GetDefaultStartNode(groundTruth.map_id, groundTruth);

            MapContract disc;
            if (discovered != null && discovered.nodes != null && discovered.nodes.Count > 0)
            {
                disc = CloneMap(discovered);
                disc.NormalizeV2();
                disc.map_id = groundTruth.map_id;
                disc.name = groundTruth.name;
                disc.map_version = groundTruth.map_version;
                disc.explored = explored;
            }
            else if (explored)
            {
                disc = CloneMap(groundTruth);
                disc.explored = true;
            }
            else
            {
                disc = BuildInitialDiscoveredGraph(groundTruth, startNode, groundTruth.map_version);
            }

            for (int i = 0; i < PRESET_IDS.Length; i++)
            {
                if (string.Equals(PRESET_IDS[i], groundTruth.map_id, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedPresetIndex = i;
                    break;
                }
            }

            ApplyTerrainInternal(groundTruth.map_id, groundTruth.name, groundTruth.map_version, startNode, explored, groundTruth, disc);
        }

        private void ApplyTerrainInternal(
            string mapId,
            string mapName,
            int mapVersion,
            string startNodeId,
            bool explored,
            MapContract groundTruth,
            MapContract discovered)
        {
            if (stateMachine == null || kinematics == null || stateMachine.activeMission != null ||
                stateMachine.semiAutoQueue.Count > 0 || stateMachine.activeAlarms.Exists(a => a != "POSE_UNKNOWN" && a != "MAP_MISMATCH") ||
                kinematics.isEStopLatched || (sensors != null && sensors.isPayloadPresent) ||
                (stateMachine.currentState != AGVState.IDLE && stateMachine.currentState != AGVState.POSE_UNKNOWN && stateMachine.currentState != AGVState.BOOT))
                throw new InvalidOperationException("Ganti medan memerlukan robot diam, tanpa misi, alarm atau muatan.");
            RequiresReview = true;
            ActiveMapId = mapId;
            ActiveMapName = mapName;
            ActiveMapVersion = mapVersion;
            StartNodeId = startNodeId;
            GroundTruthMap = groundTruth;
            DiscoveredMap = discovered;

            bool useOriginal3x3Visuals = string.Equals(mapId, "default_3x3", StringComparison.OrdinalIgnoreCase);
            if (useOriginal3x3Visuals)
            {
                ClearRuntimeTerrainVisuals();
                SetOriginalSceneObjectsActive(true);
                IsDefaultSceneVisualActive = true;
                arenaBuilder?.RefreshMarkersLookup(_originalNodeMarkers, _originalEdgeMarkers);
            }
            else
            {
                SetOriginalSceneObjectsActive(false);
                IsDefaultSceneVisualActive = false;
                BuildRuntimeTerrainVisuals(groundTruth, discovered);
                arenaBuilder?.RefreshMarkersLookup(_runtimeNodeMarkers, _runtimeEdgeMarkers);
            }

            // Definisi dunia hanya untuk konstruksi/sensor. Eksplorer mengosongkan pengetahuan saat mulai.
            DiscoveredMap = CloneMap(groundTruth);
            mapLoader.SetActiveGraph(DiscoveredMap);
            mapLoader.GetComponent<PhysicalArenaMap>().SetWorld(groundTruth);
            router?.ClearAllBlockedEdges();
            kinematics.StopMotion(true);
            float initialHeadingDeg = FindFirstOutgoingHeading(groundTruth, startNodeId);
            kinematics.SnapToNode(startNodeId, initialHeadingDeg);
            sensors?.ScanRfidNode();
            stateMachine.activeMapVersion = mapVersion;
            stateMachine.currentNode = startNodeId;
            stateMachine.poseValid = false;
            stateMachine.EnterState(AGVState.POSE_UNKNOWN, AGVSubstate.NONE);
            stateMachine.RefreshReadiness();

            ComputeMapBoundsCm(groundTruth, out float minX, out float maxX, out float minY, out float maxY);
            AGVCameraController.Instance?.ApplyTerrainBounds(minX, maxX, minY, maxY, useOriginal3x3Visuals);
        }

        public void ResetDiscoveredToStartNode()
        {
            if (GroundTruthMap == null) return;
            DiscoveredMap = BuildInitialDiscoveredGraph(GroundTruthMap, StartNodeId, ActiveMapVersion);
            if (irArray != null)
            {
                mapLoader.GetComponent<PhysicalArenaMap>().SetWorld(GroundTruthMap);
            }
            mapLoader?.SetActiveGraph(DiscoveredMap);
            router?.ClearAllBlockedEdges();

            // Perbarui warna visual piringan pada medan runtime
            foreach (var kv in _runtimeNodeDiscRenderers)
            {
                if (kv.Value == null) continue;
                bool isStart = string.Equals(kv.Key, StartNodeId, StringComparison.OrdinalIgnoreCase);
                kv.Value.sharedMaterial = isStart
                    ? (_runtimeNodeIsStation.TryGetValue(kv.Key, out bool st) && st ? _matStationDisc : _matTeeDisc)
                    : _matUndiscoveredDisc;
            }
        }

        public void MarkNodeVisualDiscovered(string nodeId, string nodeType = null)
        {
            if (string.IsNullOrEmpty(nodeId)) return;
            if (_runtimeNodeDiscRenderers.TryGetValue(nodeId, out Renderer rend) && rend != null)
            {
                bool isStation = (_runtimeNodeIsStation.TryGetValue(nodeId, out bool st) && st) ||
                                 string.Equals(nodeType, "station", StringComparison.OrdinalIgnoreCase);
                if (isStation && _matStationDisc != null) rend.sharedMaterial = _matStationDisc;
                else if (string.Equals(nodeType, "cross", StringComparison.OrdinalIgnoreCase) && _matCrossDisc != null) rend.sharedMaterial = _matCrossDisc;
                else if (_matTeeDisc != null) rend.sharedMaterial = _matTeeDisc;
            }
        }

        private void SetOriginalSceneObjectsActive(bool active)
        {
            foreach (GameObject go in _originalArenaObjects)
            {
                if (go != null)
                {
                    go.SetActive(active);
                }
            }
        }

        private void ClearRuntimeTerrainVisuals()
        {
            _runtimeNodeMarkers.Clear();
            _runtimeEdgeMarkers.Clear();
            _runtimeNodeDiscRenderers.Clear();
            _runtimeNodeIsStation.Clear();
            if (_runtimeTerrainRoot != null)
            {
                _runtimeTerrainRoot.SetActive(false);
                Destroy(_runtimeTerrainRoot);
                _runtimeTerrainRoot = null;
            }
        }

        private void EnsureDiscMaterials()
        {
            if (_matStationDisc == null) _matStationDisc = ArenaBuilder.CreateMatteMaterial("Mat_RT_Station_Blue", new Color(0.10f, 0.42f, 0.78f), 0.28f);
            if (_matTeeDisc == null) _matTeeDisc = ArenaBuilder.CreateMatteMaterial("Mat_RT_Node_Emerald", new Color(0.08f, 0.62f, 0.44f), 0.24f);
            if (_matCrossDisc == null) _matCrossDisc = ArenaBuilder.CreateMatteMaterial("Mat_RT_Cross_Coral", new Color(0.84f, 0.34f, 0.18f), 0.25f);
            if (_matUndiscoveredDisc == null) _matUndiscoveredDisc = ArenaBuilder.CreateMatteMaterial("Mat_RT_Undiscovered", new Color(0.32f, 0.38f, 0.46f), 0.16f);
        }

        private void BuildRuntimeTerrainVisuals(MapContract gtMap, MapContract discMap)
        {
            ClearRuntimeTerrainVisuals();
            EnsureDiscMaterials();

            _runtimeTerrainRoot = new GameObject($"RuntimeTerrain_{gtMap.map_id}");
            _runtimeTerrainRoot.transform.SetParent(transform, false);

            ComputeMapBoundsCm(gtMap, out float minXCm, out float maxXCm, out float minYCm, out float maxYCm);
            float marginCm = 40f;
            float floorMinXM = (minXCm - marginCm) * 0.01f;
            float floorMaxXM = (maxXCm + marginCm) * 0.01f;
            float floorMinZM = (minYCm - marginCm) * 0.01f;
            float floorMaxZM = (maxYCm + marginCm) * 0.01f;

            float floorSizeXM = Mathf.Max(2.80f, floorMaxXM - floorMinXM);
            float floorSizeZM = Mathf.Max(2.80f, floorMaxZM - floorMinZM);
            float centerXM = (floorMinXM + floorMaxXM) * 0.5f;
            float centerZM = (floorMinZM + floorMaxZM) * 0.5f;

            // 1. Lantai utama doff terang + sub-lantai pabrik
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "RuntimeArenaFloor";
            floor.transform.SetParent(_runtimeTerrainRoot.transform, false);
            floor.transform.position = new Vector3(centerXM, -ArenaBuilder.FLOOR_THICKNESS_M * 0.5f, centerZM);
            floor.transform.localScale = new Vector3(floorSizeXM, ArenaBuilder.FLOOR_THICKNESS_M, floorSizeZM);
            floor.GetComponent<Renderer>().sharedMaterial = ArenaBuilder.CreateMatteMaterial("Mat_RT_Floor", new Color(0.93f, 0.945f, 0.96f), 0.08f);

            GameObject subFloor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            subFloor.name = "RuntimeSubFloor";
            subFloor.transform.SetParent(_runtimeTerrainRoot.transform, false);
            subFloor.transform.position = new Vector3(centerXM, -ArenaBuilder.FLOOR_THICKNESS_M * 1.6f, centerZM);
            subFloor.transform.localScale = new Vector3(floorSizeXM + 0.90f, ArenaBuilder.FLOOR_THICKNESS_M, floorSizeZM + 0.90f);
            subFloor.GetComponent<Renderer>().sharedMaterial = ArenaBuilder.CreateMatteMaterial("Mat_RT_SubFloor", new Color(0.80f, 0.83f, 0.87f), 0.05f);

            // 2. Garis batas margin aman 40 cm
            Material guideMat = ArenaBuilder.CreateMatteMaterial("Mat_RT_Margin", new Color(0.74f, 0.79f, 0.85f), 0.1f);
            float spanXM = Mathf.Max(0.2f, (maxXCm - minXCm) * 0.01f);
            float spanZM = Mathf.Max(0.2f, (maxYCm - minYCm) * 0.01f);
            float minTrackXM = minXCm * 0.01f;
            float maxTrackXM = maxXCm * 0.01f;
            float minTrackZM = minYCm * 0.01f;
            float maxTrackZM = maxYCm * 0.01f;
            CreateStrip(_runtimeTerrainRoot.transform, "Border_South", new Vector3(centerXM, 0.0005f, minTrackZM), new Vector3(spanXM, 0.001f, 0.004f), guideMat);
            CreateStrip(_runtimeTerrainRoot.transform, "Border_North", new Vector3(centerXM, 0.0005f, maxTrackZM), new Vector3(spanXM, 0.001f, 0.004f), guideMat);
            CreateStrip(_runtimeTerrainRoot.transform, "Border_West", new Vector3(minTrackXM, 0.0005f, centerZM), new Vector3(0.004f, 0.001f, spanZM), guideMat);
            CreateStrip(_runtimeTerrainRoot.transform, "Border_East", new Vector3(maxTrackXM, 0.0005f, centerZM), new Vector3(0.004f, 0.001f, spanZM), guideMat);

            // 3. Lintasan lakban hitam 19 mm (Ground Truth)
            var edgesRoot = new GameObject("RuntimeEdges_TapeLines").transform;
            edgesRoot.SetParent(_runtimeTerrainRoot.transform, false);
            Material tapeMat = ArenaBuilder.CreateMatteMaterial("Mat_RT_BlackTape_19mm", new Color(0.10f, 0.11f, 0.13f), 0.15f);

            var nodesLookup = new Dictionary<string, MapNodeData>();
            foreach (MapNodeData n in gtMap.nodes)
            {
                if (n != null && !string.IsNullOrEmpty(n.id)) nodesLookup[n.id] = n;
            }

            var discoveredNodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (discMap != null && discMap.nodes != null)
            {
                foreach (MapNodeData dn in discMap.nodes)
                {
                    if (dn != null && !string.IsNullOrEmpty(dn.id)) discoveredNodeIds.Add(dn.id);
                }
            }

            foreach (MapEdgeData edge in gtMap.edges)
            {
                if (edge == null) continue;
                edge.SyncV2Fields();
                if (!nodesLookup.TryGetValue(edge.a, out MapNodeData na) || !nodesLookup.TryGetValue(edge.b, out MapNodeData nb))
                {
                    continue;
                }

                Vector3 worldA = MapLoader.ArenaCmToWorld(na.x, na.y, ArenaBuilder.TAPE_HEIGHT_M * 0.5f);
                Vector3 worldB = MapLoader.ArenaCmToWorld(nb.x, nb.y, ArenaBuilder.TAPE_HEIGHT_M * 0.5f);
                Vector3 mid = (worldA + worldB) * 0.5f;
                Vector3 delta = worldB - worldA;
                float lengthM = delta.magnitude;

                GameObject edgeGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                edgeGo.name = $"Edge_{edge.id}";
                edgeGo.transform.SetParent(edgesRoot, false);
                edgeGo.transform.position = mid;
                if (delta.sqrMagnitude > 0.0001f)
                {
                    edgeGo.transform.rotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
                }
                edgeGo.transform.localScale = new Vector3(ArenaBuilder.TAPE_WIDTH_M, ArenaBuilder.TAPE_HEIGHT_M, lengthM + ArenaBuilder.TAPE_WIDTH_M);
                Collider col = edgeGo.GetComponent<Collider>();
                if (col != null) Destroy(col);

                Renderer rend = edgeGo.GetComponent<Renderer>();
                rend.sharedMaterial = tapeMat;

                EdgeMarker marker = edgeGo.AddComponent<EdgeMarker>();
                marker.edgeId = edge.id;
                marker.nodeA = edge.a;
                marker.nodeB = edge.b;
                marker.lengthCm = edge.length_cm;
                marker.headingDeg = edge.heading_deg;
                marker.startWorld = worldA;
                marker.endWorld = worldB;
                marker.centerWorld = mid;
                marker.tapeRenderer = rend;
                _runtimeEdgeMarkers.Add(marker);
            }

            // 4. Bantalan RFID Node, palang garis 12 cm, dan label 3D
            var nodesRoot = new GameObject("RuntimeNodes_Markers").transform;
            nodesRoot.SetParent(_runtimeTerrainRoot.transform, false);
            Material rfidMat = ArenaBuilder.CreateMatteMaterial("Mat_RT_RFID", new Color(0.95f, 0.78f, 0.22f), 0.35f);
            Material crossBarMat = ArenaBuilder.CreateMatteMaterial("Mat_RT_CrossBar", new Color(0.10f, 0.11f, 0.13f), 0.15f);

            foreach (MapNodeData n in gtMap.nodes)
            {
                if (n == null) continue;
                n.SyncV2Fields();
                Vector3 nodeWorld = MapLoader.ArenaCmToWorld(n.x, n.y, 0f);
                var nodeRoot = new GameObject($"Node_{n.id}").transform;
                nodeRoot.SetParent(nodesRoot, false);
                nodeRoot.position = nodeWorld;

                GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                disc.name = "VisualDisc";
                disc.transform.SetParent(nodeRoot, false);
                disc.transform.localPosition = new Vector3(0f, 0.0025f, 0f);
                disc.transform.localScale = new Vector3(ArenaBuilder.NODE_RADIUS_M * 2f, 0.0025f, ArenaBuilder.NODE_RADIUS_M * 2f);
                Collider discCol = disc.GetComponent<Collider>();
                if (discCol != null) Destroy(discCol);

                bool isStation = n.IsStation || (!string.IsNullOrEmpty(n.role) && n.role != "junction");
                bool isKnown = discoveredNodeIds.Contains(n.id);
                Renderer discRend = disc.GetComponent<Renderer>();
                discRend.sharedMaterial = isKnown
                    ? (isStation ? _matStationDisc : (n.type == "cross" ? _matCrossDisc : _matTeeDisc))
                    : _matUndiscoveredDisc;
                _runtimeNodeDiscRenderers[n.id] = discRend;
                _runtimeNodeIsStation[n.id] = isStation;

                CreateStrip(nodeRoot, "CrossLine_X", new Vector3(0f, 0.0022f, 0f), new Vector3(0.08f, 0.0015f, ArenaBuilder.TAPE_WIDTH_M), crossBarMat);
                CreateStrip(nodeRoot, "CrossLine_Z", new Vector3(0f, 0.0022f, 0f), new Vector3(ArenaBuilder.TAPE_WIDTH_M, 0.0015f, 0.08f), crossBarMat);

                GameObject rfidChip = GameObject.CreatePrimitive(PrimitiveType.Cube);
                rfidChip.name = $"RFID_{n.rfid_uid}";
                rfidChip.transform.SetParent(nodeRoot, false);
                rfidChip.transform.localPosition = new Vector3(0f, 0.0055f, 0f);
                rfidChip.transform.localScale = new Vector3(0.028f, 0.001f, 0.028f);
                Collider rfidCol = rfidChip.GetComponent<Collider>();
                if (rfidCol != null) Destroy(rfidCol);
                rfidChip.GetComponent<Renderer>().sharedMaterial = rfidMat;

                var labelGo = new GameObject($"Label_{n.id}");
                labelGo.transform.SetParent(nodeRoot, false);
                labelGo.transform.localPosition = new Vector3(0f, 0.025f, -0.09f);
                labelGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                TextMesh tm = labelGo.AddComponent<TextMesh>();
                string roleTag = !string.IsNullOrEmpty(n.role) ? $" ({n.role})" : $" ({n.type})";
                tm.text = $"{n.id}{roleTag}\nRFID:{n.rfid_uid}";
                tm.characterSize = 0.018f;
                tm.fontSize = 42;
                tm.anchor = TextAnchor.UpperCenter;
                tm.alignment = TextAlignment.Center;
                tm.color = new Color(0.12f, 0.16f, 0.22f);

                NodeMarker nm = nodeRoot.gameObject.AddComponent<NodeMarker>();
                nm.nodeId = n.id;
                nm.nodeType = isStation ? "station" : n.type;
                nm.role = n.role;
                nm.rfidUid = n.rfid_uid;
                nm.arenaPositionCm = new Vector2(n.x, n.y);
                nm.worldPosition = nodeWorld;
                _runtimeNodeMarkers.Add(nm);
            }

            // 5. Rak stasiun 3D di luar margin aman (tanpa menghalangi jalur)
            BuildRuntimeStationRacks(_runtimeTerrainRoot.transform, gtMap, floorMinXM, floorMaxXM, floorMinZM, floorMaxZM);
        }

        private void BuildRuntimeStationRacks(Transform parent, MapContract map, float floorMinXM, float floorMaxXM, float floorMinZM, float floorMaxZM)
        {
            var racksRoot = new GameObject("RuntimeStations_Racks").transform;
            racksRoot.SetParent(parent, false);

            Material frameMat = ArenaBuilder.CreateMatteMaterial("Mat_RT_RackFrame", new Color(0.50f, 0.32f, 0.10f), 0.2f);
            Material shelfMat = ArenaBuilder.CreateMatteMaterial("Mat_RT_RackShelf", new Color(0.86f, 0.72f, 0.45f), 0.15f);
            Material boxRaw = ArenaBuilder.CreateMatteMaterial("Mat_RT_BoxRaw", new Color(0.20f, 0.50f, 0.80f), 0.2f);
            Material boxProc = ArenaBuilder.CreateMatteMaterial("Mat_RT_BoxProc", new Color(0.90f, 0.56f, 0.15f), 0.2f);
            Material boxDone = ArenaBuilder.CreateMatteMaterial("Mat_RT_BoxDone", new Color(0.16f, 0.64f, 0.38f), 0.2f);

            float midZM = (floorMinZM + floorMaxZM) * 0.5f;
            float midXM = (floorMinXM + floorMaxXM) * 0.5f;

            foreach (MapNodeData n in map.nodes)
            {
                if (n == null) continue;
                bool isStation = n.IsStation || (!string.IsNullOrEmpty(n.role) && n.role != "junction");
                if (!isStation) continue;

                float nx = n.x * 0.01f;
                float nz = n.y * 0.01f;
                // Pilih sisi tepi terdekat dari batas lantai agar rak selalu berada di luar arena (> 55 cm dari node)
                float distSouth = Mathf.Abs(nz - floorMinZM);
                float distNorth = Mathf.Abs(floorMaxZM - nz);
                float distWest = Mathf.Abs(nx - floorMinXM);
                float distEast = Mathf.Abs(floorMaxXM - nx);
                float minDist = Mathf.Min(Mathf.Min(distSouth, distNorth), Mathf.Min(distWest, distEast));

                Vector3 rackPos;
                Quaternion rackRot = Quaternion.identity;
                if (Mathf.Approximately(minDist, distSouth))
                {
                    rackPos = new Vector3(nx, 0f, floorMinZM - 0.18f);
                }
                else if (Mathf.Approximately(minDist, distNorth))
                {
                    rackPos = new Vector3(nx, 0f, floorMaxZM + 0.18f);
                }
                else if (Mathf.Approximately(minDist, distWest))
                {
                    rackPos = new Vector3(floorMinXM - 0.18f, 0f, nz);
                    rackRot = Quaternion.Euler(0f, 90f, 0f);
                }
                else
                {
                    rackPos = new Vector3(floorMaxXM + 0.18f, 0f, nz);
                    rackRot = Quaternion.Euler(0f, 90f, 0f);
                }

                var rack = new GameObject($"StationRack_{n.id}").transform;
                rack.SetParent(racksRoot, false);
                rack.position = rackPos;
                rack.rotation = rackRot;

                CreateStrip(rack, "Shelf_1", new Vector3(0f, 0.08f, 0f), new Vector3(0.42f, 0.015f, 0.22f), shelfMat);
                CreateStrip(rack, "Shelf_2", new Vector3(0f, 0.22f, 0f), new Vector3(0.42f, 0.015f, 0.22f), shelfMat);
                CreateStrip(rack, "Post_FL", new Vector3(-0.19f, 0.16f, -0.09f), new Vector3(0.022f, 0.32f, 0.022f), frameMat);
                CreateStrip(rack, "Post_FR", new Vector3(0.19f, 0.16f, -0.09f), new Vector3(0.022f, 0.32f, 0.022f), frameMat);
                CreateStrip(rack, "Post_BL", new Vector3(-0.19f, 0.16f, 0.09f), new Vector3(0.022f, 0.32f, 0.022f), frameMat);
                CreateStrip(rack, "Post_BR", new Vector3(0.19f, 0.16f, 0.09f), new Vector3(0.022f, 0.32f, 0.022f), frameMat);

                string rLower = (n.role ?? "").ToLowerInvariant();
                Material cMat = rLower == "gudang_bahan" ? boxRaw : (rLower == "gudang_jadi" ? boxDone : boxProc);
                CreateStrip(rack, "Cargo_1", new Vector3(-0.09f, 0.135f, 0f), new Vector3(0.11f, 0.09f, 0.12f), cMat);
                CreateStrip(rack, "Cargo_2", new Vector3(0.09f, 0.135f, 0f), new Vector3(0.11f, 0.09f, 0.12f), cMat);

                var signGo = new GameObject($"Sign_{n.id}");
                signGo.transform.SetParent(rack, false);
                signGo.transform.localPosition = new Vector3(0f, 0.40f, 0f);
                signGo.transform.rotation = Quaternion.identity;
                TextMesh signTm = signGo.AddComponent<TextMesh>();
                signTm.text = $"STASIUN {n.id}\n{FormatRoleLabel(n.role)}";
                signTm.characterSize = 0.021f;
                signTm.fontSize = 42;
                signTm.anchor = TextAnchor.MiddleCenter;
                signTm.alignment = TextAlignment.Center;
                signTm.color = new Color(0.12f, 0.18f, 0.28f);
            }
        }

        private static string FormatRoleLabel(string role)
        {
            if (string.IsNullOrEmpty(role)) return "Stasiun Produksi";
            switch (role.ToLowerInvariant())
            {
                case "gudang_bahan": return "Gudang Bahan Baku";
                case "proses_1": return "Stasiun Proses 1";
                case "proses_2": return "Stasiun Proses 2";
                case "proses_3": return "Stasiun Proses 3";
                case "gudang_jadi": return "Gudang Barang Jadi";
                default: return role;
            }
        }

        private static GameObject CreateStrip(Transform parent, string name, Vector3 localPos, Vector3 scale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        private static void ComputeMapBoundsCm(MapContract map, out float minX, out float maxX, out float minY, out float maxY)
        {
            minX = 40f;
            maxX = 240f;
            minY = 40f;
            maxY = 240f;
            if (map == null || map.nodes == null || map.nodes.Count == 0) return;

            minX = float.MaxValue;
            maxX = float.MinValue;
            minY = float.MaxValue;
            maxY = float.MinValue;
            foreach (MapNodeData n in map.nodes)
            {
                if (n == null) continue;
                if (n.x < minX) minX = n.x;
                if (n.x > maxX) maxX = n.x;
                if (n.y < minY) minY = n.y;
                if (n.y > maxY) maxY = n.y;
            }
        }

        private static float FindFirstOutgoingHeading(MapContract map, string nodeId)
        {
            if (map == null || map.nodes == null || map.edges == null) return 0f;
            MapNodeData start = null;
            foreach (var n in map.nodes)
            {
                if (n != null && n.id == nodeId) { start = n; break; }
            }
            if (start == null) return 0f;

            foreach (var e in map.edges)
            {
                if (e == null) continue;
                e.SyncV2Fields();
                string otherId = e.a == nodeId ? e.b : (e.b == nodeId ? e.a : null);
                if (string.IsNullOrEmpty(otherId)) continue;
                foreach (var nb in map.nodes)
                {
                    if (nb != null && nb.id == otherId)
                    {
                        return Mathf.Atan2(nb.y - start.y, nb.x - start.x) * Mathf.Rad2Deg;
                    }
                }
            }
            return 0f;
        }

        private static string GetDefaultStartNode(string presetId, MapContract map)
        {
            if (string.Equals(presetId, "medan_baru_cabang", StringComparison.OrdinalIgnoreCase)) return "N1";
            if (string.Equals(presetId, "medan_baru_loop", StringComparison.OrdinalIgnoreCase)) return "M1";
            if (map != null && map.nodes != null)
            {
                foreach (var n in map.nodes)
                {
                    if (n != null && string.Equals(n.role, "gudang_bahan", StringComparison.OrdinalIgnoreCase))
                        return n.id;
                }
                if (map.nodes.Count > 0 && map.nodes[0] != null) return map.nodes[0].id;
            }
            return "A";
        }

        private static MapContract BuildInitialDiscoveredGraph(MapContract gt, string startNodeId, int mapVer)
        {
            MapNodeData startNode = null;
            if (gt != null && gt.nodes != null)
            {
                foreach (var n in gt.nodes)
                {
                    if (n != null && string.Equals(n.id, startNodeId, StringComparison.OrdinalIgnoreCase))
                    {
                        startNode = n.Clone();
                        break;
                    }
                }
                if (startNode == null && gt.nodes.Count > 0 && gt.nodes[0] != null)
                {
                    startNode = gt.nodes[0].Clone();
                }
            }

            var disc = new MapContract
            {
                map_id = gt != null ? gt.map_id : "custom",
                name = gt != null ? gt.name : "Medan Baru",
                map_version = mapVer,
                explored = false,
                units = "cm",
                origin = "kiri-bawah",
                nodes = new List<MapNodeData>(),
                edges = new List<MapEdgeData>()
            };
            if (startNode != null) disc.nodes.Add(startNode);
            return disc;
        }

        public static MapContract CloneMap(MapContract src)
        {
            if (src == null) return BuildDefaultMapFallback(1);
            var copy = new MapContract
            {
                map_id = src.map_id,
                name = src.name,
                map_version = src.map_version,
                explored = src.explored,
                units = src.units,
                origin = src.origin,
                nodes = new List<MapNodeData>(),
                edges = new List<MapEdgeData>()
            };
            if (src.nodes != null)
            {
                foreach (var n in src.nodes)
                {
                    if (n != null) copy.nodes.Add(n.Clone());
                }
            }
            if (src.edges != null)
            {
                foreach (var e in src.edges)
                {
                    if (e != null) copy.edges.Add(e.Clone());
                }
            }
            return copy;
        }

        public static MapContract BuildPresetMap(string presetId, int mapVersion = 1)
        {
            if (string.Equals(presetId, "medan_baru_cabang", StringComparison.OrdinalIgnoreCase))
            {
                var m = new MapContract
                {
                    map_id = "medan_baru_cabang",
                    name = "Medan Baru: Jalur Cabang",
                    map_version = mapVersion,
                    explored = false,
                    nodes = new List<MapNodeData>
                    {
                        MakeNode("N1", 40, 40, "station", "gudang_bahan", "04B20001"),
                        MakeNode("N2", 140, 40, "tee", null, "04B20002"),
                        MakeNode("N3", 240, 40, "station", "proses_1", "04B20003"),
                        MakeNode("N4", 140, 140, "tee", null, "04B20004"),
                        MakeNode("N5", 40, 140, "station", "proses_2", "04B20005"),
                        MakeNode("N6", 140, 240, "tee", null, "04B20006"),
                        MakeNode("N7", 240, 240, "station", "gudang_jadi", "04B20007")
                    },
                    edges = new List<MapEdgeData>
                    {
                        MakeEdge("N1", "N2", 100f, 0f),
                        MakeEdge("N2", "N3", 100f, 0f),
                        MakeEdge("N2", "N4", 100f, 90f),
                        MakeEdge("N4", "N5", 100f, 180f),
                        MakeEdge("N4", "N6", 100f, 90f),
                        MakeEdge("N6", "N7", 100f, 0f)
                    }
                };
                m.NormalizeV2();
                return m;
            }

            if (string.Equals(presetId, "medan_baru_loop", StringComparison.OrdinalIgnoreCase))
            {
                var m = new MapContract
                {
                    map_id = "medan_baru_loop",
                    name = "Medan Baru: Loop Industri",
                    map_version = mapVersion,
                    explored = false,
                    nodes = new List<MapNodeData>
                    {
                        MakeNode("M1", 40, 40, "station", "gudang_bahan", "04C30001"),
                        MakeNode("M2", 140, 40, "tee", null, "04C30002"),
                        MakeNode("M3", 240, 40, "station", "proses_1", "04C30003"),
                        MakeNode("M4", 340, 40, "tee", null, "04C30004"),
                        MakeNode("M5", 40, 140, "tee", null, "04C30005"),
                        MakeNode("M6", 140, 140, "cross", null, "04C30006"),
                        MakeNode("M7", 240, 140, "cross", null, "04C30007"),
                        MakeNode("M8", 340, 140, "station", "proses_2", "04C30008"),
                        MakeNode("M9", 140, 240, "tee", null, "04C30009"),
                        MakeNode("M10", 240, 240, "station", "gudang_jadi", "04C30010")
                    },
                    edges = new List<MapEdgeData>
                    {
                        MakeEdge("M1", "M2", 100f, 0f),
                        MakeEdge("M2", "M3", 100f, 0f),
                        MakeEdge("M3", "M4", 100f, 0f),
                        MakeEdge("M1", "M5", 100f, 90f),
                        MakeEdge("M2", "M6", 100f, 90f),
                        MakeEdge("M3", "M7", 100f, 90f),
                        MakeEdge("M4", "M8", 100f, 90f),
                        MakeEdge("M5", "M6", 100f, 0f),
                        MakeEdge("M6", "M7", 100f, 0f),
                        MakeEdge("M7", "M8", 100f, 0f),
                        MakeEdge("M6", "M9", 100f, 90f),
                        MakeEdge("M10", "M7", 100f, -90f),
                        MakeEdge("M10", "M9", 100f, 180f)
                    }
                };
                m.NormalizeV2();
                return m;
            }

            return BuildDefaultMapFallback(mapVersion);
        }

        private static MapContract BuildDefaultMapFallback(int mapVer)
        {
            MapContract def = MapLoader.BuildDefaultMapV1();
            def.map_id = "default_3x3";
            def.name = "Arena Default 3×3";
            def.map_version = mapVer;
            def.explored = true;
            def.NormalizeV2();
            return def;
        }

        private static MapNodeData MakeNode(string id, float xCm, float yCm, string type, string role, string rfid)
        {
            return new MapNodeData
            {
                id = id,
                x = xCm,
                y = yCm,
                x_cm = xCm,
                y_cm = yCm,
                type = type,
                role = role,
                station_role = string.IsNullOrEmpty(role) ? "junction" : role,
                rfid_uid = rfid
            };
        }

        private static MapEdgeData MakeEdge(string u, string v, float lenCm, float headingDeg)
        {
            string a = string.CompareOrdinal(u, v) <= 0 ? u : v;
            string b = string.CompareOrdinal(u, v) <= 0 ? v : u;
            return new MapEdgeData
            {
                id = $"{a}-{b}",
                a = a,
                b = b,
                from = a,
                to = b,
                length_cm = lenCm,
                heading_deg = headingDeg
            };
        }
    }
}
