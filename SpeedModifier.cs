using System;
using System.Globalization;
using Il2Cpp;
using MelonLoader;
using TaleVr;
using UnityEngine;

namespace TavernCheats
{
    /// <summary>
    /// Scales the game's actual locomotion speeds. Walking uses touchedSpeed *
    /// WalkingSpeedMultiplier; running uses pressedSpeed. The final movement clamp
    /// and minimum velocity are scaled too, including SmoothLocomotion's cached
    /// clampedSpeedSquared value. WalkingSpeedMultiplier itself is not changed,
    /// so the multiplier is not applied twice.
    /// </summary>
    public static class SpeedModifier
    {
        public static Action StateChanged;
        public static Func<VrMenu> MenuResolver;

        private static SmoothLocomotion trackedLocomotion;
        private static SmoothLocomotionSettings trackedSettings;
        private static float baselineTouched;
        private static float baselinePressed;
        private static float baselineClamped;
        private static float baselineMinimum;
        private static float baselineClampedSquared;
        private static float appliedTouched;
        private static float appliedPressed;
        private static float appliedClamped;
        private static float appliedMinimum;
        private static float appliedClampedSquared;
        private static float requestedValue = 1f;
        private static bool hasOverride;
        private static bool externalChangeLogged;
        private static float nextDiagnosticTime;

        public static void Initialize()
        {
            MelonLogger.Msg("Speed lifecycle initialized: scale touch, press, minimum and cached clamp; no movement hook");
        }

        public static void Shutdown()
        {
            ClearOverride(true);
            StateChanged?.Invoke();
        }

        public static float Get()
        {
            return hasOverride ? requestedValue : 1f;
        }

        public static string GetText()
        {
            return Get().ToString(CultureInfo.InvariantCulture);
        }

        public static bool Set(string text)
        {
            if (!TryParse(text, out float value))
            {
                Toast("Enter a non-negative number like 1, 2, or 0.5");
                StateChanged?.Invoke();
                return false;
            }

            if (value == 1f)
            {
                ClearOverride(true);
                MelonLogger.Msg("Speed multiplier set to 1 (normal locomotion values restored)");
                Toast("Speed multiplier: 1 (normal)");
                StateChanged?.Invoke();
                return true;
            }

            try
            {
                SmoothLocomotion local = Fly.GetLocal();
                SmoothLocomotionSettings settings = local != null ? local.settings : null;
                if (local == null || settings == null)
                {
                    Toast("Speed needs you to be in a world");
                    StateChanged?.Invoke();
                    return false;
                }

                if (!hasOverride || trackedLocomotion != local || trackedSettings != settings)
                {
                    Detach(true);
                    Attach(local, settings);
                }
                requestedValue = value;
                hasOverride = true;
                externalChangeLogged = false;
                if (!Apply())
                {
                    Detach(true);
                    hasOverride = false;
                    requestedValue = 1f;
                    Toast("Speed multiplier is outside the supported range");
                    StateChanged?.Invoke();
                    return false;
                }
                MelonLogger.Msg("Speed multiplier set to " + Format(value) +
                    " (touch " + Format(appliedTouched) + ", press " + Format(appliedPressed) +
                    ", clamp " + Format(appliedClamped) + ", minimum " + Format(appliedMinimum) + ")");
                LogVelocity("after speed change");
                Toast("Speed multiplier: " + Format(value));
            }
            catch (Exception e)
            {
                MelonLogger.Warning("speed change failed: " + e.Message);
                Toast("Could not set speed");
                StateChanged?.Invoke();
                return false;
            }
            StateChanged?.Invoke();
            return true;
        }

        public static void Update()
        {
            if (!hasOverride) return;
            try
            {
                SmoothLocomotion local = Fly.GetLocal();
                SmoothLocomotionSettings settings = local != null ? local.settings : null;
                if (local == null || settings == null)
                {
                    Detach(true);
                    return;
                }
                if (trackedLocomotion != local || trackedSettings != settings)
                {
                    Detach(true);
                    Attach(local, settings);
                    Apply();
                    return;
                }

                // Recheck the values used by CheckInput every frame. This is a
                // field check, not a movement patch, and does not allocate.
                bool changed =
                    !NearlyEqual(settings.touchedSpeed, appliedTouched) ||
                    !NearlyEqual(settings.pressedSpeed, appliedPressed) ||
                    !NearlyEqual(settings.clampedSpeed, appliedClamped) ||
                    !NearlyEqual(settings.minimumVelocity, appliedMinimum) ||
                    !NearlyEqual(local.clampedSpeedSquared, appliedClampedSquared);
                if (changed)
                {
                    if (!externalChangeLogged)
                    {
                        externalChangeLogged = true;
                        MelonLogger.Warning("Speed values changed externally; reapplying the TavernCheats multiplier");
                    }
                    Apply();
                }
                else
                {
                    externalChangeLogged = false;
                }

                if (Time.time >= nextDiagnosticTime)
                {
                    nextDiagnosticTime = Time.time + 2f;
                    LogVelocity("periodic");
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("speed lifecycle diagnostic: " + e.Message);
            }
        }

        private static void Attach(SmoothLocomotion local, SmoothLocomotionSettings settings)
        {
            trackedLocomotion = local;
            trackedSettings = settings;
            baselineTouched = ValidOrOne(settings.touchedSpeed);
            baselinePressed = ValidOrOne(settings.pressedSpeed);
            baselineClamped = ValidOrOne(settings.clampedSpeed);
            baselineMinimum = ValidOrZero(settings.minimumVelocity);
            baselineClampedSquared = local.clampedSpeedSquared;
            if (!IsValid(baselineClampedSquared)) baselineClampedSquared = baselineClamped * baselineClamped;
            appliedTouched = baselineTouched;
            appliedPressed = baselinePressed;
            appliedClamped = baselineClamped;
            appliedMinimum = baselineMinimum;
            appliedClampedSquared = baselineClampedSquared;
            externalChangeLogged = false;
            nextDiagnosticTime = 0f;
        }

        private static bool Apply()
        {
            if (trackedSettings == null || trackedLocomotion == null) return false;
            float touched = baselineTouched * requestedValue;
            float pressed = baselinePressed * requestedValue;
            float clamped = baselineClamped * requestedValue;
            float minimum = baselineMinimum * requestedValue;
            float clampedSquared = clamped * clamped;
            if (!IsValid(touched) || !IsValid(pressed) || !IsValid(clamped) ||
                !IsValid(minimum) || !IsValid(clampedSquared)) return false;

            trackedSettings.touchedSpeed = touched;
            trackedSettings.pressedSpeed = pressed;
            trackedSettings.clampedSpeed = clamped;
            trackedSettings.minimumVelocity = minimum;
            trackedLocomotion.clampedSpeedSquared = clampedSquared;
            appliedTouched = touched;
            appliedPressed = pressed;
            appliedClamped = clamped;
            appliedMinimum = minimum;
            appliedClampedSquared = clampedSquared;
            return true;
        }

        private static void Detach(bool restore)
        {
            if (restore && hasOverride && trackedSettings != null && trackedLocomotion != null)
            {
                try
                {
                    trackedSettings.touchedSpeed = baselineTouched;
                    trackedSettings.pressedSpeed = baselinePressed;
                    trackedSettings.clampedSpeed = baselineClamped;
                    trackedSettings.minimumVelocity = baselineMinimum;
                    trackedLocomotion.clampedSpeedSquared = baselineClampedSquared;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("Speed restore failed: " + e.Message);
                }
            }
            trackedLocomotion = null;
            trackedSettings = null;
            appliedTouched = baselineTouched;
            appliedPressed = baselinePressed;
            appliedClamped = baselineClamped;
            appliedMinimum = baselineMinimum;
            appliedClampedSquared = baselineClampedSquared;
            externalChangeLogged = false;
        }

        private static void ClearOverride(bool restore)
        {
            Detach(restore);
            hasOverride = false;
            requestedValue = 1f;
            baselineTouched = 1f;
            baselinePressed = 1f;
            baselineClamped = 1f;
            baselineMinimum = 0f;
            baselineClampedSquared = 1f;
            appliedTouched = 1f;
            appliedPressed = 1f;
            appliedClamped = 1f;
            appliedMinimum = 0f;
            appliedClampedSquared = 1f;
        }

        private static void LogVelocity(string stage)
        {
            if (trackedLocomotion == null) return;
            try
            {
                float inputVelocity = trackedLocomotion.CurrentMovingVelocity.magnitude;
                float controllerVelocity = trackedLocomotion.CharacterController != null
                    ? trackedLocomotion.CharacterController.velocity.magnitude : 0f;
                MelonLogger.Msg("Speed diagnostic " + stage + ": inputVelocity=" +
                    inputVelocity.ToString("0.###", CultureInfo.InvariantCulture) +
                    ", controllerVelocity=" + controllerVelocity.ToString("0.###", CultureInfo.InvariantCulture) +
                    "; verify this while moving on the headset");
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Speed velocity diagnostic failed: " + e.Message);
            }
        }

        private static bool TryParse(string text, out float value)
        {
            string s = (text ?? "").Trim().Replace(',', '.');
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                IsValid(value);
        }

        private static bool IsValid(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f;
        }

        private static float ValidOrOne(float value)
        {
            return IsValid(value) ? value : 1f;
        }

        private static float ValidOrZero(float value)
        {
            return IsValid(value) ? value : 0f;
        }

        private static bool NearlyEqual(float a, float b)
        {
            return Math.Abs(a - b) <= 0.0001f;
        }

        private static string Format(float value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static void Toast(string message)
        {
            try { MenuResolver?.Invoke()?.Toast(message); } catch { }
        }
    }
}
