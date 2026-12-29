using System;
using Il2Cpp;
using Il2CppAlta.Character;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using TaleVr;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats;

/// <summary>
/// Gorilla-style hand locomotion. The game's UpdateInput action is paused and
/// the body capsule is disabled against the world (via No Clip); a smaller
/// sphere around the upper body handles collision so you sit near the floor.
/// Quest and multiplayer behaviour still need headset testing.
/// </summary>
public static class HandsOnly
{
    // Tuning (metres, seconds). Change these to adjust the feel.
    private const float BodyRadius = 0.25f;   // sphere that keeps you out of the world
    private const float BodyDrop = 0.30f;     // sphere centre below your head; head rests at BodyDrop + BodyRadius
    private const float HandRadius = 0.07f;
    private const float ArmLength = 1.1f;     // lower = less reach
    private const float GravityScale = 1.0f;
    private const float JumpMultiplier = 1.25f; // higher = longer throws
    private const float MinThrowSpeed = 0.4f;
    private const float MaxSpeed = 8f;
    private const float GroundFriction = 8f;
    private const int HistorySize = 8;

    public static Action StateChanged;
    public static Func<VrMenu> MenuResolver;
    public static Func<Camera> HeadResolver;

    private sealed class HandState
    {
        public Controller Controller;
        public Vector3 Anchor;   // where the virtual hand is in the world
        public bool Ready;
        public bool Touching;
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
    private static Camera head;
    private static Vector3 velocity;
    private static Vector3 lastBody;
    private static bool hasBody;
    private static bool wasTouching;
    private static bool ownsNoClip;
    private static readonly Vector3[] history = new Vector3[HistorySize];
    private static int historyIndex;
    private static int lastWarningFrame = -1000;

    /// <summary>Forget momentum and contacts so a teleport is not undone.</summary>
    public static void Teleported()
    {
        ResetMotion();
    }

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

            // Turn the game's body capsule off against the world, the same way
            // No Clip does. Our own sphere handles collision from here.
            ownsNoClip = !NoClip.IsOn();
            if (ownsNoClip) NoClip.Set(true);
            if (!NoClip.IsOn()) throw new InvalidOperationException("could not disable body collider");

            player = current;
            playerId = ((Object)current).GetInstanceID();
            locomotion = local;
            ResetMotion();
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
            ReleaseNoClip();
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

            if (!NoClip.IsOn())
            {
                Stop("Hands-only OFF: No Clip was turned off");
                return;
            }

            Step(current);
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
        ReleaseNoClip();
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
            ReleaseNoClip();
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
            ReleaseNoClip();
            Toast("Hands-only could not attach to the new local player");
            StateChanged?.Invoke();
            return;
        }
        player = current;
        playerId = ((Object)current).GetInstanceID();
        locomotion = local;
        ResetMotion();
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
        head = null;
        ResetMotion();
        restorePending = false;
    }

    private static HandState MakeHandState(Controller controller)
    {
        return controller == null ? null : new HandState { Controller = controller };
    }

    private static void ResetMotion()
    {
        velocity = Vector3.zero;
        hasBody = false;
        wasTouching = false;
        historyIndex = 0;
        Array.Clear(history, 0, history.Length);
    }

    private static void ReleaseNoClip()
    {
        if (ownsNoClip && NoClip.IsOn()) NoClip.Set(false);
        ownsNoClip = false;
    }

    // Gorilla-style movement: a hand that touches the world stays planted, and
    // the body moves opposite to your arm. Letting go keeps the momentum.
    private static void Step(PlayerController current)
    {
        if (head == null || !head.gameObject.activeInHierarchy) head = HeadResolver?.Invoke();
        if (head == null) return;
        float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);

        Vector3 headPos = head.transform.position;
        Vector3 tracked = headPos + Vector3.down * BodyDrop;
        // lastBody is our authoritative position. Reset after a teleport.
        if (!hasBody || (tracked - lastBody).sqrMagnitude > 9f)
        {
            ResetMotion();
            lastBody = tracked;
            hasBody = true;
            if (leftHand != null) leftHand.Ready = false;
            if (rightHand != null) rightHand.Ready = false;
        }

        Vector3 leftPush = HandPush(leftHand, current, headPos, dt);
        Vector3 rightPush = HandPush(rightHand, current, headPos, dt);
        bool leftOn = leftHand != null && leftHand.Touching;
        bool rightOn = rightHand != null && rightHand.Touching;
        bool touching = leftOn || rightOn;

        // The speed multiplier scales how hard you launch off your hands.
        float speed = Mathf.Clamp(SpeedModifier.Get(), 0f, 5f);
        Vector3 push = leftPush + rightPush;
        if (leftOn && rightOn) push *= 0.5f;

        if (touching)
        {
            velocity = Vector3.zero;
        }
        else
        {
            if (wasTouching)
            {
                // Just let go: launch with the recent average body speed.
                Vector3 average = Vector3.zero;
                foreach (Vector3 v in history) average += v;
                average /= HistorySize;
                if (average.magnitude > MinThrowSpeed)
                    velocity = Vector3.ClampMagnitude(average * (JumpMultiplier * speed), MaxSpeed * speed);
            }
            velocity += Physics.gravity * (GravityScale * dt);
            velocity = Vector3.ClampMagnitude(velocity, MaxSpeed * 1.5f * Mathf.Max(1f, speed));
        }
        wasTouching = touching;

        // Sweep from the last safe position so you cannot lean or fly through walls.
        Vector3 wanted = tracked + push + velocity * dt;
        Vector3 resolved = Slide(current, lastBody, wanted - lastBody);
        Vector3 correction = resolved - tracked;

        history[historyIndex] = (resolved - lastBody) / dt;
        historyIndex = (historyIndex + 1) % HistorySize;
        lastBody = resolved;

        if (correction.sqrMagnitude > 0.00000001f) MoveBody(current, correction);

        PlaceHand(leftHand, current, headPos + correction);
        PlaceHand(rightHand, current, headPos + correction);
    }

    private static Vector3 HandTarget(HandState hand, Vector3 headPos)
    {
        Vector3 position = ((Component)hand.Controller).transform.position;
        return headPos + Vector3.ClampMagnitude(position - headPos, ArmLength);
    }

    // How far the body has to move so this planted hand stays where it is.
    private static Vector3 HandPush(HandState hand, PlayerController current, Vector3 headPos, float dt)
    {
        if (hand == null || hand.Controller == null) return Vector3.zero;
        Vector3 target = HandTarget(hand, headPos);
        if (!hand.Ready || (target - hand.Anchor).sqrMagnitude > 2.25f)
        {
            hand.Anchor = target;
            hand.Ready = true;
            hand.Touching = false;
            return Vector3.zero;
        }

        Vector3 delta = target - hand.Anchor;
        // A planted hand presses down slightly so it does not flicker off the floor.
        if (hand.Touching) delta += Vector3.down * 0.01f;

        float distance = delta.magnitude;
        RaycastHit hit;
        if (distance < 0.0001f || !TrySweep(current, hand.Anchor, HandRadius, delta / distance, distance, out hit))
        {
            hand.Touching = false;
            return Vector3.zero;
        }

        Vector3 contact = hand.Touching
            ? hand.Anchor
            : hand.Anchor + delta / distance * Mathf.Max(0f, hit.distance - 0.002f);
        hand.Anchor = contact;
        hand.Touching = true;

        // Pulled far past the surface: let go instead of dragging the body.
        if ((contact - target).magnitude > 0.8f)
        {
            hand.Touching = false;
            return Vector3.zero;
        }
        return contact - target;
    }

    private static void PlaceHand(HandState hand, PlayerController current, Vector3 headPos)
    {
        if (hand == null || hand.Controller == null || hand.Touching) return;
        // The controller has already moved with the rig, so read it again.
        Vector3 target = HandTarget(hand, headPos);
        Vector3 delta = target - headPos;
        float distance = delta.magnitude;
        RaycastHit hit;
        hand.Anchor = distance > 0.0001f && TrySweep(current, headPos, HandRadius, delta / distance, distance, out hit)
            ? headPos + delta / distance * Mathf.Max(0f, hit.distance - 0.002f)
            : target;
    }

    private static Vector3 Slide(PlayerController current, Vector3 from, Vector3 move)
    {
        Vector3 position = from;
        for (int i = 0; i < 3; i++)
        {
            float distance = move.magnitude;
            if (distance < 0.00001f) break;
            Vector3 direction = move / distance;
            RaycastHit hit;
            if (!TrySweep(current, position, BodyRadius, direction, distance + 0.01f, out hit))
                return position + move;

            float travel = Mathf.Max(0f, hit.distance - 0.01f);
            position += direction * travel;
            move = Vector3.ProjectOnPlane(direction * (distance - travel), hit.normal);

            if (Vector3.Dot(velocity, hit.normal) < 0f) velocity = Vector3.ProjectOnPlane(velocity, hit.normal);
            if (hit.normal.y > 0.7f)
                velocity *= Mathf.Clamp01(1f - GroundFriction * Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f));
        }
        return position;
    }

    private static bool TrySweep(PlayerController current, Vector3 origin, float radius, Vector3 direction,
        float distance, out RaycastHit best)
    {
        best = default(RaycastHit);
        var hits = Physics.SphereCastAll(origin, radius, direction, distance, ~0, QueryTriggerInteraction.Ignore);
        if (hits == null) return false;
        float nearest = float.MaxValue;
        foreach (RaycastHit hit in hits)
        {
            // Distance 0 means we started inside it; it has no usable normal.
            if (hit.distance <= 0f || hit.distance >= nearest || !IsWorldContact(hit.collider, current)) continue;
            nearest = hit.distance;
            best = hit;
        }
        return nearest < float.MaxValue;
    }

    private static bool IsWorldContact(Collider world, PlayerController current)
    {
        if (world == null || !world.enabled || world.isTrigger || !world.gameObject.activeInHierarchy) return false;
        try
        {
            // Never treat a CharacterController/body capsule as floor or hand
            // contact geometry. This is a query filter, not a collider toggle.
            if (world.TryCast<CharacterController>() != null) return false;
            // Your backpack, tools and anything stored on them are not ground.
            if (world.GetComponentInParent<Pickup>() != null) return false;
            // Skip loose and held items so your own tools cannot launch you.
            if (world.attachedRigidbody != null && !world.attachedRigidbody.isKinematic) return false;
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
