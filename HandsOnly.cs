using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppAlta.Character;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using TaleVr;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats;

/// <summary>
/// Experimental hand-contact-driven movement. The registered UpdateInput node
/// stays in place while its action is temporarily replaced and then restored.
/// Movement uses the virtual Reposition overload; Quest runtime synchronization
/// and remote rendering still require headset and multiplayer validation.
/// No collider, height, head, or scale state is changed by this class.
/// </summary>
public static class HandsOnly
{
    private const float MaxHandPush = 0.08f;
    private const float MaxBodyStep = 0.50f;
    private const float ContactMemorySeconds = 0.18f;

    public static Action StateChanged;
    public static Func<VrMenu> MenuResolver;

    private sealed class HandState
    {
        public Controller Controller;
        public int ControllerId;
        public HandCollisionsController Collisions;
        public readonly List<Collider> FallbackColliders = new List<Collider>();
        public Transform Pose;
        public Vector3 PreviousLocal;
        public bool HasPrevious;
        public bool Sampled;
        public bool CurrentContact;
        public bool Contact;
        public Vector3 Normal = Vector3.up;
        public float LastContactTime = -1000f;
        public float Penetration;
        public float BestDistance;
        public Vector3 BestNormal;
        public int LastContactLogFrame = -1000;
    }

    private static bool active;
    private static bool stockSuspended;
    private static bool restorePending;
    private static PlayerController player;
    private static int playerId;
    private static SmoothLocomotion locomotion;
    private static UpdateModule.MethodNode suspendedNode;
    private static IUnityUpdateMethod suspendedToken;
    private static Il2CppSystem.Action originalAction;
    private static Il2CppSystem.Action suspendedAction;
    private static System.Action suspendedManagedAction;
    private static readonly System.Action noOpManagedAction = () => { };
    private static Il2CppSystem.Action noOpAction;
    private static HandState leftHand;
    private static HandState rightHand;
    private static float verticalVelocity;
    private static int lastWarningFrame = -1000;
    private static int lastDiagnosticFrame = -1000;
    private static bool floorFound;
    private static Vector3 floorPoint;
    private static Vector3 floorProbeOrigin;
    private static float floorProbeDistance;
    private static int floorProbeMask;
    private static string floorColliderName = "none";

    public static bool IsOn()
    {
        return active;
    }

    public static void Set(bool on)
    {
        if (on == active && !restorePending)
        {
            StateChanged?.Invoke();
            return;
        }

        if (restorePending)
        {
            if (!RestoreStock())
            {
                Toast("Hands-only: restore retry pending");
                StateChanged?.Invoke();
                return;
            }
            ClearSession();
            restorePending = false;
        }

        if (!on)
        {
            Stop("Hands-only OFF");
            return;
        }

        try
        {
            PlayerController current = PlayerController.Current;
            if ((Object)(object)current == (Object)null)
            {
                Toast("Hands-only needs you to be in a world");
                StateChanged?.Invoke();
                return;
            }
            if (!current.IsLocalPlayer)
            {
                MelonLogger.Warning("Hands-only could not start: Current player '" + current.name +
                    "' is not the local player");
                Toast("Hands-only needs the local player, not a remote avatar");
                StateChanged?.Invoke();
                return;
            }

            SmoothLocomotion local = GetLocomotion(current);
            if (local == null)
            {
                Toast("Hands-only could not find local locomotion");
                StateChanged?.Invoke();
                return;
            }

            if (!SuspendStock(local))
            {
                Toast("Hands-only could not suspend stock locomotion");
                StateChanged?.Invoke();
                return;
            }

            player = current;
            playerId = ((Object)current).GetInstanceID();
            locomotion = local;
            verticalVelocity = 0f;
            leftHand = MakeHandState(current.LeftController);
            rightHand = MakeHandState(current.RightController);
            active = true;
            restorePending = false;
            MelonLogger.Msg("Hands-only ON: experimental hand-contact movement; UpdateInput action temporarily replaced");
            Toast("Hands-only ON (experimental)");
        }
        catch (Exception ex)
        {
            active = false;
            if (!RestoreStock()) restorePending = true;
            else ClearSession();
            MelonLogger.Warning("hands-only toggle failed: " + ex.Message);
            Toast(restorePending ? "Hands-only failed; restore pending" : "Hands-only failed");
        }
        StateChanged?.Invoke();
    }

    public static void Update()
    {
        if (restorePending)
        {
            if (RestoreStock())
            {
                ClearSession();
                restorePending = false;
                Toast("Hands-only: UpdateInput restored or left unchanged");
            }
            return;
        }
        if (!active) return;

        try
        {
            PlayerController current = PlayerController.Current;
            if ((Object)(object)current == (Object)null)
            {
                Stop("Hands-only OFF: player unloaded");
                return;
            }

            if (((Object)current).GetInstanceID() != playerId)
            {
                SwitchPlayer(current);
                return;
            }

            if ((Object)(object)locomotion == (Object)null)
            {
                Stop("Hands-only OFF: local locomotion disappeared");
                return;
            }

            if (!IsSuspensionIntact())
            {
                Stop("Hands-only OFF: UpdateInput changed externally");
                return;
            }

            Vector3 movement = Vector3.zero;
            movement += UpdateHand(leftHand, current);
            movement += UpdateHand(rightHand, current);
            float gravityStep = UpdateGravity(current, locomotion);
            movement.y += gravityStep;

            if (movement.sqrMagnitude > 0.00000001f)
            {
                if (movement.magnitude > MaxBodyStep) movement = movement.normalized * MaxBodyStep;
                MoveBody(current, movement);
            }

            if (Time.frameCount - lastDiagnosticFrame >= 60)
            {
                lastDiagnosticFrame = Time.frameCount;
                MelonLogger.Msg("Hands-only: feet=" + current.PlayerFeetPosition +
                    " vy=" + verticalVelocity.ToString("0.00") +
                    " leftContact=" + (leftHand != null && leftHand.Contact) +
                    " rightContact=" + (rightHand != null && rightHand.Contact) +
                    " stockSuspended=" + stockSuspended +
                    " body=" + BodyDiagnostic(locomotion) +
                    " floor=" + (floorFound ? floorPoint + " [" + floorColliderName + "]" : "not found") +
                    " probeOrigin=" + floorProbeOrigin + " probeDistance=" + floorProbeDistance.ToString("0.00") +
                    " probeMask=" + floorProbeMask);
            }
        }
        catch (Exception ex)
        {
            if (Time.frameCount - lastWarningFrame >= 120)
            {
                lastWarningFrame = Time.frameCount;
                MelonLogger.Warning("hands-only update failed: " + ex.Message);
            }
            Stop("Hands-only OFF: update error");
        }
    }

    private static void Stop(string message)
    {
        active = false;
        if (!RestoreStock())
        {
            restorePending = true;
            Toast(message + "; restore pending");
        }
        else
        {
            restorePending = false;
            ClearSession();
            Toast(message);
        }
        StateChanged?.Invoke();
    }

    private static SmoothLocomotion GetLocomotion(PlayerController current)
    {
        try
        {
            SmoothLocomotionPlayerController local = current.TryCast<SmoothLocomotionPlayerController>();
            SmoothLocomotion locomotion = local != null ? local.SmoothLocomotion : null;
            if (locomotion != null) return locomotion;
            // Quest rigs do not always parent SmoothLocomotion beneath the
            // PlayerController transform, so retain a hierarchy fallback.
            return ((Component)current).GetComponentInChildren<SmoothLocomotion>(true);
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("Hands-only locomotion lookup failed: " + ex.Message);
            return null;
        }
    }

    private static void SwitchPlayer(PlayerController current)
    {
        if (!current.IsLocalPlayer)
        {
            Stop("Hands-only OFF: new current player is not local");
            return;
        }
        if (!RestoreStock())
        {
            active = false;
            restorePending = true;
            Toast("Hands-only: restore retry pending");
            StateChanged?.Invoke();
            return;
        }
        ClearSession();

        SmoothLocomotion local = GetLocomotion(current);
        if (local == null || !SuspendStock(local))
        {
            active = false;
            Toast("Hands-only could not attach to the new local player");
            StateChanged?.Invoke();
            return;
        }
        player = current;
        playerId = ((Object)current).GetInstanceID();
        locomotion = local;
        verticalVelocity = 0f;
        leftHand = MakeHandState(current.LeftController);
        rightHand = MakeHandState(current.RightController);
        MelonLogger.Msg("Hands-only: attached to the new local player");
    }

    private static bool SuspendStock(SmoothLocomotion local)
    {
        if (stockSuspended) return true;
        UpdateModule.MethodNode node = null;
        Il2CppSystem.Action original = null;
        Il2CppSystem.Action replacement = null;
        System.Action managedReplacement = null;
        try
        {
            IUnityUpdateMethod token = local.updateInput;
            if (token == null)
            {
                MelonLogger.Warning("Hands-only: local UpdateInput is not registered yet");
                return false;
            }
            node = token.TryCast<UpdateModule.MethodNode>();
            if (node == null || node.Method == null || node.Module == null)
            {
                MelonLogger.Warning("Hands-only: UpdateInput token has no restorable action");
                return false;
            }

            original = node.Method;
            var subscribers = original.GetInvocationList();
            if (subscribers == null || subscribers.Length != 1)
            {
                MelonLogger.Warning("Hands-only: UpdateInput action is shared; refusing to replace other subscribers");
                return false;
            }
            if (noOpAction == null || noOpAction.WasCollected)
            {
                noOpAction = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(noOpManagedAction);
            }
            replacement = noOpAction;
            managedReplacement = noOpManagedAction;
            // Keep the node and its links registered. Only its action is
            // replaced, so FixedUpdate and other update-module state remain intact.
            node.Method = replacement;
            if (!SameNativeObject(node.Method, replacement))
                throw new InvalidOperationException("UpdateInput action replacement did not stick");

            suspendedNode = node;
            suspendedToken = token;
            originalAction = original;
            suspendedAction = replacement;
            suspendedManagedAction = managedReplacement;
            stockSuspended = true;
            restorePending = false;
            return true;
        }
        catch (Exception ex)
        {
            // If assignment reached the node, put back the original action. If
            // another mod changed it first, leave that action untouched.
            try
            {
                if (node != null && original != null && replacement != null &&
                    SameNativeObject(node.Method, replacement))
                {
                    node.Method = original;
                }
            }
            catch { }
            ClearSuspension();
            MelonLogger.Warning("Hands-only could not suspend UpdateInput: " + ex.Message);
            return false;
        }
    }

    private static bool RestoreStock()
    {
        if (!stockSuspended) return true;
        try
        {
            if (suspendedNode == null || suspendedNode.WasCollected)
            {
                // There is no live node to restore; release only our references.
                ClearSuspension();
                return true;
            }
            if (originalAction == null || suspendedAction == null) return false;

            Il2CppSystem.Action current = suspendedNode.Method;
            if (!SameNativeObject(current, suspendedAction))
            {
                // The game or another mod replaced the action while we were
                // active. Do not overwrite that newer registration.
                MelonLogger.Warning("Hands-only: UpdateInput action changed externally; leaving it untouched");
                ClearSuspension();
                return true;
            }
            suspendedNode.Method = originalAction;
            if (!SameNativeObject(suspendedNode.Method, originalAction)) return false;
            ClearSuspension();
            return true;
        }
        catch (Exception ex)
        {
            if (Time.frameCount - lastWarningFrame >= 120)
            {
                lastWarningFrame = Time.frameCount;
                MelonLogger.Warning("Hands-only could not restore UpdateInput: " + ex.Message);
            }
            return false;
        }
    }

    private static bool IsSuspensionIntact()
    {
        if (!stockSuspended) return true;
        if (suspendedNode == null || suspendedNode.WasCollected || suspendedAction == null || suspendedToken == null) return false;
        if ((Object)(object)locomotion == (Object)null) return false;
        if (!SameNativeObject(locomotion.updateInput, suspendedToken)) return false;
        return SameNativeObject(suspendedNode.Method, suspendedAction);
    }

    private static bool SameNativeObject(Il2CppObjectBase first, Il2CppObjectBase second)
    {
        if (first == null || second == null) return first == null && second == null;
        if (first.WasCollected || second.WasCollected) return false;
        return first.Pointer == second.Pointer;
    }

    private static void ClearSuspension()
    {
        stockSuspended = false;
        suspendedNode = null;
        suspendedToken = null;
        originalAction = null;
        suspendedAction = null;
        suspendedManagedAction = null;
    }

    private static void ClearSession()
    {
        player = null;
        playerId = 0;
        locomotion = null;
        leftHand = null;
        rightHand = null;
        verticalVelocity = 0f;
        restorePending = false;
    }

    private static HandState MakeHandState(Controller controller)
    {
        if (controller == null) return null;
        var state = new HandState
        {
            Controller = controller,
            ControllerId = ((Object)controller).GetInstanceID(),
            Pose = controller.GripPoint != null ? controller.GripPoint : controller.transform
        };
        RefreshHandState(state);
        return state;
    }

    private static void RefreshHandState(HandState state)
    {
        if (state == null || state.Controller == null) return;
        if (state.Collisions == null && Time.frameCount % 30 == 0)
        {
            try
            {
                state.Collisions = state.Controller.GetComponentInChildren<HandCollisionsController>(true);
                if (state.Collisions == null && state.Controller.Hand != null && state.Controller.Hand.MasterHand != null)
                {
                    state.Collisions = state.Controller.Hand.MasterHand.GetComponentInChildren<HandCollisionsController>(true);
                }
                if (state.Collisions == null && state.FallbackColliders.Count == 0)
                {
                    foreach (Collider collider in state.Controller.GetComponentsInChildren<Collider>(true))
                    {
                        if (collider != null) state.FallbackColliders.Add(collider);
                    }
                }
            }
            catch (Exception ex)
            {
                if (Time.frameCount - lastWarningFrame >= 120)
                {
                    lastWarningFrame = Time.frameCount;
                    MelonLogger.Warning("Hands-only hand lookup failed: " + ex.Message);
                }
            }
        }
        if (state.Controller.GripPoint != null) state.Pose = state.Controller.GripPoint;
        if (state.Pose == null) state.Pose = state.Controller.transform;
    }

    private static Vector3 UpdateHand(HandState state, PlayerController current)
    {
        if (state == null || state.Controller == null || state.Pose == null) return Vector3.zero;
        if (((Object)state.Controller).GetInstanceID() != state.ControllerId)
        {
            return Vector3.zero;
        }
        RefreshHandState(state);

        Vector3 local = current.transform.InverseTransformPoint(state.Pose.position);
        Vector3 localDelta = state.HasPrevious ? local - state.PreviousLocal : Vector3.zero;
        state.PreviousLocal = local;
        state.HasPrevious = true;
        state.CurrentContact = false;
        state.Penetration = 0f;

        // Contact queries are more expensive than reading a tracked pose. Sample
        // at about 20 Hz and retain the last normal briefly between samples.
        if (!state.Sampled || Time.frameCount % 3 == 0)
        {
            state.Sampled = true;
            SampleHand(state, current);
        }

        bool usableContact = state.Contact &&
            (state.CurrentContact || Time.time - state.LastContactTime <= ContactMemorySeconds);
        if (!usableContact)
        {
            state.Contact = false;
            return Vector3.zero;
        }

        Vector3 worldDelta = current.transform.TransformDirection(localDelta);
        Vector3 push = Vector3.zero;
        // A hand moving into the contacted surface relative to the body pushes
        // the body in the opposite direction. Pulling away never pulls the body.
        if (Vector3.Dot(worldDelta, state.Normal) < -0.00001f) push -= worldDelta;
        if (state.CurrentContact && state.Penetration > 0f)
        {
            push += state.Normal * Mathf.Min(state.Penetration, 0.04f);
        }
        if (push.magnitude > MaxHandPush) push = push.normalized * MaxHandPush;

        if (state.CurrentContact && Time.frameCount - state.LastContactLogFrame >= 90)
        {
            state.LastContactLogFrame = Time.frameCount;
            MelonLogger.Msg("Hands-only contact: normal=" + state.Normal +
                " penetration=" + state.Penetration.ToString("0.000"));
        }
        return push;
    }

    private static void SampleHand(HandState state, PlayerController current)
    {
        state.BestDistance = float.MaxValue;
        state.BestNormal = state.Normal;
        if (state.Collisions != null)
        {
            SampleCollider(state, state.Collisions.thumbCollider, current);
            SampleCollider(state, state.Collisions.indexFingerCollider, current);
            SampleCollider(state, state.Collisions.middleFingerCollider, current);
            SampleCollider(state, state.Collisions.ringFingerCollider, current);
            SampleCollider(state, state.Collisions.littleFingerCollider, current);
        }
        else
        {
            foreach (Collider collider in state.FallbackColliders) SampleCollider(state, collider, current);
        }

        if (state.BestDistance < float.MaxValue)
        {
            state.Contact = true;
            state.CurrentContact = true;
            state.Normal = state.BestNormal;
            state.LastContactTime = Time.time;
        }
        else if (Time.time - state.LastContactTime > ContactMemorySeconds)
        {
            state.Contact = false;
        }
    }

    private static void SampleCollider(HandState state, Collider handCollider, PlayerController current)
    {
        if (handCollider == null || !handCollider.enabled || handCollider.isTrigger ||
            !handCollider.gameObject.activeInHierarchy) return;
        try
        {
            Bounds bounds = handCollider.bounds;
            Vector3 center = bounds.center;
            float radius = Mathf.Clamp(bounds.extents.magnitude * 0.60f, 0.008f, 0.055f);
            var overlaps = Physics.OverlapSphere(center, radius + 0.025f, ~0, QueryTriggerInteraction.Ignore);
            if (overlaps == null) return;
            foreach (Collider world in overlaps)
            {
                if (!IsWorldContact(world, current)) continue;
                Vector3 closest = world.ClosestPoint(center);
                Vector3 away = center - closest;
                float distance = away.magnitude;
                if (distance > radius + 0.018f) continue;

                Vector3 normal;
                if (distance > 0.00001f)
                {
                    normal = away / distance;
                }
                else
                {
                    // ClosestPoint returns the input point for an overlapping
                    // center. Use the collider center to recover an outward normal.
                    away = center - world.bounds.center;
                    if (away.sqrMagnitude < 0.00000001f) away = center - current.transform.position;
                    normal = away.sqrMagnitude < 0.00000001f ? state.Normal : away.normalized;
                }
                float penetration = Mathf.Max(0f, radius - distance);
                if (distance < state.BestDistance)
                {
                    state.BestDistance = distance;
                    state.BestNormal = normal;
                    state.Penetration = penetration;
                }
            }
        }
        catch (Exception ex)
        {
            if (Time.frameCount - lastWarningFrame >= 120)
            {
                lastWarningFrame = Time.frameCount;
                MelonLogger.Warning("Hands-only contact query failed: " + ex.Message);
            }
        }
    }

    private static bool IsWorldContact(Collider world, PlayerController current)
    {
        if (world == null || !world.enabled || world.isTrigger || !world.gameObject.activeInHierarchy) return false;
        try
        {
            // Never treat a CharacterController/body capsule as floor or hand
            // contact geometry. This is a query filter, not a collider toggle.
            if (world is CharacterController) return false;
            if (world.transform.IsChildOf(current.transform)) return false;
            // World geometry, not another player's body, is the contact surface.
            if (world.GetComponentInParent<PlayerController>() != null) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string BodyDiagnostic(SmoothLocomotion local)
    {
        try
        {
            CharacterController body = local != null ? local.CharacterController : null;
            if (body == null) return "missing";
            return "enabled=" + ((Collider)body).enabled +
                ", detectCollisions=" + body.detectCollisions +
                ", active=" + body.gameObject.activeInHierarchy;
        }
        catch (Exception ex)
        {
            return "query-error:" + ex.Message;
        }
    }

    private static float UpdateGravity(PlayerController current, SmoothLocomotion local)
    {
        float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
        float gravity = Physics.gravity.y;
        if (local.settings != null) gravity *= local.settings.GravityMultiplier;
        verticalVelocity = Mathf.Max(-12f, verticalVelocity + gravity * dt);
        float fall = verticalVelocity * dt;

        Vector3 feet = current.PlayerFeetPosition;
        float skin = 0.01f;
        CharacterController controller = local.CharacterController;
        if (controller != null) skin = Mathf.Clamp(controller.skinWidth, 0.001f, 0.05f);
        float probeDistance = Mathf.Max(0.60f, -fall + 0.40f);
        RaycastHit floorHit;
        if (TryFindFloor(current, local, feet + Vector3.up * 0.20f, probeDistance + 0.20f, out floorHit))
        {
            float floorY = floorHit.point.y + skin + 0.005f;
            float difference = feet.y - floorY;
            if (difference <= 0.10f && verticalVelocity <= 0f)
            {
                verticalVelocity = 0f;
                return Mathf.Clamp(floorY - feet.y, -0.30f, 0.30f);
            }
            if (fall < 0f && feet.y + fall <= floorY)
            {
                verticalVelocity = 0f;
                return floorY - feet.y;
            }
        }
        return fall;
    }

    private static bool TryFindFloor(PlayerController current, SmoothLocomotion local, Vector3 origin,
        float maxDistance, out RaycastHit bestHit)
    {
        bestHit = default(RaycastHit);
        floorFound = false;
        floorColliderName = "none";
        floorProbeOrigin = origin;
        floorProbeDistance = maxDistance;
        int mask = local.settings != null ? (int)local.settings.StandableMask : ~0;
        if (mask == 0) mask = ~0;
        floorProbeMask = mask;
        var hits = Physics.RaycastAll(origin, Vector3.down, maxDistance, mask, QueryTriggerInteraction.Ignore);
        if (hits == null) return false;
        float bestDistance = float.MaxValue;
        bool found = false;
        foreach (RaycastHit hit in hits)
        {
            if (!IsWorldContact(hit.collider, current) || hit.normal.y < 0.35f) continue;
            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                bestHit = hit;
                found = true;
            }
        }
        if (found)
        {
            floorFound = true;
            floorPoint = bestHit.point;
            floorColliderName = bestHit.collider != null ? bestHit.collider.name : "unknown";
        }
        return found;
    }

    private static void MoveBody(PlayerController current, Vector3 movement)
    {
        Vector3 target = current.PlayerFeetPosition + movement;
        if (float.IsNaN(target.x) || float.IsNaN(target.y) || float.IsNaN(target.z) ||
            float.IsInfinity(target.x) || float.IsInfinity(target.y) || float.IsInfinity(target.z)) return;
        LocomotionController controller = current.LocomotionController;
        if (controller == null) return;
        // Quest exposes this virtual two-argument overload. The target is based
        // on PlayerFeetPosition; Quest coordinate and synchronization behavior
        // remains a headset test item rather than an assumed guarantee.
        controller.MoveTo(target, LocomotionFunction.Reposition);
        current.MarkMovedForViewComfort();
    }

    private static void Toast(string message)
    {
        try { MenuResolver?.Invoke()?.Toast(message); } catch { }
    }
}
