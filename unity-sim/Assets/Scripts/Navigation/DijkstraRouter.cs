using System;
using System.Collections.Generic;
using UnityEngine;
using AGV.Core;
using AGV.Environment;

namespace AGV.Navigation
{
    /// <summary>
    /// Hasil perhitungan rute terpendek Dijkstra lengkap dengan metrik tie-break dan estimasi waktu/energi.
    /// </summary>
    [Serializable]
    public class RouteResult
    {
        public bool found;
        public List<string> nodes = new List<string>();
        public List<string> edgeIds = new List<string>();
        public float totalLengthCm;
        public int turnCount;
        public string lexicographicKey;
        public float estimatedDurationS;
        public float estimatedSocCostPct;
    }

    /// <summary>
    /// Algoritma Routing Dijkstra di atas graf peta 9 node (A-I) dan 12 edge (Bagian 1 Desain Arena & ENV-04):
    /// - Mengabaikan seluruh edge berstatus `blocked == true` (baik dari `arena/edges` maupun blokir lokal).
    /// - Menerapkan aturan tie-break wajib secara berurutan jika ada beberapa rute dengan panjang yang sama:
    ///   1. Total panjang edge terpendek (`length_cm`).
    ///   2. Jumlah belokan (perubahan arah `heading_deg`) paling sedikit.
    ///   3. Urutan ID node terkecil secara leksikografis (mis. `A-B-C` menang atas `A-D-E`).
    /// </summary>
    public class DijkstraRouter : MonoBehaviour
    {
        [Header("Referensi Peta & Arena")]
        public MapLoader mapLoader;
        public ArenaBuilder arenaBuilder;

        [Header("Daftar Edge Terblokir Saat Ini (arena/edges)")]
        public List<string> activeBlockedEdges = new List<string>();

        private readonly HashSet<string> _blockedEdgeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void Awake()
        {
            if (mapLoader == null) mapLoader = FindObjectOfType<MapLoader>();
            if (arenaBuilder == null) arenaBuilder = FindObjectOfType<ArenaBuilder>();
            SyncBlockedEdgesFromMap();
        }

        /// <summary>
        /// Menyinkronkan daftar edge terblokir dari `MapLoader.loadedMap.edges`.
        /// </summary>
        public void SyncBlockedEdgesFromMap()
        {
            _blockedEdgeSet.Clear();
            activeBlockedEdges.Clear();
            if (mapLoader == null || mapLoader.loadedMap == null || mapLoader.loadedMap.edges == null) return;

            foreach (MapEdgeData edge in mapLoader.loadedMap.edges)
            {
                if (edge != null && edge.blocked)
                {
                    string cid = CanonicalEdgeId(edge.id);
                    _blockedEdgeSet.Add(cid);
                    activeBlockedEdges.Add(cid);
                }
            }
            UpdateArenaEdgeVisuals();
        }

        /// <summary>
        /// Mengatur status blokir sebuah edge (`edgeId` mis. `"B-E"` atau `"E-B"`).
        /// </summary>
        public void SetEdgeBlocked(string edgeId, bool blocked, string source = "DETECTED", bool urgent = false, int repeatCount = 0, long reopenAtTs = 0)
        {
            if (string.IsNullOrEmpty(edgeId)) return;
            string cid = CanonicalEdgeId(edgeId);

            if (blocked)
            {
                _blockedEdgeSet.Add(cid);
                if (!activeBlockedEdges.Contains(cid))
                {
                    activeBlockedEdges.Add(cid);
                }
            }
            else
            {
                _blockedEdgeSet.Remove(cid);
                activeBlockedEdges.Remove(cid);
            }

            if (mapLoader != null)
            {
                MapEdgeData edge = mapLoader.GetEdge(cid);
                if (edge != null)
                {
                    edge.blocked = blocked;
                    edge.source = blocked ? source : null;
                    edge.urgent = blocked && urgent;
                    edge.repeat_count = repeatCount;
                    edge.reopen_at_ts = blocked ? reopenAtTs : 0;
                }
            }

            UpdateArenaEdgeVisuals();
        }

        /// <summary>
        /// Mereset seluruh blokir edge.
        /// </summary>
        public void ClearAllBlockedEdges()
        {
            _blockedEdgeSet.Clear();
            activeBlockedEdges.Clear();
            if (mapLoader != null && mapLoader.loadedMap != null && mapLoader.loadedMap.edges != null)
            {
                foreach (MapEdgeData e in mapLoader.loadedMap.edges)
                {
                    e.blocked = false;
                    e.source = null;
                    e.urgent = false;
                }
            }
            UpdateArenaEdgeVisuals();
        }

        public bool IsEdgeBlocked(string edgeId)
        {
            if (string.IsNullOrEmpty(edgeId)) return false;
            string cid = CanonicalEdgeId(edgeId);
            if (_blockedEdgeSet.Contains(cid)) return true;

            if (mapLoader != null)
            {
                MapEdgeData edge = mapLoader.GetEdge(cid);
                if (edge != null && edge.blocked) return true;
            }
            return false;
        }

        public bool IsEdgeBlockedBetween(string nodeA, string nodeB)
        {
            return IsEdgeBlocked($"{nodeA}-{nodeB}");
        }

        /// <summary>
        /// Menormalisasi ID edge dua arah menjadi bentuk kanonik sesuai urutan alfabet (`A-B`, `B-E`, dst.).
        /// </summary>
        public static string CanonicalEdgeId(string edgeId)
        {
            if (string.IsNullOrEmpty(edgeId)) return string.Empty;
            string trimmed = edgeId.Trim().ToUpperInvariant();
            string[] parts = trimmed.Split('-');
            if (parts.Length == 2)
            {
                return string.CompareOrdinal(parts[0], parts[1]) <= 0
                    ? $"{parts[0]}-{parts[1]}"
                    : $"{parts[1]}-{parts[0]}";
            }
            return trimmed;
        }

        public static string CanonicalEdgeId(string nodeA, string nodeB)
        {
            if (string.IsNullOrEmpty(nodeA) || string.IsNullOrEmpty(nodeB)) return string.Empty;
            string a = nodeA.Trim().ToUpperInvariant();
            string b = nodeB.Trim().ToUpperInvariant();
            return string.CompareOrdinal(a, b) <= 0 ? $"{a}-{b}" : $"{b}-{a}";
        }

        /// <summary>
        /// Mencari daftar node rute terpendek dari `startNode` ke `goalNode` dengan aturan tie-break wajib:
        /// 1. Total `length_cm` terkecil
        /// 2. Jumlah belokan (`turnCount`) terkecil
        /// 3. Urutan ID node secara leksikografis terkecil (`A-B-C` < `A-D-E`).
        /// </summary>
        public List<string> FindShortestPath(string startNode, string goalNode, HashSet<string> extraBlockedEdges = null)
        {
            RouteResult res = ComputeRoute(startNode, goalNode, extraBlockedEdges);
            return res != null && res.found ? res.nodes : null;
        }

        /// <summary>
        /// Menghitung rute terpendek lengkap beserta daftar edge, jumlah belokan, estimasi durasi, dan estimasi konsumsi baterai.
        /// </summary>
        public RouteResult ComputeRoute(string startNode, string goalNode, HashSet<string> extraBlockedEdges = null)
        {
            var result = new RouteResult { found = false };
            if (string.IsNullOrEmpty(startNode) || string.IsNullOrEmpty(goalNode))
            {
                return result;
            }

            if (mapLoader == null)
            {
                mapLoader = FindObjectOfType<MapLoader>();
                if (mapLoader == null) return result;
            }

            MapNodeData nStart = mapLoader.GetNode(startNode);
            MapNodeData nGoal = mapLoader.GetNode(goalNode);
            if (nStart == null || nGoal == null)
            {
                return result;
            }

            if (startNode == goalNode)
            {
                result.found = true;
                result.nodes = new List<string> { startNode };
                result.lexicographicKey = startNode;
                return result;
            }

            // Bangun adjacency list dari seluruh edge yang TIDAK terblokir
            var adj = new Dictionary<string, List<(string neighbor, MapEdgeData edge)>>();
            if (mapLoader.loadedMap != null && mapLoader.loadedMap.edges != null)
            {
                foreach (MapEdgeData edge in mapLoader.loadedMap.edges)
                {
                    if (edge == null) continue;
                    string cid = CanonicalEdgeId(edge.id);
                    bool blocked = edge.blocked || _blockedEdgeSet.Contains(cid) ||
                                   (extraBlockedEdges != null && (extraBlockedEdges.Contains(cid) || extraBlockedEdges.Contains(edge.id)));
                    if (blocked) continue;

                    if (!adj.ContainsKey(edge.a)) adj[edge.a] = new List<(string, MapEdgeData)>();
                    if (!adj.ContainsKey(edge.b)) adj[edge.b] = new List<(string, MapEdgeData)>();
                    adj[edge.a].Add((edge.b, edge));
                    adj[edge.b].Add((edge.a, edge));
                }
            }

            // Priority queue berbasis kandidat path untuk menjamin tie-break 3 tingkat:
            // (1) length_cm, (2) turnCount, (3) lexicographic path key
            var openList = new List<CandidateState>
            {
                new CandidateState
                {
                    currentNode = startNode,
                    nodes = new List<string> { startNode },
                    edges = new List<string>(),
                    totalLengthCm = 0f,
                    turnCount = 0,
                    lexKey = startNode,
                    hasLastHeading = false,
                    lastHeadingDeg = 0f
                }
            };

            // Menyimpan batas optimal per (node, incomingHeadingBucket) agar tidak memangkas kandidat tie-break yang valid
            var bestVisited = new Dictionary<string, (float dist, int turns, string lexKey)>();

            while (openList.Count > 0)
            {
                openList.Sort(CompareCandidates);
                CandidateState current = openList[0];
                openList.RemoveAt(0);

                if (current.currentNode == goalNode)
                {
                    result.found = true;
                    result.nodes = current.nodes;
                    result.edgeIds = current.edges;
                    result.totalLengthCm = current.totalLengthCm;
                    result.turnCount = current.turnCount;
                    result.lexicographicKey = current.lexKey;
                    PopulateRouteEstimates(result);
                    return result;
                }

                if (!adj.TryGetValue(current.currentNode, out var neighbors))
                {
                    continue;
                }

                foreach (var (nextNode, edge) in neighbors)
                {
                    // Hindari siklus sederhana
                    if (current.nodes.Contains(nextNode))
                    {
                        continue;
                    }

                    float stepHeadingDeg = mapLoader.GetDirectedEdgeHeadingDeg(current.currentNode, nextNode);
                    int addedTurn = 0;
                    if (current.hasLastHeading)
                    {
                        float deltaDeg = Mathf.Abs(Mathf.DeltaAngle(current.lastHeadingDeg, stepHeadingDeg));
                        if (deltaDeg > 15f)
                        {
                            addedTurn = 1;
                        }
                    }

                    float newDist = current.totalLengthCm + edge.length_cm;
                    int newTurns = current.turnCount + addedTurn;
                    string newLexKey = current.lexKey + "-" + nextNode;
                    int headingBucket = Mathf.RoundToInt(Mathf.Repeat(stepHeadingDeg, 360f) / 90f) % 4;
                    string stateKey = $"{nextNode}@{headingBucket}";

                    if (bestVisited.TryGetValue(stateKey, out var prev))
                    {
                        if (newDist > prev.dist + 0.001f) continue;
                        if (Mathf.Approximately(newDist, prev.dist))
                        {
                            if (newTurns > prev.turns) continue;
                            if (newTurns == prev.turns && string.CompareOrdinal(newLexKey, prev.lexKey) >= 0) continue;
                        }
                    }
                    bestVisited[stateKey] = (newDist, newTurns, newLexKey);

                    var nextNodes = new List<string>(current.nodes) { nextNode };
                    var nextEdges = new List<string>(current.edges) { CanonicalEdgeId(edge.id) };

                    openList.Add(new CandidateState
                    {
                        currentNode = nextNode,
                        nodes = nextNodes,
                        edges = nextEdges,
                        totalLengthCm = newDist,
                        turnCount = newTurns,
                        lexKey = newLexKey,
                        hasLastHeading = true,
                        lastHeadingDeg = stepHeadingDeg
                    });
                }
            }

            return result;
        }

        private void PopulateRouteEstimates(RouteResult route)
        {
            if (route == null || !route.found) return;
            float vEdgeCmps = 12f;     // Cadangan v1.1; nilai sebenarnya dari default_params.json
            float vApproachCmps = 6f;
            float approachDistCm = 15f;
            float turnRadps = 0.5f; // FR-50

            if (mapLoader != null && mapLoader.RuntimeParams != null)
            {
                vEdgeCmps = Mathf.Max(5f, mapLoader.RuntimeParams.v_edge * 100f);
                vApproachCmps = Mathf.Max(5f, mapLoader.RuntimeParams.v_approach * 100f);
                approachDistCm = Mathf.Max(5f, mapLoader.RuntimeParams.approach_distance_cm);
                turnRadps = Mathf.Max(0.1f, mapLoader.RuntimeParams.omega_turn_rads);
            }

            int edgeCount = Mathf.Max(0, route.nodes.Count - 1);
            float totalTimeS = 0f;
            for (int i = 0; i < edgeCount; i++)
            {
                float lenCm = 100f;
                MapEdgeData e = mapLoader != null ? mapLoader.GetEdgeBetween(route.nodes[i], route.nodes[i + 1]) : null;
                if (e != null) lenCm = e.length_cm;

                float cruiseCm = Mathf.Max(0f, lenCm - approachDistCm);
                totalTimeS += (cruiseCm / vEdgeCmps) + (Mathf.Min(lenCm, approachDistCm) / vApproachCmps);
            }

            // Tambah waktu belok 90° (~1.57 s per belokan pada 1.0 rad/s)
            totalTimeS += route.turnCount * ((Mathf.PI * 0.5f) / turnRadps);
            route.estimatedDurationS = Mathf.Round(totalTimeS * 100f) / 100f;

            // Estimasi konsumsi SoC baterai (~0.8% per edge + 0.25% per belokan untuk komparasi energi FR-37)
            route.estimatedSocCostPct = (edgeCount * 0.8f) + (route.turnCount * 0.25f);
        }

        private static int CompareCandidates(CandidateState a, CandidateState b)
        {
            // 1. Total panjang edge terpendek (length_cm)
            int cmpDist = a.totalLengthCm.CompareTo(b.totalLengthCm);
            if (Mathf.Abs(a.totalLengthCm - b.totalLengthCm) > 0.001f && cmpDist != 0)
            {
                return cmpDist;
            }

            // 2. Jumlah belokan (perubahan arah heading_deg) paling sedikit
            int cmpTurns = a.turnCount.CompareTo(b.turnCount);
            if (cmpTurns != 0)
            {
                return cmpTurns;
            }

            // 3. Urutan ID node terkecil secara leksikografis (mis. A-B-C menang atas A-D-E)
            return string.CompareOrdinal(a.lexKey, b.lexKey);
        }

        private void UpdateArenaEdgeVisuals()
        {
            if (arenaBuilder == null || arenaBuilder.edgeMarkers == null) return;
            foreach (EdgeMarker em in arenaBuilder.edgeMarkers)
            {
                if (em == null) continue;
                bool blocked = IsEdgeBlocked(em.edgeId);
                em.isBlocked = blocked;
                if (em.tapeRenderer != null && em.tapeRenderer.sharedMaterial != null)
                {
                    Material mat = Application.isPlaying ? em.tapeRenderer.material : em.tapeRenderer.sharedMaterial;
                    mat.color = blocked
                        ? new Color(0.85f, 0.20f, 0.18f, 1f) // Merah gelap jika edge diblokir di arena/edges
                        : new Color(0.10f, 0.11f, 0.13f, 1f); // Hitam lakban normal
                }
            }
        }

        private struct CandidateState
        {
            public string currentNode;
            public List<string> nodes;
            public List<string> edges;
            public float totalLengthCm;
            public int turnCount;
            public string lexKey;
            public bool hasLastHeading;
            public float lastHeadingDeg;
        }
    }
}
