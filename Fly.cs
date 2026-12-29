using System;
using Il2Cpp;
using TaleVr;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>
    /// The game's own dev "debug movement" flight (the same toggle the dev
    /// QuickAccess menu action runs): SmoothLocomotion.ToggleDebug().
    /// </summary>
    public static class Fly
    {
        /// <summary>Fired after every toggle attempt so the menu widget can sync.</summary>
        public static Action StateChanged;

        /// <summary>Mod sets this so Fly can toast through the TaleVr menu.</summary>
        public static Func<VrMenu> MenuResolver;

        public static bool IsOn()
        {
            var smooth = Get();
            return smooth != null && smooth.IsDebugMovement;
        }

        public static void Set(bool on)
        {
            var smooth = Get();
            if (smooth == null)
            {
                Toast("Fly needs you to be in a world");
                StateChanged?.Invoke();
                return;
            }

            try
            {
                if (smooth.IsDebugMovement != on)
                {
                    smooth.ToggleDebug();
                    Toast(on ? "Fly ON" : "Fly OFF");
                }
            }
            catch (Exception e)
            {
                MelonLoader.MelonLogger.Warning("fly toggle failed: " + e.Message);
            }
            StateChanged?.Invoke();
        }

        /// <summary>Returns only the local player's SmoothLocomotion.</summary>
        public static SmoothLocomotion GetLocal()
        {
            try
            {
                var pc = PlayerController.Current;
                if (pc != null)
                {
                    var spc = pc.TryCast<SmoothLocomotionPlayerController>();
                    if (spc != null && spc.SmoothLocomotion != null) return spc.SmoothLocomotion;
                }
            }
            catch { }
            return null;
        }

        public static SmoothLocomotion Get()
        {
            // Never fall back to a remote player's locomotion component.
            return GetLocal();
        }

        static void Toast(string message)
        {
            try
            {
                MenuResolver?.Invoke()?.Toast(message);
            }
            catch { }
        }
    }
}
