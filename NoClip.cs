using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using TaleVr;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats;

/// <summary>
/// Disables world collision response for the local CharacterController while
/// preserving the controller's ability to call Move.
///
/// CharacterController.detectCollisions only controls incoming bodies; it does
/// not suppress collisions produced by CharacterController.Move. The mod therefore
/// leases each overlapping controller/world collider pair with
/// Physics.IgnoreCollision. The controller collider is kept enabled while the
/// leases are active because deactivating a collider can discard that ignore
/// state and can also prevent movement. Both controller states are saved and
/// restored, and every lease restores the pair's previous ignore value.
/// No standableMask, layer settings, hand colliders, or dock contents are changed.
/// </summary>
public static class NoClip
{
    private sealed class SavedController
    {
        public readonly CharacterController Controller;
        public readonly int Id;
        public readonly bool WasDetecting;
        public readonly bool WasColliderEnabled;

        public SavedController(CharacterController controller)
        {
            Controller = controller;
            Id = ((Object)controller).GetInstanceID();
            WasDetecting = controller.detectCollisions;
            WasColliderEnabled = ((Collider)controller).enabled;
        }
    }

    private sealed class CollisionLease
    {
        public readonly Collider Local;
        public readonly Collider World;
        public readonly int LocalId;
        public readonly int WorldId;
        public readonly bool OriginalIgnoring;
        public bool Applied;

        public CollisionLease(Collider local, Collider world, bool originalIgnoring)
        {
            Local = local;
            World = world;
            LocalId = ((Object)local).GetInstanceID();
            WorldId = ((Object)world).GetInstanceID();
            OriginalIgnoring = originalIgnoring;
            Applied = true;
        }

        public string Key
        {
            get { return LocalId + ":" + WorldId; }
        }
    }

    public static Action StateChanged;
    public static Func<VrMenu> MenuResolver;

    private static readonly List<SavedController> saved = new List<SavedController>();
    private static readonly List<CollisionLease> leases = new List<CollisionLease>();
    private static PlayerController player;
    private static int playerId;
    private static bool active;
    private static bool externalChangeLogged;
    private static int lastLeaseWarningFrame = -1000;

    public static bool IsOn()
    {
        return active;
    }

    public static void Set(bool on)
    {
        if (on == active)
        {
            if (!on) Restore();
            StateChanged?.Invoke();
            return;
        }

        if (!on)
        {
            active = false;
            bool restored = Restore();
            player = null;
            playerId = 0;
            externalChangeLogged = false;
            if (restored)
            {
                MelonLogger.Msg("No Clip OFF: controller states and collision leases restored");
                Toast("No Clip OFF");
            }
            else
            {
                MelonLogger.Msg("No Clip OFF requested: restore retry pending");
                Toast("No Clip OFF: restore retry pending");
            }
            StateChanged?.Invoke();
            return;
        }

        try
        {
            // Do not start a new player session on top of an unfinished restore.
            if ((saved.Count > 0 || leases.Count > 0) && !Restore())
            {
                Toast("No Clip restore retry pending");
                StateChanged?.Invoke();
                return;
            }
            PlayerController current = PlayerController.Current;
            if ((Object)(object)current == (Object)null)
            {
                MelonLogger.Warning("No Clip could not start: PlayerController.Current is null");
                Toast("No Clip needs you to be in a world");
                StateChanged?.Invoke();
                return;
            }
            if (!current.IsLocalPlayer)
            {
                MelonLogger.Warning("No Clip could not start: Current player '" + current.name +
                    "' is not the local player");
                Toast("No Clip needs the local player, not a remote avatar");
                StateChanged?.Invoke();
                return;
            }

            player = current;
            playerId = ((Object)current).GetInstanceID();
            int count = DisableCollisions(current);
            if (count == 0)
            {
                LogControllerDiscoveryFailure(current);
                Restore();
                player = null;
                playerId = 0;
                Toast("No local player CharacterController found");
                StateChanged?.Invoke();
                return;
            }

            active = true;
            externalChangeLogged = false;
            MelonLogger.Msg("No Clip ON: saved controller states on " + count +
                " character controller(s); leased " + leases.Count + " controller/world pair(s)");
            Toast("No Clip ON");
        }
        catch (Exception ex)
        {
            active = false;
            Restore();
            player = null;
            playerId = 0;
            MelonLogger.Warning("no-clip toggle failed: " + ex.Message);
            Toast("No Clip failed");
        }
        StateChanged?.Invoke();
    }

    public static void Update()
    {
        if (!active)
        {
            // A previous restore can fail transiently while a collider is being
            // streamed. Retry without leaving the mod permanently half-restored.
            if ((saved.Count > 0 || leases.Count > 0) && Time.frameCount % 30 == 0)
            {
                try { Restore(); }
                catch (Exception ex) { MelonLogger.Warning("no-clip restore retry failed: " + ex.Message); }
            }
            return;
        }
        try
        {
            PlayerController current = PlayerController.Current;
            if ((Object)(object)current == (Object)null)
            {
                // Restore before the old rig is unloaded. The requested state is
                // retained and will be applied to the next local player.
                if (saved.Count > 0 || leases.Count > 0)
                {
                    if (!Restore())
                    {
                        active = false;
                        player = null;
                        playerId = 0;
                        Toast("No Clip restore retry pending");
                        StateChanged?.Invoke();
                        return;
                    }
                    MelonLogger.Msg("No Clip: restored controller states and leases while the local player was unloaded");
                }
                player = null;
                playerId = 0;
                return;
            }
            if (!current.IsLocalPlayer)
            {
                if (saved.Count > 0 || leases.Count > 0) Restore();
                active = false;
                player = null;
                playerId = 0;
                Toast("No Clip OFF: current player is not local");
                StateChanged?.Invoke();
                return;
            }

            if ((Object)(object)player == (Object)null || ((Object)current).GetInstanceID() != playerId)
            {
                if (!Restore())
                {
                    active = false;
                    player = null;
                    playerId = 0;
                    Toast("No Clip restore retry pending");
                    StateChanged?.Invoke();
                    return;
                }
                player = current;
                playerId = ((Object)current).GetInstanceID();
                int count = DisableCollisions(current);
                if (count == 0)
                {
                    LogControllerDiscoveryFailure(current);
                    Toast("No local player CharacterController found");
                }
                else MelonLogger.Msg("No Clip: applied saved states to the new local player; leased " + leases.Count + " pair(s)");
                return;
            }

            bool reapplied = ReapplyControllerStates();
            if (Time.frameCount % 10 == 0)
            {
                // Discover controllers added by a respawn without overwriting
                // their saved original states, then refresh overlap leases.
                int before = saved.Count;
                DiscoverControllers(current);
                reapplied |= saved.Count != before || ReapplyControllerStates();
                RefreshLeases();
            }
            if (reapplied && !externalChangeLogged)
            {
                externalChangeLogged = true;
                MelonLogger.Msg("No Clip: reapplied controller collision state after a game change");
            }
            if (!reapplied) externalChangeLogged = false;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("no-clip refresh failed: " + ex.Message);
        }
    }

    private static int DisableCollisions(PlayerController current)
    {
        DiscoverControllers(current);
        ReapplyControllerStates();
        RefreshLeases();
        return saved.Count;
    }

    private static void DiscoverControllers(PlayerController current)
    {
        // Prefer the locomotion component's own controller. Some Quest rigs keep
        // it outside the PlayerController transform hierarchy, which made the
        // previous hierarchy-only lookup report "no character controller".
        CharacterController direct = FindLocomotionController(current);
        if (direct != null) AddController(direct);

        var controllers = ((Component)current).GetComponentsInChildren<CharacterController>(true);
        if (controllers == null) return;
        foreach (CharacterController controller in controllers) AddController(controller);
    }

    private static SmoothLocomotion FindLocomotion(PlayerController current)
    {
        try
        {
            var local = current.TryCast<SmoothLocomotionPlayerController>();
            SmoothLocomotion locomotion = local != null ? local.SmoothLocomotion : null;
            if (locomotion != null) return locomotion;
            return ((Component)current).GetComponentInChildren<SmoothLocomotion>(true);
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("No Clip locomotion lookup failed: " + ex.Message);
            return null;
        }
    }

    private static CharacterController FindLocomotionController(PlayerController current)
    {
        try
        {
            SmoothLocomotion locomotion = FindLocomotion(current);
            if (locomotion == null) return null;
            CharacterController controller = locomotion.CharacterController;
            return controller != null ? controller : locomotion.characterController;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("No Clip locomotion controller lookup failed: " + ex.Message);
            return null;
        }
    }

    private static void AddController(CharacterController controller)
    {
        if ((Object)(object)controller == (Object)null || Find(controller) != null) return;
        saved.Add(new SavedController(controller));
    }

    private static void LogControllerDiscoveryFailure(PlayerController current)
    {
        try
        {
            var local = current.TryCast<SmoothLocomotionPlayerController>();
            SmoothLocomotion locomotion = FindLocomotion(current);
            CharacterController direct = locomotion != null ? locomotion.CharacterController : null;
            MelonLogger.Warning("No Clip discovery failed for '" + current.name +
                "': localPlayer=" + current.IsLocalPlayer +
                ", smoothPlayer=" + (local != null) +
                ", smoothLocomotion=" + (locomotion != null) +
                ", directController=" + (direct != null) +
                ", hierarchyControllers=" + ((Component)current).GetComponentsInChildren<CharacterController>(true).Length);
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("No Clip discovery diagnostics failed: " + ex.Message);
        }
    }

    private static bool ReapplyControllerStates()
    {
        bool reapplied = false;
        for (int i = 0; i < saved.Count; i++)
        {
            CharacterController controller = saved[i].Controller;
            if ((Object)(object)controller == (Object)null) continue;
            Collider collider = (Collider)controller;
            // Keep the actual controller collider active so Move and the
            // controller/world ignore leases remain usable. The original value
            // is restored by Restore(), including when it was initially false.
            if (!collider.enabled)
            {
                collider.enabled = true;
                reapplied = true;
            }
            if (controller.detectCollisions)
            {
                controller.detectCollisions = false;
                reapplied = true;
            }
        }
        return reapplied;
    }

    private static SavedController Find(CharacterController controller)
    {
        int instanceId = ((Object)controller).GetInstanceID();
        for (int i = 0; i < saved.Count; i++)
        {
            if (saved[i].Id == instanceId) return saved[i];
        }
        return null;
    }

    private static void RefreshLeases()
    {
        if (player == null || saved.Count == 0) return;
        var seen = new HashSet<string>();
        try
        {
            for (int i = 0; i < saved.Count; i++)
            {
                CharacterController controller = saved[i].Controller;
                if ((Object)(object)controller == (Object)null || !controller.gameObject.activeInHierarchy) continue;
                Collider local = (Collider)controller;
                Vector3 point0;
                Vector3 point1;
                float radius;
                GetCapsule(controller, out point0, out point1, out radius);
                Il2CppReferenceArray<Collider> overlaps = Physics.OverlapCapsule(
                    point0, point1, radius, ~0, QueryTriggerInteraction.Ignore);
                if (overlaps == null) continue;
                foreach (Collider world in overlaps)
                {
                    if (!ShouldLease(world)) continue;
                    string key = ((Object)local).GetInstanceID() + ":" + ((Object)world).GetInstanceID();
                    seen.Add(key);
                    CollisionLease lease = FindLease(local, world);
                    if (lease == null) AcquireLease(local, world);
                    else ReapplyLease(lease);
                }
            }
        }
        catch (Exception ex)
        {
            // Do not release existing leases because of a transient physics or
            // streamed-object error. They will be retried next refresh.
            if (Time.frameCount - lastLeaseWarningFrame > 120)
            {
                lastLeaseWarningFrame = Time.frameCount;
                MelonLogger.Warning("No Clip collision lease refresh failed: " + ex.Message);
            }
            return;
        }

        // A collider that is no longer overlapping no longer needs our lease.
        // Restore only pairs that this mod actually changed.
        for (int i = leases.Count - 1; i >= 0; i--)
        {
            if (seen.Contains(leases[i].Key)) continue;
            if (RestoreLease(leases[i])) leases.RemoveAt(i);
        }
    }

    private static void GetCapsule(CharacterController controller, out Vector3 point0, out Vector3 point1, out float radius)
    {
        Vector3 scale = controller.transform.lossyScale;
        float radiusScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float heightScale = Mathf.Abs(scale.y);
        radius = Mathf.Max(0.01f, controller.radius * radiusScale);
        float height = Mathf.Max(radius * 2f, controller.height * heightScale);
        float halfSegment = Mathf.Max(0f, height * 0.5f - radius);
        Vector3 center = controller.transform.TransformPoint(controller.center);
        Vector3 axis = controller.transform.TransformDirection(Vector3.up);
        if (axis.sqrMagnitude < 0.000001f) axis = Vector3.up;
        else axis.Normalize();
        point0 = center - axis * halfSegment;
        point1 = center + axis * halfSegment;
        // Include the controller skin and a small margin so a supporting floor
        // or wall is leased before the capsule is already penetrating it.
        radius += Mathf.Max(0.005f, controller.skinWidth * radiusScale) + 0.01f;
    }

    private static bool ShouldLease(Collider world)
    {
        if (world == null || !world.gameObject.activeInHierarchy || world.isTrigger || !world.enabled || player == null) return false;
        try
        {
            // Never modify a pair belonging to the local rig itself. External
            // colliders, including another player's collider, are leased only
            // against the local controller; remote rigs are not globally changed.
            if (world.transform.IsChildOf(player.transform)) return false;
            PlayerController owner = world.GetComponentInParent<PlayerController>();
            if (owner != null && owner == player) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static CollisionLease FindLease(Collider local, Collider world)
    {
        int localId = ((Object)local).GetInstanceID();
        int worldId = ((Object)world).GetInstanceID();
        for (int i = 0; i < leases.Count; i++)
        {
            if (leases[i].LocalId == localId && leases[i].WorldId == worldId) return leases[i];
        }
        return null;
    }

    private static void AcquireLease(Collider local, Collider world)
    {
        try
        {
            bool original = Physics.GetIgnoreCollision(local, world);
            // Own the pair even if it was already ignored: if another system
            // later clears it, RefreshLeases can restore our desired state and
            // Restore() will put back the saved value.
            var lease = new CollisionLease(local, world, original);
            leases.Add(lease);
            Physics.IgnoreCollision(local, world, true);
        }
        catch (Exception ex)
        {
            if (Time.frameCount - lastLeaseWarningFrame > 120)
            {
                lastLeaseWarningFrame = Time.frameCount;
                MelonLogger.Warning("No Clip could not lease a collider pair: " + ex.Message);
            }
        }
    }

    private static void ReapplyLease(CollisionLease lease)
    {
        if (lease == null || (Object)(object)lease.Local == (Object)null ||
            (Object)(object)lease.World == (Object)null) return;
        try
        {
            if (!Physics.GetIgnoreCollision(lease.Local, lease.World))
            {
                lease.Applied = true;
                Physics.IgnoreCollision(lease.Local, lease.World, true);
            }
        }
        catch { }
    }

    private static bool RestoreLease(CollisionLease lease)
    {
        if (lease == null || !lease.Applied) return true;
        if ((Object)(object)lease.Local == (Object)null || (Object)(object)lease.World == (Object)null) return true;
        try
        {
            // Restore the saved value, not a blanket false: another system may
            // already have ignored this pair before No Clip was enabled.
            Physics.IgnoreCollision(lease.Local, lease.World, lease.OriginalIgnoring);
            lease.Applied = false;
            return true;
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("No Clip could not restore a collider pair: " + ex.Message);
            return false;
        }
    }

    private static bool Restore()
    {
        // Restore leases while the controller collider is still active. Then
        // restore both saved controller states, including the original enabled
        // value, without leaving a blanket false behind.
        for (int i = leases.Count - 1; i >= 0; i--)
        {
            // Keep a failed lease so a later toggle/unload can retry it. Clearing
            // the list here could leave that pair ignored forever.
            if (RestoreLease(leases[i])) leases.RemoveAt(i);
        }
        if (leases.Count > 0)
        {
            MelonLogger.Warning("No Clip retained " + leases.Count + " collider lease(s) that could not be restored");
            // Do not discard the saved controller states while their leases are
            // still unresolved; the next restore attempt can finish the job.
            return false;
        }

        bool controllersRestored = true;
        for (int i = 0; i < saved.Count; i++)
        {
            try
            {
                CharacterController controller = saved[i].Controller;
                if ((Object)(object)controller != (Object)null)
                {
                    ((Collider)controller).enabled = saved[i].WasColliderEnabled;
                    controller.detectCollisions = saved[i].WasDetecting;
                }
            }
            catch (Exception ex)
            {
                controllersRestored = false;
                MelonLogger.Warning("No Clip could not restore a controller state: " + ex.Message);
            }
        }
        if (!controllersRestored) return false;
        saved.Clear();
        return true;
    }

    private static void Toast(string message)
    {
        try { MenuResolver?.Invoke()?.Toast(message); } catch { }
    }
}
