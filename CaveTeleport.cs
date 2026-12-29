using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppAlta.Chunks;
using Il2CppAlta.Caves;
using Il2CppAlta.Networking.Scripts.Player;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>
    /// Local cave-layer arrival for the Quest client.
    ///
    /// CaveTeleporterManager.TeleportPlayer is server-only in the PC reference:
    /// its non-server branch just invokes the callback. We therefore resolve a
    /// loaded cave layer/teleporter position, load that chunk through the local
    /// PlayerChunkManager, and use the normal local MoveToAndFace path. While
    /// always-on arrival is enabled, the destination chunk temporarily supplies
    /// a safety anchor and a local MoveToSafety guard to avoid sending the
    /// player back to an old surface position. Always-on arrival fails closed
    /// if that guard cannot be installed; headset testing is still required.
    /// </summary>
    public static class CaveTeleport
    {
        private sealed class Arrival
        {
            public int ControllerId;
            public LocationChunk Chunk;
            public Vector3 Position;
            public Vector3 Forward;
            public float NextRetry;
            public float RestoreAt;
            public int Retries;
        }

        private sealed class OverrideState
        {
            public LocationChunk Chunk;
            public bool OriginalOverride;
            public bool OriginalForceLoaded;
            public float RestoreAt;
        }

        private static readonly List<Arrival> arrivals = new List<Arrival>();
        private static readonly List<OverrideState> overrides = new List<OverrideState>();
        private static bool alwaysArrive = true;
        private static bool updateWarningLogged;
        private static HarmonyLib.Harmony safetyHarmony;
        private static bool safetyPatchAttempted;
        private static bool safetyHookReady;

        public static bool SafetyGuardReady { get { return safetyHookReady; } }

        public static bool AlwaysArrive
        {
            get { return alwaysArrive; }
            set
            {
                alwaysArrive = value;
                if (!value)
                {
                    arrivals.Clear();
                    RestoreAllOverrides();
                }
            }
        }

        public static bool TeleportToLayer(string text, out string message)
        {
            message = "";
            int layer;
            if (!int.TryParse((text ?? "").Trim(), out layer) || layer < 0 || layer > 1000)
            {
                message = "Enter a cave layer number, such as 1, 2 or 3";
                return false;
            }
            // Layer 1 is ID 9, layer 2 is ID 19, and so on.
            int number = layer;
            if (layer > 0) layer = layer * 10 - 1;

            try
            {
                PlayerController current = PlayerController.Current;
                if (IsNull(current) || !current.IsLocalPlayer)
                {
                    message = "You need your local player controller in a world";
                    return false;
                }
                IPlayer player = Player.Current;
                if (player == null || player.ChunkManager == null)
                {
                    message = "The local player chunk manager is not ready";
                    return false;
                }
                if (current.LocomotionController == null)
                {
                    message = "The local locomotion controller is not ready";
                    return false;
                }

                PlayerChunkManager chunkManager = player.ChunkManager;
                if (alwaysArrive && !EnsureSafetyHook())
                {
                    message = "Always-on arrival is unavailable because the MoveToSafety guard could not be installed";
                    return false;
                }
                Vector3 position;
                LocationChunk chunk;
                string error;
                if (!TryResolveDestination(layer, chunkManager, out position, out chunk, out error))
                {
                    message = error;
                    return false;
                }

                Vector3 forward = current.transform.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
                else forward.Normalize();

                if (!LoadDestination(chunkManager, chunk, position))
                {
                    message = "The destination chunk for cave layer " + number + " did not load; no teleport was performed";
                    return false;
                }

                if (!alwaysArrive)
                {
                    MoveOnce(current, position, forward);
                    message = "Teleported to cave layer " + number;
                    MelonLogger.Msg("Cave teleport: layer " + layer + " at " + position);
                    return true;
                }

                var arrival = new Arrival
                {
                    ControllerId = current.GetInstanceID(),
                    Chunk = chunk,
                    Position = position,
                    Forward = forward,
                    NextRetry = Time.time + 0.6f,
                    RestoreAt = Time.time + 8f,
                    Retries = 0
                };
                arrivals.Add(arrival);
                ApplyArrival(arrival, current, chunkManager);
                message = "Teleporting to cave layer " + number + "; arrival safety anchor and MoveToSafety guard enabled";
                MelonLogger.Msg("Cave teleport: layer " + layer + " at " + position + "; always-on arrival enabled; safetyGuard=" + safetyHookReady);
                return true;
            }
            catch (Exception e)
            {
                message = "Cave teleport failed: " + e.Message;
                MelonLogger.Warning("Cave teleport failed: " + e);
                return false;
            }
        }

        public static void Update()
        {
            try
            {
                for (int i = arrivals.Count - 1; i >= 0; i--)
                {
                    Arrival arrival = arrivals[i];
                    PlayerController current = PlayerController.Current;
                    if (IsNull(current) || current.GetInstanceID() != arrival.ControllerId)
                    {
                        arrivals.RemoveAt(i);
                        continue;
                    }
                    if (alwaysArrive && arrival.Retries < 3 && Time.time >= arrival.NextRetry)
                    {
                        IPlayer player = Player.Current;
                        if (player != null && player.ChunkManager != null)
                        {
                            ApplyArrival(arrival, current, player.ChunkManager);
                            arrival.Retries++;
                            arrival.NextRetry = Time.time + 0.6f;
                        }
                    }
                    if (Time.time >= arrival.RestoreAt || arrival.Retries >= 3)
                        arrivals.RemoveAt(i);
                }

                // Keep the anchor while the player is in the destination chunk;
                // restore the serialized chunk flags after they leave. This
                // avoids leaving a cave chunk permanently force-loaded.
                for (int i = overrides.Count - 1; i >= 0; i--)
                {
                    OverrideState state = overrides[i];
                    if (Time.time < state.RestoreAt) continue;
                    if (IsPlayerInChunk(state.Chunk))
                    {
                        state.RestoreAt = Time.time + 1f;
                        continue;
                    }
                    RestoreOverride(state);
                    overrides.RemoveAt(i);
                }
            }
            catch (Exception e)
            {
                if (!updateWarningLogged)
                {
                    updateWarningLogged = true;
                    MelonLogger.Warning("Cave teleport update failed: " + e.Message);
                }
            }
        }

        public static void Shutdown()
        {
            arrivals.Clear();
            RestoreAllOverrides();
            try
            {
                if (safetyHarmony != null) safetyHarmony.UnpatchSelf();
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Cave teleport: safety hook cleanup failed: " + e.Message);
            }
            safetyHarmony = null;
            safetyHookReady = false;
            safetyPatchAttempted = false;
        }

        private static bool EnsureSafetyHook()
        {
            if (safetyHookReady) return true;
            if (safetyPatchAttempted) return false;
            safetyPatchAttempted = true;
            try
            {
                // MoveToSafety() has no parameters. This is intentionally not a
                // patch on ApplyMovement or RepositionCharacter(Vector3), whose
                // struct signatures are unsafe for Quest ARM64 detours.
                var target = AccessTools.Method(typeof(SmoothLocomotion), "MoveToSafety", Type.EmptyTypes);
                if (target == null) throw new MissingMethodException("SmoothLocomotion.MoveToSafety()");
                foreach (var parameter in target.GetParameters())
                {
                    if (parameter.ParameterType.IsValueType)
                        throw new InvalidOperationException("Refusing struct parameter on MoveToSafety");
                }
                safetyHarmony = new HarmonyLib.Harmony("TavernCheats.CaveTeleport");
                safetyHarmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(CaveTeleport), nameof(MoveToSafetyPrefix)));
                safetyHookReady = true;
                MelonLogger.Msg("Cave teleport: MoveToSafety guard installed (1/1)");
                return true;
            }
            catch (Exception e)
            {
                safetyHookReady = false;
                try { if (safetyHarmony != null) safetyHarmony.UnpatchSelf(); } catch { }
                safetyHarmony = null;
                MelonLogger.Warning("Cave teleport: MoveToSafety guard unavailable: " + e.Message);
                return false;
            }
        }

        private static bool MoveToSafetyPrefix(SmoothLocomotion __instance)
        {
            if (!alwaysArrive || !HasActiveArrival()) return true;
            SmoothLocomotion local = Fly.GetLocal();
            if (IsNull(local) || IsNull(__instance)) return true;
            // Do not suppress safety for remote players or unrelated locomotion
            // components. Only the local player's active cave arrival is guarded.
            return (Object)(object)__instance != (Object)(object)local;
        }

        private static bool HasActiveArrival()
        {
            if (arrivals.Count > 0) return true;
            for (int i = 0; i < overrides.Count; i++)
            {
                if (!IsNull(overrides[i].Chunk) && IsPlayerInChunk(overrides[i].Chunk)) return true;
            }
            return false;
        }

        private static bool TryResolveDestination(int layer, PlayerChunkManager chunkManager,
            out Vector3 position, out LocationChunk chunk, out string error)
        {
            position = Vector3.zero;
            chunk = null;
            error = null;

            CaveTeleporterManager teleporters = CaveTeleporterManager.Instance;
            CaveTeleporterProxy proxy = null;
            bool hasProxy = false;
            if (!IsNull(teleporters) && teleporters.AvailableLayers != null)
                hasProxy = teleporters.AvailableLayers.TryGetValue(layer, out proxy);

            CaveLayerManager layerManager = CaveLayerManager.Instance;
            ICaveLayer caveLayer = null;
            bool hasLayer = false;
            if (!IsNull(layerManager) && layerManager.Layers != null)
                hasLayer = layerManager.Layers.TryGetValue(layer, out caveLayer);

            if (!hasProxy && !hasLayer)
            {
                error = "Cave layer " + ((layer + 1) / 10) + " is not available or loaded yet";
                return false;
            }

            bool havePosition = false;
            if (hasProxy && proxy != null)
            {
                // This is the same source used by CaveTeleporterManager's
                // GetTeleportPosition on PC; do not use the outside-cave fallback.
                if (proxy.Data != null && IsFinite(proxy.Data.position) &&
                    (layer == 0 || proxy.Data.position.sqrMagnitude > 0.0001f))
                {
                    position = proxy.Data.position;
                    havePosition = true;
                }
                else if (!IsNull(proxy.teleporter))
                {
                    position = proxy.teleporter.TeleportToTarget;
                    havePosition = IsFinite(position) &&
                        (layer == 0 || position.sqrMagnitude > 0.0001f);
                }
            }

            if (!havePosition && hasLayer && caveLayer != null && !IsNull(caveLayer.PortalTransform))
            {
                // PortalTransform is the loaded layer's entrance/portal. Use a
                // small upward offset for the feet rather than the outside-cave
                // fallback, which could silently undo the requested teleport.
                position = caveLayer.PortalTransform.position + Vector3.up * 0.1f;
                havePosition = IsFinite(position);
            }

            if (!havePosition)
            {
                error = "Cave layer " + layer + " has no loaded destination position yet";
                return false;
            }

            if (hasLayer && caveLayer != null) chunk = caveLayer.Chunk;
            if (IsNull(chunk))
                chunk = LocationChunkHelper.GetBestContaining(position, chunkManager.Chunk);
            if (IsNull(chunk))
            {
                error = "The destination chunk for cave layer " + layer + " is not loaded";
                return false;
            }
            return true;
        }

        private static bool LoadDestination(PlayerChunkManager chunkManager,
            LocationChunk chunk, Vector3 position)
        {
            if (IsNull(chunk) || chunkManager == null) return false;
            try
            {
                // LoadChunkAt performs the game's own chunk lookup and local
                // player change events. Do not raise those events a second time.
                if (chunkManager.Chunk != chunk) chunkManager.LoadChunkAt(chunk, position);
                return chunkManager.Chunk == chunk;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Cave teleport: destination chunk load failed: " + e.Message);
                return false;
            }
        }

        private static void MoveOnce(PlayerController current, Vector3 position, Vector3 forward)
        {
            current.LocomotionController.MoveToAndFace(position, forward);
            current.MarkMovedForViewComfort();
        }

        private static void ApplyArrival(Arrival arrival, PlayerController current,
            PlayerChunkManager chunkManager)
        {
            if (IsNull(current) || current.GetInstanceID() != arrival.ControllerId) return;
            if (current.LocomotionController == null) return;
            if (!LoadDestination(chunkManager, arrival.Chunk, arrival.Position)) return;

            if (!IsNull(arrival.Chunk)) AnchorChunk(arrival.Chunk);

            SmoothLocomotion smooth = Fly.GetLocal();
            if (smooth != null)
            {
                smooth.LastSafePosition = arrival.Position;
                smooth.TreatAsGrounded();
            }
            current.LocomotionController.MoveToAndFace(arrival.Position, arrival.Forward);
            current.MarkMovedForViewComfort();
            if (smooth != null)
            {
                smooth.LastSafePosition = arrival.Position;
                smooth.TreatAsGrounded();
            }
        }

        private static void AnchorChunk(LocationChunk chunk)
        {
            if (!alwaysArrive || IsNull(chunk)) return;
            OverrideState state = null;
            for (int i = 0; i < overrides.Count; i++)
            {
                if (overrides[i].Chunk == chunk)
                {
                    state = overrides[i];
                    break;
                }
            }
            if (state == null)
            {
                state = new OverrideState
                {
                    Chunk = chunk,
                    OriginalOverride = chunk.isOverridingSafePosition,
                    OriginalForceLoaded = chunk.IsForceLoaded
                };
                overrides.Add(state);
            }
            chunk.isOverridingSafePosition = true;
            chunk.IsForceLoaded = true;
            state.RestoreAt = Mathf.Max(state.RestoreAt, Time.time + 8f);
        }

        private static bool IsPlayerInChunk(LocationChunk chunk)
        {
            if (IsNull(chunk)) return false;
            try
            {
                IPlayer player = Player.Current;
                return player != null && player.ChunkManager != null && player.ChunkManager.Chunk == chunk;
            }
            catch { return false; }
        }

        private static void RestoreOverride(OverrideState state)
        {
            if (state == null || IsNull(state.Chunk)) return;
            try
            {
                state.Chunk.isOverridingSafePosition = state.OriginalOverride;
                state.Chunk.IsForceLoaded = state.OriginalForceLoaded;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Cave teleport: could not restore chunk flags: " + e.Message);
            }
        }

        private static void RestoreAllOverrides()
        {
            for (int i = 0; i < overrides.Count; i++) RestoreOverride(overrides[i]);
            overrides.Clear();
        }

        private static bool IsNull(Object value)
        {
            return (Object)(object)value == (Object)null;
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsNaN(value.z) &&
                !float.IsInfinity(value.x) && !float.IsInfinity(value.y) && !float.IsInfinity(value.z);
        }
    }
}
