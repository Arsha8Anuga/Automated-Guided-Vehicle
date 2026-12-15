using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AGV.Core
{
    /// <summary>
    /// Memuat kontrak peta 9 node (A-I) dan 12 edge dari `StreamingAssets/contracts/maps/map_v1.json`
    /// serta menyediakan konversi koordinat arena (x_cm, y_cm) <-> koordinat 3D Unity (X, 0, Z) dalam meter
    /// sesuai IF-23 (1 unit Unity = 1 meter; Node A = (0.40, 0, 0.40), Node I = (2.40, 0, 2.40)).
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(AGV.Environment.PhysicalArenaMap))]
    public class MapLoader : MonoBehaviour
    {
        public const float CM_TO_M = 0.01f;
        public const float M_TO_CM = 100.0f;
        public const float ARENA_WIDTH_M = 2.80f;
        public const float ARENA_LENGTH_M = 2.80f;
        public const float SAFETY_MARGIN_M = 0.40f;

        [Header("Path Kontrak di dalam StreamingAssets")]
        public string relativeMapPath = "contracts/maps/map_v1.json";
        public string relativeEnumsPath = "contracts/enums/enums.json";
        public string relativeParamsPath = "contracts/params/default_params.json";

        [Header("Data Kontrak Termuat")]
        public MapContract loadedMap;
        public EnumsContract loadedEnums;
        public DefaultParamsContract loadedDefaultParams;
        public AGVRuntimeParams runtimeParams = new AGVRuntimeParams();
        public AGVRuntimeParams RuntimeParams => runtimeParams;

        private readonly Dictionary<string, MapNodeData> _nodesById = new Dictionary<string, MapNodeData>();
        private readonly Dictionary<string, MapEdgeData> _edgesById = new Dictionary<string, MapEdgeData>();

        public IReadOnlyDictionary<string, MapNodeData> NodesById => _nodesById;
        public IReadOnlyDictionary<string, MapEdgeData> EdgesById => _edgesById;

        private void Awake()
        {
            if (Application.isPlaying && GetComponent<AGV.Environment.PhysicalArenaMap>() == null)
                gameObject.AddComponent<AGV.Environment.PhysicalArenaMap>();
            LoadAllContracts();
        }

        private void OnEnable()
        {
            if (loadedMap == null || loadedMap.nodes == null || loadedMap.nodes.Count == 0)
            {
                LoadAllContracts();
            }
        }

        /// <summary>
        /// Memuat seluruh file kontrak dari `StreamingAssets/contracts/` (dengan fallback ke `../contracts/`
        /// pada monorepo maupun fallback bawaan Grid 3x3).
        /// </summary>
        public void LoadAllContracts()
        {
            string mapJson = ReadContractFileText(relativeMapPath);
            if (!string.IsNullOrEmpty(mapJson))
            {
                loadedMap = JsonUtility.FromJson<MapContract>(mapJson);
            }

            if (loadedMap == null || loadedMap.nodes == null || loadedMap.nodes.Count == 0)
            {
                loadedMap = BuildDefaultMapV1();
            }

            loadedMap.NormalizeV2();
            AssignDefaultVirtualRfidUids(loadedMap);
            RebuildLookupTables();

            string enumsJson = ReadContractFileText(relativeEnumsPath);
            if (!string.IsNullOrEmpty(enumsJson))
            {
                loadedEnums = JsonUtility.FromJson<EnumsContract>(enumsJson);
            }

            string paramsJson = ReadContractFileText(relativeParamsPath);
            if (!string.IsNullOrEmpty(paramsJson))
            {
                loadedDefaultParams = JsonUtility.FromJson<DefaultParamsContract>(paramsJson);
                runtimeParams = AGVRuntimeParams.FromContract(loadedDefaultParams);
            }
            else if (runtimeParams == null)
            {
                runtimeParams = new AGVRuntimeParams();
            }
        }

        private string ReadContractFileText(string relativePath)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(Application.streamingAssetsPath))
            {
                candidates.Add(Path.Combine(Application.streamingAssetsPath, relativePath));
            }
            // Fallback ke folder `contracts/` di root monorepo
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            candidates.Add(Path.Combine(projectRoot, relativePath));

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                {
                    return File.ReadAllText(path);
                }
            }
            return null;
        }

        private static void AssignDefaultVirtualRfidUids(MapContract map)
        {
            if (map == null || map.nodes == null) return;
            for (int i = 0; i < map.nodes.Count; i++)
            {
                MapNodeData node = map.nodes[i];
                if (string.IsNullOrEmpty(node.rfid_uid) || node.rfid_uid == "TBD")
                {
                    node.rfid_uid = $"04A1000{i + 1}";
                }
            }
        }

        /// <summary>
        /// Memasang peta baru dari server (`arena/map`). UID RFID virtual diisi ulang untuk node yang
        /// masih "TBD" dan status blokir edge yang sedang berlaku dipertahankan. Dulu peta diganti
        /// mentah: semua `rfid_uid` menjadi "TBD" dan blokir edge hilang setiap kali pesan retained
        /// `arena/map` diterima (yaitu setiap kali tersambung ke broker).
        /// </summary>
        public bool ApplyMapFromServer(MapContract newMap, int mapVersion)
        {
            if (newMap == null || newMap.nodes == null || newMap.nodes.Count == 0) return false;

            newMap.NormalizeV2();
            var previousEdges = new Dictionary<string, MapEdgeData>(_edgesById);
            newMap.map_version = mapVersion;
            AssignDefaultVirtualRfidUids(newMap);

            if (newMap.edges != null)
            {
                foreach (MapEdgeData e in newMap.edges)
                {
                    if (e == null || string.IsNullOrEmpty(e.id)) continue;
                    if (previousEdges.TryGetValue(e.id, out MapEdgeData old) && old != null)
                    {
                        e.blocked = old.blocked;
                        e.source = old.source;
                        e.urgent = old.urgent;
                        e.repeat_count = old.repeat_count;
                        e.reopen_at_ts = old.reopen_at_ts;
                    }
                }
            }

            loadedMap = newMap;
            RebuildLookupTables();
            return true;
        }

        public void SetActiveGraph(MapContract map)
        { ApplyMapFromServer(map, map.map_version); }

        public void RebuildLookupTables()
        {
            _nodesById.Clear();
            _edgesById.Clear();
            if (loadedMap == null) return;

            if (loadedMap.nodes != null)
            {
                foreach (MapNodeData n in loadedMap.nodes)
                {
                    if (!string.IsNullOrEmpty(n.id))
                    {
                        _nodesById[n.id] = n;
                    }
                }
            }

            if (loadedMap.edges != null)
            {
                foreach (MapEdgeData e in loadedMap.edges)
                {
                    if (!string.IsNullOrEmpty(e.id))
                    {
                        _edgesById[e.id] = e;
                    }
                }
            }
        }

        // =====================================================================
        // Konversi Sistem Koordinat Arena <-> Dunia 3D Unity (IF-23)
        // =====================================================================

        /// <summary>
        /// Mengonversi koordinat arena `(x_cm, y_cm)` ke posisi dunia 3D Unity `(X, yHeight, Z)` dalam meter.
        /// Contoh: Node A (40, 40) -> (0.40, 0, 0.40), Node I (240, 240) -> (2.40, 0, 2.40).
        /// </summary>
        public static Vector3 ArenaCmToWorld(float xCm, float yCm, float yHeight = 0f)
        {
            return new Vector3(xCm * CM_TO_M, yHeight, yCm * CM_TO_M);
        }

        /// <summary>
        /// Mengonversi Vector2 koordinat arena `(x_cm, y_cm)` ke Vector3 posisi dunia Unity `(X, yHeight, Z)`.
        /// </summary>
        public static Vector3 ArenaCmToWorld(Vector2 arenaCm, float yHeight = 0f)
        {
            return new Vector3(arenaCm.x * CM_TO_M, yHeight, arenaCm.y * CM_TO_M);
        }

        /// <summary>
        /// Mengonversi posisi dunia 3D Unity `(X, Y, Z)` ke koordinat arena `(x_cm, y_cm)`.
        /// </summary>
        public static Vector2 WorldToArenaCm(Vector3 worldPosition)
        {
            return new Vector2(worldPosition.x * M_TO_CM, worldPosition.z * M_TO_CM);
        }

        public static Vector2 WorldMetersToArenaCm(Vector3 worldPosition)
        {
            return WorldToArenaCm(worldPosition);
        }

        /// <summary>
        /// Mengonversi sudut arah arena `theta_deg` (IF-23: 0° = arah +X, positif berlawanan jarum jam / menuju +Z)
        /// ke vektor arah satuan pada bidang XZ Unity.
        /// </summary>
        public static Vector3 ArenaThetaDegToDirection(float thetaDeg)
        {
            float rad = thetaDeg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)).normalized;
        }

        /// <summary>
        /// Mengonversi sudut arah arena `theta_deg` (0° = +X, 90° = +Z) menjadi Quaternion rotasi Unity
        /// di mana sumbu lokal `+Z` (`transform.forward`) menghadap arah `theta_deg`.
        /// </summary>
        public static Quaternion ArenaThetaDegToRotation(float thetaDeg)
        {
            Vector3 dir = ArenaThetaDegToDirection(thetaDeg);
            return dir.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(dir, Vector3.up) : Quaternion.identity;
        }

        /// <summary>
        /// Mengonversi arah hadap `transform.forward` di dunia Unity menjadi sudut arena `theta_deg` [-180, 180]
        /// dengan konvensi IF-23 (0° = +X, 90° = +Z).
        /// </summary>
        public static float DirectionToArenaThetaDeg(Vector3 worldForward)
        {
            Vector3 flat = new Vector3(worldForward.x, 0f, worldForward.z);
            if (flat.sqrMagnitude < 0.0001f) return 0f;
            flat.Normalize();
            return Mathf.Atan2(flat.z, flat.x) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Menormalisasi selisih dua sudut derajat ke rentang [-180, 180].
        /// </summary>
        public static float NormalizeAngleDeltaDeg(float targetDeg, float currentDeg)
        {
            return Mathf.DeltaAngle(currentDeg, targetDeg);
        }

        // =====================================================================
        // Query Node, Edge, dan Routing Dijkstra (dengan Tie-Break Bagian 1)
        // =====================================================================

        public MapNodeData GetNode(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId)) return null;
            if (_nodesById.Count == 0) RebuildLookupTables();
            _nodesById.TryGetValue(nodeId, out MapNodeData node);
            return node;
        }

        public string GetRfidUid(string nodeId)
        {
            MapNodeData n = GetNode(nodeId);
            return n != null && !string.IsNullOrEmpty(n.rfid_uid) ? n.rfid_uid : $"04A10001";
        }

        public List<string> FindShortestNodePath(string startNode, string goalNode, HashSet<string> blockedEdgeIds = null)
        {
            return FindShortestRoute(startNode, goalNode, blockedEdgeIds);
        }

        public Vector3 GetNodeWorldPosition(string nodeId, float yHeight = 0f)
        {
            MapNodeData node = GetNode(nodeId);
            if (node == null) return new Vector3(0.40f, yHeight, 0.40f);
            return ArenaCmToWorld(node.x, node.y, yHeight);
        }

        public MapEdgeData GetEdge(string edgeId)
        {
            if (string.IsNullOrEmpty(edgeId)) return null;
            if (_edgesById.Count == 0) RebuildLookupTables();
            if (_edgesById.TryGetValue(edgeId, out MapEdgeData edge))
            {
                return edge;
            }
            if (edgeId.Contains("-"))
            {
                string[] parts = edgeId.Split('-');
                if (parts.Length == 2 && _edgesById.TryGetValue($"{parts[1]}-{parts[0]}", out MapEdgeData rev))
                {
                    return rev;
                }
            }
            return null;
        }

        public MapEdgeData GetEdgeBetween(string nodeA, string nodeB)
        {
            return GetEdge($"{nodeA}-{nodeB}");
        }

        public float GetDirectedEdgeHeadingDeg(string fromNode, string toNode)
        {
            MapEdgeData edge = GetEdgeBetween(fromNode, toNode);
            if (edge != null)
            {
                if (edge.a == fromNode && edge.b == toNode)
                {
                    return edge.heading_deg;
                }
                return Mathf.Repeat(edge.heading_deg + 180f, 360f);
            }

            MapNodeData na = GetNode(fromNode);
            MapNodeData nb = GetNode(toNode);
            if (na != null && nb != null)
            {
                return Mathf.Atan2(nb.y - na.y, nb.x - na.x) * Mathf.Rad2Deg;
            }
            return 0f;
        }

        /// <summary>
        /// Menghitung rute terpendek dengan aturan tie-break Bagian 1:
        /// 1. Jarak total terpendek
        /// 2. Jumlah belokan paling sedikit
        /// 3. Urutan leksikografis ID node terkecil
        /// </summary>
        public List<string> FindShortestRoute(string startNode, string goalNode, HashSet<string> blockedEdgeIds = null)
        {
            if (_nodesById.Count == 0) RebuildLookupTables();
            if (!_nodesById.ContainsKey(startNode) || !_nodesById.ContainsKey(goalNode))
            {
                return null;
            }
            if (startNode == goalNode)
            {
                return new List<string> { startNode };
            }

            var adj = new Dictionary<string, List<(string neighbor, MapEdgeData edge)>>();
            foreach (MapEdgeData edge in loadedMap.edges)
            {
                if (edge.blocked || (blockedEdgeIds != null && blockedEdgeIds.Contains(edge.id)))
                {
                    continue;
                }
                if (!adj.ContainsKey(edge.a)) adj[edge.a] = new List<(string, MapEdgeData)>();
                if (!adj.ContainsKey(edge.b)) adj[edge.b] = new List<(string, MapEdgeData)>();
                adj[edge.a].Add((edge.b, edge));
                adj[edge.b].Add((edge.a, edge));
            }

            var candidates = new List<(float dist, int turns, string pathKey, List<string> path, float? lastHeading)>();
            candidates.Add((0f, 0, startNode, new List<string> { startNode }, null));

            var bestAtNode = new Dictionary<string, (float dist, int turns, string pathKey)>();

            while (candidates.Count > 0)
            {
                candidates.Sort((x, y) =>
                {
                    int cmpDist = x.dist.CompareTo(y.dist);
                    if (cmpDist != 0) return cmpDist;
                    int cmpTurns = x.turns.CompareTo(y.turns);
                    if (cmpTurns != 0) return cmpTurns;
                    return string.CompareOrdinal(x.pathKey, y.pathKey);
                });

                var current = candidates[0];
                candidates.RemoveAt(0);

                string u = current.path[current.path.Count - 1];
                if (u == goalNode)
                {
                    return current.path;
                }

                if (!adj.TryGetValue(u, out var neighbors)) continue;

                foreach (var (v, edge) in neighbors)
                {
                    if (current.path.Contains(v)) continue;

                    float stepHeading = GetDirectedEdgeHeadingDeg(u, v);
                    int extraTurn = 0;
                    if (current.lastHeading.HasValue)
                    {
                        float diff = Mathf.Abs(Mathf.DeltaAngle(current.lastHeading.Value, stepHeading));
                        if (diff > 15f) extraTurn = 1;
                    }

                    float newDist = current.dist + edge.length_cm;
                    int newTurns = current.turns + extraTurn;
                    string newKey = current.pathKey + "-" + v;

                    if (bestAtNode.TryGetValue(v, out var prevBest))
                    {
                        if (newDist > prevBest.dist + 0.01f) continue;
                        if (Mathf.Approximately(newDist, prevBest.dist) && newTurns > prevBest.turns) continue;
                    }
                    bestAtNode[v] = (newDist, newTurns, newKey);

                    var nextPath = new List<string>(current.path) { v };
                    candidates.Add((newDist, newTurns, newKey, nextPath, stepHeading));
                }
            }

            return null;
        }

        /// <summary>
        /// Fallback peta `map_v1.json` bawaan jika file belum disalin ke StreamingAssets.
        /// </summary>
        public static MapContract BuildDefaultMapV1()
        {
            return new MapContract
            {
                map_version = 1,
                units = "cm",
                origin = "kiri-bawah",
                nodes = new List<MapNodeData>
                {
                    new MapNodeData { id = "A", x = 40, y = 40, type = "station", role = "gudang_bahan", rfid_uid = "04A10001" },
                    new MapNodeData { id = "B", x = 140, y = 40, type = "tee", role = null, rfid_uid = "04A10002" },
                    new MapNodeData { id = "C", x = 240, y = 40, type = "station", role = "proses_1", rfid_uid = "04A10003" },
                    new MapNodeData { id = "D", x = 40, y = 140, type = "tee", role = null, rfid_uid = "04A10004" },
                    new MapNodeData { id = "E", x = 140, y = 140, type = "cross", role = null, rfid_uid = "04A10005" },
                    new MapNodeData { id = "F", x = 240, y = 140, type = "tee", role = null, rfid_uid = "04A10006" },
                    new MapNodeData { id = "G", x = 40, y = 240, type = "station", role = "proses_2", rfid_uid = "04A10007" },
                    new MapNodeData { id = "H", x = 140, y = 240, type = "tee", role = null, rfid_uid = "04A10008" },
                    new MapNodeData { id = "I", x = 240, y = 240, type = "station", role = "gudang_jadi", rfid_uid = "04A10009" },
                },
                edges = new List<MapEdgeData>
                {
                    new MapEdgeData { id = "A-B", a = "A", b = "B", length_cm = 100, heading_deg = 0 },
                    new MapEdgeData { id = "B-C", a = "B", b = "C", length_cm = 100, heading_deg = 0 },
                    new MapEdgeData { id = "D-E", a = "D", b = "E", length_cm = 100, heading_deg = 0 },
                    new MapEdgeData { id = "E-F", a = "E", b = "F", length_cm = 100, heading_deg = 0 },
                    new MapEdgeData { id = "G-H", a = "G", b = "H", length_cm = 100, heading_deg = 0 },
                    new MapEdgeData { id = "H-I", a = "H", b = "I", length_cm = 100, heading_deg = 0 },
                    new MapEdgeData { id = "A-D", a = "A", b = "D", length_cm = 100, heading_deg = 90 },
                    new MapEdgeData { id = "D-G", a = "D", b = "G", length_cm = 100, heading_deg = 90 },
                    new MapEdgeData { id = "B-E", a = "B", b = "E", length_cm = 100, heading_deg = 90 },
                    new MapEdgeData { id = "E-H", a = "E", b = "H", length_cm = 100, heading_deg = 90 },
                    new MapEdgeData { id = "C-F", a = "C", b = "F", length_cm = 100, heading_deg = 90 },
                    new MapEdgeData { id = "F-I", a = "F", b = "I", length_cm = 100, heading_deg = 90 },
                }
            };
        }
    }
}
