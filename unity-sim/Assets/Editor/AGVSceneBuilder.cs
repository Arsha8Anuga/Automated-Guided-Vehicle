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
    /// 3. Membangun Robot AGV (0.30 m panjang x 0.20 m lebar) lengkap dengan 2 roda tengah Ø 60 mm,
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
            AGVIrArray irArray = agvRoot.AddComponent<AGVIrArray>();
            irArray.mapLoader = mapLoader;
            for (int i = 0; i < 8; i++)
                irArray.channels[i] = agvRoot.transform.Find("IR_Channel_" + (i + 1));
            runtimeHud.irArray = irArray;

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
        /// Membangun model 3D AGV sesuai CON-03 (0.30 m panjang x 0.20 m lebar), 2 roda tengah Ø 60 mm,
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

            // Rigidbody kinematik & BoxCollider utama bodi (0.30 m panjang x 0.20 m lebar)
            Rigidbody rb = agvRoot.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;

            BoxCollider bodyCol = agvRoot.AddComponent<BoxCollider>();
            bodyCol.center = new Vector3(0f, 0.09f, 0f);
            bodyCol.size = new Vector3(0.20f, 0.16f, 0.30f);

            // Geometri S1: +X kanan, +Y atas, +Z maju; seluruh ukuran dalam meter.
            Color wood = new Color(0.63f, 0.43f, 0.24f);
            Color deck = new Color(0.48f, 0.52f, 0.56f);
            Color metal = new Color(0.70f, 0.74f, 0.78f);
            Color black = new Color(0.08f, 0.08f, 0.10f);
            Color red = new Color(0.92f, 0.12f, 0.12f);
            Color pcb = new Color(0.12f, 0.55f, 0.32f);

            CreatePrimitiveChild(PrimitiveType.Cube, "Base", agvRoot.transform,
                new Vector3(0f, 0.045f, 0f), new Vector3(0.200f, 0.012f, 0.300f), wood);
            CreatePrimitiveChild(PrimitiveType.Cube, "Deck_Mid", agvRoot.transform,
                new Vector3(0f, 0.090f, 0f), new Vector3(0.190f, 0.005f, 0.280f), deck);
            CreatePrimitiveChild(PrimitiveType.Cube, "Deck_Top", agvRoot.transform,
                new Vector3(0f, 0.140f, 0f), new Vector3(0.190f, 0.005f, 0.280f), deck);

            // Standoff menghubungkan permukaan antar-dek tanpa collider dekoratif.
            for (int x = -1; x <= 1; x += 2)
            {
                for (int z = -1; z <= 1; z += 2)
                {
                    string corner = (z > 0 ? "F" : "B") + (x < 0 ? "L" : "R");
                    CreatePrimitiveChild(PrimitiveType.Cylinder, "Standoff_Mid_" + corner, agvRoot.transform,
                        new Vector3(x * 0.080f, 0.06925f, z * 0.120f),
                        new Vector3(0.006f, 0.01825f, 0.006f), metal);
                    CreatePrimitiveChild(PrimitiveType.Cylinder, "Standoff_Top_" + corner, agvRoot.transform,
                        new Vector3(x * 0.080f, 0.115f, z * 0.120f),
                        new Vector3(0.006f, 0.0225f, 0.006f), metal);
                }
            }

            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Front", agvRoot.transform,
                new Vector3(0f, 0.040f, 0.155f), new Vector3(0.252f, 0.025f, 0.010f), red);
            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Left", agvRoot.transform,
                new Vector3(-0.121f, 0.040f, 0f), new Vector3(0.010f, 0.025f, 0.260f), red);
            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Right", agvRoot.transform,
                new Vector3(0.121f, 0.040f, 0f), new Vector3(0.010f, 0.025f, 0.260f), red);
            // Kontak bumper tetap dibaca oleh OverlapBox pada AGVSensors.
            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Switch_FL", agvRoot.transform,
                new Vector3(-0.060f, 0.040f, 0.145f), new Vector3(0.012f, 0.006f, 0.010f), black);
            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Switch_FR", agvRoot.transform,
                new Vector3(0.060f, 0.040f, 0.145f), new Vector3(0.012f, 0.006f, 0.010f), black);
            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Switch_L", agvRoot.transform,
                new Vector3(-0.111f, 0.040f, 0f), new Vector3(0.010f, 0.006f, 0.012f), black);
            CreatePrimitiveChild(PrimitiveType.Cube, "Bumper_Switch_R", agvRoot.transform,
                new Vector3(0.111f, 0.040f, 0f), new Vector3(0.010f, 0.006f, 0.012f), black);

            // Roda di luar plat (penempatan 16 Nov): pusat roda ±0.108 m; motor N20 di bawah plat, y ±58–100 mm.
            Transform leftWheelPivot = new GameObject("Wheel_L").transform;
            leftWheelPivot.SetParent(agvRoot.transform, false);
            leftWheelPivot.localPosition = new Vector3(-0.108f, 0.030f, 0f);
            GameObject leftWheelMesh = CreatePrimitiveChild(PrimitiveType.Cylinder, "Wheel_L_Mesh",
                leftWheelPivot, Vector3.zero, new Vector3(0.060f, 0.010f, 0.060f), black);
            leftWheelMesh.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

            Transform rightWheelPivot = new GameObject("Wheel_R").transform;
            rightWheelPivot.SetParent(agvRoot.transform, false);
            rightWheelPivot.localPosition = new Vector3(0.108f, 0.030f, 0f);
            GameObject rightWheelMesh = CreatePrimitiveChild(PrimitiveType.Cylinder, "Wheel_R_Mesh",
                rightWheelPivot, Vector3.zero, new Vector3(0.060f, 0.010f, 0.060f), black);
            rightWheelMesh.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

            CreatePrimitiveChild(PrimitiveType.Cube, "Motor_L", agvRoot.transform,
                new Vector3(-0.079f, 0.030f, 0f), new Vector3(0.042f, 0.010f, 0.012f), metal);
            CreatePrimitiveChild(PrimitiveType.Cube, "Motor_R", agvRoot.transform,
                new Vector3(0.079f, 0.030f, 0f), new Vector3(0.042f, 0.010f, 0.012f), metal);

            string[] casterNames = { "Caster_FL", "Caster_FR", "Caster_BL", "Caster_BR" };
            Vector3[] casterOffsets =
            {
                new Vector3(-0.075f, 0.010f, 0.125f),
                new Vector3(0.075f, 0.010f, 0.125f),
                new Vector3(-0.075f, 0.010f, -0.125f),
                new Vector3(0.075f, 0.010f, -0.125f)
            };
            for (int i = 0; i < casterOffsets.Length; i++)
            {
                CreatePrimitiveChild(PrimitiveType.Sphere, casterNames[i], agvRoot.transform,
                    casterOffsets[i], Vector3.one * 0.020f, metal);
            }

            CreatePrimitiveChild(PrimitiveType.Cube, "Load_Cell", agvRoot.transform,
                new Vector3(0f, 0.145f, 0f), new Vector3(0.012f, 0.005f, 0.060f), metal);
            GameObject tray = CreatePrimitiveChild(PrimitiveType.Cube, "Tray", agvRoot.transform,
                new Vector3(0f, 0.150f, 0f), new Vector3(0.190f, 0.005f, 0.280f), deck);
            // Bibir setinggi 10 mm dari permukaan tray, dengan parent berskala satu.
            Transform trayRim = new GameObject("Tray_Rim").transform;
            trayRim.SetParent(agvRoot.transform, false);
            CreatePrimitiveChild(PrimitiveType.Cube, "Tray_Lip_F", trayRim,
                new Vector3(0f, 0.1575f, 0.138f), new Vector3(0.190f, 0.010f, 0.004f), deck);
            CreatePrimitiveChild(PrimitiveType.Cube, "Tray_Lip_B", trayRim,
                new Vector3(0f, 0.1575f, -0.138f), new Vector3(0.190f, 0.010f, 0.004f), deck);
            CreatePrimitiveChild(PrimitiveType.Cube, "Tray_Lip_L", trayRim,
                new Vector3(-0.093f, 0.1575f, 0f), new Vector3(0.004f, 0.010f, 0.272f), deck);
            CreatePrimitiveChild(PrimitiveType.Cube, "Tray_Lip_R", trayRim,
                new Vector3(0.093f, 0.1575f, 0f), new Vector3(0.004f, 0.010f, 0.272f), deck);

            GameObject payloadVisual = CreatePrimitiveChild(PrimitiveType.Cube, "PayloadBox_Visual",
                agvRoot.transform, new Vector3(0f, 0.2125f, 0f),
                new Vector3(0.150f, 0.120f, 0.160f), new Color(0.20f, 0.58f, 0.92f));
            payloadVisual.SetActive(false);

            CreatePrimitiveChild(PrimitiveType.Cylinder, "EStop", agvRoot.transform,
                new Vector3(-0.070f, 0.160f, -0.120f), new Vector3(0.022f, 0.005f, 0.022f), red, true);
            GameObject phoneMount = CreatePrimitiveChild(PrimitiveType.Cube, "Phone_Mount",
                agvRoot.transform, new Vector3(0f, 0.165f, -0.110f),
                new Vector3(0.080f, 0.010f, 0.165f), black);
            phoneMount.transform.localRotation = Quaternion.Euler(25f, 0f, 0f);

            CreatePrimitiveChild(PrimitiveType.Cube, "IR_Array", agvRoot.transform,
                new Vector3(0f, 0.008f, 0.100f), new Vector3(0.105f, 0.006f, 0.015f), black);
            for (int i = 0; i < 8; i++)
            {
                CreatePrimitiveChild(PrimitiveType.Cube, "IR_Channel_" + (i + 1), agvRoot.transform,
                    new Vector3((i - 3.5f) * 0.0127f, 0.0045f, 0.100f),
                    new Vector3(0.006f, 0.001f, 0.006f), pcb);
            }
            string[] tofNames = { "ToF_L", "ToF_C", "ToF_R" };
            for (int i = 0; i < 3; i++)
            {
                CreatePrimitiveChild(PrimitiveType.Cube, tofNames[i], agvRoot.transform,
                    new Vector3((i - 1) * 0.060f, 0.060f, 0.150f),
                    new Vector3(0.025f, 0.011f, 0.004f), pcb);
            }
            CreatePrimitiveChild(PrimitiveType.Cube, "RFID_RC522", agvRoot.transform,
                new Vector3(0f, 0.030f, 0f), new Vector3(0.040f, 0.003f, 0.060f), pcb);

            // Delapan LED IF-32 tetap dikendalikan melalui statusLedRenderers.
            Vector3[] ledPositions =
            {
                new Vector3(-0.060f, 0.145f, 0.137f), new Vector3(0.060f, 0.145f, 0.137f),
                new Vector3(0.092f, 0.145f, 0.070f), new Vector3(0.092f, 0.145f, -0.070f),
                new Vector3(0.060f, 0.145f, -0.137f), new Vector3(-0.060f, 0.145f, -0.137f),
                new Vector3(-0.092f, 0.145f, -0.070f), new Vector3(-0.092f, 0.145f, 0.070f)
            };
            Renderer[] ledRenderers = new Renderer[8];
            for (int i = 0; i < ledPositions.Length; i++)
            {
                GameObject led = CreatePrimitiveChild(PrimitiveType.Sphere, "LED_" + (i + 1),
                    agvRoot.transform, ledPositions[i], Vector3.one * 0.005f,
                    new Color(0.10f, 0.92f, 0.28f), true);
                ledRenderers[i] = led.GetComponent<Renderer>();
            }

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

            // Geometri dari penempatan 16 Nov; wheelTrackM diganti hasil ukur setelah motor terpasang.
            kinematics.bodyWidthM = 0.20f;
            kinematics.wheelTrackM = 0.216f;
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

            // Post-processing URP dipulihkan setiap kali builder dijalankan.
            mainCam.allowHDR = true;
            var cameraData = mainCam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            if (cameraData == null)
                cameraData = mainCam.gameObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            cameraData.renderPostProcessing = true;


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
            dirLight.shadows = LightShadows.Soft;
            dirLight.shadowStrength = 0.70f;
            dirLight.shadowBias = 0.02f;
            dirLight.shadowNormalBias = 0.10f;

            // Cahaya lingkungan netral menjaga dek dan sensor tetap terbaca.
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.42f, 0.46f, 0.52f);
            RenderSettings.ambientEquatorColor = new Color(0.25f, 0.28f, 0.32f);
            RenderSettings.ambientGroundColor = new Color(0.12f, 0.13f, 0.15f);

        }
    }
}
#endif
