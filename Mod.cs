using System;
using System.Collections.Generic;
using MelonLoader;
using TaleVr;
using TabletUILib;
using UnityEngine;

[assembly: MelonInfo(typeof(TavernCheats.Mod), "TavernCheats", "1.4.0", "TheeFizzjay")]
[assembly: MelonGame("Alta", "Att_Quest")]
[assembly: MelonAdditionalDependencies("TabletUILib")]

namespace TavernCheats
{
    public sealed class Mod : MelonMod
    {
        VrMenu menu;
        VrToggle flyWidget;
        VrToggle noClipWidget;
        VrToggle handsOnlyWidget;
        VrToggle rayGrabWidget;
        VrToggle undockWidget;
        VrToggle undockerWidget;
        VrTextField speedWidget;
        VrTextField nameWidget;
        VrTextField amountWidget;
        VrTextField caveLayerWidget;
        VrTab teleportTab;
        VrTextField locationNameWidget;
        VrLabel teleportCountWidget;
        readonly List<VrButton> teleportLocationButtons = new List<VrButton>();
        bool teleportLocationsDirty;

        public override void OnInitializeMelon()
        {
            Fly.MenuResolver = () => menu;
            NoClip.MenuResolver = () => menu;
            HandsOnly.MenuResolver = () => menu;
            SpeedModifier.MenuResolver = () => menu;
            RayGrab.MenuResolver = () => menu;

            SpeedModifier.Initialize();
            TeleportLocations.Changed += SyncTeleportLocations;
            TeleportLocations.Initialize();

            // One bubble on the game's quick-access (radial) wheel.
            // "Open Menu" opens the TaleVr world-space menu; all cheats stay in that menu.
            var bubble = TabletUI.AddBubble("Tavern Cheats", "TC");
            bubble.Action("Open Menu", "MENU", ToggleMenu);

            Fly.StateChanged += SyncFlyWidget;
            NoClip.StateChanged += SyncNoClipWidget;
            HandsOnly.StateChanged += SyncHandsOnlyWidget;
            SpeedModifier.StateChanged += SyncSpeedWidget;
            RayGrab.StateChanged += SyncRayGrabWidget;
            MelonLogger.Msg("TavernCheats 1.4.0 loaded - radial wheel: Open Menu only; cheats are inside the TaleVr menu");
        }

        Camera FindCamera()
        {
            try
            {
                Camera fallback = null;
                foreach (var camera in UnityEngine.Object.FindObjectsOfType<Camera>())
                {
                    if (camera == null || !camera.gameObject.activeInHierarchy) continue;
                    if (fallback == null) fallback = camera;
                    string name = camera.name ?? "";
                    if (name.IndexOf("VR Head", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0) return camera;
                }
                if (Camera.main != null) return Camera.main;
                return fallback;
            }
            catch { return Camera.main; }
        }

        void ToggleMenu()
        {
            MelonLogger.Msg("TavernCheats: Open Menu requested");
            EnsureMenu();
            if (menu == null)
            {
                MelonLogger.Warning("no camera yet, can't spawn the menu");
                return;
            }
            if (menu.HeadOverride == null) menu.HeadOverride = FindCamera();
            menu.ToggleOpen();
            MelonLogger.Msg("TavernCheats: menu " + (menu.IsOpen ? "opened" : "closed"));
        }

        void EnsureMenu()
        {
            if (menu != null) return;
            var head = FindCamera();
            if (head == null) return;
            try
            {
                menu = new VrMenu("Tavern Cheats");
                menu.HeadOverride = head;

                var cheats = menu.Tab("Cheats");
                cheats.Header("Cheats");
                flyWidget = cheats.Toggle("Fly", Fly.IsOn(), v => Fly.Set(v));
                flyWidget.Hint("The game's built-in debug flight");
                noClipWidget = cheats.Toggle("No Clip", NoClip.IsOn(), v => NoClip.Set(v));
                noClipWidget.Hint("Disable local controller world collision; saves and restores controller and collider-pair states");
                handsOnlyWidget = cheats.Toggle("Hands-only (experimental)", HandsOnly.IsOn(), v => HandsOnly.Set(v));
                handsOnlyWidget.Hint("Experimental client-side hand-contact movement; body collider states unchanged; headset and multiplayer validation required");
                speedWidget = cheats.TextField("Speed multiplier", SpeedModifier.GetText(), v => { });
                speedWidget.Hint("1 = normal; scales walking, running, minimum speed and movement clamp");
                speedWidget.Submitted += text => SpeedModifier.Set(text);

                var grab = menu.Tab("Grab");
                grab.Header("Grab");
                rayGrabWidget = grab.Toggle("Ray Grab", RayGrab.IsOn(), v => RayGrab.Set(v));
                rayGrabWidget.Hint("Visible palm-origin ray grabs loose pickups and docks; normal grip and release");
                undockWidget = grab.Toggle("Undock fallback (after failed grab)", RayGrab.IsUndockFallbackOn(), v => RayGrab.SetUndockFallback(v));
                undockWidget.Hint("Off by default; retry only the targeted docked pickup through Undock(..., 1)");
                undockerWidget = grab.Toggle("Undocker (targeted item)", RayGrab.IsUndockerOn(), v => RayGrab.SetUndocker(v));
                undockerWidget.Hint("Opt in: undock only the targeted pickup (quantity 1), then grab it; never UndockAll");
                nameWidget = grab.TextField("Item name (partial)", "", v => { });
                nameWidget.Hint("Case-insensitive partial item-name match");
                amountWidget = grab.TextField("Amount (blank = all loaded)", "", v => { });
                amountWidget.Hint("Positive amount: nearest matches within ray reach; blank: all loaded matches");
                grab.Button("Grab by name sequentially", () => RayGrab.GrabByName(nameWidget.Value, amountWidget.Value));
                grab.Button("Cancel name grab and release current", () => RayGrab.CancelNameGrab(true));

                var mining = menu.Tab("Mining");
                mining.Header("Mining");
                mining.Label("Swing modes are optional; the buttons perform an immediate hit.");
                mining.Toggle("Rock circle", Mining.RockCircle, v => Mining.RockCircle = v)
                    .Hint("Also hits nearby rocks in an XZ circle centered on your feet after a valid tool hit");
                mining.Slider("Circle radius", 1f, 12f, Mining.Radius, v => Mining.Radius = v, 0.5f)
                    .Hint("Horizontal radius in meters; rocks more than 3 m above or below your feet are skipped");
                mining.Button("Mine circle now", () => menu.Toast(Mining.TriggerCircle(), 4f));
                mining.Toggle("Instant break (authoritative only)", Mining.InstantBreak, v => Mining.InstantBreak = v)
                    .Hint("Authoritative local process: uses normal damage/death/drops. Quest client: creates a full-effectiveness hit; the server decides");
                mining.Button("Break aimed rock now", () => menu.Toast(Mining.TriggerInstantBreak(), 4f));
                mining.Header("Cave teleport");
                caveLayerWidget = mining.TextField("Cave layer ID", "", v => { });
                caveLayerWidget.Hint("Exact loaded layer ID; the level-select layers are commonly 9, 19, 29, and so on");
                mining.Button("Teleport to cave layer", () =>
                {
                    string message;
                    CaveTeleport.TeleportToLayer(caveLayerWidget.Value, out message);
                    if (menu != null) menu.Toast(message, 4f);
                });
                mining.Toggle("Always-on cave arrival", CaveTeleport.AlwaysArrive, v => CaveTeleport.AlwaysArrive = v)
                    .Hint("Loads and retries the destination chunk, then temporarily anchors Move to Safety to the cave destination; headset validation required");

                teleportTab = menu.Tab("Teleport");
                teleportTab.Header("Teleport");
                locationNameWidget = teleportTab.TextField("Location name", "", v => { });
                locationNameWidget.Hint("Save the current feet position and facing direction; using an existing name replaces it");
                teleportTab.Button("Save current location", SaveTeleportLocation);
                teleportCountWidget = teleportTab.Label("");
                RebuildTeleportLocationButtons();

                MelonLogger.Msg("TavernCheats: TaleVr menu built with Cheats, Grab, Mining, and Teleport tabs");
            }
            catch (Exception e)
            {
                MelonLogger.Error("could not build the menu: " + e);
                menu = null;
            }
        }

        void SaveTeleportLocation()
        {
            string message;
            bool saved = TeleportLocations.SaveCurrent(locationNameWidget.Value, out message);
            if (menu != null) menu.Toast(message, 3.5f);
            if (saved)
            {
                locationNameWidget.Set("", false);
                teleportLocationsDirty = true;
            }
        }

        void SyncTeleportLocations()
        {
            teleportLocationsDirty = true;
        }

        void RebuildTeleportLocationButtons()
        {
            teleportLocationsDirty = false;
            if (teleportTab == null || teleportCountWidget == null) return;

            foreach (VrButton button in teleportLocationButtons) teleportTab.Remove(button);
            teleportLocationButtons.Clear();

            int count = TeleportLocations.All.Count;
            teleportCountWidget.Text = count == 0
                ? "No saved locations yet. Save the current location above."
                : "Saved locations: " + count + ". Tap a location to teleport.";

            foreach (SavedTeleportLocation location in TeleportLocations.All)
            {
                SavedTeleportLocation captured = location;
                VrButton button = teleportTab.Button("Teleport: " + location.Name, () =>
                {
                    string message;
                    TeleportLocations.Teleport(captured, out message);
                    if (menu != null) menu.Toast(message, 3.5f);
                });
                button.Hint("Teleport to this saved feet position and facing direction");
                teleportLocationButtons.Add(button);
            }
        }

        void SyncFlyWidget()
        {
            try
            {
                if (flyWidget != null) flyWidget.Set(Fly.IsOn(), false);
            }
            catch { }
        }

        void SyncNoClipWidget()
        {
            try
            {
                if (noClipWidget != null) noClipWidget.Set(NoClip.IsOn(), false);
            }
            catch { }
        }

        void SyncHandsOnlyWidget()
        {
            try
            {
                if (handsOnlyWidget != null) handsOnlyWidget.Set(HandsOnly.IsOn(), false);
            }
            catch { }
        }

        void SyncSpeedWidget()
        {
            try
            {
                if (speedWidget != null) speedWidget.Set(SpeedModifier.GetText(), false);
            }
            catch { }
        }

        void SyncRayGrabWidget()
        {
            try
            {
                if (rayGrabWidget != null) rayGrabWidget.Set(RayGrab.IsOn(), false);
                if (undockWidget != null) undockWidget.Set(RayGrab.IsUndockFallbackOn(), false);
                if (undockerWidget != null) undockerWidget.Set(RayGrab.IsUndockerOn(), false);
            }
            catch { }
        }

        public override void OnDeinitializeMelon()
        {
            TeleportLocations.Changed -= SyncTeleportLocations;
            Mining.Shutdown();
            CaveTeleport.Shutdown();
            RayGrab.Shutdown();
            SpeedModifier.Shutdown();
            HandsOnly.Set(false);
            // Do not leave the local player without collision after unloading the mod.
            NoClip.Set(false);
        }

        public override void OnLateUpdate()
        {
            try
            {
                if (teleportLocationsDirty) RebuildTeleportLocationButtons();
                EnsureMenu();
                NoClip.Update();
                HandsOnly.Update();
                SpeedModifier.Update();
                RayGrab.Update();
                CaveTeleport.Update();
                if (menu != null)
                {
                    if (menu.HeadOverride == null || !menu.HeadOverride.gameObject.activeInHierarchy)
                        menu.HeadOverride = FindCamera();
                    menu.Tick();
                }
            }
            catch (Exception e)
            {
                MelonLogger.Error(e);
            }
        }
    }
}
