using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>Replaces the shapes and materials of loose ore. Visual and client-side only.</summary>
    public static class OreSwap
    {
        private sealed class Look
        {
            public string Name;          // matched against the game's material / object names
            public float Metallic, Gloss, GlossScale, Bump;
        }

        // Values come from the ore material. The diffuse texture supplies the colour;
        // a white material tint prevents it from being darkened a second time.
        private static readonly Look[] Looks =
        {
            new Look { Name = "iron", Metallic = 0.908f, Gloss = 0.543f, GlossScale = 0.531f, Bump = 0.75f },
            new Look { Name = "stone", Metallic = 0f, Gloss = 0.5f, GlossScale = 1f, Bump = 1f },
        };

        private sealed class Replacement
        {
            public MeshRenderer Renderer;
            public MeshFilter Filter;
            public Mesh OriginalMesh;
            public Material OriginalMaterial;
            public bool WasEnabled;
        }

        private sealed class Swapped
        {
            public Pickup Pickup;
            public readonly List<Replacement> Replacements = new List<Replacement>();
        }

        private const float ScanSeconds = 3f;
        private static readonly Dictionary<int, Swapped> swapped = new Dictionary<int, Swapped>();
        private static readonly Dictionary<string, Mesh> meshes = new Dictionary<string, Mesh>();
        private static readonly Dictionary<string, Material> materials = new Dictionary<string, Material>();
        private static readonly HashSet<string> logged = new HashSet<string>();
        private static Texture2D normal;
        private static Texture2D diffuse;
        private static float nextScan;

        public static bool Enabled { get; private set; } = true;
        public static Action<string> Notify;

        public static void Set(bool on)
        {
            Enabled = on;
            nextScan = 0f;
            if (on) return;
            foreach (Swapped state in swapped.Values) Restore(state);
            swapped.Clear();
        }

        public static void Update()
        {
            if (!Enabled || Time.unscaledTime < nextScan) return;
            nextScan = Time.unscaledTime + ScanSeconds;
            try { Scan(); }
            catch (Exception e) { MelonLogger.Warning("Ore swap: " + e.Message); }
        }

        // Finds ore by its item name, so it does not depend on the game's mesh names.
        private static void Scan()
        {
            int changed = 0;
            foreach (Pickup pickup in Object.FindObjectsOfType<Pickup>())
            {
                if (pickup == null || swapped.ContainsKey(pickup.GetInstanceID())) continue;
                string item = (pickup.Item != null ? pickup.Item.name : pickup.name).ToLowerInvariant();
                foreach (Look look in Looks)
                {
                    bool matches = item.Contains(look.Name + " ore");
                    if (look.Name == "stone" && item.Contains("stone") && item.Contains("ore")) matches = true;
                    if (!matches) continue;
                    if (Apply(pickup, look)) changed++;
                    break;
                }
            }
            if (changed > 0) Notify?.Invoke("Ore swap: changed " + changed + " ore");
        }

        private static bool Apply(Pickup pickup, Look look)
        {
            var state = new Swapped { Pickup = pickup };
            try
            {
                var candidates = new List<Replacement>();
                foreach (MeshRenderer renderer in pickup.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer == null || !renderer.enabled || renderer.sharedMaterial == null) continue;
                    // Leave anything docked on the ore, and any text, alone.
                    if (renderer.GetComponentInParent<Pickup>() != pickup) continue;
                    MeshFilter filter = renderer.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null) continue;
                    string shaderName = renderer.sharedMaterial.shader != null ? renderer.sharedMaterial.shader.name : "";
                    if (shaderName.Contains("TextMesh")) continue;
                    candidates.Add(new Replacement
                    {
                        Renderer = renderer,
                        Filter = filter,
                        OriginalMesh = filter.sharedMesh,
                        OriginalMaterial = renderer.sharedMaterial,
                        WasEnabled = renderer.enabled,
                    });
                }

                if (candidates.Count == 0)
                {
                    if (logged.Add("none:" + pickup.name)) MelonLogger.Msg("Ore swap: no mesh found on " + pickup.name);
                    return false;
                }

                // Use one renderer, not all four embedded shapes at once. The
                // largest original mesh is the best candidate for the ore body;
                // any other original mesh renderers are hidden only while active.
                Replacement primary = candidates[0];
                for (int i = 1; i < candidates.Count; i++)
                    if (candidates[i].Filter.sharedMesh.vertexCount > primary.Filter.sharedMesh.vertexCount)
                        primary = candidates[i];

                string shape = ShapeFor(pickup, primary.Filter.sharedMesh, look);
                Mesh mesh = BuildMesh(shape);
                if (mesh == null) return false;
                Material material = BuildMaterial(look, primary.OriginalMaterial);
                if (logged.Add(primary.Filter.sharedMesh.name + primary.Renderer.sharedMaterial.name + shape))
                    MelonLogger.Msg("Ore swap: replacing mesh '" + primary.Filter.sharedMesh.name + "' material '" +
                        primary.Renderer.sharedMaterial.name + "' with one '" + shape + "' model");

                foreach (Replacement replacement in candidates)
                {
                    state.Replacements.Add(replacement);
                    if (replacement == primary)
                    {
                        replacement.Filter.sharedMesh = mesh;
                        replacement.Renderer.sharedMaterial = material;
                    }
                    else
                    {
                        replacement.Renderer.enabled = false;
                    }
                }
                swapped[pickup.GetInstanceID()] = state;
                return true;
            }
            catch
            {
                Restore(state);
                throw;
            }
        }

        private static void Restore(Swapped state)
        {
            foreach (Replacement replacement in state.Replacements)
            {
                if (replacement.Filter != null) replacement.Filter.sharedMesh = replacement.OriginalMesh;
                if (replacement.Renderer != null)
                {
                    replacement.Renderer.sharedMaterial = replacement.OriginalMaterial;
                    replacement.Renderer.enabled = replacement.WasEnabled;
                }
            }
        }

        private static string ShapeFor(Pickup pickup, Mesh source, Look look)
        {
            string text = ((source != null ? source.name : "") + " " + (pickup.name ?? "")).ToLowerInvariant();
            if (look.Name == "stone")
                return text.Contains("02") ? "ore_stone_02_geo" : "ore_stone_01_geo";
            return text.Contains("02") ? "ore_metal_02_geo" : "ore_metal_01_geo";
        }

        private static byte[] Unpack(string data)
        {
            var raw = new MemoryStream();
            using (var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(data)), CompressionMode.Decompress))
                zip.CopyTo(raw);
            return raw.ToArray();
        }

        private static Mesh BuildMesh(string name)
        {
            Mesh mesh;
            if (meshes.TryGetValue(name, out mesh) && mesh != null) return mesh;

            string data = OreAssets.Mesh(name);
            if (string.IsNullOrEmpty(data)) return null;
            byte[] b = Unpack(data);
            if (b.Length < 8) throw new InvalidDataException("Ore mesh data is too short: " + name);
            int count = BitConverter.ToInt32(b, 0), indexCount = BitConverter.ToInt32(b, 4);
            if (count < 0 || indexCount < 0 || b.Length < 8 + count * 48 + indexCount * 2)
                throw new InvalidDataException("Ore mesh data is incomplete: " + name);

            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var uv = new Vector2[count];
            var tangents = new Vector4[count];
            Func<int, float> f = at => BitConverter.ToSingle(b, at);
            for (int i = 0; i < count; i++)
            {
                int o = 8 + i * 48;
                positions[i] = new Vector3(f(o), f(o + 4), f(o + 8));
                normals[i] = new Vector3(f(o + 12), f(o + 16), f(o + 20));
                uv[i] = new Vector2(f(o + 24), f(o + 28));
                tangents[i] = new Vector4(f(o + 32), f(o + 36), f(o + 40), f(o + 44));
            }
            var triangles = new int[indexCount];
            for (int i = 0; i < indexCount; i++) triangles[i] = BitConverter.ToUInt16(b, 8 + count * 48 + i * 2);

            mesh = new Mesh();
            mesh.name = name;
            mesh.hideFlags = HideFlags.HideAndDontSave;
            mesh.vertices = positions;
            mesh.normals = normals;
            mesh.uv = uv;
            mesh.tangents = tangents;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            meshes[name] = mesh;
            return mesh;
        }

        private static Texture2D NormalMap()
        {
            // Linear, so the directions are not gamma corrected.
            if (normal == null) normal = Load(OreAssets.Normal, OreAssets.NormalWidth, OreAssets.NormalHeight, true, false);
            return normal;
        }

        private static Texture2D DiffuseMap()
        {
            // The supplied atlas has meaningful-looking alpha values but is used as
            // an opaque ore colour map. Forcing alpha to 255 prevents black/transparent
            // patches when the game's shader uses alpha.
            if (diffuse == null) diffuse = Load(OreAssets.Diffuse, OreAssets.DiffuseWidth, OreAssets.DiffuseHeight, false, true);
            return diffuse;
        }

        private static Texture2D Load(string data, int width, int height, bool linear, bool opaque)
        {
            byte[] b = Unpack(data);
            if (b.Length != width * height * 4) throw new InvalidDataException("Unexpected ore texture size");
            var pixels = new Color32[b.Length / 4];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(b[i * 4], b[i * 4 + 1], b[i * 4 + 2], opaque ? (byte)255 : b[i * 4 + 3]);
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, linear);
            texture.name = opaque ? "TavernCheats ore diffuse" : "TavernCheats ore normal";
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.filterMode = FilterMode.Trilinear;
            texture.wrapMode = TextureWrapMode.Repeat;
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        // Copies the game's own material so its Quest shader is kept. Support both
        // the Standard property names and the URP names used by newer Quest builds.
        private static Material BuildMaterial(Look look, Material source)
        {
            string shaderName = source.shader != null ? source.shader.name : "";
            string key = look.Name + "|" + shaderName + "|" + source.name;
            Material material;
            if (materials.TryGetValue(key, out material) && material != null) return material;

            material = new Material(source);
            material.name = "tc_ore_" + look.Name;
            material.hideFlags = HideFlags.HideAndDontSave;
            SetTexture(material, "_MainTex", DiffuseMap());
            SetTexture(material, "_BaseMap", DiffuseMap());
            SetTexture(material, "_BumpMap", NormalMap());
            SetTexture(material, "_NormalMap", NormalMap());
            // Use scalar metallic/smoothness values rather than the atlas alpha.
            // The supplied diffuse atlas is a colour map, not a smoothness map.
            SetTexture(material, "_MetallicGlossMap", null);
            SetTexture(material, "_SpecGlossMap", null);
            SetColor(material, "_Color", Color.white);
            SetColor(material, "_BaseColor", Color.white);
            SetFloat(material, "_BumpScale", look.Bump);
            SetFloat(material, "_Metallic", look.Metallic);
            SetFloat(material, "_Glossiness", look.Gloss);
            SetFloat(material, "_Smoothness", look.Gloss);
            SetFloat(material, "_GlossMapScale", look.GlossScale);
            SetFloat(material, "_SmoothnessTextureChannel", 0f);
            if (material.HasProperty("_BumpMap") || material.HasProperty("_NormalMap")) material.EnableKeyword("_NORMALMAP");
            material.DisableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
            MelonLogger.Msg("Ore swap: built " + look.Name + " material from shader " + shaderName);
            materials[key] = material;
            return material;
        }

        private static void SetTexture(Material material, string property, Texture texture)
        {
            if (material.HasProperty(property)) material.SetTexture(property, texture);
        }

        private static void SetColor(Material material, string property, Color color)
        {
            if (material.HasProperty(property)) material.SetColor(property, color);
        }

        private static void SetFloat(Material material, string property, float value)
        {
            if (material.HasProperty(property)) material.SetFloat(property, value);
        }
    }
}
