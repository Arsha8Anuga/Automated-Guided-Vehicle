#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using AGV.Core;
using AGV.Environment;
using AGV.Controller;
using AGV.Navigation;
using AGV.Network;

namespace AGV.EditorTools
{
    /// <summary>
    /// Editor Auto-Builder satu klik untuk membangun seluruh simulasi 3D AGV:
    /// Menu: Tools -> AGV -> Build Arena & Robot
    /// 1. Menyalin seluruh kontrak JSON dari ../contracts/ ke Assets/StreamingAssets/contracts/
    /// 2. Membangun Arena 2.80 x 2.80 m, 9 Node (A-I), 12 Edge lakban hitam 19 mm, dan 4 Rak Stasiun
    /// 3. Membangun Robot AGV (0.30 x 0.20 x 0.30 m) lengkap dengan 2 roda tengah Ø 60 mm,
    ///    4 ball caster sudut, tray load cell, strip LED keliling, dudukan HP, tombol E-Stop, dan sensor
    /// 4. Memasangkan SimpleMqttClient, DijkstraRouter, AGVStateMachine, dan AGVMqttBridge pada AGV_Robot
    /// 5. Mengatur Main Camera sudut isometrik & Directional Light serta menghubungkan seluruh referensi script.
    /// </summary>
    public static class AGVSceneBuilder
    {
        [MenuItem("Tools/AGV/Build Arena & Robot", false, 1)]
        public static void BuildArenaAndRobot()
        {
            // 1. Salin file kontrak JSON ke StreamingAssets/contracts/
            SyncContractsToStreamingAssets();

            // 2. Bersihkan seluruh Missing Script & objek simulasi lama agar scene bersih 100%
            RemoveAllMissingScriptsInActiveScene();
            CleanupExistingSimulationObjects();

            // 3. Buat root manager & muat kontrak peta
            GameObject simManagerObj = new GameObject("AGVSimulationManager");
            Undo.RegisterCreatedObjectUndo(simManagerObj, "Create AGVSimulationManager");

            MapLoader mapLoader = simManagerObj.AddComponent<MapLoader>();
            mapLoader.LoadAllContracts();

            ArenaBuilder arenaBuilder = simManagerObj.AddComponent<ArenaBuilder>();
            arenaBuilder.mapLoader = mapLoader;
            arenaBuilder.BuildArena();

            ObstacleManager obstacleManager = simManagerObj.AddComponent<ObstacleManager>();
            obstacleManager.mapLoader = mapLoader;
            obstacleManager.arenaBuilder = arenaBuilder;

            // 4. Bangun hierarki 3D Robot AGV di Node A (0.40, 0, 0.40) menghadap +X (theta = 0°)
            //    lengkap dengan SimpleMqttClient, DijkstraRouter, AGVStateMachine, dan AGVMqttBridge
            GameObject agvRoot = BuildAGVRobotHierarchy(mapLoader, arenaBuilder);

            AGVKinematics kinematics = agvRoot.GetComponent<AGVKinematics>();
            AGVSensors sensors = agvRoot.GetComponent<AGVSensors>();
            DijkstraRouter router = agvRoot.GetComponent<DijkstraRouter>();
            AGVStateMachine stateMachine = agvRoot.GetComponent<AGVStateMachine>();
            SimpleMqttClient mqttClient = agvRoot.GetComponent<SimpleMqttClient>();
            AGVMqttBridge mqttBridge = agvRoot.GetComponent<AGVMqttBridge>();

            // 5. Pasang Runtime HUD pada AGVSimulationManager dan hubungkan seluruh referensi
            AGVRuntimeHUD runtimeHud = simManagerObj.AddComponent<AGVRuntimeHUD>();
            runtimeHud.kinematics = kinematics;
            runtimeHud.sensors = sensors;
            runtimeHud.stateMachine = stateMachine;
            runtimeHud.router = router;
            runtimeHud.mqttClient = mqttClient;
            runtimeHud.mqttBridge = mqttBridge;
            runtimeHud.obstacleManager = obstacleManager;
            runtimeHud.mapLoader = mapLoader;

            // 6. Konfigurasi Main Camera sudut isometrik & Directional Light
            SetupIsometricCameraAndLight();

            // 7. Pastikan tidak ada satu pun komponen Missing Script tersisa di Scene
            RemoveAllMissingScriptsInActiveScene();

            // Tandai scene dirty agar perubahan dapat disimpan
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Selection.activeGameObject = agvRoot;

            Debug.Log("[AGVSceneBuilder] Arena 2.80x2.80m & Robot AGV (lengkap dengan StateMachine, DijkstraRouter, dan MQTT Bridge) berhasil dibangun tanpa referensi null!");
        }

        [MenuItem("Tools/AGV/Sync Contracts to StreamingAssets Only", false, 2)]
        public static void SyncContractsToStreamingAssets()
        {
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? "";
            string monorepoRoot = Directory.GetParent(projectRoot)?.FullName ?? "";
            string sourceContractsDir = Path.Combine(monorepoRoot, "contracts");

            if (!Directory.Exists(sourceContractsDir))
            {
                string altSource = Path.Combine(projectRoot, "contracts");
                if (Directory.Exists(altSource))
                {
                    sourceContractsDir = altSource;
                }
            }

            string targetContractsDir = Path.Combine(Application.streamingAssetsPath, "contracts");
            if (!Directory.Exists(targetContractsDir))
            {
                Directory.CreateDirectory(targetContractsDir);
            }

            if (Directory.Exists(sourceContractsDir))
            {
                int copiedCount = CopyDirectoryRecursive(sourceContractsDir, targetContractsDir);
                AssetDatabase.Refresh();
                Debug.Log($"[AGVSceneBuilder] Tersinkronisasi {copiedCount} file kontrak dari '{sourceContractsDir}' ke '{targetContractsDir}'.");
            }
            else
            {
                Debug.LogWarning($"[AGVSceneBuilder] Folder sumber kontrak tidak ditemukan di '{sourceContractsDir}'. Pastikan file sudah ada di StreamingAssets/contracts.");
            }
        }

        private static int CopyDirectoryRecursive(string sourceDir, string targetDir)
        {
            int count = 0;
            Directory.CreateDirectory(targetDir);

            foreach (string file in Directory.GetFiles(sourceDir, "*.json"))
            {
                string destFile = Path.Combine(targetDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
                count++;
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string subDirName = Path.GetFileName(subDir);
                string destSubDir = Path.Combine(targetDir, subDirName);
                count += CopyDirectoryRecursive(subDir, destSubDir);
            }

            return count;
        }

        [MenuItem("Tools/AGV/Clean Missing Scripts in Scene", false, 3)]
        public static int RemoveAllMissingScriptsInActiveScene()
        {
            int removedCount = 0;
            var activeScene = EditorSceneManager.GetActiveScene();
            if (!activeScene.IsValid()) return 0;

            GameObject[] rootObjects = activeScene.GetRootGameObjects();
            foreach (GameObject root in rootObjects)
            {
                if (root == null) continue;
                Transform[] allTransforms = root.GetComponentsInChildren<Transform>(true);
                foreach (Transform t in allTransforms)
                {
                    if (t == null || t.gameObject == null) continue;
                    int count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                    if (count > 0)
                    {
                        Undo.RegisterCompleteObjectUndo(t.gameObject, "Remove Missing Scripts");
                        removedCount += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
                    }
                }
            }

            if (removedCount > 0)
            {
                EditorSceneManager.MarkSceneDirty(activeScene);
                Debug.Log($"[AGVSceneBuilder] Berhasil membersihkan {removedCount} komponen Missing Script dari Scene '{activeScene.name}'.");
            }
            return removedCount;
        }

        private static void CleanupExistingSimulationObjects()
        {
            string[] rootNames = { "AGVSimulationManager", "AGVSystemManager", "Arena_Grid_3x3", "AGV_Robot", "AGV_1" };
            foreach (string objName in rootNames)
            {
                GameObject existing = GameObject.Find(objName);
                while (existing != null)
                {
                    Undo.DestroyObjectImmediate(existing);
                    existing = GameObject.Find(objName);
                }
            }
        }

        /// <summary>
        /// Membangun model 3D AGV sesuai CON-03 (0.30 x 0.20 x 0.30 m), 2 roda tengah Ø 60 mm,
        /// 4 ball caster sudut, tray atas, strip LED keliling, sensor, serta komponen navigasi & MQTT.
        /// </summary>
        private static GameObject BuildAGVRobotHierarchy(MapLoader mapLoader, ArenaBuilder arenaBuilder)
        {
            GameObject agvRoot = new GameObject("AGV_Robot");
            Undo.RegisterCreatedObjectUndo(agvRoot, "Create AGV_Robot");

            // Posisi awal di Node A (0.40, 0, 0.40) menghadap +X (theta_deg = 0° -> menuju Node B)
            Vector3 startPos = new Vector3(0.40f, 0f, 0.40f);
            if (mapLoader != null && mapLoader.GetNode("A") != null)
            {
                startPos = mapLoader.GetNode("A").ToWorldPosition(0f);
            }
            agvRoot.transform.position = startPos;
            agvRoot.transform.rotation = MapLoader.ArenaThetaDegToRotation(0f);

            // Rigidbody kinematik & BoxCollider utama bodi (0.30 x 0.20 x 0.30 m)
            Rigidbody rb = agvRoot.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;

            BoxCollider bodyCol = agvRoot.AddComponent<BoxCollider>();
            bodyCol.center = new Vector3(0f, 0.105f, 0f);
            bodyCol.size = new Vector3(0.30f, 0.19f, 0.30f);

            // 1. Sasis Bodi Utama (30 cm lebar X, 16 cm tinggi sasis, 30 cm panjang Z)
            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "Chassis_Body",
                agvRoot.transform,
                new Vector3(0f, 0.098f, 0f),
                new Vector3(0.29f, 0.155f, 0.29f),
                new Color(0.18f, 0.22f, 0.28f));

            // Bumper depan
            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "Front_Bumper",
                agvRoot.transform,
                new Vector3(0f, 0.045f, 0.148f),
                new Vector3(0.30f, 0.035f, 0.012f),
                new Color(0.12f, 0.14f, 0.18f));

            // Bumper kiri & kanan (micro switch samping, keputusan 13 Nov). Hanya visual:
            // deteksi kontak dilakukan AGVSensors.ScanBumpers (Physics.OverlapBox). Tidak ada bumper belakang.
            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "Left_Bumper",
                agvRoot.transform,
                new Vector3(-0.148f, 0.045f, 0f),
                new Vector3(0.012f, 0.035f, 0.28f),
                new Color(0.12f, 0.14f, 0.18f));
            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "Right_Bumper",
                agvRoot.transform,
                new Vector3(0.148f, 0.045f, 0f),
                new Vector3(0.012f, 0.035f, 0.28f),
                new Color(0.12f, 0.14f, 0.18f));

            // 2. Dua Roda Penggerak Tengah (Diameter 60 mm = 0.060 m, tebal 26 mm = 0.026 m)
            Transform leftWheelPivot = new GameObject("LeftWheel_Pivot").transform;
            leftWheelPivot.SetParent(agvRoot.transform, false);
            leftWheelPivot.localPosition = new Vector3(-0.135f, 0.030f, 0f);

            GameObject leftWheelMesh = CreatePrimitiveChild(
                PrimitiveType.Cylinder,
                "LeftWheel_Mesh",
                leftWheelPivot,
                Vector3.zero,
                new Vector3(0.060f, 0.013f, 0.060f),
                new Color(0.10f, 0.10f, 0.12f));
            leftWheelMesh.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

            Transform rightWheelPivot = new GameObject("RightWheel_Pivot").transform;
            rightWheelPivot.SetParent(agvRoot.transform, false);
            rightWheelPivot.localPosition = new Vector3(0.135f, 0.030f, 0f);

            GameObject rightWheelMesh = CreatePrimitiveChild(
                PrimitiveType.Cylinder,
                "RightWheel_Mesh",
                rightWheelPivot,
                Vector3.zero,
                new Vector3(0.060f, 0.013f, 0.060f),
                new Color(0.10f, 0.10f, 0.12f));
            rightWheelMesh.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

            // 3. Empat Ball Caster Sudut (Diameter 18 mm = 0.018 m)
            Vector3[] casterOffsets =
            {
                new Vector3(-0.115f, 0.009f,  0.115f),
                new Vector3( 0.115f, 0.009f,  0.115f),
                new Vector3(-0.115f, 0.009f, -0.115f),
                new Vector3( 0.115f, 0.009f, -0.115f)
            };
            for (int i = 0; i < casterOffsets.Length; i++)
            {
                CreatePrimitiveChild(
                    PrimitiveType.Sphere,
                    $"BallCaster_{i + 1}",
                    agvRoot.transform,
                    casterOffsets[i],
                    new Vector3(0.018f, 0.018f, 0.018f),
                    new Color(0.70f, 0.74f, 0.78f));
            }

            // 4. Strip Lampu LED Status Keliling Bodi (IF-32: Hijau / Kuning / Merah)
            Transform ledRoot = new GameObject("Perimeter_LED_Strip").transform;
            ledRoot.SetParent(agvRoot.transform, false);

            Color initGreen = new Color(0.10f, 0.92f, 0.28f);
            GameObject ledFront = CreatePrimitiveChild(
                PrimitiveType.Cube, "LED_Front", ledRoot,
                new Vector3(0f, 0.155f, 0.148f), new Vector3(0.295f, 0.012f, 0.008f), initGreen, true);
            GameObject ledBack = CreatePrimitiveChild(
                PrimitiveType.Cube, "LED_Back", ledRoot,
                new Vector3(0f, 0.155f, -0.148f), new Vector3(0.295f, 0.012f, 0.008f), initGreen, true);
            GameObject ledLeft = CreatePrimitiveChild(
                PrimitiveType.Cube, "LED_Left", ledRoot,
                new Vector3(-0.148f, 0.155f, 0f), new Vector3(0.008f, 0.012f, 0.295f), initGreen, true);
            GameObject ledRight = CreatePrimitiveChild(
                PrimitiveType.Cube, "LED_Right", ledRoot,
                new Vector3(0.148f, 0.155f, 0f), new Vector3(0.008f, 0.012f, 0.295f), initGreen, true);

            Renderer[] ledRenderers =
            {
                ledFront.GetComponent<Renderer>(),
                ledBack.GetComponent<Renderer>(),
                ledLeft.GetComponent<Renderer>(),
                ledRight.GetComponent<Renderer>()
            };

            // 5. Tray Atas Load Cell (Tinggi permukaan 20 cm = 0.20 m) + Visual Payload Box
            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "Top_LoadCell_Tray",
                agvRoot.transform,
                new Vector3(0f, 0.19f, -0.015f),
                new Vector3(0.26f, 0.02f, 0.22f),
                new Color(0.28f, 0.33f, 0.40f));

            GameObject payloadVisual = CreatePrimitiveChild(
                PrimitiveType.Cube,
                "PayloadBox_Visual",
                agvRoot.transform,
                new Vector3(0f, 0.26f, -0.015f),
                new Vector3(0.18f, 0.12f, 0.16f),
                new Color(0.20f, 0.58f, 0.92f));
            payloadVisual.SetActive(false);

            // 6. Dudukan Miring HP Android (Kontroler Utama / HMI) & Tombol Jamur Merah E-Stop
            GameObject phoneMount = CreatePrimitiveChild(
                PrimitiveType.Cube,
                "AndroidPhone_HMI",
                agvRoot.transform,
                new Vector3(-0.05f, 0.205f, 0.115f),
                new Vector3(0.12f, 0.01f, 0.065f),
                new Color(0.08f, 0.12f, 0.20f));
            phoneMount.transform.localRotation = Quaternion.Euler(25f, 0f, 0f);

            CreatePrimitiveChild(
                PrimitiveType.Cylinder,
                "EStop_Mushroom_Button",
                agvRoot.transform,
                new Vector3(0.095f, 0.205f, 0.115f),
                new Vector3(0.036f, 0.014f, 0.036f),
                new Color(0.92f, 0.12f, 0.12f));

            // 7. Visualisasi Sensor ToF Depan (3x VL53L0X), RFID Reader, & Line Sensor Array
            Transform sensorGroup = new GameObject("Sensors_Group").transform;
            sensorGroup.SetParent(agvRoot.transform, false);

            float[] tofXOffsets = { -0.11f, 0f, 0.11f };
            for (int i = 0; i < tofXOffsets.Length; i++)
            {
                CreatePrimitiveChild(
                    PrimitiveType.Cube,
                    $"ToF_VL53L0X_{i + 1}",
                    sensorGroup,
                    new Vector3(tofXOffsets[i], 0.09f, 0.148f),
                    new Vector3(0.024f, 0.016f, 0.008f),
                    new Color(0.15f, 0.75f, 0.95f));
            }

            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "RFID_Reader_RC522",
                sensorGroup,
                new Vector3(0f, 0.022f, 0f),
                new Vector3(0.06f, 0.006f, 0.04f),
                new Color(0.12f, 0.55f, 0.32f));

            CreatePrimitiveChild(
                PrimitiveType.Cube,
                "IR_LineSensor_Array8",
                sensorGroup,
                new Vector3(0f, 0.020f, 0.125f),
                new Vector3(0.12f, 0.006f, 0.018f),
                new Color(0.85f, 0.65f, 0.15f));

            // 8. Pasang & hubungkan seluruh komponen Fisika, Navigasi, State Machine, dan MQTT
            AGVSensors sensors = agvRoot.AddComponent<AGVSensors>();
            AGVKinematics kinematics = agvRoot.AddComponent<AGVKinematics>();
            DijkstraRouter router = agvRoot.AddComponent<DijkstraRouter>();
            AGVStateMachine stateMachine = agvRoot.AddComponent<AGVStateMachine>();
            SimpleMqttClient mqttClient = agvRoot.AddComponent<SimpleMqttClient>();
            AGVMqttBridge mqttBridge = agvRoot.AddComponent<AGVMqttBridge>();

            sensors.mapLoader = mapLoader;
            sensors.arenaBuilder = arenaBuilder;
            sensors.kinematics = kinematics;
            sensors.payloadVisualObject = payloadVisual;
            sensors.payloadRenderer = payloadVisual.GetComponent<Renderer>();

            kinematics.mapLoader = mapLoader;
            kinematics.arenaBuilder = arenaBuilder;
            kinematics.sensors = sensors;
            kinematics.leftWheelVisual = leftWheelPivot;
            kinematics.rightWheelVisual = rightWheelPivot;
            kinematics.statusLedRenderers = ledRenderers;
            kinematics.SetStatusLED(LEDStatusColor.GREEN);
            kinematics.UpdateOdometryFromTransform();

            router.mapLoader = mapLoader;
            router.arenaBuilder = arenaBuilder;

            stateMachine.mapLoader = mapLoader;
            stateMachine.kinematics = kinematics;
            stateMachine.sensors = sensors;
            stateMachine.router = router;

            mqttBridge.mqttClient = mqttClient;
            mqttBridge.stateMachine = stateMachine;
            mqttBridge.kinematics = kinematics;
            mqttBridge.sensors = sensors;
            mqttBridge.router = router;
            mqttBridge.mapLoader = mapLoader;

            return agvRoot;
        }

        private static GameObject CreatePrimitiveChild(
            PrimitiveType type,
            string name,
            Transform parent,
            Vector3 localPos,
            Vector3 localScale,
            Color color,
            bool emissive = false)
        {
            GameObject obj = GameObject.CreatePrimitive(type);
            obj.name = name;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = localPos;
            obj.transform.localScale = localScale;

            Collider col = obj.GetComponent<Collider>();
            if (col != null)
            {
                UnityEngine.Object.DestroyImmediate(col);
            }

            Renderer r = obj.GetComponent<Renderer>();
            if (r != null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null) shader = Shader.Find("Standard");
                Material mat = new Material(shader) { color = color };
                if (emissive && mat.HasProperty("_EmissionColor"))
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.SetColor("_EmissionColor", color * 1.5f);
                }
                r.sharedMaterial = mat;
            }

            return obj;
        }

        private static void SetupIsometricCameraAndLight()
        {
            Camera mainCam = Camera.main;
            if (mainCam == null)
            {
                GameObject camObj = new GameObject("Main Camera");
                camObj.tag = "MainCamera";
                mainCam = camObj.AddComponent<Camera>();
                camObj.AddComponent<AudioListener>();
                Undo.RegisterCreatedObjectUndo(camObj, "Create Main Camera");
            }

            mainCam.transform.position = new Vector3(1.40f, 3.15f, -0.85f);
            mainCam.transform.LookAt(new Vector3(1.40f, 0.05f, 1.35f));
            mainCam.fieldOfView = 46f;
            mainCam.nearClipPlane = 0.05f;
            mainCam.farClipPlane = 25f;
            mainCam.clearFlags = CameraClearFlags.SolidColor;
            mainCam.backgroundColor = new Color(0.11f, 0.14f, 0.19f);

            Light dirLight = UnityEngine.Object.FindObjectOfType<Light>();
            if (dirLight == null)
            {
                GameObject lightObj = new GameObject("Directional Light");
                dirLight = lightObj.AddComponent<Light>();
                dirLight.type = LightType.Directional;
                Undo.RegisterCreatedObjectUndo(lightObj, "Create Directional Light");
            }

            dirLight.transform.position = new Vector3(2.0f, 4.5f, 1.0f);
            dirLight.transform.rotation = Quaternion.Euler(52f, -35f, 0f);
            dirLight.intensity = 1.15f;
            dirLight.color = new Color(1.0f, 0.98f, 0.94f);
        }
    }
}
#endif
