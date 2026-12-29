using System;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>
    /// A world-space aiming line owned by the mod, not by the hand rig. The
    /// hand rig can be rebuilt on respawn without destroying this object.
    /// </summary>
    internal sealed class RayAimLine
    {
        private readonly string label;
        private GameObject root;
        private LineRenderer line;
        private Material material;
        private bool shaderWarningLogged;

        public RayAimLine(string label)
        {
            this.label = label;
        }

        public void Set(bool visible, Vector3 from, Vector3 to, Color color)
        {
            if (!visible)
            {
                if (line != null) line.enabled = false;
                return;
            }

            try
            {
                EnsureCreated();
                if (line == null) return;
                line.enabled = true;
                line.positionCount = 2;
                line.useWorldSpace = true;
                line.startWidth = 0.006f;
                line.endWidth = 0.003f;
                line.startColor = color;
                line.endColor = color;
                line.SetPosition(0, from);
                line.SetPosition(1, to);
            }
            catch (Exception e)
            {
                if (line != null) line.enabled = false;
                if (!shaderWarningLogged)
                {
                    shaderWarningLogged = true;
                    MelonLogger.Warning("Ray Grab " + label + " aim line unavailable: " + e.Message);
                }
            }
        }

        private void EnsureCreated()
        {
            if (line != null) return;
            root = new GameObject("TavernCheats " + label + " Ray Grab Line");
            Object.DontDestroyOnLoad(root);
            line = root.AddComponent<LineRenderer>();
            line.positionCount = 2;
            line.useWorldSpace = true;
            line.startWidth = 0.006f;
            line.endWidth = 0.003f;

            // Unlit/Color is present in the Quest build and is preferable to a
            // lit material for a small, always-readable aiming line.
            Shader shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("UI/Default");
            if (shader != null)
            {
                material = new Material(shader);
                line.material = material;
            }
            else if (!shaderWarningLogged)
            {
                shaderWarningLogged = true;
                MelonLogger.Warning("Ray Grab " + label + " aim line has no available unlit shader");
            }
        }

        public void Dispose()
        {
            try
            {
                if (line != null) line.enabled = false;
                if (material != null) Object.Destroy(material);
                if (root != null) Object.Destroy(root);
            }
            catch { }
            line = null;
            material = null;
            root = null;
        }
    }
}
