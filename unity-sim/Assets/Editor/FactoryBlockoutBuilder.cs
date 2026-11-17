#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using AGV.Environment.Decor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace AGV.EditorTools
{
    /// <summary>Blockout pabrik primitif, terpisah dari arena dan seluruh komponen fungsional AGV.</summary>
    public static class FactoryBlockoutBuilder
    {
        const string Folder = "Assets/Settings/Decor";
        static int _layer;
        static Material _concrete, _metal, _dark, _yellow, _blue, _raw, _box, _green, _redOff, _amberOff, _white, _belt;

        [MenuItem("Tools/AGV/Build Factory Blockout", false, 10)]
        public static void Build()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("Bangun blockout di Edit Mode.");
            _layer = LayerMask.NameToLayer("Decor");
            if (_layer < 0) throw new InvalidOperationException("Layer Decor belum tersedia.");
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Settings", "Decor");
            var old = GameObject.Find("Env_Factory");
            if (old != null) Undo.DestroyObjectImmediate(old);
            // Rak generik lama adalah visual saja; penggantinya berada di root yang bertahan saat rebuild.
            var legacy = GameObject.Find("Stations_4_Racks_OutsideMargin");
            if (legacy != null) Undo.DestroyObjectImmediate(legacy);
            var root = Group("Env_Factory", null, Vector3.zero);
            Undo.RegisterCreatedObjectUndo(root.gameObject, "Bangun blockout pabrik");
            Materials();

            Floor(root);
            Rack(root, "Env_Rack_01", new Vector3(-0.58f, 0f, 0.46f), 0.34f, false);
            Dock(root);
            Conveyor(root);
            Machine(root);
            Rack(root, "Env_Rack_02", new Vector3(3.39f, 0f, 2.40f), 0.58f, true);
            StackLight(root, "Env_StackLight_01", new Vector3(-0.40f, 0f, 0.85f), 0.38f);
            StackLight(root, "Env_StackLight_02", new Vector3(3.20f, 0f, 0.95f), 0.38f);
            StackLight(root, "Env_StackLight_03", new Vector3(-0.40f, 0f, 2.73f), 0.62f);
            StackLight(root, "Env_StackLight_04", new Vector3(3.20f, 0f, 2.73f), 0.62f);
            Backdrop(root);
            Barrier(root, "Env_Barrier_01", new Vector3(-0.43f, 0f, 1.68f), 0.68f, 0f);
            Barrier(root, "Env_Barrier_02", new Vector3(3.23f, 0f, 1.68f), 0.68f, 0f);
            Barrier(root, "Env_Barrier_03", new Vector3(1.40f, 0f, -0.44f), 1.00f, 90f);
            Barrier(root, "Env_Barrier_04", new Vector3(1.40f, 0f, 3.18f), 0.85f, 90f);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Selection.activeGameObject = root.gameObject;
            Debug.Log("[FactoryBlockout] Blockout pabrik selesai: empat kelompok animasi, seluruh objek pada Decor tanpa collider.");
        }

        static Material Mat(string name, Color color, float emission = 0f)
        {
            string path = Folder + "/" + name + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.color = color;
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", 0.08f);
            mat.globalIlluminationFlags = emission > 0f
                ? MaterialGlobalIlluminationFlags.BakedEmissive
                : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            if (emission > 0f) mat.SetColor("_EmissionColor", color * emission);
            else mat.SetColor("_EmissionColor", Color.black);
            MaterialEditor.FixupEmissiveFlag(mat);
            if (emission > 0f) mat.EnableKeyword("_EMISSION");
            else mat.DisableKeyword("_EMISSION");
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static void Materials()
        {
            _concrete = Mat("Env_Concrete", new Color(0.35f, 0.38f, 0.41f));
            _metal = Mat("Env_Metal", new Color(0.61f, 0.66f, 0.69f));
            _dark = Mat("Env_DarkMetal", new Color(0.10f, 0.13f, 0.16f));
            _yellow = Mat("Env_SafetyYellow", new Color(0.98f, 0.71f, 0.06f));
            _blue = Mat("Env_MachineBlue", new Color(0.16f, 0.36f, 0.48f));
            _raw = Mat("Env_RawBox", new Color(0.33f, 0.52f, 0.62f));
            _box = Mat("Env_Cardboard", new Color(0.63f, 0.45f, 0.26f));
            _green = Mat("Env_GreenOn", new Color(0.08f, 0.92f, 0.24f), 1.6f);
            _redOff = Mat("Env_RedOff", new Color(0.20f, 0.035f, 0.025f));
            _amberOff = Mat("Env_AmberOff", new Color(0.22f, 0.13f, 0.025f));
            _white = Mat("Env_LampWhite", new Color(0.94f, 0.96f, 0.90f), 1.5f);
            _belt = Mat("Env_Belt", Color.white);
            string path = Folder + "/Env_BeltPattern.asset";
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null)
            {
                texture = new Texture2D(16, 64, TextureFormat.RGBA32, false);
                texture.name = "Env_BeltPattern";
                var pixels = new Color[16 * 64];
                for (int y = 0; y < 64; y++)
                    for (int x = 0; x < 16; x++)
                        pixels[y * 16 + x] = y % 16 < 3 ? new Color(0.43f, 0.49f, 0.53f) : new Color(0.12f, 0.16f, 0.19f);
                texture.SetPixels(pixels);
                texture.wrapMode = TextureWrapMode.Repeat;
                texture.filterMode = FilterMode.Bilinear;
                texture.Apply();
                AssetDatabase.CreateAsset(texture, path);
            }
            _belt.SetTexture("_BaseMap", texture);
            _belt.SetTextureOffset("_BaseMap", Vector2.zero);
            EditorUtility.SetDirty(_belt);
        }

        static Transform Group(string name, Transform parent, Vector3 position)
        {
            var obj = new GameObject(name);
            obj.layer = _layer;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position;
            return obj.transform;
        }

        static Transform Part(Transform parent, string name, PrimitiveType type, Vector3 p, Vector3 scale, Material mat)
        {
            var obj = GameObject.CreatePrimitive(type);
            obj.name = name;
            obj.layer = _layer;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = p;
            obj.transform.localScale = scale;
            UnityEngine.Object.DestroyImmediate(obj.GetComponent<Collider>());
            var renderer = obj.GetComponent<Renderer>();
            renderer.sharedMaterial = mat;
            // Environment tidak melempar bayangan ke jalur hitam atau penanda RFID.
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return obj.transform;
        }

        static Transform Box(Transform parent, string name, Vector3 p, Vector3 size, Material mat)
        {
            return Part(parent, name, PrimitiveType.Cube, p, size, mat);
        }

        static void Label(Transform parent, string name, Vector3 p, string text, float width = 0.31f)
        {
            var plate = Group(name, parent, p);
            plate.rotation = Camera.main.transform.rotation;
            Box(plate, "Env_Plate_01", new Vector3(0f, 0f, 0.003f), new Vector3(width, 0.050f, 0.012f), _blue);
            var go = Group("Env_Text_01", plate, new Vector3(0f, 0f, -0.005f));
            var tm = go.gameObject.AddComponent<TextMesh>();
            tm.text = text;
            tm.characterSize = 0.006f;
            tm.fontSize = 44;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = new Color(0.95f, 0.97f, 0.98f);
            tm.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
        }

        static void Floor(Transform parent)
        {
            var group = Group("Env_Floor_01", parent, Vector3.zero);
            Box(group, "Env_FloorTile_01", new Vector3(-0.475f, -0.024f, 1.375f), new Vector3(0.95f, 0.012f, 4.35f), _concrete);
            Box(group, "Env_FloorTile_02", new Vector3(3.275f, -0.024f, 1.375f), new Vector3(0.95f, 0.012f, 4.35f), _concrete);
            Box(group, "Env_FloorTile_03", new Vector3(1.40f, -0.024f, -0.40f), new Vector3(2.80f, 0.012f, 0.80f), _concrete);
            Box(group, "Env_FloorTile_04", new Vector3(1.40f, -0.024f, 3.175f), new Vector3(2.80f, 0.012f, 0.75f), _concrete);
            var walkway = Group("Env_Walkway_01", parent, Vector3.zero);
            int n = 1;
            foreach (float offset in new[] { 0.07f, 0.36f })
            {
                float span = 2.80f + offset * 2f;
                Box(walkway, "Env_YellowLine_" + (n++).ToString("D2"), new Vector3(1.40f, -0.0165f, -offset), new Vector3(span, 0.002f, 0.055f), _yellow);
                Box(walkway, "Env_YellowLine_" + (n++).ToString("D2"), new Vector3(1.40f, -0.0165f, 2.80f + offset), new Vector3(span, 0.002f, 0.055f), _yellow);
                Box(walkway, "Env_YellowLine_" + (n++).ToString("D2"), new Vector3(-offset, -0.0165f, 1.40f), new Vector3(0.055f, 0.002f, span), _yellow);
                Box(walkway, "Env_YellowLine_" + (n++).ToString("D2"), new Vector3(2.80f + offset, -0.0165f, 1.40f), new Vector3(0.055f, 0.002f, span), _yellow);
            }
        }

        static void Rack(Transform parent, string name, Vector3 p, float height, bool finished)
        {
            var g = Group(name, parent, p);
            int n = 1;
            foreach (float x in new[] { -0.145f, 0.145f })
                foreach (float z in new[] { -0.285f, 0.285f })
                    Box(g, "Env_RackPost_" + (n++).ToString("D2"), new Vector3(x, height * 0.5f, z), new Vector3(0.025f, height, 0.025f), _metal);
            float lower = finished ? 0.12f : 0.08f;
            float upper = finished ? 0.36f : 0.22f;
            Box(g, "Env_Shelf_01", new Vector3(0f, lower, 0f), new Vector3(0.32f, 0.018f, 0.62f), _dark);
            Box(g, "Env_Shelf_02", new Vector3(0f, upper, 0f), new Vector3(0.32f, 0.018f, 0.62f), _dark);
            n = 1;
            foreach (float shelf in new[] { lower, upper })
                foreach (float z in new[] { -0.15f, 0.15f })
                {
                    float h = finished ? 0.13f : 0.09f;
                    var box = Group("Env_Box_" + (n++).ToString("D2"), g, new Vector3(0f, shelf + 0.01f + h * 0.5f, z));
                    Box(box, "Env_Carton_01", Vector3.zero, new Vector3(0.21f, h, 0.21f), finished ? _box : _raw);
                    Box(box, "Env_PackingBand_01", new Vector3(0f, h * 0.5f + 0.001f, 0f), new Vector3(0.025f, 0.002f, 0.215f), _yellow);
                }
            Label(g, "Env_Label_01", new Vector3(0f, height + 0.015f, -0.29f), finished ? "I / BARANG JADI" : "A / BAHAN BAKU");
        }

        static void Dock(Transform parent)
        {
            var g = Group("Env_ChargeDock_01", parent, new Vector3(-0.54f, 0f, 1.05f));
            Box(g, "Env_DockBase_01", new Vector3(0f, 0.035f, 0f), new Vector3(0.28f, 0.07f, 0.25f), _dark);
            Box(g, "Env_DockBack_01", new Vector3(-0.11f, 0.10f, 0f), new Vector3(0.035f, 0.16f, 0.25f), _blue);
            Box(g, "Env_Contact_01", new Vector3(0.14f, 0.06f, -0.06f), new Vector3(0.018f, 0.035f, 0.035f), _metal);
            Box(g, "Env_Contact_02", new Vector3(0.14f, 0.06f, 0.06f), new Vector3(0.018f, 0.035f, 0.035f), _metal);
            Label(g, "Env_Label_01", new Vector3(0f, 0.20f, 0f), "A / HOME");
        }

        static void Conveyor(Transform parent)
        {
            var g = Group("Env_Conveyor_01", parent, new Vector3(3.40f, 0f, 0.55f));
            int n = 1;
            foreach (float x in new[] { -0.13f, 0.13f })
                foreach (float z in new[] { -0.27f, 0.27f })
                    Box(g, "Env_ConveyorLeg_" + (n++).ToString("D2"), new Vector3(x, 0.10f, z), new Vector3(0.035f, 0.20f, 0.035f), _metal);
            Box(g, "Env_ConveyorBase_01", new Vector3(0f, 0.225f, 0f), new Vector3(0.35f, 0.065f, 0.72f), _blue);
            Box(g, "Env_ConveyorRail_01", new Vector3(-0.168f, 0.275f, 0f), new Vector3(0.018f, 0.035f, 0.72f), _metal);
            Box(g, "Env_ConveyorRail_02", new Vector3(0.168f, 0.275f, 0f), new Vector3(0.018f, 0.035f, 0.72f), _metal);
            var belt = Box(g, "Env_BeltSurface_01", new Vector3(0f, 0.27f, 0f), new Vector3(0.30f, 0.012f, 0.67f), _belt);
            n = 1;
            foreach (float z in new[] { -0.33f, 0.33f })
            {
                var roller = Part(g, "Env_Roller_" + (n++).ToString("D2"), PrimitiveType.Cylinder, new Vector3(0f, 0.25f, z), new Vector3(0.045f, 0.15f, 0.045f), _metal);
                roller.localRotation = Quaternion.Euler(0f, 0f, 90f);
            }
            var motion = g.gameObject.AddComponent<DecorConstantMotion>();
            motion.beltRenderer = belt.GetComponent<Renderer>();
            motion.textureSpeed = new Vector2(0f, 0.03f);
            Label(g, "Env_Label_01", new Vector3(0f, 0.34f, -0.30f), "C / PROSES 1");
        }

        static void Machine(Transform parent)
        {
            var g = Group("Env_Machine_01", parent, new Vector3(-0.58f, 0f, 2.40f));
            Box(g, "Env_MachineBase_01", new Vector3(0f, 0.05f, 0f), new Vector3(0.42f, 0.10f, 0.58f), _dark);
            Box(g, "Env_MachineBody_01", new Vector3(0f, 0.27f, 0f), new Vector3(0.38f, 0.34f, 0.50f), _blue);
            Box(g, "Env_WorkTable_01", new Vector3(0f, 0.455f, 0f), new Vector3(0.44f, 0.03f, 0.56f), _metal);
            Box(g, "Env_MachinePost_01", new Vector3(-0.17f, 0.54f, 0.20f), new Vector3(0.04f, 0.17f, 0.04f), _dark);
            Box(g, "Env_MachinePost_02", new Vector3(0.17f, 0.54f, 0.20f), new Vector3(0.04f, 0.17f, 0.04f), _dark);
            Box(g, "Env_MachineArm_01", new Vector3(0f, 0.61f, 0.09f), new Vector3(0.38f, 0.035f, 0.28f), _blue);
            var spindle = Part(g, "Env_Spindle_01", PrimitiveType.Cylinder, new Vector3(0f, 0.535f, 0f), new Vector3(0.07f, 0.055f, 0.07f), _metal);
            Box(spindle, "Env_SpindleMark_01", new Vector3(0f, 0f, 0.49f), new Vector3(0.18f, 1.8f, 0.04f), _dark);
            var motion = g.gameObject.AddComponent<DecorConstantMotion>();
            motion.rotatingPart = spindle;
            motion.localAxis = Vector3.up;
            motion.degreesPerSecond = 35f;
            Label(g, "Env_Label_01", new Vector3(0f, 0.32f, -0.28f), "G / PROSES 2", 0.34f);
        }

        static void StackLight(Transform parent, string name, Vector3 p, float height)
        {
            var g = Group(name, parent, p);
            float pole = height - 0.145f;
            Part(g, "Env_LightBase_01", PrimitiveType.Cylinder, new Vector3(0f, 0.012f, 0f), new Vector3(0.08f, 0.012f, 0.08f), _dark);
            Part(g, "Env_LightPole_01", PrimitiveType.Cylinder, new Vector3(0f, pole * 0.5f, 0f), new Vector3(0.018f, pole * 0.5f, 0.018f), _metal);
            Part(g, "Env_GreenLens_01", PrimitiveType.Cylinder, new Vector3(0f, pole + 0.020f, 0f), new Vector3(0.055f, 0.018f, 0.055f), _green);
            Part(g, "Env_AmberLens_01", PrimitiveType.Cylinder, new Vector3(0f, pole + 0.061f, 0f), new Vector3(0.055f, 0.018f, 0.055f), _amberOff);
            Part(g, "Env_RedLens_01", PrimitiveType.Cylinder, new Vector3(0f, pole + 0.102f, 0f), new Vector3(0.055f, 0.018f, 0.055f), _redOff);
            Part(g, "Env_LightCap_01", PrimitiveType.Cylinder, new Vector3(0f, pole + 0.133f, 0f), new Vector3(0.061f, 0.009f, 0.061f), _dark);
        }

        static void Backdrop(Transform parent)
        {
            var wall = Group("Env_Wall_01", parent, new Vector3(1.40f, 0f, 3.24f));
            Box(wall, "Env_WallPanel_01", new Vector3(0f, 0.33f, 0f), new Vector3(4.25f, 0.66f, 0.06f), _concrete);
            Box(wall, "Env_WallPlinth_01", new Vector3(0f, 0.065f, -0.045f), new Vector3(4.25f, 0.13f, 0.025f), _dark);
            Fan(parent, "Env_Fan_01", new Vector3(0.65f, 0.35f, 3.17f), 45f);
            Fan(parent, "Env_Fan_02", new Vector3(2.15f, 0.35f, 3.17f), 40f);
            CeilingLight(parent, "Env_CeilingLight_01", new Vector3(0.65f, 0.72f, 2.94f));
            CeilingLight(parent, "Env_CeilingLight_02", new Vector3(2.15f, 0.72f, 2.94f));
        }

        static void Fan(Transform parent, string name, Vector3 p, float speed)
        {
            var g = Group(name, parent, p);
            Box(g, "Env_FanHousing_01", new Vector3(0f, 0f, 0.018f), new Vector3(0.38f, 0.38f, 0.035f), _dark);
            var rotor = Group("Env_FanRotor_01", g, new Vector3(0f, 0f, -0.016f));
            var hub = Part(rotor, "Env_FanHub_01", PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.07f, 0.012f, 0.07f), _metal);
            hub.localRotation = Quaternion.Euler(90f, 0f, 0f);
            for (int i = 0; i < 4; i++)
            {
                var arm = Group("Env_BladePivot_" + (i + 1).ToString("D2"), rotor, Vector3.zero);
                arm.localRotation = Quaternion.Euler(0f, 0f, i * 90f + 20f);
                Box(arm, "Env_FanBlade_01", new Vector3(0.077f, 0f, 0f), new Vector3(0.13f, 0.044f, 0.015f), _metal);
            }
            var motion = g.gameObject.AddComponent<DecorConstantMotion>();
            motion.rotatingPart = rotor;
            motion.localAxis = Vector3.forward;
            motion.degreesPerSecond = speed;
        }

        static void CeilingLight(Transform parent, string name, Vector3 p)
        {
            var g = Group(name, parent, p);
            Box(g, "Env_LampBody_01", Vector3.zero, new Vector3(0.46f, 0.025f, 0.12f), _dark);
            Box(g, "Env_LampDiffuser_01", new Vector3(0f, -0.016f, 0f), new Vector3(0.40f, 0.006f, 0.085f), _white);
            Box(g, "Env_LampBracket_01", new Vector3(0f, 0.015f, 0.13f), new Vector3(0.018f, 0.015f, 0.28f), _metal);
        }

        static void Barrier(Transform parent, string name, Vector3 p, float length, float angle)
        {
            var g = Group(name, parent, p);
            g.localRotation = Quaternion.Euler(0f, angle, 0f);
            Box(g, "Env_BarrierPost_01", new Vector3(0f, 0.125f, -length * 0.5f), new Vector3(0.035f, 0.25f, 0.035f), _dark);
            Box(g, "Env_BarrierPost_02", new Vector3(0f, 0.125f, length * 0.5f), new Vector3(0.035f, 0.25f, 0.035f), _dark);
            Box(g, "Env_BarrierRail_01", new Vector3(0f, 0.11f, 0f), new Vector3(0.027f, 0.025f, length), _yellow);
            Box(g, "Env_BarrierRail_02", new Vector3(0f, 0.225f, 0f), new Vector3(0.027f, 0.025f, length), _yellow);
        }
    }
}
#endif
