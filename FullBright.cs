using System;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>Daylight everywhere, on your screen only.</summary>
    public static class FullBright
    {
        public static bool Enabled { get; private set; }

        private static GameObject sun;
        private static AmbientMode mode;
        private static Color ambient;
        private static float intensity;
        private static bool fog;

        public static void Set(bool on)
        {
            if (on == Enabled) return;
            Enabled = on;
            try
            {
                if (on)
                {
                    mode = RenderSettings.ambientMode;
                    ambient = RenderSettings.ambientLight;
                    intensity = RenderSettings.ambientIntensity;
                    fog = RenderSettings.fog;
                    sun = new GameObject("TavernCheats Sun");
                    Object.DontDestroyOnLoad(sun);
                    sun.transform.rotation = Quaternion.Euler(55f, 30f, 0f);
                    Light light = sun.AddComponent<Light>();
                    light.type = LightType.Directional;
                    light.intensity = 0.8f;
                    light.color = new Color(1f, 0.96f, 0.9f);
                    light.shadows = LightShadows.None;
                    Update();
                }
                else
                {
                    RenderSettings.ambientMode = mode;
                    RenderSettings.ambientLight = ambient;
                    RenderSettings.ambientIntensity = intensity;
                    RenderSettings.fog = fog;
                    if (sun != null) Object.Destroy(sun);
                }
            }
            catch (Exception e) { MelonLogger.Warning("Full bright: " + e.Message); }
        }

        // The day cycle keeps writing these, so put them back every frame.
        public static void Update()
        {
            if (!Enabled) return;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.85f, 0.85f, 0.85f);
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.fog = false;
        }
    }
}
