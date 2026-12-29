using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppAlta.Inventory;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats
{
    /// <summary>After an instant mine, puts nearby loose ore into your inventory.
    /// Stacks on the same ore first, then empty bag slots, then other slots.</summary>
    public static class AutoPickup
    {
        private const float WindowSeconds = 8f;
        private const float StepSeconds = 0.3f;
        public static bool Enabled = true;

        private static float minedAt = -100f;
        private static Vector3 minedPoint;
        private static float nextStep;
        private static readonly Dictionary<int, int> tries = new Dictionary<int, int>();

        public static void Mined(Vector3 point)
        {
            minedAt = Time.time;
            minedPoint = point;
            tries.Clear();
            nextStep = Time.time + 0.6f; // give the drops time to spawn
        }

        public static void Update()
        {
            if (!Enabled || Time.time - minedAt > WindowSeconds || Time.time < nextStep) return;
            nextStep = Time.time + StepSeconds;
            try { CollectOne(); }
            catch (Exception e) { MelonLogger.Warning("Auto pickup: " + e.Message); }
        }

        private static void CollectOne()
        {
            PlayerController player = PlayerController.Current;
            if (player == null || player.RightController == null) return;
            PickupDock[] docks = null;

            foreach (Pickup ore in Object.FindObjectsOfType<Pickup>())
            {
                if (ore == null || ore.IsDocked || ore.Item == null) continue;
                if (ore.Item.name.IndexOf(" ore", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (ore.Interactors != null && ore.Interactors.Count > 0) continue;
                if ((ore.transform.position - minedPoint).sqrMagnitude > 64f) continue;

                int id = ore.GetInstanceID();
                int attempts;
                tries.TryGetValue(id, out attempts);
                if (attempts >= 2) continue;

                if (docks == null) docks = Object.FindObjectsOfType<PickupDock>();
                PickupDock dock = BestDock(docks, ore, player);
                if (dock == null) continue;

                tries[id] = attempts + 1;
                ore.DockInto(player.RightController.Interactor, dock, ore.GetQuantity(), true);
                return;
            }
        }

        private static PickupDock BestDock(PickupDock[] docks, Pickup ore, PlayerController player)
        {
            PickupDock best = null;
            int bestScore = 0;
            foreach (PickupDock dock in docks)
            {
                bool inBag;
                if (dock == null || !IsMine(dock, player, out inBag)) continue;

                int score;
                if (dock.HasDockedPickup)
                {
                    Pickup held = dock.DockedPickup;
                    if (held == null || held.Item == null || held.Item.name != ore.Item.name || !ore.Item.IsStackable) continue;
                    score = inBag ? 4 : 3;
                }
                else
                {
                    if (dock.QuantityStored > 0) continue;
                    score = inBag ? 2 : 1;
                }
                if (score > bestScore && dock.CanAccept(ore))
                {
                    best = dock;
                    bestScore = score;
                }
            }
            return best;
        }

        // Walks from a slot up through containers until it reaches your body.
        private static bool IsMine(PickupDock dock, PlayerController player, out bool inBag)
        {
            inBag = false;
            PickupDock current = dock;
            for (int i = 0; i < 4 && current != null; i++)
            {
                if (current._PlayerController_k__BackingField == player) return true;
                Pickup container = current.GetComponentInParent<Pickup>();
                if (container == null) break;
                string name = container.name.ToLowerInvariant();
                if (name.Contains("bag") || name.Contains("pack") || name.Contains("pouch")) inBag = true;
                current = container.Dock;
            }
            return false;
        }
    }
}
