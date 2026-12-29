using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace TavernCheats
{
    /// <summary>Swaps the colour texture on your own body and hands. The model is unchanged.</summary>
    public static class BodySwap
    {
        public static bool Enabled { get; private set; }

        private sealed class Saved
        {
            public Renderer Renderer;
            public Material[] Materials;
        }

        private static readonly Dictionary<int, Saved> saved = new Dictionary<int, Saved>();
        private static readonly HashSet<string> logged = new HashSet<string>();
        private static Texture2D skin;
        private static float nextScan;

        public static void Set(bool on)
        {
            if (on == Enabled) return;
            Enabled = on;
            nextScan = 0f;
            if (on) return;
            foreach (Saved state in saved.Values)
                if (state.Renderer != null) state.Renderer.sharedMaterials = state.Materials;
            saved.Clear();
        }

        public static void Update()
        {
            if (!Enabled || Time.unscaledTime < nextScan) return;
            nextScan = Time.unscaledTime + 3f;
            try
            {
                PlayerController player = PlayerController.Current;
                if (player == null) return;

                // Use the game's body controller when available. Renderer names
                // vary between avatar versions, so a name-only check can miss the
                // body and leave its old purple material in place.
                Il2CppAlta.Character.PlayerCharacter character = FindPlayerCharacter(player);
                if (character != null && character.BodyController != null)
                {
                    Il2CppAlta.Character.BodyController body = character.BodyController;
                    if (body.BodyTransform != null) Scan(body.BodyTransform, true);
                    if (body.Head != null) Scan(body.Head, true);
                    if (body.leftHand != null) Scan(body.leftHand, true);
                    if (body.rightHand != null) Scan(body.rightHand, true);
                }
                Scan(player.transform);
                if (player.LeftController != null) Scan(player.LeftController.transform);
                if (player.RightController != null) Scan(player.RightController.transform);
            }
            catch (Exception e) { MelonLogger.Warning("Boy skin: " + e.Message); }
        }

        private static void Scan(Transform root, bool bodyHierarchy = false)
        {
            if (root == null) return;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || saved.ContainsKey(renderer.GetInstanceID())) continue;
                Material[] originals = renderer.sharedMaterials;
                if (originals == null || originals.Length == 0) continue;
                var replaced = new Material[originals.Length];
                bool changed = false;
                for (int i = 0; i < originals.Length; i++)
                {
                    replaced[i] = Replace(renderer, originals[i], bodyHierarchy);
                    changed |= replaced[i] != originals[i];
                }
                if (!changed) continue;
                saved[renderer.GetInstanceID()] = new Saved { Renderer = renderer, Materials = originals };
                renderer.sharedMaterials = replaced;
            }
        }

        private static Material Replace(Renderer renderer, Material source, bool bodyHierarchy)
        {
            if (source == null) return null;
            bool bodyPart = bodyHierarchy || IsBody(renderer.name) || IsBody(source.name);
            var targets = new List<string>();
            string report = "";
            foreach (string property in source.GetTexturePropertyNames())
            {
                // Never replace a normal, roughness, metallic, or other data map
                // with the colour image. Those maps can make the body look purple.
                if (property != "_MainTex" && property != "_BaseMap") continue;
                Texture texture = source.GetTexture(property);
                if (texture == null) continue;
                report += " " + property + "=" + texture.name;
                string name = texture.name.ToLowerInvariant();
                if (name.StartsWith("body_texture_02") || bodyPart || name.Contains("body") || name.Contains("skin"))
                    targets.Add(property);
            }

            string logKey = renderer.GetInstanceID() + "|" + source.name;
            if (logged.Add(logKey))
                MelonLogger.Msg("Boy skin: " + renderer.name + " / " + source.name + " shader " + source.shader.name +
                    " colour textures:" + report + " replacing " + targets.Count);
            if (targets.Count == 0) return source;

            var material = new Material(source);
            material.hideFlags = HideFlags.HideAndDontSave;
            foreach (string property in targets) material.SetTexture(property, Skin());
            // Clear both Standard and URP tints. A leftover purple tint is enough
            // to make an otherwise correct skin texture look purple.
            SetColor(material, "_Color", Color.white);
            SetColor(material, "_BaseColor", Color.white);
            SetColor(material, "_EmissionColor", Color.black);
            if (material.HasProperty("_EmissionMap")) material.SetTexture("_EmissionMap", null);
            material.DisableKeyword("_EMISSION");
            return material;
        }

        private static void SetColor(Material material, string property, Color color)
        {
            if (material.HasProperty(property)) material.SetColor(property, color);
        }

        private static Il2CppAlta.Character.PlayerCharacter FindPlayerCharacter(PlayerController player)
        {
            try
            {
                if (player.NetworkPlayer != null)
                {
                    Il2CppAlta.Character.PlayerCharacter character = player.NetworkPlayer.PlayerCharacter;
                    if (character != null) return character;
                }
                return player.GetComponent<Il2CppAlta.Character.PlayerCharacter>();
            }
            catch { return null; }
        }

        private static bool IsBody(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            return n.Contains("body") || n.Contains("hand") || n.Contains("skin");
        }

        private static Texture2D Skin()
        {
            if (skin != null) return skin;
            var raw = new MemoryStream();
            using (var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(BodyAssets.Data)), CompressionMode.Decompress))
                zip.CopyTo(raw);
            byte[] b = raw.ToArray();
            if (b.Length != BodyAssets.Width * BodyAssets.Height * 4)
                throw new InvalidDataException("Unexpected boy skin texture size");
            var pixels = new Color32[b.Length / 4];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(b[i * 4], b[i * 4 + 1], b[i * 4 + 2], b[i * 4 + 3]);
            // BodyAssets is stored in Unity's bottom-up row order.
            skin = new Texture2D(BodyAssets.Width, BodyAssets.Height, TextureFormat.RGBA32, true, false);
            skin.name = "TavernCheats boy skin";
            skin.hideFlags = HideFlags.HideAndDontSave;
            skin.filterMode = FilterMode.Trilinear;
            skin.wrapMode = TextureWrapMode.Clamp;
            skin.SetPixels32(pixels);
            skin.Apply();
            return skin;
        }
    }
}
