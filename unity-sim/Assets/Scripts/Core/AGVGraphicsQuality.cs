using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace AGV.Core
{
    /// <summary>
    /// Pengaturan kualitas rendering HD runtime yang non-destruktif untuk scene <c>Coba.unity</c>.
    /// Tidak mengubah aset scene/project terserialisasi dan tidak menambah GameObject maupun
    /// memodifikasi posisi/warna lampu serta kamera.
    /// </summary>
    public static class AGVGraphicsQuality
    {
        private static bool _sceneHookRegistered = false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitializeRuntimeGraphicsQuality()
        {
            if (!_sceneHookRegistered)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                _sceneHookRegistered = true;
            }

            ApplyRuntimeGraphicsQuality();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyRuntimeGraphicsQuality();
        }

        /// <summary>
        /// Menerapkan MSAA 4x, Anisotropic Filtering penuh, Soft Shadows resolusi tinggi,
        /// serta mengaktifkan HDR &amp; MSAA pada kamera utama setelah scene dimuat.
        /// </summary>
        public static void ApplyRuntimeGraphicsQuality()
        {
            // 1. Anti-Aliasing & Ketajaman Tekstur
            QualitySettings.antiAliasing = 4;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;

            // 2. Soft Shadows Resolusi Tinggi
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            QualitySettings.shadowCascades = 4;
            QualitySettings.shadowDistance = 20f;

            Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            for (int i = 0; i < lights.Length; i++)
            {
                Light light = lights[i];
                if (light != null && light.type == LightType.Directional)
                {
                    light.shadows = LightShadows.Soft;
                    light.shadowStrength = 0.55f;
                    light.shadowBias = 0.015f;
                    light.shadowNormalBias = 0.15f;
                }
            }

            // 3. Kamera HDR & MSAA (tanpa mengubah transform, FOV, clearFlags, atau backgroundColor)
            Camera mainCam = Camera.main;
            if (mainCam == null)
            {
                mainCam = UnityEngine.Object.FindFirstObjectByType<Camera>();
            }
            if (mainCam != null)
            {
                mainCam.allowHDR = true;
                mainCam.allowMSAA = true;
            }

            // 4. Safeguard URP khusus Standalone Player agar tidak menandai aset URP dirty di Editor
            if (!Application.isEditor && GraphicsSettings.currentRenderPipeline != null)
            {
                try
                {
                    RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
                    TrySetMemberValue(pipeline, "msaaSampleCount", 4);
                    TrySetMemberValue(pipeline, "supportsHDR", true);
                    TrySetMemberValue(pipeline, "shadowDistance", 20f);
                    TrySetMemberValue(pipeline, "shadowCascadeCount", 4);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AGVGraphicsQuality] Penyesuaian URP Player dilewati: {ex.Message}");
                }
            }
        }

        private static void TrySetMemberValue(object target, string memberName, object value)
        {
            if (target == null) return;
            Type type = target.GetType();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            PropertyInfo prop = type.GetProperty(memberName, flags);
            if (prop != null && prop.CanWrite)
            {
                object converted = ConvertToTargetType(value, prop.PropertyType);
                prop.SetValue(target, converted);
                return;
            }

            FieldInfo field = type.GetField(memberName, flags);
            if (field != null)
            {
                object converted = ConvertToTargetType(value, field.FieldType);
                field.SetValue(target, converted);
            }
        }

        private static object ConvertToTargetType(object value, Type targetType)
        {
            if (value == null) return null;
            if (targetType.IsInstanceOfType(value)) return value;
            if (targetType.IsEnum)
            {
                return Enum.ToObject(targetType, Convert.ToInt32(value));
            }
            return Convert.ChangeType(value, targetType);
        }
    }
}
