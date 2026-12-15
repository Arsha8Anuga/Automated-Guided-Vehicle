using System.Collections.Generic;
using AGV.Core;
using UnityEngine;

namespace AGV.Environment
{
    /// <summary>
    /// Komponen penanda pada setiap objek halangan dinamis agar `AGVSensors`
    /// (`Physics.BoxCast` ToF depan & `Physics.OverlapBox` bumper) dapat mengenalinya secara akurat.
    /// </summary>
    public class DynamicObstacleTag : MonoBehaviour
    {
        public string obstacleId;
        public string edgeId;
        public bool isSideObstacle;
    }

    /// <summary>
    /// Mengelola pemunculan dan penghapusan kotak halangan fisik (`BoxCollider`)
    /// di tengah edge pilihan (mis. `A-B`, `B-E`, `D-E`, dst.), tepat di depan AGV,
    /// atau di samping bodi AGV untuk menguji bumper kiri/kanan saat putar di tempat (SR-27, FR-17, FR-50).
    /// </summary>
    public class ObstacleManager : MonoBehaviour
    {
        public static readonly string[] ALL_EDGE_IDS =
        {
            "A-B", "B-C", "D-E", "E-F", "G-H", "H-I",
            "A-D", "D-G", "B-E", "E-H", "C-F", "F-I"
        };

        public List<string> GetAvailableEdgeIds()
        {
            EnsureReferences();
            var list = new List<string>();
            if (arenaBuilder != null && arenaBuilder.edgeMarkers != null && arenaBuilder.edgeMarkers.Count > 0)
            {
                foreach (EdgeMarker em in arenaBuilder.edgeMarkers)
                {
                    if (em != null && !string.IsNullOrEmpty(em.edgeId) && !list.Contains(em.edgeId))
                    {
                        list.Add(em.edgeId);
                    }
                }
            }
            else if (mapLoader != null && mapLoader.loadedMap != null && mapLoader.loadedMap.edges != null && mapLoader.loadedMap.edges.Count > 0)
            {
                foreach (MapEdgeData e in mapLoader.loadedMap.edges)
                {
                    if (e != null && !string.IsNullOrEmpty(e.id) && !list.Contains(e.id))
                    {
                        list.Add(e.id);
                    }
                }
            }

            if (list.Count == 0)
            {
                list.AddRange(ALL_EDGE_IDS);
            }
            return list;
        }

        [Header("Referensi")]
        public MapLoader mapLoader;
        public ArenaBuilder arenaBuilder;
        public Transform obstaclesContainer;

        [Header("Ukuran Kotak Halangan Fisik (PR-17)")]
        public Vector3 obstacleSizeM = new Vector3(0.18f, 0.18f, 0.18f);

        private readonly Dictionary<string, GameObject> _edgeObstacles = new Dictionary<string, GameObject>();
        private GameObject _frontObstacle;
        private GameObject _sideObstacle;
        private Material _obstacleMaterial;

        public IReadOnlyDictionary<string, GameObject> ActiveEdgeObstacles => _edgeObstacles;
        public bool HasFrontObstacle => _frontObstacle != null;
        public bool HasSideObstacle => _sideObstacle != null;

        private void Awake()
        {
            EnsureReferences();
        }

        private void EnsureReferences()
        {
            if (mapLoader == null)
            {
                mapLoader = FindFirstObjectByType<MapLoader>();
            }
            if (obstaclesContainer == null)
            {
                GameObject existing = GameObject.Find("DynamicObstacles");
                if (existing != null)
                {
                    obstaclesContainer = existing.transform;
                }
                else
                {
                    var go = new GameObject("DynamicObstacles");
                    go.transform.SetParent(transform, false);
                    obstaclesContainer = go.transform;
                }
            }
            if (_obstacleMaterial == null)
            {
                _obstacleMaterial = ArenaBuilder.CreateMatteMaterial(
                    "Mat_HazardObstacle",
                    new Color(0.92f, 0.32f, 0.12f),
                    0.3f
                );
            }
        }

        /// <summary>
        /// Memeriksa apakah terdapat halangan fisik aktif pada edge `edgeId`.
        /// </summary>
        public bool IsEdgeObstacleActive(string edgeId)
        {
            return _edgeObstacles.TryGetValue(edgeId, out GameObject go) && go != null;
        }

        /// <summary>
        /// Memunculkan atau menghilangkan kotak halangan fisik di titik tengah edge `edgeId`.
        /// </summary>
        public bool ToggleEdgeObstacle(string edgeId)
        {
            if (IsEdgeObstacleActive(edgeId))
            {
                RemoveEdgeObstacle(edgeId);
                return false;
            }
            SpawnEdgeObstacle(edgeId);
            return true;
        }

        /// <summary>
        /// Memunculkan kotak halangan fisik (`BoxCollider`) di tengah edge `edgeId`.
        /// </summary>
        public GameObject SpawnEdgeObstacle(string edgeId)
        {
            EnsureReferences();
            if (IsEdgeObstacleActive(edgeId))
            {
                return _edgeObstacles[edgeId];
            }

            Vector3 midpoint = GetEdgeMidpointWorld(edgeId);
            midpoint.y = obstacleSizeM.y * 0.5f;

            GameObject box = CreateObstacleBox($"Obstacle_Edge_{edgeId}", midpoint, edgeId, isSideObstacle: false);
            _edgeObstacles[edgeId] = box;
            return box;
        }

        /// <summary>
        /// Menghapus kotak halangan fisik dari edge `edgeId`.
        /// </summary>
        public void RemoveEdgeObstacle(string edgeId)
        {
            if (_edgeObstacles.TryGetValue(edgeId, out GameObject go))
            {
                if (go != null)
                {
                    if (Application.isPlaying) Destroy(go);
                    else DestroyImmediate(go);
                }
                _edgeObstacles.Remove(edgeId);
            }
        }

        /// <summary>
        /// Memunculkan atau menghilangkan halangan tepat di depan AGV (di dalam zona deteksi ToF 35 cm).
        /// </summary>
        public bool ToggleFrontObstacle(Transform agvTransform, float distanceAheadM = 0.26f)
        {
            EnsureReferences();
            if (_frontObstacle != null)
            {
                if (Application.isPlaying) Destroy(_frontObstacle);
                else DestroyImmediate(_frontObstacle);
                _frontObstacle = null;
                return false;
            }

            if (agvTransform == null) return false;
            // Sisi depan badan AGV berjarak 0.15 m dari poros tengah + jarak di depan bumper
            Vector3 spawnPos = agvTransform.position + agvTransform.forward * (0.15f + distanceAheadM);
            spawnPos.y = obstacleSizeM.y * 0.5f;
            _frontObstacle = CreateObstacleBox("Obstacle_Front_AGV", spawnPos, "FRONT", isSideObstacle: false);
            return true;
        }

        public bool ToggleObstacleInFrontOfAGV(Transform agvTransform, float distanceAheadM = 0.22f)
        {
            return ToggleFrontObstacle(agvTransform, distanceAheadM);
        }

        /// <summary>
        /// Memunculkan atau menghilangkan halangan di samping kanan bodi AGV. Halangan ini tidak terlihat
        /// ToF depan; saat AGV berputar di tempat, sudut bodi menyentuhnya dan bumper samping aktif (SR-27).
        /// </summary>
        public bool ToggleSideObstacle(Transform agvTransform, float lateralRadiusM = 0.23f)
        {
            EnsureReferences();
            if (_sideObstacle != null)
            {
                if (Application.isPlaying) Destroy(_sideObstacle);
                else DestroyImmediate(_sideObstacle);
                _sideObstacle = null;
                return false;
            }

            if (agvTransform == null) return false;
            Vector3 spawnPos = agvTransform.position + agvTransform.right * lateralRadiusM;
            spawnPos.y = obstacleSizeM.y * 0.5f;
            _sideObstacle = CreateObstacleBox(
                "Obstacle_Side_AGV",
                spawnPos,
                "SIDE",
                isSideObstacle: true,
                customSize: new Vector3(0.10f, 0.18f, 0.10f)
            );
            return true;
        }

        /// <summary>
        /// Menghapus seluruh halangan dinamis dari arena.
        /// </summary>
        public void ClearAllObstacles()
        {
            foreach (var kv in new List<KeyValuePair<string, GameObject>>(_edgeObstacles))
            {
                if (kv.Value != null)
                {
                    if (Application.isPlaying) Destroy(kv.Value);
                    else DestroyImmediate(kv.Value);
                }
            }
            _edgeObstacles.Clear();

            if (_frontObstacle != null)
            {
                if (Application.isPlaying) Destroy(_frontObstacle);
                else DestroyImmediate(_frontObstacle);
                _frontObstacle = null;
            }

            if (_sideObstacle != null)
            {
                if (Application.isPlaying) Destroy(_sideObstacle);
                else DestroyImmediate(_sideObstacle);
                _sideObstacle = null;
            }
        }

        public Vector3 GetEdgeMidpointWorld(string edgeId)
        {
            EnsureReferences();
            if (arenaBuilder != null && arenaBuilder.edgeMarkers != null)
            {
                foreach (EdgeMarker em in arenaBuilder.edgeMarkers)
                {
                    if (em != null && string.Equals(em.edgeId, edgeId, System.StringComparison.OrdinalIgnoreCase))
                    {
                        return em.centerWorld;
                    }
                }
            }
            if (mapLoader != null)
            {
                MapEdgeData edge = mapLoader.GetEdge(edgeId);
                if (edge != null)
                {
                    Vector3 posA = mapLoader.GetNodeWorldPosition(edge.a, 0f);
                    Vector3 posB = mapLoader.GetNodeWorldPosition(edge.b, 0f);
                    return (posA + posB) * 0.5f;
                }
            }
            return new Vector3(0.90f, 0f, 0.40f); // Default tengah A-B
        }

        private GameObject CreateObstacleBox(
            string objName,
            Vector3 worldPos,
            string edgeId,
            bool isSideObstacle,
            Vector3? customSize = null)
        {
            Vector3 size = customSize ?? obstacleSizeM;
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = objName;
            box.transform.SetParent(obstaclesContainer, false);
            box.transform.position = worldPos;
            box.transform.localScale = size;

            Renderer rend = box.GetComponent<Renderer>();
            if (rend != null)
            {
                rend.sharedMaterial = _obstacleMaterial;
            }

            // Pastikan BoxCollider aktif untuk deteksi Physics.BoxCast (ToF) & Physics.OverlapBox (bumper)
            BoxCollider bc = box.GetComponent<BoxCollider>();
            if (bc == null) bc = box.AddComponent<BoxCollider>();
            bc.isTrigger = false;

            DynamicObstacleTag tagComp = box.AddComponent<DynamicObstacleTag>();
            tagComp.obstacleId = objName;
            tagComp.edgeId = edgeId;
            tagComp.isSideObstacle = isSideObstacle;

            return box;
        }
    }
}
