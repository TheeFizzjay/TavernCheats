using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Il2Cpp;
using Il2CppAlta.Inventory;
using Il2CppAlta.Character;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using TaleVr;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>
    /// Controller-ray selection through the game's normal interaction path.
    /// Loose pickups and docks are both supported. The ray starts at a
    /// bone-derived palm position; the saved grip uses the palm orientation.
    /// </summary>
    public static class RayGrab
    {
        private const float Reach = 12f;
        private const float CastRadius = 0.08f;
        // Sphere casts can report the supporting floor a few centimetres before
        // the item resting on it. Only that small tolerance may bypass a blocker;
        // walls and other solid geometry still occlude distant items.
        private const float FloorTolerance = 0.18f;
        private const int AimRefreshFrames = 3;
        private const float PendingSeconds = 0.5f;
        private const float NameStepSeconds = 0.2f;

        private enum RequestResult
        {
            Started,
            Pending,
            Failed
        }

        private sealed class Target
        {
            public Interactable Interactable;
            public Pickup Pickup;
            public PickupDock Dock;
            public float Distance;
            public int Quantity;
        }

        private sealed class AimResult
        {
            public Controller Controller;
            public PalmFrame Frame;
            public Vector3 Origin;
            public Vector3 Direction;
            public float Distance;
            public Target Target;
        }

        private sealed class PalmFrame
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Normal;
            public Transform Wrist;
            public bool FromBones;
            public bool UsedBoneNames;
            public string BindingTier;
            public string ThumbName;
            public string MiddleName;
        }

        private sealed class PalmState
        {
            public Controller Controller;
            public Interactor Interactor;
            public Transform Grip;
            public Transform OriginalParent;
            public Vector3 OriginalLocalPosition;
            public Quaternion OriginalLocalRotation;
            public Vector3 OriginalLocalScale;
            public TransformSave OriginalSave;
            public float PendingUntil;
            public bool Active;
        }

        private sealed class PendingGrab
        {
            public Interactor Interactor;
            public Target Target;
            public PalmState Palm;
            public float Due;
            public bool TriedUndock;
            public bool IsNameRequest;
        }

        private sealed class NamedPickup
        {
            public Pickup Pickup;
            public float Distance;
        }

        public static Action StateChanged;
        public static Func<VrMenu> MenuResolver;

        private static HarmonyLib.Harmony harmony;
        private static bool patchAttempted;
        private static bool patchReady;
        private static bool enabled;
        private static bool undockFallback;
        private static bool undocker;

        private static readonly ItemHighlighter highlighter = new ItemHighlighter();
        private static readonly RayAimLine leftAimLine = new RayAimLine("left-hand");
        private static readonly RayAimLine rightAimLine = new RayAimLine("right-hand");
        private static readonly List<PalmState> palmStates = new List<PalmState>();
        private static readonly List<PendingGrab> pendingGrabs = new List<PendingGrab>();
        private static AimResult leftAim;
        private static AimResult rightAim;
        private static readonly Color IdleLineColor = new Color(0.35f, 0.85f, 1f, 0.65f);
        private static readonly Color TargetLineColor = new Color(1f, 0.78f, 0.12f, 0.95f);

        private static readonly Queue<Pickup> nameQueue = new Queue<Pickup>();
        private static Interactor nameHand;
        private static bool nameQueueActive;
        private static bool nameWaitingForRequest;
        private static bool nameOwnsHeldItem;
        private static float nextNameGrabTime;
        private static int nameTotal;

        public static bool IsOn()
        {
            return enabled;
        }

        // Name grabs ignore the local player's bag and hotbar by default. Items
        // already in either hand remain eligible, as requested.
        public static bool ExcludeInventory { get; private set; } = true;

        public static void SetExcludeInventory(bool on)
        {
            ExcludeInventory = on;
            Toast(on ? "Name grabs will ignore your bag and hotbar (not your hands)" : "Name grabs will include your bag and hotbar");
        }

        public static bool IsUndockFallbackOn()
        {
            return undockFallback;
        }

        public static void SetUndockFallback(bool on)
        {
            undockFallback = on;
            Toast(on ? "Targeted undock fallback ON" : "Targeted undock fallback OFF");
            StateChanged?.Invoke();
        }

        public static bool IsUndockerOn()
        {
            return undocker;
        }

        public static void SetUndocker(bool on)
        {
            undocker = on;
            Toast(on ? "Undocker ON: targeted undock before grab" : "Undocker OFF");
            StateChanged?.Invoke();
        }

        private static bool EnsureInitialized()
        {
            if (patchReady) return true;
            if (patchAttempted) return false;
            patchAttempted = true;
            try
            {
                // CheckHold takes a reference-typed PlayerInput. Resolve the exact
                // signature so an overload cannot be patched by accident.
                var checkHold = AccessTools.Method(typeof(Interactor), "CheckHold", new[] { typeof(PlayerInput) });
                if (checkHold == null) throw new MissingMethodException("Interactor.CheckHold(PlayerInput)");
                harmony = new HarmonyLib.Harmony("TavernCheats.RayGrab");
                harmony.Patch(checkHold, prefix: new HarmonyMethod(typeof(RayGrab), nameof(CheckHoldPrefix)));
                int installed = 1;

                // These hooks improve restoration timing, but are optional. The
                // update loop still restores the original saved grip after release.
                try
                {
                    var stopInteract = AccessTools.Method(typeof(Interactor), "StopInteract", new[] { typeof(bool), typeof(bool) });
                    if (stopInteract == null) throw new MissingMethodException("Interactor.StopInteract(Boolean,Boolean)");
                    harmony.Patch(stopInteract, prefix: new HarmonyMethod(typeof(RayGrab), nameof(StopInteractPrefix)));
                    installed++;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("Ray Grab optional StopInteract hook unavailable: " + e.Message);
                }
                try
                {
                    var detach = AccessTools.Method(typeof(Il2CppAlta.Character.Hand), "Detach", Type.EmptyTypes);
                    if (detach == null) throw new MissingMethodException("Hand.Detach()");
                    harmony.Patch(detach, prefix: new HarmonyMethod(typeof(RayGrab), nameof(DetachPrefix)));
                    installed++;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("Ray Grab optional Hand.Detach hook unavailable: " + e.Message);
                }

                patchReady = true;
                MelonLogger.Msg("Ray Grab initialized: " + installed + "/3 hooks; palm rays, loose pickups and docks");
                return true;
            }
            catch (Exception e)
            {
                patchReady = false;
                try { harmony?.UnpatchSelf(); } catch { }
                harmony = null;
                MelonLogger.Error("Ray Grab unavailable; required CheckHold hook failed: " + e.Message);
                return false;
            }
        }

        public static void Set(bool on)
        {
            if (on && !EnsureInitialized())
            {
                Toast("Ray Grab unavailable; see log");
                StateChanged?.Invoke();
                return;
            }
            if (enabled == on)
            {
                if (!on)
                {
                    CancelNameGrab(true);
                    pendingGrabs.Clear();
                    RestoreAllPalms();
                    highlighter.Clear();
                    HideAimLines();
                }
                StateChanged?.Invoke();
                return;
            }

            enabled = on;
            if (on)
            {
                leftAim = null;
                rightAim = null;
                MelonLogger.Msg("Ray Grab ON: palm-origin ray and visible aim line; loose floor pickups, shelves and pouches supported");
                Toast("Ray Grab ON");
            }
            else
            {
                CancelNameGrab(true);
                pendingGrabs.Clear();
                RestoreAllPalms();
                highlighter.Clear();
                leftAim = null;
                rightAim = null;
                HideAimLines();
                MelonLogger.Msg("Ray Grab OFF: normal game input, aim lines and original grip transforms restored");
                Toast("Ray Grab OFF");
            }
            StateChanged?.Invoke();
        }

        public static void Shutdown()
        {
            enabled = false;
            CancelNameGrab(true);
            RestoreAllPalms();
            highlighter.Clear();
            pendingGrabs.Clear();
            leftAim = null;
            rightAim = null;
            HideAimLines();
            leftAimLine.Dispose();
            rightAimLine.Dispose();
            try { harmony?.UnpatchSelf(); } catch (Exception e) { MelonLogger.Warning("Ray Grab unpatch: " + e.Message); }
            harmony = null;
            patchReady = false;
            patchAttempted = false;
            undockFallback = false;
            undocker = false;
        }

        public static void Update()
        {
            try { UpdatePendingGrabs(); } catch (Exception e) { MelonLogger.Warning("Ray Grab pending update: " + e.Message); }
            try { UpdateNameQueue(); } catch (Exception e) { MelonLogger.Warning("Ray Grab name queue: " + e.Message); }
            try { RestoreReleasedPalms(); } catch (Exception e) { MelonLogger.Warning("Ray Grab palm cleanup: " + e.Message); }
            try { UpdateAimCache(); } catch (Exception e) { MelonLogger.Warning("Ray Grab aim update: " + e.Message); }
            try { UpdateAimLines(); } catch (Exception e) { MelonLogger.Warning("Ray Grab aim line update: " + e.Message); }

            if (enabled && !nameQueueActive && Time.frameCount % AimRefreshFrames == 0)
            {
                try { UpdateHighlight(); } catch (Exception e) { MelonLogger.Warning("Ray Grab highlight update: " + e.Message); }
            }
        }

        // Restore before the game destroys the joint. MoveGripPoint(false) and
        // Hand.Detach() both read gripPointSave, so this must happen first.
        private static void StopInteractPrefix(Interactor __instance)
        {
            try { if (__instance != null) RestorePalmFor(__instance); }
            catch (Exception e) { MelonLogger.Warning("Ray Grab release restore failed: " + e.Message); }
        }

        private static void DetachPrefix(Il2CppAlta.Character.Hand __instance)
        {
            try
            {
                if (__instance != null && __instance.Controller != null)
                    RestorePalmFor(__instance.Controller.Interactor);
            }
            catch (Exception e) { MelonLogger.Warning("Ray Grab detach restore failed: " + e.Message); }
        }

        // Returning false claims only a press with a valid ray target. With no
        // target, the original overlap interaction remains available.
        private static bool CheckHoldPrefix(Interactor __instance)
        {
            bool claimed = false;
            try
            {
                if (!enabled || !patchReady || __instance == null) return true;
                if (nameQueueActive && nameHand != null && __instance == nameHand) return false;
                if (__instance.IsToggleHolding || !__instance.IsLocal || __instance.IsInteracting) return true;
                Controller controller = __instance.Controller;
                if (!IsLocalController(controller)) return true;
                if (HasPending(__instance)) return false;

                AimResult aim = FindAim(controller, __instance);
                SetAimCache(controller, aim);
                PalmFrame frame = aim != null ? aim.Frame : null;
                Target target = aim != null ? aim.Target : null;
                if (target == null) return true;
                claimed = true;
                __instance.OnStartInteractionAttempt();
                PalmState palm = BeginPalm(controller, __instance, frame);
                if (palm == null)
                {
                    MelonLogger.Warning("Ray Grab could not bind a palm grip for " + NameOf(target.Interactable));
                    Toast("Ray Grab palm is unavailable");
                    return false;
                }

                RequestResult result = RequestTarget(__instance, target, palm, false);
                LogTarget(controller, target, result, frame);
                return false;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab CheckHold diagnostic: " + e.Message);
                return !claimed;
            }
        }

        private static RequestResult RequestTarget(Interactor interactor, Target target, PalmState palm, bool isNameRequest)
        {
            if (isNameRequest)
                highlighter.SetTarget(target.Interactable, target.Pickup != target.Interactable ? target.Pickup : null);

            // The undocker is an explicit opt-in to undock first. The fallback
            // below is deliberately different: it only runs after a normal
            // interaction request has failed.
            if (undocker && CanUndock(target)) return RequestUndockThenGrab(interactor, target, palm, isNameRequest);
            return RequestNormalTarget(interactor, target, palm, isNameRequest);
        }

        private static RequestResult RequestNormalTarget(Interactor interactor, Target target, PalmState palm, bool isNameRequest)
        {
            try
            {
                interactor.GetConfirmationOnInteractable(target.Interactable);
                if (interactor.IsInteracting) return InteractionStarted(palm);
                return QueuePending(interactor, target, palm, isNameRequest, false, Time.time + PendingSeconds);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab interaction request failed: " + e.Message);
                if (interactor.IsInteracting) return InteractionStarted(palm);
                // A forwarding exception is a failed normal grab. Only the
                // explicit fallback opt-in may try the per-item path here; the
                // undocker has its own before-grab path above.
                if (undockFallback && CanUndock(target))
                    return QueuePending(interactor, target, palm, isNameRequest, false, Time.time);
                RestorePalm(palm);
                return RequestResult.Failed;
            }
        }

        private static RequestResult RequestUndockThenGrab(Interactor interactor, Target target, PalmState palm, bool isNameRequest)
        {
            try
            {
                UndockTarget(interactor, target);
                interactor.GetConfirmationOnInteractable(target.Interactable);
                if (interactor.IsInteracting) return InteractionStarted(palm);
                // The undock was already attempted. Do not undock a second time
                // if the native confirmation is asynchronous or fails.
                return QueuePending(interactor, target, palm, isNameRequest, true, Time.time + PendingSeconds);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab undocker request failed: " + e.Message);
                if (interactor.IsInteracting) return InteractionStarted(palm);
                // If undocking did succeed but confirmation threw, retain the
                // exact loose pickup for one normal retry, never another undock.
                if (target.Pickup != null && !target.Pickup.IsDocked && target.Pickup.IsInteractable && target.Pickup.Rigidbody != null)
                {
                    target.Interactable = target.Pickup;
                    target.Dock = null;
                    return QueuePending(interactor, target, palm, isNameRequest, true, Time.time + PendingSeconds);
                }
                RestorePalm(palm);
                return RequestResult.Failed;
            }
        }

        private static RequestResult InteractionStarted(PalmState palm)
        {
            if (palm != null) palm.PendingUntil = Time.time + PendingSeconds;
            MelonLogger.Msg("Ray Grab interaction started");
            return RequestResult.Started;
        }

        private static RequestResult QueuePending(Interactor interactor, Target target, PalmState palm,
            bool isNameRequest, bool triedUndock, float due)
        {
            pendingGrabs.Add(new PendingGrab
            {
                Interactor = interactor,
                Target = target,
                Palm = palm,
                Due = due,
                TriedUndock = triedUndock,
                IsNameRequest = isNameRequest
            });
            if (palm != null) palm.PendingUntil = Time.time + PendingSeconds;
            return RequestResult.Pending;
        }

        private static bool CanUndock(Target target)
        {
            try
            {
                return target != null && target.Pickup != null && target.Pickup.IsDocked && target.Pickup.Dock != null;
            }
            catch
            {
                return false;
            }
        }

        private static void UndockTarget(Interactor interactor, Target target)
        {
            if (!CanUndock(target)) throw new InvalidOperationException("target is no longer docked");
            Pickup pickup = target.Pickup;
            // This is the game's per-item operation. Never call UndockAll:
            // other dock contents must remain undisturbed.
            pickup.Undock(interactor, true, 1);
            interactor.ResetTimeout();
            target.Interactable = pickup;
            target.Dock = null;
            if (pickup.IsDocked || !pickup.IsInteractable || pickup.Rigidbody == null)
                throw new InvalidOperationException("targeted undock left the pickup unavailable");
            MelonLogger.Msg("Ray Grab targeted undock: one item requested for " + NameOf(pickup));
        }

        private static void UpdatePendingGrabs()
        {
            if (!enabled)
            {
                pendingGrabs.Clear();
                return;
            }
            for (int i = pendingGrabs.Count - 1; i >= 0; i--)
            {
                PendingGrab pending = pendingGrabs[i];
                if (pending.Interactor == null || pending.Target == null || pending.Target.Interactable == null)
                {
                    pendingGrabs.RemoveAt(i);
                    RestorePalm(pending.Palm);
                    if (pending.IsNameRequest) NameRequestFinished(false);
                    continue;
                }
                if (pending.Interactor.IsInteracting)
                {
                    pendingGrabs.RemoveAt(i);
                    CompletePending(pending, true, "confirmed");
                    continue;
                }
                if (Time.time < pending.Due) continue;

                if (!pending.TriedUndock && undockFallback && CanUndock(pending.Target))
                {
                    // Set this before calling native code so an exception can
                    // never cause a second undock of the same targeted item.
                    pending.TriedUndock = true;
                    try
                    {
                        UndockTarget(pending.Interactor, pending.Target);
                        pending.Interactor.GetConfirmationOnInteractable(pending.Target.Interactable);
                        if (pending.Interactor.IsInteracting)
                        {
                            pendingGrabs.RemoveAt(i);
                            CompletePending(pending, true, "confirmed after targeted undock");
                            continue;
                        }
                    }
                    catch (Exception e)
                    {
                        MelonLogger.Warning("Ray Grab targeted undock failed: " + e.Message);
                    }
                    pending.Due = Time.time + PendingSeconds;
                    continue;
                }

                pendingGrabs.RemoveAt(i);
                CompletePending(pending, false, "no interaction started");
            }
        }

        private static void CompletePending(PendingGrab pending, bool success, string reason)
        {
            if (success)
            {
                if (pending.Palm != null) pending.Palm.PendingUntil = Time.time + PendingSeconds;
                MelonLogger.Msg("Ray Grab request " + reason + ": " + NameOf(pending.Interactor.InteractingWith));
            }
            else
            {
                RestorePalm(pending.Palm);
                MelonLogger.Warning("Ray Grab request failed: " + reason + " for " + NameOf(pending.Target.Interactable));
            }
            if (pending.IsNameRequest) NameRequestFinished(success);
        }

        private static void NameRequestFinished(bool success)
        {
            if (!nameQueueActive) return;
            nameWaitingForRequest = false;
            nameOwnsHeldItem = success;
            nextNameGrabTime = Time.time + NameStepSeconds;
        }

        private static bool IsLocalController(Controller controller)
        {
            if (controller == null) return false;
            try
            {
                PlayerController player = PlayerController.Current;
                if (player == null) return false;
                return player.LeftController == controller || player.RightController == controller;
            }
            catch
            {
                return false;
            }
        }

        private static AimResult FindAim(Controller controller, Interactor interactor)
        {
            PalmFrame frame = GetPalmFrame(controller);
            if (controller == null || interactor == null || frame == null) return null;
            Vector3 direction = GetAimDirection(controller, frame);
            if (direction.sqrMagnitude < 0.001f) return null;

            // The cast and the visible line use this exact palm origin. Do not
            // move the origin to the controller or to a thumb/grip point.
            Vector3 origin = frame.Position;
            int mask = interactor.collisionMask;
            if (mask == 0) mask = ~0;
            PlayerController player = PlayerController.Current;
            var allHits = new List<RaycastHit>();
            try
            {
                Il2CppStructArray<RaycastHit> rayHits = Physics.RaycastAll(origin, direction, Reach, mask, QueryTriggerInteraction.Collide);
                AddHits(allHits, rayHits);
                Il2CppStructArray<RaycastHit> castHits = Physics.SphereCastAll(origin, CastRadius, direction, Reach, mask, QueryTriggerInteraction.Collide);
                AddHits(allHits, castHits);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab raycast diagnostic: " + e.Message);
            }

            Target best = ConsiderHits(allHits, interactor, player);
            float distance = Reach;
            if (best != null)
            {
                distance = best.Distance;
            }
            else
            {
                // End the line on the first visible surface, or at full reach
                // when the palm is pointing into open space.
                foreach (RaycastHit hit in allHits)
                {
                    if (hit.collider == null || hit.collider.isTrigger || IsOwnCollider(hit.collider, player)) continue;
                    distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance));
                }
            }
            distance = Mathf.Clamp(distance, 0.05f, Reach);
            return new AimResult
            {
                Controller = controller,
                Frame = frame,
                Origin = origin,
                Direction = direction,
                Distance = distance,
                Target = best
            };
        }

        // true: the ray shoots out of the palm's face. false: it starts at the
        // palm but follows the controller's pointing direction.
        private static readonly bool AimFromPalmFace = true;
        private const float PalmLift = 0.02f;     // metres out from the bones to the skin

        // The finger "root" bone can be the joint down by the wrist, which puts
        // the midpoint under the thumb. Step along it until we reach the knuckle.
        private static Vector3 Knuckle(Transform finger, Vector3 wrist)
        {
            Transform joint = finger;
            for (int i = 0; i < 2 && joint.childCount > 0 && (joint.position - wrist).magnitude < 0.06f; i++)
                joint = joint.GetChild(0);
            return joint.position;
        }

        private static Vector3 GetAimDirection(Controller controller, PalmFrame frame)
        {
            if (AimFromPalmFace && frame.FromBones) return frame.Normal;
            // Keep the tracked controller's intuitive pointing direction, but
            // anchor it at the bone-derived palm. The palm rotation is the
            // fallback when a platform does not provide a controller forward.
            Vector3 direction = controller.transform.forward;
            if (direction.sqrMagnitude < 0.001f) direction = frame.Rotation * Vector3.forward;
            if (direction.sqrMagnitude < 0.001f) return Vector3.zero;
            return direction.normalized;
        }

        private static void AddHits(List<RaycastHit> destination, Il2CppStructArray<RaycastHit> source)
        {
            if (source == null) return;
            for (int i = 0; i < source.Length; i++) destination.Add(source[i]);
        }

        private static Target ConsiderHits(List<RaycastHit> hits, Interactor interactor, PlayerController player)
        {
            Target best = null;
            foreach (RaycastHit hit in hits)
            {
                if (IsOwnCollider(hit.collider, player)) continue;
                Target candidate = TargetFor(hit.collider, hit.distance, interactor, player);
                if (candidate == null) continue;
                if (IsBlocked(candidate, hit, hits, interactor, player)) continue;
                if (best == null || hit.distance < best.Distance) best = candidate;
            }
            return best;
        }

        private static bool IsBlocked(Target candidate, RaycastHit candidateHit, List<RaycastHit> hits,
            Interactor interactor, PlayerController player)
        {
            foreach (RaycastHit blocker in hits)
            {
                if (blocker.collider == null || IsOwnCollider(blocker.collider, player) || blocker.collider.isTrigger) continue;
                if (blocker.distance >= candidateHit.distance - 0.001f) continue;

                Target blockerTarget = TargetFor(blocker.collider, blocker.distance, interactor, player);
                if (blockerTarget != null && SameTarget(blockerTarget, candidate)) continue;
                // Only an upward-facing supporting surface may be bypassed for
                // an item resting on it. A wall, ceiling, or other solid hit
                // still occludes the candidate even within FloorTolerance.
                if (IsSupportingSurface(blocker, candidate)) continue;
                return true;
            }
            return false;
        }

        private static bool SameTarget(Target a, Target b)
        {
            if (a == null || b == null) return false;
            if (a.Pickup != null && b.Pickup != null && a.Pickup == b.Pickup) return true;
            if (a.Interactable != null && a.Interactable == b.Interactable) return true;
            return a.Dock != null && a.Dock == b.Dock;
        }

        private static bool IsSupportingSurface(RaycastHit blocker, Target candidate)
        {
            if (blocker.normal.y < 0.35f) return false;
            try
            {
                Component value = candidate.Pickup != null ? (Component)candidate.Pickup : (Component)candidate.Interactable;
                if (value == null) return false;
                // The item origin must be on/above the supporting surface (with
                // a small tolerance), not behind a floor or shelf from below.
                return value.transform.position.y >= blocker.point.y - FloorTolerance;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsOwnCollider(Collider collider, PlayerController player)
        {
            if (collider == null || player == null) return false;
            try
            {
                if (collider.transform.IsChildOf(player.transform)) return true;
                return collider.GetComponentInParent<PlayerController>() == player;
            }
            catch { return false; }
        }

        private static Target TargetFor(Collider collider, float distance, Interactor interactor, PlayerController player)
        {
            if (collider == null || interactor == null) return null;
            try
            {
                // Match the game's own collider-to-body resolution first. A
                // plain parent lookup alone can miss a pickup whose collider is
                // on a child or whose body owns the interactable component.
                Interactable interactable = ResolveInteractable(collider);
                Pickup pickup = ResolvePickup(collider, interactable);
                PickupDock dock = ResolveDock(collider, interactable, pickup);
                PickupContainer container = ResolveContainer(collider, interactable);

                // The pickup's own dock state is authoritative. In particular,
                // a loose child with a stale Dock reference must remain loose.
                if (pickup != null)
                {
                    if (pickup.IsDocked)
                    {
                        if (pickup.Dock == null) return null;
                        Interactable preferred = container != null && container.Pickup == pickup ? container : null;
                        return MakeDockTarget(pickup.Dock, pickup, distance, interactor, preferred);
                    }
                    return TargetForLoosePickup(pickup, distance, interactor);
                }

                if (container != null)
                {
                    Pickup containerPickup = container.Pickup;
                    if (containerPickup != null && containerPickup.IsDocked && containerPickup.Dock != null)
                        return MakeDockTarget(containerPickup.Dock, containerPickup, distance, interactor, container);
                    PickupDock containerDock = FindContainerDock(container, dock, containerPickup);
                    if (containerDock != null && HasContents(containerDock))
                    {
                        Pickup docked = containerDock.DockedPickup;
                        return MakeDockTarget(containerDock, docked, distance, interactor, container);
                    }
                }

                if (dock != null && HasContents(dock))
                {
                    Pickup docked = dock.DockedPickup;
                    return MakeDockTarget(dock, docked, distance, interactor, null);
                }
                return null;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab target diagnostic: " + e.Message);
                return null;
            }
        }

        private static Interactable ResolveInteractable(Collider collider)
        {
            Interactable value = collider.GetComponentIncludingBody<Interactable>();
            return value != null ? value : collider.GetComponentInParent<Interactable>();
        }

        private static Pickup ResolvePickup(Collider collider, Interactable interactable)
        {
            Pickup value = interactable != null ? interactable.TryCast<Pickup>() : null;
            if (value != null) return value;
            value = collider.GetComponentIncludingBody<Pickup>();
            return value != null ? value : collider.GetComponentInParent<Pickup>();
        }

        private static PickupDock ResolveDock(Collider collider, Interactable interactable, Pickup pickup)
        {
            PickupDock value = interactable != null ? interactable.TryCast<PickupDock>() : null;
            if (value != null) return value;
            if (pickup != null && pickup.IsDocked && pickup.Dock != null) return pickup.Dock;
            value = collider.GetComponentIncludingBody<PickupDock>();
            return value != null ? value : collider.GetComponentInParent<PickupDock>();
        }

        private static PickupContainer ResolveContainer(Collider collider, Interactable interactable)
        {
            PickupContainer value = interactable != null ? interactable.TryCast<PickupContainer>() : null;
            if (value != null) return value;
            value = collider.GetComponentIncludingBody<PickupContainer>();
            return value != null ? value : collider.GetComponentInParent<PickupContainer>();
        }

        private static PickupDock FindContainerDock(PickupContainer container, PickupDock resolved, Pickup containerPickup)
        {
            if (containerPickup != null && containerPickup.Dock != null) return containerPickup.Dock;
            if (resolved != null) return resolved;
            PickupDock value = container.GetComponentInChildren<PickupDock>(true);
            return value != null ? value : container.GetComponentInParent<PickupDock>();
        }

        private static Pickup GetDockPickup(PickupDock dock)
        {
            if (dock == null) return null;
            try
            {
                if (dock.DockedPickup != null) return dock.DockedPickup;
                // On a client, quantity-only docks can forward through this
                // list even while DockedPickup is temporarily null.
                var clientDocked = dock.clientDocked;
                if (clientDocked != null && clientDocked.Count > 0) return clientDocked[0];
            }
            catch { }
            return null;
        }

        private static Target MakeDockTarget(PickupDock dock, Pickup pickup, float distance, Interactor interactor, Interactable preferred)
        {
            if (dock == null || interactor == null) return null;
            if (pickup == null) pickup = GetDockPickup(dock);
            Interactable request = preferred != null && preferred.IsInteractable ? preferred : null;
            if (request == null && dock.IsInteractable) request = dock;
            if (request == null && pickup != null && pickup.IsInteractable) request = pickup;
            // An inactive dock can still forward to its contained pickup. Keep
            // it as the request target when no active alternative was found;
            // StartInteract performs the game's normal forwarding and filters.
            if (request == null) request = dock;
            if (request == null) return null;
            if ((request.Channels & interactor.Channels) == 0 &&
                (dock.Channels & interactor.Channels) == 0 &&
                (pickup == null || (pickup.Channels & interactor.Channels) == 0)) return null;
            return new Target
            {
                Interactable = request,
                Pickup = pickup,
                Dock = dock,
                Distance = distance,
                Quantity = Math.Max(1, dock.QuantityStored)
            };
        }

        private static Target TargetForLoosePickup(Pickup pickup, float distance, Interactor interactor)
        {
            if (pickup == null || !pickup.IsInteractable || pickup.Rigidbody == null) return null;
            if ((pickup.Channels & interactor.Channels) == 0) return null;
            return new Target
            {
                Interactable = pickup,
                Pickup = pickup,
                Dock = null,
                Distance = distance,
                Quantity = Math.Max(1, pickup.GetQuantity())
            };
        }

        private static Target TargetForNamedPickup(Pickup pickup, Interactor interactor)
        {
            if (pickup == null || pickup.Rigidbody == null) return null;
            if (pickup.IsDocked)
            {
                if (pickup.Dock == null) return null;
                return MakeDockTarget(pickup.Dock, pickup, 0f, interactor, null);
            }
            return TargetForLoosePickup(pickup, 0f, interactor);
        }

        private static bool HasContents(PickupDock dock)
        {
            if (dock == null) return false;
            try
            {
                return dock.HasDockedPickup || dock.QuantityStored > 0 || GetDockPickup(dock) != null;
            }
            catch
            {
                return false;
            }
        }

        private static PalmFrame GetPalmFrame(Controller controller)
        {
            Transform fallback = controller != null && controller.GripPoint != null
                ? controller.GripPoint : (controller != null ? controller.transform : null);
            var frame = new PalmFrame
            {
                Position = fallback != null ? fallback.position : Vector3.zero,
                Rotation = fallback != null ? fallback.rotation : Quaternion.identity,
                Normal = fallback != null ? fallback.up : Vector3.up,
                Wrist = fallback,
                FromBones = false,
                UsedBoneNames = false,
                BindingTier = "grip-fallback"
            };
            if (controller == null) return frame;
            try
            {
                var hand = controller.Hand;
                var master = hand != null ? hand.MasterHand : null;
                // MasterHand is on the same GameObject as Controller and Hand.
                if (master == null) master = controller.GetComponent<Il2CppAlta.Character.MasterHand>();
                if (master == null && hand != null) master = hand.GetComponent<Il2CppAlta.Character.MasterHand>();
                if (master == null)
                    master = controller.GetComponentInChildren<Il2CppAlta.Character.MasterHand>(true);
                if (master == null) return frame;

                Transform wrist = master.MasterHandRoot;
                if (wrist == null)
                    wrist = FindNamedTransform(controller.transform, IsRightHand(controller) ? "wrist_R_jnt" : "wrist_L_jnt");
                if (wrist == null) return frame;

                Il2CppReferenceArray<Transform> fingers = null;
                try { fingers = Il2CppAlta.Character.MasterHand.GetFingerBonesFromRoot(wrist); }
                catch { fingers = null; }
                Transform thumb = null;
                Transform middle = null;
                bool usedNames = false;
                if (fingers != null)
                {
                    // Prefer the actual root names; some rigs have a different
                    // child ordering even though the usual map is [thumb,index,middle,...].
                    for (int i = 0; i < fingers.Length; i++)
                    {
                        Transform finger = fingers[i];
                        if (finger == null) continue;
                        string fingerName = finger.name ?? "";
                        if (thumb == null && fingerName.IndexOf("thumb", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            thumb = finger;
                            usedNames = true;
                        }
                        if (middle == null && fingerName.IndexOf("middle", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            middle = finger;
                            usedNames = true;
                        }
                    }
                    if (thumb == null && fingers.Length > 0) thumb = fingers[0];
                    if (middle == null && fingers.Length > 2) middle = fingers[2];
                }
                if (thumb == null)
                {
                    thumb = FindNamedTransform(wrist, "thumbroot");
                    if (thumb != null) usedNames = true;
                }
                if (middle == null)
                {
                    middle = FindNamedTransform(wrist, "middleroot");
                    if (middle != null) usedNames = true;
                }
                if (thumb == null || middle == null) return frame;
                frame.ThumbName = thumb.name ?? "<unnamed>";
                frame.MiddleName = middle.name ?? "<unnamed>";

                Vector3 wristPosition = wrist.position;
                Vector3 middleVector = middle.position - wristPosition;
                Vector3 thumbVector = thumb.position - wristPosition;
                if (middleVector.sqrMagnitude < 0.000001f || thumbVector.sqrMagnitude < 0.000001f) return frame;
                Vector3 normal = IsRightHand(controller) ? Vector3.Cross(middleVector, thumbVector) : Vector3.Cross(thumbVector, middleVector);
                if (normal.sqrMagnitude < 0.000001f) normal = Vector3.Cross(middleVector, thumbVector);
                if (normal.sqrMagnitude < 0.000001f) return frame;
                normal.Normalize();
                Vector3 tangent = middleVector.normalized;
                // Centre of the palm: most of the way to the middle knuckle, nudged
                // away from the thumb, then out to the palm's surface.
                Vector3 knuckle = Knuckle(middle, wristPosition);
                Vector3 centre = Vector3.Lerp(wristPosition, knuckle, 0.65f);
                Vector3 awayFromThumb = Vector3.ProjectOnPlane(wristPosition - thumb.position, (knuckle - wristPosition).normalized);
                awayFromThumb = Vector3.ProjectOnPlane(awayFromThumb, normal);
                if (awayFromThumb.sqrMagnitude > 0.000001f) centre += awayFromThumb.normalized * 0.008f;
                frame.Position = centre + normal * PalmLift;
                frame.Rotation = Quaternion.LookRotation(tangent, normal);
                frame.Normal = normal;
                frame.Wrist = wrist;
                frame.FromBones = true;
                frame.UsedBoneNames = usedNames;
                frame.BindingTier = usedNames ? "master-hand-bones-by-name" : "master-hand-bones-index-fallback";
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab palm bone diagnostic: " + e.Message);
            }
            return frame;
        }

        private static Transform FindNamedTransform(Transform root, string name)
        {
            if (root == null) return null;
            try
            {
                var transforms = root.GetComponentsInChildren<Transform>(true);
                foreach (Transform candidate in transforms)
                {
                    if (candidate == null) continue;
                    string candidateName = candidate.name ?? "";
                    if (candidateName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return candidate;
                }
            }
            catch { }
            return null;
        }

        private static bool IsRightHand(Controller controller)
        {
            try
            {
                PlayerController player = PlayerController.Current;
                return player != null && player.RightController == controller;
            }
            catch { return false; }
        }

        private static PalmState BeginPalm(Controller controller, Interactor interactor, PalmFrame frame)
        {
            if (controller == null || interactor == null || frame == null || controller.GripPoint == null) return null;
            int id = ((Object)controller).GetInstanceID();
            for (int i = palmStates.Count - 1; i >= 0; i--)
            {
                PalmState old = palmStates[i];
                if ((Object)(object)old.Controller == (Object)null)
                {
                    RestorePalm(old);
                    palmStates.RemoveAt(i);
                    continue;
                }
                if (old.Interactor == null)
                {
                    RestorePalm(old);
                    palmStates.RemoveAt(i);
                    continue;
                }
                if (((Object)old.Controller).GetInstanceID() == id)
                {
                    if (old.Interactor != null && old.Interactor.IsInteracting) return old;
                    RestorePalm(old);
                    palmStates.RemoveAt(i);
                }
            }

            var hand = controller.Hand;
            Transform grip = controller.GripPoint;
            if (hand == null) return null;
            Transform saveParent = frame.Wrist;
            if (saveParent == null && hand.MasterHand != null) saveParent = hand.MasterHand.MasterHandRoot;
            if (saveParent == null) saveParent = grip.parent;
            if (saveParent == null) return null;

            Transform originalParent = grip.parent;
            Vector3 originalLocalPosition = grip.localPosition;
            Quaternion originalLocalRotation = grip.localRotation;
            Vector3 originalLocalScale = grip.localScale;
            TransformSave originalSave = hand.gripPointSave;
            if (originalSave == null)
            {
                // SetupWithController normally creates this save. Recreate an
                // equivalent local save if a platform has not initialized it yet.
                originalSave = grip.Save(true, true);
                if (originalSave == null) throw new InvalidOperationException("Transform.Save returned null");
                originalSave.Set(originalLocalPosition, originalLocalRotation,
                    originalLocalScale, originalParent, true, true);
            }
            var state = new PalmState
            {
                Controller = controller,
                Interactor = interactor,
                Grip = grip,
                OriginalParent = originalParent,
                OriginalLocalPosition = originalLocalPosition,
                OriginalLocalRotation = originalLocalRotation,
                OriginalLocalScale = originalLocalScale,
                OriginalSave = originalSave,
                PendingUntil = Time.time + PendingSeconds,
                Active = true
            };
            try
            {
                Vector3 localPosition = saveParent.InverseTransformPoint(frame.Position);
                Quaternion localRotation = Quaternion.Inverse(saveParent.rotation) * frame.Rotation;
                TransformSave palmSave = grip.Save(true, true);
                if (palmSave == null) throw new InvalidOperationException("Transform.Save returned null for palm grip");
                Vector3 palmLocalScale = grip.localScale;
                palmSave.Set(localPosition, localRotation, palmLocalScale, saveParent, true, true);
                hand.gripPointSave = palmSave;
                // TransformSave.Set only records a pose. Apply the new parent and
                // local pose too, otherwise the old rig parent continues to move
                // the grip while the item is held.
                grip.parent = saveParent;
                grip.localPosition = localPosition;
                grip.localRotation = localRotation;
                grip.localScale = palmLocalScale;
                palmStates.Add(state);
                MelonLogger.Msg("Ray Grab palm bind: tier=" + frame.BindingTier + ", bones=" + frame.FromBones +
                    ", boneNames=" + frame.UsedBoneNames + ", wrist=" + (frame.Wrist != null ? frame.Wrist.name : "<null>") +
                    ", thumb=" + frame.ThumbName + ", middle=" + frame.MiddleName +
                    ", origin=" + frame.Position + ", rotation=" + frame.Rotation);
                return state;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab palm bind failed: " + e.Message);
                RestorePalm(state);
                return null;
            }
        }

        private static void RestoreReleasedPalms()
        {
            for (int i = palmStates.Count - 1; i >= 0; i--)
            {
                PalmState state = palmStates[i];
                if (state == null)
                {
                    palmStates.RemoveAt(i);
                    continue;
                }
                if (!state.Active)
                {
                    palmStates.RemoveAt(i);
                    continue;
                }
                if ((Object)(object)state.Controller == (Object)null || (Object)(object)state.Interactor == (Object)null)
                {
                    // The interactor may be destroyed while the grip object is
                    // still alive. Restore the saved transform before dropping
                    // the state instead of leaving the palm displaced.
                    RestorePalm(state);
                    palmStates.RemoveAt(i);
                    continue;
                }
                if (HasPending(state.Interactor)) continue;
                if (!state.Interactor.IsInteracting && Time.time >= state.PendingUntil)
                {
                    RestorePalm(state);
                    palmStates.RemoveAt(i);
                }
            }
        }

        private static bool HasPending(Interactor interactor)
        {
            for (int i = 0; i < pendingGrabs.Count; i++)
                if (pendingGrabs[i].Interactor == interactor) return true;
            return false;
        }

        private static void RestoreAllPalms()
        {
            for (int i = 0; i < palmStates.Count; i++) RestorePalm(palmStates[i]);
            palmStates.Clear();
        }

        private static void RestorePalmFor(Interactor interactor)
        {
            for (int i = palmStates.Count - 1; i >= 0; i--)
            {
                if (palmStates[i].Interactor == interactor)
                {
                    RestorePalm(palmStates[i]);
                    palmStates.RemoveAt(i);
                }
            }
        }

        private static void RestorePalm(PalmState state)
        {
            if (state == null || !state.Active) return;
            try
            {
                if ((Object)(object)state.Controller != (Object)null)
                {
                    var hand = state.Controller.Hand;
                    if ((Object)(object)hand != (Object)null && state.OriginalSave != null)
                        hand.gripPointSave = state.OriginalSave;
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab hand save restore failed: " + e.Message);
            }
            try
            {
                if ((Object)(object)state.Grip != (Object)null)
                {
                    state.Grip.parent = state.OriginalParent;
                    state.Grip.localPosition = state.OriginalLocalPosition;
                    state.Grip.localRotation = state.OriginalLocalRotation;
                    state.Grip.localScale = state.OriginalLocalScale;
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab grip transform restore failed: " + e.Message);
            }
            state.Active = false;
        }

        private static void SetAimCache(Controller controller, AimResult aim)
        {
            if (controller == null) return;
            if (IsRightHand(controller)) rightAim = aim;
            else leftAim = aim;
        }

        private static void UpdateAimCache()
        {
            if (!enabled || nameQueueActive || Time.frameCount % AimRefreshFrames != 0) return;
            PlayerController player = PlayerController.Current;
            if (player == null)
            {
                leftAim = null;
                rightAim = null;
                highlighter.Clear();
                return;
            }
            leftAim = FindAim(player.LeftController, player.LeftController != null ? player.LeftController.Interactor : null);
            rightAim = FindAim(player.RightController, player.RightController != null ? player.RightController.Interactor : null);
        }

        private static void UpdateAimLines()
        {
            if (!enabled || nameQueueActive)
            {
                HideAimLines();
                return;
            }
            PlayerController player = PlayerController.Current;
            if (player == null)
            {
                HideAimLines();
                return;
            }
            UpdateAimLine(player.LeftController, leftAim, leftAimLine);
            UpdateAimLine(player.RightController, rightAim, rightAimLine);
        }

        private static void UpdateAimLine(Controller controller, AimResult cached, RayAimLine line)
        {
            if (controller == null || controller.Interactor == null || controller.Interactor.IsInteracting)
            {
                line.Set(false, Vector3.zero, Vector3.zero, IdleLineColor);
                return;
            }
            if (cached != null && cached.Controller == controller)
            {
                // Use the same origin/direction/distance that produced the
                // cached cast result, so the visible line cannot drift to a
                // different palm frame between refreshes.
                Color cachedColor = cached.Target != null ? TargetLineColor : IdleLineColor;
                line.Set(true, cached.Origin, cached.Origin + cached.Direction * cached.Distance, cachedColor);
                return;
            }

            PalmFrame frame = GetPalmFrame(controller);
            if (frame == null)
            {
                line.Set(false, Vector3.zero, Vector3.zero, IdleLineColor);
                return;
            }
            Vector3 direction = GetAimDirection(controller, frame);
            if (direction.sqrMagnitude < 0.001f)
            {
                line.Set(false, Vector3.zero, Vector3.zero, IdleLineColor);
                return;
            }
            line.Set(true, frame.Position, frame.Position + direction * Reach, IdleLineColor);
        }

        private static void HideAimLines()
        {
            leftAimLine.Set(false, Vector3.zero, Vector3.zero, IdleLineColor);
            rightAimLine.Set(false, Vector3.zero, Vector3.zero, IdleLineColor);
        }

        private static void UpdateHighlight()
        {
            if (nameQueueActive) return;
            PlayerController player = PlayerController.Current;
            if (player == null || !enabled)
            {
                highlighter.Clear();
                return;
            }
            Target best = null;
            Controller left = player.LeftController;
            Controller right = player.RightController;
            if (leftAim != null && leftAim.Controller == left && left != null && left.Interactor != null &&
                !left.Interactor.IsInteracting && leftAim.Target != null) best = leftAim.Target;
            if (rightAim != null && rightAim.Controller == right && right != null && right.Interactor != null &&
                !right.Interactor.IsInteracting && rightAim.Target != null &&
                (best == null || rightAim.Target.Distance < best.Distance)) best = rightAim.Target;
            if (best == null) highlighter.Clear();
            else highlighter.SetTarget(best.Interactable, best.Pickup != best.Interactable ? best.Pickup : null);
        }

        /// <summary>
        /// Starts a nearest-first sequence of game grabs. Blank amount means all
        /// matching loaded pickups. The previous queued item is released before
        /// the next request; the final successfully grabbed item stays held.
        /// </summary>
        public static bool GrabByName(string name, string amountText)
        {
            string query = (name ?? "").Trim();
            if (query.Length == 0)
            {
                Toast("Enter an item name first");
                return false;
            }
            if (!enabled)
            {
                Toast("Enable Ray Grab before using grab by name");
                return false;
            }
            if (!EnsureInitialized()) return false;

            CancelNameGrab(true);
            PlayerController player = PlayerController.Current;
            if (player == null)
            {
                Toast("Grab by name needs you to be in a world");
                return false;
            }
            Interactor hand = ChooseFreeHand(player);
            if (hand == null)
            {
                Toast("Both hands are busy; release an item first");
                return false;
            }

            int amount;
            string amountInput = (amountText ?? "").Trim();
            if (amountInput.Length == 0) amount = int.MaxValue;
            else if (!int.TryParse(amountInput, NumberStyles.Integer, CultureInfo.InvariantCulture, out amount) || amount <= 0)
            {
                Toast("Amount must be a positive whole number, or blank for everything");
                return false;
            }

            bool allLoaded = amountInput.Length == 0;
            nameHand = hand;
            List<NamedPickup> matches = FindMatches(hand, query, !allLoaded);
            if (matches.Count == 0)
            {
                nameHand = null;
                Toast(allLoaded ? "No loaded pickups match that name" : "No matching pickups within ray reach");
                return false;
            }
            int count = Math.Min(amount, matches.Count);
            for (int i = 0; i < count; i++) nameQueue.Enqueue(matches[i].Pickup);
            nameTotal = count;
            nameQueueActive = true;
            nameWaitingForRequest = false;
            nameOwnsHeldItem = false;
            nextNameGrabTime = Time.time;
            MelonLogger.Msg("Grab by name '" + query + "': " + count + (allLoaded
                ? " nearest loaded match(es) from the entire loaded scene"
                : " nearest loaded match(es) within ray reach") +
                ", sequential hand grabs; partial case-insensitive matching");
            Toast("Grab by name: " + count + " item(s)");
            return true;
        }

        public static void CancelNameGrab(bool releaseHeld)
        {
            bool wasActive = nameQueueActive;
            Interactor hand = nameHand;
            nameQueueActive = false;
            nameWaitingForRequest = false;
            nameQueue.Clear();
            if (hand != null)
            {
                // Remove a pending request as well as clearing the queue. Otherwise
                // its timeout could start an interaction after cancellation.
                for (int i = pendingGrabs.Count - 1; i >= 0; i--)
                {
                    if (pendingGrabs[i].IsNameRequest && pendingGrabs[i].Interactor == hand)
                    {
                        RestorePalm(pendingGrabs[i].Palm);
                        pendingGrabs.RemoveAt(i);
                    }
                }
                if (releaseHeld && nameOwnsHeldItem)
                {
                    try
                    {
                        if (hand.IsInteracting) hand.StopInteract(false, false);
                    }
                    catch (Exception e) { MelonLogger.Warning("Ray Grab name release failed: " + e.Message); }
                }
                RestorePalmFor(hand);
            }
            nameOwnsHeldItem = false;
            nameHand = null;
            nameTotal = 0;
            if (wasActive) Toast(releaseHeld ? "Name grab cancelled" : "Name grab stopped; current item remains held");
        }

        private static Interactor ChooseFreeHand(PlayerController player)
        {
            Controller right = player.RightController;
            Controller left = player.LeftController;
            if (right != null && right.Interactor != null && !right.Interactor.IsInteracting) return right.Interactor;
            if (left != null && left.Interactor != null && !left.Interactor.IsInteracting) return left.Interactor;
            return null;
        }

        private static List<NamedPickup> FindMatches(Interactor hand, string query, bool limitToRayReach)
        {
            var matches = new List<NamedPickup>();
            PalmFrame handFrame = hand.Controller != null ? GetPalmFrame(hand.Controller) : null;
            Vector3 handPosition = handFrame != null ? handFrame.Position : hand.transform.position;
            float reachSquared = Reach * Reach;
            PlayerController player = PlayerController.Current;
            try
            {
                var loaded = Object.FindObjectsOfType<Pickup>();
                if (loaded != null)
                {
                    foreach (Pickup pickup in loaded)
                    {
                        try
                        {
                            if (pickup == null || pickup.gameObject == null || !pickup.gameObject.activeInHierarchy) continue;
                            if (pickup.Rigidbody == null) continue;
                            if (ExcludeInventory && IsInventoryPickup(pickup, player)) continue;
                            if (!MatchesName(pickup, query)) continue;
                            float distance = (pickup.transform.position - handPosition).sqrMagnitude;
                            // A positive amount uses the normal interaction reach. A blank
                            // amount deliberately has no 12 m / ray-reach restriction.
                            if (limitToRayReach && distance > reachSquared) continue;
                            matches.Add(new NamedPickup { Pickup = pickup, Distance = distance });
                        }
                        catch { }
                    }
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Ray Grab name discovery failed: " + e.Message);
            }
            matches.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            return matches;
        }

        private static bool IsInventoryPickup(Pickup pickup, PlayerController player)
        {
            if (pickup == null || player == null) return false;
            try
            {
                // Hands are deliberately not inventory for this feature. Check
                // this before looking at docks: a held item can also have a dock.
                if (IsHeldInHand(pickup, player)) return false;
                if (!pickup.IsDocked || pickup.Dock == null) return false;

                // The game exposes separate stores for the back/hip/belt (the
                // bag/hotbar) and the two hands. Use the dock stores, not the
                // hand stores, so the distinction remains explicit.
                PlayerCharacter character = FindPlayerCharacter(player);
                if (character != null && character.Inventory != null)
                {
                    Il2CppAlta.Character.Inventory inventory = character.Inventory;
                    if (IsInDockStore(pickup, inventory.BackDock) ||
                        IsInDockStore(pickup, inventory.LeftHipDock) ||
                        IsInDockStore(pickup, inventory.RightHipDock) ||
                        IsInDockStore(pickup, inventory.LeftBeltDock) ||
                        IsInDockStore(pickup, inventory.RightBeltDock)) return true;
                }

                // Fallback for game versions where the inventory object is not
                // available yet. Only player-owned, non-hand docks are excluded;
                // a world shelf or another player's dock is not excluded.
                PickupDock current = pickup.Dock;
                for (int i = 0; i < 8 && current != null; i++)
                {
                    if (current._PlayerController_k__BackingField == player && !IsHandDock(current)) return true;
                    Pickup container = current.GetComponentInParent<Pickup>();
                    if (container == null || container == pickup) break;
                    current = container.Dock;
                }
            }
            catch { }
            return false;
        }

        private static PlayerCharacter FindPlayerCharacter(PlayerController player)
        {
            try
            {
                if (player.NetworkPlayer != null)
                {
                    PlayerCharacter character = player.NetworkPlayer.PlayerCharacter;
                    if (character != null) return character;
                }
                return player.GetComponent<PlayerCharacter>();
            }
            catch { return null; }
        }

        private static bool IsHeldInHand(Pickup pickup, PlayerController player)
        {
            Controller[] controllers = { player.LeftController, player.RightController };
            for (int i = 0; i < controllers.Length; i++)
            {
                Controller controller = controllers[i];
                if (controller == null) continue;
                try
                {
                    Pickup held;
                    if (controller.TryGetHeldPickup(out held) && held == pickup) return true;
                    if (pickup.bestGrabInteractor != null && pickup.bestGrabInteractor == controller.Interactor) return true;
                    if (pickup.transform != null && pickup.transform.IsChildOf(controller.transform)) return true;
                }
                catch { }
            }
            return false;
        }

        private static bool IsInDockStore(Pickup pickup, Il2CppAlta.Character.IInventoryStore<PickupDock> store)
        {
            try
            {
                if (store == null) return false;
                PickupDock source = store.Source;
                if (source == null) return false;
                PickupDock current = pickup.Dock;
                for (int i = 0; i < 8 && current != null; i++)
                {
                    if (current == source) return true;
                    Pickup container = current.GetComponentInParent<Pickup>();
                    if (container == null || container == pickup) break;
                    current = container.Dock;
                }
            }
            catch { }
            return false;
        }

        private static bool IsHandDock(PickupDock dock)
        {
            if (dock.Settings != null && dock.Settings.IsHandDockingAllowed) return true;
            string name = (dock.name ?? "").ToLowerInvariant();
            return name.Contains("hand") || name.Contains("grip") || name.Contains("controller");
        }

        private static bool MatchesName(Pickup pickup, string query)
        {
            string itemName = pickup.Item != null ? pickup.Item.name : "";
            string instanceName = pickup.name ?? "";
            return Contains(itemName, query) || Contains(instanceName, query);
        }

        private static bool Contains(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void UpdateNameQueue()
        {
            if (!enabled)
            {
                if (nameQueueActive) CancelNameGrab(true);
                return;
            }
            if (!nameQueueActive || nameWaitingForRequest || Time.time < nextNameGrabTime) return;
            if (nameHand == null)
            {
                CancelNameGrab(false);
                return;
            }

            // The last successful item is intentionally left in the hand.
            if (nameQueue.Count == 0)
            {
                FinishNameQueue();
                return;
            }

            if (nameOwnsHeldItem)
            {
                if (nameHand.IsInteracting)
                {
                    RestorePalmFor(nameHand);
                    nameHand.StopInteract(false, false);
                    // Do not start the next item until the game has actually
                    // finished releasing the previous one.
                    if (nameHand.IsInteracting)
                    {
                        nextNameGrabTime = Time.time + NameStepSeconds;
                        return;
                    }
                    nameOwnsHeldItem = false;
                    nextNameGrabTime = Time.time + NameStepSeconds;
                    MelonLogger.Msg("Grab by name: released previous queued item");
                }
                else
                {
                    nameOwnsHeldItem = false;
                    RestorePalmFor(nameHand);
                }
                return;
            }

            if (nameHand.IsInteracting)
            {
                Toast("Name grab stopped: hand is busy");
                CancelNameGrab(false);
                return;
            }

            Pickup next = null;
            while (nameQueue.Count > 0)
            {
                Pickup candidate = nameQueue.Dequeue();
                if (IsValidNamePickup(candidate)) { next = candidate; break; }
            }
            if (next == null)
            {
                nextNameGrabTime = Time.time + NameStepSeconds;
                return;
            }

            Target target = TargetForNamedPickup(next, nameHand);
            if (target == null)
            {
                MelonLogger.Warning("Grab by name: skipped ungrabbable pickup " + NameOf(next));
                nextNameGrabTime = Time.time + NameStepSeconds;
                return;
            }
            PalmFrame frame = GetPalmFrame(nameHand.Controller);
            PalmState palm = BeginPalm(nameHand.Controller, nameHand, frame);
            if (palm == null)
            {
                Toast("Name grab could not bind the palm");
                CancelNameGrab(false);
                return;
            }
            nameHand.OnStartInteractionAttempt();
            RequestResult result = RequestTarget(nameHand, target, palm, true);
            if (result == RequestResult.Started)
            {
                nameOwnsHeldItem = true;
                nameWaitingForRequest = false;
                nextNameGrabTime = Time.time + NameStepSeconds;
            }
            else if (result == RequestResult.Pending)
            {
                nameWaitingForRequest = true;
            }
            else
            {
                nameWaitingForRequest = false;
                nextNameGrabTime = Time.time + NameStepSeconds;
            }
        }

        private static bool IsValidNamePickup(Pickup pickup)
        {
            try
            {
                if (pickup == null || pickup.gameObject == null || !pickup.gameObject.activeInHierarchy ||
                    pickup.Rigidbody == null) return false;
                return !ExcludeInventory || !IsInventoryPickup(pickup, PlayerController.Current);
            }
            catch { return false; }
        }

        private static void FinishNameQueue()
        {
            bool leftHeld = nameOwnsHeldItem;
            nameQueueActive = false;
            nameWaitingForRequest = false;
            nameOwnsHeldItem = false;
            nameHand = null;
            nameQueue.Clear();
            highlighter.Clear();
            MelonLogger.Msg("Grab by name finished: " + nameTotal + " requested; " +
                (leftHeld ? "the last item remains held" : "no item remains held"));
            nameTotal = 0;
            Toast(leftHeld ? "Name grab finished; last item held" : "Name grab finished");
        }

        private static void LogTarget(Controller controller, Target target, RequestResult result, PalmFrame frame)
        {
            string side = "unknown";
            try
            {
                PlayerController player = PlayerController.Current;
                if (player != null)
                {
                    if (player.LeftController == controller) side = "left";
                    else if (player.RightController == controller) side = "right";
                }
            }
            catch { }
            MelonLogger.Msg("Ray Grab " + side + ": " + (target.Dock != null ? "dock" : "loose pickup") +
                " request for " + NameOf(target.Interactable) + ", quantity=" + target.Quantity +
                ", distance=" + target.Distance.ToString("0.00", CultureInfo.InvariantCulture) +
                ", palm=" + (frame.FromBones ? "bones" : "fallback") +
                ", origin=" + frame.Position + ", direction=" + GetAimDirection(controller, frame) +
                ", normal=" + frame.Normal + ", result=" + result);
        }

        private static string NameOf(Object value)
        {
            return value != null ? value.name : "<null>";
        }

        private static void Toast(string message)
        {
            try { MenuResolver?.Invoke()?.Toast(message); } catch { }
        }
    }
}
