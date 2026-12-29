using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using Il2CppAlta.Impact;
using Il2CppAlta.Networking;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>
    /// Mining through the game's impact pipeline.
    ///
    /// Quest patches are deliberately limited to methods whose parameters are
    /// reference types. GenerateHit and SyncImpact contain struct parameters
    /// and are not patched: ARM64 detours for those signatures can crash a
    /// headset. Normal swings are enhanced only after the game has produced a
    /// valid hit. The explicit menu actions use GenerateImpactOnDetector, which
    /// is a call into the game (not a Harmony patch), to construct each hit.
    ///
    /// A Quest client cannot authoritatively destroy a networked rock. On a
    /// client, instant mode sends a full-effectiveness hit and the server
    /// decides. On an authoritative local process, HealthMultiplier is raised
    /// before the normal hit event so the game's own damage/death/drop path runs.
    /// </summary>
    internal static class Mining
    {
        private sealed class HitState
        {
            public ImpactDetector Detector;
            public ImpactHitWithTool Hit;
            public bool Circle;
            public bool Instant;
        }

        private const float DefaultRadius = 4f;
        private const float MaximumRadius = 12f;
        private const float InstantMultiplier = 1000000f;

        private static HarmonyLib.Harmony harmony;
        private static bool initialized;
        private static int hookCount;
        private static bool rockCircle;
        private static bool instantBreak;
        private static float radius = DefaultRadius;
        private static bool applyingCircle;
        private static int directActionDepth;
        private static bool directInstant;

        public static bool RockCircle
        {
            get { return rockCircle; }
            set
            {
                rockCircle = value;
                if (value) Initialize();
            }
        }

        public static bool InstantBreak
        {
            get { return instantBreak; }
            set
            {
                instantBreak = value;
                if (value) Initialize();
            }
        }

        public static float Radius
        {
            get { return radius; }
            set { radius = Mathf.Clamp(value, 1f, MaximumRadius); }
        }

        public static int HookCount { get { return hookCount; } }

        /// <summary>Lazy initialization; safe to call from a menu action.</summary>
        public static void Initialize()
        {
            if (initialized) return;
            try
            {
                harmony = new HarmonyLib.Harmony("TavernCheats.Mining");
                hookCount = 0;

                // All four targets take ImpactHitWithTool (a reference type),
                // or no parameters. Do not substitute GenerateHit or SyncImpact.
                PatchReferenceOnly(typeof(ImpactGenerator), "HitImpactDetector",
                    nameof(HitPrefix), null);
                PatchReferenceOnly(typeof(ImpactTool), "HitImpactDetector",
                    nameof(HitPrefix), null);
                PatchReferenceOnly(typeof(ImpactTool), "Hit",
                    nameof(HitPrefix), null);
                PatchReferenceOnly(typeof(ImpactDetector), "OnToolHit",
                    nameof(OnToolHitPrefix), nameof(OnToolHitPostfix));

                initialized = true;
                MelonLogger.Msg("Mining: " + hookCount + "/4 reference-type-only hooks installed; both modes are off by default");
            }
            catch (Exception e)
            {
                initialized = false;
                hookCount = 0;
                try { if (harmony != null) harmony.UnpatchSelf(); } catch { }
                harmony = null;
                MelonLogger.Error("Mining: initialization failed; mining hooks disabled: " + e);
            }
        }

        public static void Shutdown()
        {
            rockCircle = false;
            instantBreak = false;
            applyingCircle = false;
            directActionDepth = 0;
            directInstant = false;
            try
            {
                if (harmony != null) harmony.UnpatchSelf();
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: hook cleanup failed: " + e.Message);
            }
            harmony = null;
            initialized = false;
            hookCount = 0;
        }

        private static void PatchReferenceOnly(Type type, string methodName,
            string prefixName, string postfixName)
        {
            MethodBase target = AccessTools.Method(type, methodName,
                new[] { typeof(ImpactHitWithTool) });
            if (target == null) throw new MissingMethodException(type.FullName + "." + methodName + "(ImpactHitWithTool)");

            // This is a deliberate Quest safety check, not just a style rule.
            // A value-type target parameter can produce an InvalidProgramException
            // in the ARM64 native detour. Reference-type parameters are proven.
            foreach (var parameter in target.GetParameters())
            {
                if (parameter.ParameterType.IsValueType)
                    throw new InvalidOperationException("Refusing Quest-unsafe struct parameter on " +
                        type.FullName + "." + methodName + ": " + parameter.ParameterType.FullName);
            }

            var prefix = new HarmonyMethod(typeof(Mining), prefixName);
            HarmonyMethod postfix = postfixName == null ? null : new HarmonyMethod(typeof(Mining), postfixName);
            harmony.Patch(target, prefix, postfix);
            hookCount++;
        }

        private static bool IsNull(Object value)
        {
            return (Object)(object)value == (Object)null;
        }

        private static bool IsLocalTool(ImpactTool tool)
        {
            if (IsNull(tool)) return false;
            try { return tool.IsWieldedByLocalPlayer(); }
            catch { return false; }
        }

        private static bool IsRockDetector(ImpactDetector detector)
        {
            if (IsNull(detector)) return false;
            try
            {
                HealthObject health = detector.HealthTarget;
                if (!IsNull(health))
                {
                    Rock rock = health.TryCast<Rock>();
                    if (!IsNull(rock)) return true;
                }

                // Cave content can use a mining channel without a Rock
                // component. Keep this narrow; combat hits are not changed.
                var channels = detector.Channels;
                if (channels == null) return false;
                foreach (ImpactChannel channel in channels)
                {
                    if (IsNull(channel)) continue;
                    string name = channel.name;
                    if (name == null) continue;
                    if (name.IndexOf("min", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("ore", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("pick", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool ShouldModify(ImpactHitWithTool hit)
        {
            if (hit == null || (!rockCircle && !instantBreak && directActionDepth == 0)) return false;
            try { return IsLocalTool(hit.Tool) && IsRockDetector(hit.ImpactDetector); }
            catch { return false; }
        }

        private static void PrepareHit(ImpactHitWithTool hit)
        {
            if (!ShouldModify(hit)) return;
            try
            {
                // OnToolHit constructs ImpactSyncArguments, so this must happen
                // before the original detector method sends the hit.
                hit.Effectiveness = 1f;
                if ((instantBreak || directInstant) && NetworkSceneManager.IsServer)
                    hit.HealthMultiplier = Mathf.Max(hit.HealthMultiplier, InstantMultiplier);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: could not prepare hit: " + e.Message);
            }
        }

        // Shared by ImpactGenerator.HitImpactDetector, ImpactTool.Hit, and
        // ImpactTool.HitImpactDetector. All have the same reference-typed arg.
        private static void HitPrefix(ImpactHitWithTool hit)
        {
            PrepareHit(hit);
        }

        private static bool OnToolHitPrefix(ImpactDetector __instance,
            ImpactHitWithTool impactWithTool, out HitState __state)
        {
            __state = null;
            if (!ShouldModify(impactWithTool) || !IsRockDetector(__instance)) return true;
            try
            {
                impactWithTool.Effectiveness = 1f;
                if ((instantBreak || directInstant) && NetworkSceneManager.IsServer)
                    impactWithTool.HealthMultiplier = Mathf.Max(impactWithTool.HealthMultiplier, InstantMultiplier);
                __state = new HitState
                {
                    Detector = __instance,
                    Hit = impactWithTool,
                    Circle = rockCircle && directActionDepth == 0 && !applyingCircle,
                    Instant = instantBreak || directInstant
                };
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: could not inspect detector hit: " + e.Message);
            }
            // Always run the original method. In particular, do not replace the
            // game's Hit event, which is what applies HealthObject damage.
            return true;
        }

        private static void OnToolHitPostfix(ImpactDetector __instance,
            ImpactHitWithTool impactWithTool, HitState __state)
        {
            if (__state == null) return;
            try
            {
                if (__state.Instant && NetworkSceneManager.IsServer)
                    ForceRemainingHealth(__state.Detector, __state.Hit);
                if (__state.Instant) AutoPickup.Mined(__state.Detector.transform.position);
                if (__state.Circle)
                    ApplyCircle(__state.Detector, __state.Hit, null);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: post-hit action failed: " + e.Message);
            }
        }

        /// <summary>
        /// Authoritative fallback after the normal hit event. ReceiveDamage still
        /// drives HealthStat, HandleObjectReachedZeroHealth, OnKilled and drops.
        /// Clients never take this branch.
        /// </summary>
        private static void ForceRemainingHealth(ImpactDetector detector, ImpactHitWithTool hit)
        {
            try
            {
                if (!NetworkSceneManager.IsServer || IsNull(detector) || hit == null) return;
                HealthObject health = detector.HealthTarget;
                if (IsNull(health) || health.Health <= 0f) return;
                health.ReceiveDamage(health.Health + 1f, 0f, hit);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: authoritative damage fallback failed: " + e.Message);
            }
        }

        private static ImpactTool FindLocalTool()
        {
            try
            {
                foreach (ImpactTool tool in Object.FindObjectsOfType<ImpactTool>())
                {
                    if (IsLocalTool(tool) && tool.indexedImpactors != null && tool.indexedImpactors.Count > 0)
                        return tool;
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: could not find the wielded tool: " + e.Message);
            }
            return null;
        }

        private static bool TryGetImpactor(ImpactTool tool, ImpactGenerator preferred,
            out int impactorIndex)
        {
            impactorIndex = -1;
            if (IsNull(tool) || tool.indexedImpactors == null) return false;
            try
            {
                var impactors = tool.indexedImpactors;
                if (!IsNull(preferred))
                {
                    for (int i = 0; i < impactors.Count; i++)
                    {
                        ImpactGenerator candidate = impactors[i];
                        if (!IsNull(candidate) && candidate.Channels != null && candidate.Channels.Count > 0 &&
                            ((Object)(object)candidate) == (Object)(object)preferred)
                        {
                            impactorIndex = i;
                            return true;
                        }
                    }
                }
                for (int i = 0; i < impactors.Count; i++)
                {
                    ImpactGenerator candidate = impactors[i];
                    if (!IsNull(candidate) && candidate.Channels != null && candidate.Channels.Count > 0)
                    {
                        impactorIndex = i;
                        return true;
                    }
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: could not select an impactor: " + e.Message);
            }
            return false;
        }

        private static bool TryGetChannel(ImpactTool tool, int impactorIndex,
            ImpactDetector detector, ImpactChannel preferred, out int channelIndex)
        {
            channelIndex = -1;
            try
            {
                ImpactGenerator impactor = tool.indexedImpactors[impactorIndex];
                if (IsNull(impactor) || impactor.Channels == null || impactor.Channels.Count == 0) return false;
                var impactorChannels = impactor.Channels;

                if (!IsNull(preferred))
                {
                    for (int i = 0; i < impactorChannels.Count; i++)
                    {
                        ImpactChannel candidate = impactorChannels[i];
                        if (!IsNull(candidate) && ((Object)(object)candidate) == (Object)(object)preferred)
                        {
                            channelIndex = i;
                            return true;
                        }
                    }
                }

                // Prefer a channel accepted by this rock, then fall back to the
                // impactor's first channel. The server remains the validator.
                var detectorChannels = detector == null ? null : detector.Channels;
                if (detectorChannels != null)
                {
                    foreach (ImpactChannel wanted in detectorChannels)
                    {
                        if (IsNull(wanted)) continue;
                        for (int i = 0; i < impactorChannels.Count; i++)
                        {
                            ImpactChannel candidate = impactorChannels[i];
                            if (!IsNull(candidate) && ((Object)(object)candidate) == (Object)(object)wanted)
                            {
                                channelIndex = i;
                                return true;
                            }
                        }
                    }
                }
                channelIndex = 0;
                return true;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: could not select an impact channel: " + e.Message);
                return false;
            }
        }

        private static ImpactDetector FindDetector(Collider collider)
        {
            if (IsNull(collider)) return null;
            try
            {
                if (collider.attachedRigidbody != null)
                {
                    ImpactDetector detector = collider.attachedRigidbody.GetComponent<ImpactDetector>();
                    if (!IsNull(detector)) return detector;
                }
                return collider.GetComponentInParent<ImpactDetector>();
            }
            catch { return null; }
        }

        private static bool HitDetector(ImpactTool tool, ImpactDetector detector,
            int impactorIndex, int channelIndex, Vector3 point, Vector3 normal,
            bool forceInstant)
        {
            if (IsNull(tool) || IsNull(detector)) return false;
            directActionDepth++;
            bool oldDirectInstant = directInstant;
            directInstant = forceInstant;
            try
            {
                ImpactHitWithTool hit = tool.GenerateImpactOnDetector(
                    detector, impactorIndex, 1f, channelIndex, point, normal);
                if (hit == null) return false;
                if (forceInstant && NetworkSceneManager.IsServer)
                    hit.HealthMultiplier = Mathf.Max(hit.HealthMultiplier, InstantMultiplier);
                hit.Hit();
                if (forceInstant) AutoPickup.Mined(point);
                if (forceInstant && NetworkSceneManager.IsServer)
                    ForceRemainingHealth(detector, hit);
                return true;
            }
            finally
            {
                directInstant = oldDirectInstant;
                directActionDepth--;
            }
        }

        private static int ApplyCircle(ImpactDetector original, ImpactHitWithTool originalHit,
            ImpactTool forcedTool)
        {
            PlayerController player = PlayerController.Current;
            if (IsNull(player) || !player.IsLocalPlayer) return 0;
            ImpactTool tool = forcedTool;
            if (IsNull(tool) && originalHit != null) tool = originalHit.Tool;
            if (IsNull(tool) || !IsLocalTool(tool)) return 0;

            ImpactGenerator preferredImpactor = originalHit == null ? null : originalHit.Impactor;
            ImpactChannel preferredChannel = originalHit == null ? null : originalHit.FirstChannel;
            int impactorIndex;
            if (!TryGetImpactor(tool, preferredImpactor, out impactorIndex)) return 0;

            Vector3 center = player.PlayerFeetPosition;
            float radiusSquared = radius * radius;
            Collider[] found = Physics.OverlapSphere(center, radius, ~0, QueryTriggerInteraction.Ignore);
            if (found == null) return 0;
            var visited = new HashSet<int>();
            int hits = 0;
            applyingCircle = true;
            try
            {
                for (int i = 0; i < found.Length; i++)
                {
                    Collider collider = found[i];
                    if (IsNull(collider)) continue;
                    try
                    {
                        ImpactDetector detector = FindDetector(collider);
                        if (IsNull(detector) || detector == original || !IsRockDetector(detector)) continue;
                        int id = ((Object)detector).GetInstanceID();
                        if (!visited.Add(id)) continue;

                        Vector3 point = collider.bounds.center;
                        Vector3 offset = point - center;
                        offset.y = 0f;
                        if (offset.sqrMagnitude > radiusSquared) continue;
                        if (Mathf.Abs(point.y - center.y) > 3f) continue;

                        int channelIndex;
                        if (!TryGetChannel(tool, impactorIndex, detector, preferredChannel, out channelIndex)) continue;
                        Vector3 normal = point - center;
                        if (normal.sqrMagnitude < 0.0001f) normal = Vector3.up;
                        else normal.Normalize();
                        if (HitDetector(tool, detector, impactorIndex, channelIndex,
                            point, normal, instantBreak)) hits++;
                    }
                    catch (Exception e)
                    {
                        MelonLogger.Warning("Mining: skipped a circle target: " + e.Message);
                    }
                }
            }
            finally
            {
                applyingCircle = false;
            }
            return hits;
        }

        /// <summary>Explicit menu action: hit rocks in a feet-centered XZ circle.</summary>
        public static string TriggerCircle()
        {
            try
            {
                Initialize();
                ImpactTool tool = FindLocalTool();
                if (IsNull(tool)) return "Hold a tool with an impactor to use Rock circle";
                int hits = ApplyCircle(null, null, tool);
                if (hits == 0) return "No rocks found in the feet-centered circle";
                if (!NetworkSceneManager.IsServer)
                    return "Created " + hits + " circle hit(s); the server confirms damage and drops";
                return "Hit " + hits + " rock(s) in the feet-centered circle";
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: Rock circle action failed: " + e.Message);
                return "Rock circle failed: " + e.Message;
            }
        }

        /// <summary>Explicit menu action: hit the rock under the view ray.</summary>
        public static string TriggerInstantBreak()
        {
            try
            {
                Initialize();
                ImpactTool tool = FindLocalTool();
                if (IsNull(tool)) return "Hold a tool with an impactor to break a rock";
                PlayerController player = PlayerController.Current;
                if (IsNull(player) || !player.IsLocalPlayer) return "Your local player is not ready";

                Camera camera = Camera.main;
                Vector3 origin;
                Vector3 direction;
                if (!IsNull(camera))
                {
                    origin = camera.transform.position;
                    direction = camera.transform.forward;
                }
                else
                {
                    origin = player.PlayerFeetPosition + Vector3.up * 1.6f;
                    direction = player.transform.forward;
                }
                RaycastHit ray;
                if (!Physics.Raycast(origin, direction, out ray, 12f, ~0, QueryTriggerInteraction.Ignore))
                    return "Aim at a rock within 12 m";
                ImpactDetector detector = FindDetector(ray.collider);
                if (!IsRockDetector(detector)) return "Aim at a rock within 12 m";

                int impactorIndex;
                if (!TryGetImpactor(tool, null, out impactorIndex)) return "The wielded tool has no usable impactor";
                int channelIndex;
                if (!TryGetChannel(tool, impactorIndex, detector, null, out channelIndex))
                    return "The wielded tool has no usable impact channel";
                Vector3 point = ray.point;
                Vector3 normal = ray.normal;
                if (!HitDetector(tool, detector, impactorIndex, channelIndex, point, normal, true))
                    return "The game could not create the rock hit";
                if (!NetworkSceneManager.IsServer)
                    return "Full-effectiveness hit created; a Quest client cannot force server-side instant destruction";
                return "Instant-break hit created through the authoritative game path";
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Mining: instant-break action failed: " + e.Message);
                return "Instant break failed: " + e.Message;
            }
        }
    }
}
