using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>
    /// Temporary, per-renderer material instances used only for ray-target feedback.
    /// Shared materials are restored when the target changes or Ray Grab is disabled.
    /// </summary>
    internal sealed class ItemHighlighter
    {
        private sealed class MaterialState
        {
            public Material Material;
            public string ColorProperty;
            public Color Color;
            public bool HasEmission;
            public Color Emission;
            public bool EmissionKeyword;
        }

        private sealed class RendererState
        {
            public Renderer Renderer;
            public Il2CppReferenceArray<Material> OriginalMaterials;
            public readonly List<MaterialState> Materials = new List<MaterialState>();
        }

        private static readonly Color Tint = new Color(1f, 0.78f, 0.12f, 1f);
        private static readonly Color Emission = new Color(1f, 0.48f, 0.03f, 1f);
        private readonly List<RendererState> states = new List<RendererState>();
        private readonly HashSet<int> addedRenderers = new HashSet<int>();
        private int primaryId;
        private int secondaryId;

        public void SetTarget(Interactable primary, Interactable secondary)
        {
            int primaryKey = Key(primary);
            int secondaryKey = Key(secondary);
            if (primaryKey == primaryId && secondaryKey == secondaryId && states.Count > 0) return;
            Clear();
            primaryId = primaryKey;
            secondaryId = secondaryKey;
            if (primaryKey != 0) Add(primary);
            if (secondaryKey != 0 && secondaryKey != primaryKey) Add(secondary);
        }

        public void Clear()
        {
            for (int i = 0; i < states.Count; i++)
            {
                RendererState state = states[i];
                try
                {
                    for (int j = 0; j < state.Materials.Count; j++)
                    {
                        MaterialState material = state.Materials[j];
                        if ((Object)(object)material.Material == (Object)null) continue;
                        if (material.ColorProperty != null)
                            material.Material.SetColor(material.ColorProperty, material.Color);
                        if (material.HasEmission)
                        {
                            material.Material.SetColor("_EmissionColor", material.Emission);
                            if (material.EmissionKeyword) material.Material.EnableKeyword("_EMISSION");
                            else material.Material.DisableKeyword("_EMISSION");
                        }
                    }
                    if ((Object)(object)state.Renderer != (Object)null && state.OriginalMaterials != null)
                        state.Renderer.sharedMaterials = state.OriginalMaterials;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("Ray Grab highlight restore failed: " + e.Message);
                }
            }
            states.Clear();
            addedRenderers.Clear();
            primaryId = 0;
            secondaryId = 0;
        }

        private static int Key(Interactable value)
        {
            return value == null ? 0 : ((Object)value).GetInstanceID();
        }

        private void Add(Interactable target)
        {
            if (target == null) return;
            try
            {
                var renderers = target.GetComponentsInChildren<Renderer>(true);
                if (renderers == null) return;
                foreach (Renderer renderer in renderers)
                {
                    if ((Object)(object)renderer == (Object)null) continue;
                    // A dock can contain the pickup being highlighted. Do not
                    // capture the same renderer twice, or restoration can put
                    // the second, already-tinted material back on screen.
                    if (!addedRenderers.Add(((Object)renderer).GetInstanceID())) continue;
                    try
                    {
                        Il2CppReferenceArray<Material> original = renderer.sharedMaterials;
                        Il2CppReferenceArray<Material> instantiated = renderer.materials;
                        if (instantiated == null) continue;
                        var state = new RendererState { Renderer = renderer, OriginalMaterials = original };
                        foreach (Material material in instantiated)
                        {
                            if ((Object)(object)material == (Object)null) continue;
                            var materialState = new MaterialState { Material = material };
                            if (material.HasProperty("_Color"))
                            {
                                materialState.ColorProperty = "_Color";
                                materialState.Color = material.GetColor("_Color");
                                Color tinted = Color.Lerp(materialState.Color, Tint, 0.42f);
                                tinted.a = materialState.Color.a;
                                material.SetColor("_Color", tinted);
                            }
                            else if (material.HasProperty("_BaseColor"))
                            {
                                materialState.ColorProperty = "_BaseColor";
                                materialState.Color = material.GetColor("_BaseColor");
                                Color tinted = Color.Lerp(materialState.Color, Tint, 0.42f);
                                tinted.a = materialState.Color.a;
                                material.SetColor("_BaseColor", tinted);
                            }
                            if (material.HasProperty("_EmissionColor"))
                            {
                                materialState.HasEmission = true;
                                materialState.Emission = material.GetColor("_EmissionColor");
                                materialState.EmissionKeyword = material.IsKeywordEnabled("_EMISSION");
                                material.SetColor("_EmissionColor", Emission);
                                material.EnableKeyword("_EMISSION");
                            }
                            state.Materials.Add(materialState);
                        }
                        if (state.Materials.Count > 0) states.Add(state);
                    }
                    catch (Exception e)
                    {
                        MelonLogger.Warning("Ray Grab highlight skipped a renderer: " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab highlight failed: " + e.Message);
            }
        }
    }
}
