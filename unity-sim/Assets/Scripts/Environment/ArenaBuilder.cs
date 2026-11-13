using System.Collections.Generic;
using AGV.Core;
using UnityEngine;

namespace AGV.Environment
{
    /// <summary>
    /// Komponen penanda metadata pada setiap objek Node (A-I) di Arena 3D.
    /// Dipakai oleh RFID Reader (`RC522`) dan sistem navigasi.
    /// </summary>
    public class NodeMarker : MonoBehaviour
    {
        public string nodeId;
        public string nodeType;
        public string role;
        public string rfidUid;
        public Vector2 arenaPositionCm;
        public Vector3 worldPosition;
    }

    /// <summary>
    /// Komponen penanda metadata pada setiap segmen garis lakban Edge (12 edge @ 100 cm).
    /// </summary>
    public class EdgeMarker : MonoBehaviour
    {
        public string edgeId;
        public string nodeA;
        public string nodeB;
        public float lengthCm = 100f;
        public float headingDeg = 0f;
        public Vector3 startWorld;
        public Vector3 endWorld;
        public Vector3 centerWorld;
        public bool isBlocked = false;
        public Renderer tapeRenderer;
    }

    /// <summary>
    /// Membangun Arena Grid 3x3 secara prosedural sesuai Bagian 1 Desain Arena & AGV:
    /// - Lantai permukaan arena 2.80 x 2.80 m (280 x 280 cm) doff terang, titik asal (0,0,0) di sudut kiri-bawah
    /// - Margin aman 0.40 m di keempat sisi (area jalur 2.00 x 2.00 m dari (0.40, 0.40) s/d (2.40, 2.40))
    /// - Garis lakban hitam lebar 0.019 m (19 mm) sepanjang 1.00 m untuk ke-12 edge
    /// - Penanda visual 9 node (A-I) dengan warna berbeda untuk `station` (A/C/G/I), `tee` (B/D/F/H), dan `cross` (E),
    ///   lengkap dengan label nama node dan UID RFID virtual
    /// - Objek 3D rak stasiun di luar margin aman 0.40 m (ENV-08, ENV-09) pada stasiun A, C, G, dan I.
    /// </summary>
    [ExecuteAlways]
    public class ArenaBuilder : MonoBehaviour
    {
        public const float FLOOR_SIZE_M = 2.80f;
        public const float FLOOR_THICKNESS_M = 0.02f;
        public const float TAPE_WIDTH_M = 0.019f; // 19 mm lakban listrik hitam (OPEN-08)
        public const float TAPE_HEIGHT_M = 0.002f;
        public const float NODE_RADIUS_M = 0.045f;
        public const float SAFETY_MARGIN_M = 0.40f; // ENV-08, ENV-09

        [Header("Referensi")]
        public MapLoader mapLoader;
        public Transform arenaRoot;

        [Header("Daftar Objek Terbangun")]
        public List<NodeMarker> nodeMarkers = new List<NodeMarker>();
        public List<EdgeMarker> edgeMarkers = new List<EdgeMarker>();

        private readonly Dictionary<string, NodeMarker> _nodeMarkersById = new Dictionary<string, NodeMarker>();
        public IReadOnlyDictionary<string, NodeMarker> NodeMarkers
        {
            get
            {
                if (_nodeMarkersById.Count == 0 && nodeMarkers != null)
                {
                    foreach (NodeMarker nm in nodeMarkers)
                    {
                        if (nm != null && !string.IsNullOrEmpty(nm.nodeId))
                        {
                            _nodeMarkersById[nm.nodeId] = nm;
                        }
                    }
                }
                return _nodeMarkersById;
            }
        }

        public static Shader GetStandardShader()
        {
            Shader s = Shader.Find("Universal Render Pipeline/Lit");
            if (s == null) s = Shader.Find("Standard");
            if (s == null) s = Shader.Find("Diffuse");
            return s;
        }

        public static Material CreateMatteMaterial(string name, Color color, float smoothness = 0.12f)
        {
            var mat = new Material(GetStandardShader())
            {
                name = name,
                color = color
            };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            return mat;
        }

        public void BuildArena()
        {
            if (mapLoader == null)
            {
                mapLoader = FindFirstObjectByType<MapLoader>();
            }
            if (mapLoader != null)
            {
                mapLoader.LoadAllContracts();
            }

            MapContract map = (mapLoader != null && mapLoader.loadedMap != null)
                ? mapLoader.loadedMap
                : MapLoader.BuildDefaultMapV1();

            if (arenaRoot == null)
            {
                GameObject existing = GameObject.Find("Arena_Grid_3x3");
                if (existing != null)
                {
                    DestroyImmediate(existing);
                }
                var rootGo = new GameObject("Arena_Grid_3x3");
                rootGo.transform.SetParent(transform, false);
                arenaRoot = rootGo.transform;
            }
            else
            {
                for (int i = arenaRoot.childCount - 1; i >= 0; i--)
                {
                    DestroyImmediate(arenaRoot.GetChild(i).gameObject);
                }
            }

            nodeMarkers.Clear();
            edgeMarkers.Clear();

            BuildArenaFloor(arenaRoot);
            BuildMarginGuides(arenaRoot);
            BuildAllEdges(arenaRoot, map);
            BuildAllNodes(arenaRoot, map);
            BuildStationRacks(arenaRoot, map);
        }

        private void BuildArenaFloor(Transform parent)
        {
            // Permukaan spanduk doff terang 2.80 x 2.80 m; sudut kiri-bawah di (0, 0, 0), pusat di (1.40, -0.01, 1.40)
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "ArenaFloor_280x280cm";
            floor.transform.SetParent(parent, false);
            floor.transform.position = new Vector3(FLOOR_SIZE_M * 0.5f, -FLOOR_THICKNESS_M * 0.5f, FLOOR_SIZE_M * 0.5f);
            floor.transform.localScale = new Vector3(FLOOR_SIZE_M, FLOOR_THICKNESS_M, FLOOR_SIZE_M);

            Material floorMat = CreateMatteMaterial("Mat_ArenaFloor_Doff", new Color(0.93f, 0.945f, 0.96f), 0.08f);
            floor.GetComponent<Renderer>().sharedMaterial = floorMat;

            // Lantai dasar ruang demo (3.60 x 3.60 m) di bawah spanduk sebagai dudukan rak stasiun di luar tepi
            GameObject subFloor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            subFloor.name = "DemoRoomSubFloor_360x360cm";
            subFloor.transform.SetParent(parent, false);
            subFloor.transform.position = new Vector3(FLOOR_SIZE_M * 0.5f, -FLOOR_THICKNESS_M * 1.6f, FLOOR_SIZE_M * 0.5f);
            subFloor.transform.localScale = new Vector3(3.60f, FLOOR_THICKNESS_M, 3.60f);
            subFloor.GetComponent<Renderer>().sharedMaterial = CreateMatteMaterial(
                "Mat_SubFloor",
                new Color(0.82f, 0.84f, 0.87f),
                0.05f
            );
        }

        private void BuildMarginGuides(Transform parent)
        {
            // Garis batas tipis penanda margin aman 0.40 m (area jalur 2.00 x 2.00 m)
            var guideContainer = new GameObject("SafetyMarginBorder_40cm").transform;
            guideContainer.SetParent(parent, false);
            Material guideMat = CreateMatteMaterial("Mat_MarginGuide", new Color(0.76f, 0.80f, 0.85f), 0.1f);

            float min = SAFETY_MARGIN_M;               // 0.40 m
            float max = FLOOR_SIZE_M - SAFETY_MARGIN_M; // 2.40 m
            float center = FLOOR_SIZE_M * 0.5f;         // 1.40 m
            float span = max - min;                     // 2.00 m
            float thickness = 0.004f;

            CreateFlatStrip(guideContainer, "Border_South", new Vector3(center, 0.0005f, min), new Vector3(span, 0.001f, thickness), guideMat);
            CreateFlatStrip(guideContainer, "Border_North", new Vector3(center, 0.0005f, max), new Vector3(span, 0.001f, thickness), guideMat);
            CreateFlatStrip(guideContainer, "Border_West", new Vector3(min, 0.0005f, center), new Vector3(thickness, 0.001f, span), guideMat);
            CreateFlatStrip(guideContainer, "Border_East", new Vector3(max, 0.0005f, center), new Vector3(thickness, 0.001f, span), guideMat);
        }

        private void BuildAllEdges(Transform parent, MapContract map)
        {
            var edgesContainer = new GameObject("Edges_12_TapeLines").transform;
            edgesContainer.SetParent(parent, false);

            Material tapeMat = CreateMatteMaterial("Mat_BlackTape_19mm", new Color(0.10f, 0.11f, 0.13f), 0.15f);
            var nodesLookup = new Dictionary<string, MapNodeData>();
            foreach (MapNodeData n in map.nodes)
            {
                nodesLookup[n.id] = n;
            }

            foreach (MapEdgeData edge in map.edges)
            {
                if (!nodesLookup.TryGetValue(edge.a, out MapNodeData na) ||
                    !nodesLookup.TryGetValue(edge.b, out MapNodeData nb))
                {
                    continue;
                }

                Vector3 worldA = MapLoader.ArenaCmToWorld(na.x, na.y, TAPE_HEIGHT_M * 0.5f);
                Vector3 worldB = MapLoader.ArenaCmToWorld(nb.x, nb.y, TAPE_HEIGHT_M * 0.5f);
                Vector3 center = (worldA + worldB) * 0.5f;
                Vector3 delta = worldB - worldA;
                float lengthM = delta.magnitude;

                GameObject edgeGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                edgeGo.name = $"Edge_{edge.id}";
                edgeGo.transform.SetParent(edgesContainer, false);
                edgeGo.transform.position = center;

                // Orientasikan lakban sepanjang vektor A -> B
                if (delta.sqrMagnitude > 0.0001f)
                {
                    edgeGo.transform.rotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
                }
                // Tambah 19 mm pada ujung agar persimpangan lakban tampak menyatu rapi
                edgeGo.transform.localScale = new Vector3(TAPE_WIDTH_M, TAPE_HEIGHT_M, lengthM + TAPE_WIDTH_M);

                // Matikan collider pada lakban agar tidak mengganggu BoxCast sensor halangan
                Collider col = edgeGo.GetComponent<Collider>();
                if (col != null) DestroyImmediate(col);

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
                marker.centerWorld = center;
                marker.tapeRenderer = rend;

                edgeMarkers.Add(marker);
            }
        }

        private void BuildAllNodes(Transform parent, MapContract map)
        {
            var nodesContainer = new GameObject("Nodes_9_Markers").transform;
            nodesContainer.SetParent(parent, false);

            Material stationMat = CreateMatteMaterial("Mat_Node_Station_Blue", new Color(0.10f, 0.37f, 0.65f), 0.25f);
            Material teeMat = CreateMatteMaterial("Mat_Node_Tee_Slate", new Color(0.37f, 0.37f, 0.35f), 0.20f);
            Material crossMat = CreateMatteMaterial("Mat_Node_Cross_Coral", new Color(0.82f, 0.31f, 0.18f), 0.25f);
            Material rfidMat = CreateMatteMaterial("Mat_RFID_Tag", new Color(0.95f, 0.78f, 0.22f), 0.35f);
            Material crossBarMat = CreateMatteMaterial("Mat_NodeCrossBar", new Color(0.10f, 0.11f, 0.13f), 0.15f);

            foreach (MapNodeData n in map.nodes)
            {
                Vector3 nodeWorld = MapLoader.ArenaCmToWorld(n.x, n.y, 0f);
                var nodeRoot = new GameObject($"Node_{n.id}").transform;
                nodeRoot.SetParent(nodesContainer, false);
                nodeRoot.position = nodeWorld;

                // 1. Piringan visual node berdasarkan jenis (`station`, `tee`, `cross`)
                GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                disc.name = "VisualDisc";
                disc.transform.SetParent(nodeRoot, false);
                disc.transform.localPosition = new Vector3(0f, 0.0025f, 0f);
                disc.transform.localScale = new Vector3(NODE_RADIUS_M * 2f, 0.0025f, NODE_RADIUS_M * 2f);

                Collider discCol = disc.GetComponent<Collider>();
                if (discCol != null) DestroyImmediate(discCol);

                Material chosenMat = teeMat;
                if (n.type == "station") chosenMat = stationMat;
                else if (n.type == "cross") chosenMat = crossMat;
                disc.GetComponent<Renderer>().sharedMaterial = chosenMat;

                // 2. Penanda garis tegak lurus (FR-47) untuk deteksi presisi node oleh array IR
                CreateFlatStrip(nodeRoot, "CrossLine_X", new Vector3(0f, 0.0022f, 0f), new Vector3(0.08f, 0.0015f, TAPE_WIDTH_M), crossBarMat);
                CreateFlatStrip(nodeRoot, "CrossLine_Z", new Vector3(0f, 0.0022f, 0f), new Vector3(TAPE_WIDTH_M, 0.0015f, 0.08f), crossBarMat);

                // 3. Tag RFID virtual di tengah node
                GameObject rfidChip = GameObject.CreatePrimitive(PrimitiveType.Cube);
                rfidChip.name = $"RFID_{n.rfid_uid}";
                rfidChip.transform.SetParent(nodeRoot, false);
                rfidChip.transform.localPosition = new Vector3(0f, 0.0055f, 0f);
                rfidChip.transform.localScale = new Vector3(0.028f, 0.001f, 0.028f);
                Collider rfidCol = rfidChip.GetComponent<Collider>();
                if (rfidCol != null) DestroyImmediate(rfidCol);
                rfidChip.GetComponent<Renderer>().sharedMaterial = rfidMat;

                // 4. Label Teks 3D (Nama Node + Peran + UID RFID)
                var labelGo = new GameObject($"Label_{n.id}");
                labelGo.transform.SetParent(nodeRoot, false);
                labelGo.transform.localPosition = new Vector3(0f, 0.025f, -0.09f);
                labelGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

                TextMesh tm = labelGo.AddComponent<TextMesh>();
                string roleInfo = !string.IsNullOrEmpty(n.role) ? $" ({n.role})" : $" ({n.type})";
                tm.text = $"{n.id}{roleInfo}\nRFID:{n.rfid_uid}";
                tm.characterSize = 0.018f;
                tm.fontSize = 42;
                tm.anchor = TextAnchor.UpperCenter;
                tm.alignment = TextAlignment.Center;
                tm.color = new Color(0.12f, 0.16f, 0.22f);

                NodeMarker marker = nodeRoot.gameObject.AddComponent<NodeMarker>();
                marker.nodeId = n.id;
                marker.nodeType = n.type;
                marker.role = n.role;
                marker.rfidUid = n.rfid_uid;
                marker.arenaPositionCm = new Vector2(n.x, n.y);
                marker.worldPosition = nodeWorld;

                nodeMarkers.Add(marker);
            }
        }

        private void BuildStationRacks(Transform parent, MapContract map)
        {
            // Objek 3D rak stasiun di luar margin aman 0.40 m (ENV-08, ENV-09) pada stasiun A, C, G, I
            var racksContainer = new GameObject("Stations_4_Racks_OutsideMargin").transform;
            racksContainer.SetParent(parent, false);

            Material frameMat = CreateMatteMaterial("Mat_RackFrame_Amber", new Color(0.55f, 0.34f, 0.08f), 0.2f);
            Material shelfMat = CreateMatteMaterial("Mat_RackShelf", new Color(0.88f, 0.72f, 0.44f), 0.15f);
            Material cargoMatA = CreateMatteMaterial("Mat_RawMaterialBox", new Color(0.22f, 0.52f, 0.78f), 0.2f);
            Material cargoMatProc = CreateMatteMaterial("Mat_WorkInProgressBox", new Color(0.88f, 0.56f, 0.16f), 0.2f);
            Material cargoMatDone = CreateMatteMaterial("Mat_FinishedGoodsBox", new Color(0.18f, 0.62f, 0.36f), 0.2f);

            foreach (MapNodeData n in map.nodes)
            {
                if (n.type != "station") continue;

                // Tempatkan rak di luar batas spanduk 2.80 m (berjarak > 0.40 m dari titik node stasiun)
                float nodeX = n.x * MapLoader.CM_TO_M;
                float nodeZ = n.y * MapLoader.CM_TO_M;
                bool isSouthRow = n.y < 140f; // A dan C di baris bawah (y=40cm -> Z=0.40m); G dan I di baris atas (y=240cm -> Z=2.40m)
                float rackZ = isSouthRow ? -0.18f : (FLOOR_SIZE_M + 0.18f); // > 0.58 m dari titik node (di luar margin 0.40 m)

                var rackRoot = new GameObject($"StationRack_{n.id}_{n.role}").transform;
                rackRoot.SetParent(racksContainer, false);
                rackRoot.position = new Vector3(nodeX, 0f, rackZ);

                float rackWidth = 0.44f;
                float rackDepth = 0.22f;
                float rackHeight = 0.32f;

                // 4 tiang penyangga sudut rak
                float[] dx = { -rackWidth * 0.46f, rackWidth * 0.46f };
                float[] dz = { -rackDepth * 0.44f, rackDepth * 0.44f };
                foreach (float px in dx)
                {
                    foreach (float pz in dz)
                    {
                        CreateBoxPart(
                            rackRoot,
                            "Post",
                            new Vector3(px, rackHeight * 0.5f, pz),
                            new Vector3(0.022f, rackHeight, 0.022f),
                            frameMat,
                            withCollider: false
                        );
                    }
                }

                // 2 ambalan rak (bawah & atas)
                CreateBoxPart(rackRoot, "Shelf_Lower", new Vector3(0f, 0.08f, 0f), new Vector3(rackWidth, 0.015f, rackDepth), shelfMat, withCollider: false);
                CreateBoxPart(rackRoot, "Shelf_Upper", new Vector3(0f, 0.22f, 0f), new Vector3(rackWidth, 0.015f, rackDepth), shelfMat, withCollider: false);

                // Kotak muatan dekoratif sesuai peran stasiun
                Material boxMat = n.id == "A" ? cargoMatA : (n.id == "I" ? cargoMatDone : cargoMatProc);
                CreateBoxPart(rackRoot, "CargoBox_1", new Vector3(-0.10f, 0.135f, 0f), new Vector3(0.11f, 0.09f, 0.12f), boxMat, withCollider: false);
                CreateBoxPart(rackRoot, "CargoBox_2", new Vector3(0.10f, 0.135f, 0f), new Vector3(0.11f, 0.09f, 0.12f), boxMat, withCollider: false);

                // Papan nama stasiun 3D
                var signGo = new GameObject($"Sign_{n.id}");
                signGo.transform.SetParent(rackRoot, false);
                signGo.transform.localPosition = new Vector3(0f, rackHeight + 0.08f, 0f);
                TextMesh signTm = signGo.AddComponent<TextMesh>();
                signTm.text = $"STASIUN {n.id}\n{FormatStationRole(n.role)}";
                signTm.characterSize = 0.022f;
                signTm.fontSize = 44;
                signTm.anchor = TextAnchor.MiddleCenter;
                signTm.alignment = TextAlignment.Center;
                signTm.color = new Color(0.15f, 0.20f, 0.28f);
            }
        }

        private static string FormatStationRole(string role)
        {
            switch (role)
            {
                case "gudang_bahan": return "Gudang Bahan Baku (Home)";
                case "proses_1": return "Stasiun Proses 1";
                case "proses_2": return "Stasiun Proses 2";
                case "gudang_jadi": return "Gudang Barang Jadi";
                default: return role ?? "Stasiun";
            }
        }

        private static GameObject CreateFlatStrip(Transform parent, string name, Vector3 localPos, Vector3 scale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            Collider col = go.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        private static GameObject CreateBoxPart(Transform parent, string name, Vector3 localPos, Vector3 scale, Material mat, bool withCollider)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            if (!withCollider)
            {
                Collider col = go.GetComponent<Collider>();
                if (col != null) DestroyImmediate(col);
            }
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }
    }
}
