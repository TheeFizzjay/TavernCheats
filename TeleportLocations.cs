using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Il2Cpp;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TavernCheats;

/// <summary>A named world position saved by the local player.</summary>
public sealed class SavedTeleportLocation
{
    public string Name { get; private set; }
    public Vector3 Position { get; private set; }
    public Vector3 Forward { get; private set; }

    public SavedTeleportLocation(string name, Vector3 position, Vector3 forward)
    {
        Name = name;
        Position = position;
        Forward = forward;
    }
}

/// <summary>
/// Named teleport destinations persisted below MelonLoader's UserData directory.
/// The file is intentionally a small TSV file rather than a game save object, so
/// locations survive scene changes and game restarts without constructing IL2CPP
/// save types.
/// </summary>
public static class TeleportLocations
{
    private const int MaxNameLength = 64;
    private static readonly List<SavedTeleportLocation> locations = new List<SavedTeleportLocation>();
    private static string filePath;

    public static event Action Changed;

    public static IReadOnlyList<SavedTeleportLocation> All
    {
        get { return locations; }
    }

    public static void Initialize()
    {
        EnsurePath();
        locations.Clear();
        if (!File.Exists(filePath))
        {
            MelonLogger.Msg("Teleport locations: no saved file yet; ready to save");
            return;
        }

        try
        {
            string[] lines = File.ReadAllLines(filePath);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0 || line[0] == '#') continue;
                try
                {
                    SavedTeleportLocation location = Parse(line);
                    if (location == null) continue;
                    int existing = FindIndex(location.Name);
                    if (existing >= 0) locations[existing] = location;
                    else locations.Add(location);
                }
                catch (Exception ex)
                {
                    MelonLogger.Warning("Teleport locations: skipped line " + (i + 1) + ": " + ex.Message);
                }
            }
            MelonLogger.Msg("Teleport locations: loaded " + locations.Count + " saved location(s) from " + filePath);
        }
        catch (Exception ex)
        {
            locations.Clear();
            MelonLogger.Warning("Teleport locations: could not read " + filePath + ": " + ex.Message);
        }
        Changed?.Invoke();
    }

    public static bool SaveCurrent(string name, out string message)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0)
        {
            message = "Enter a name for this location";
            return false;
        }
        if (name.Length > MaxNameLength)
        {
            message = "Location names are limited to " + MaxNameLength + " characters";
            return false;
        }

        try
        {
            PlayerController current = PlayerController.Current;
            if ((Object)(object)current == (Object)null)
            {
                message = "You need to be in a world to save a location";
                return false;
            }
            if (!current.IsLocalPlayer)
            {
                message = "You can only save your local player's location";
                return false;
            }
            Vector3 forward = current.transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            else forward.Normalize();

            var previous = new List<SavedTeleportLocation>(locations);
            var saved = new SavedTeleportLocation(name, current.PlayerFeetPosition, forward);
            int existing = FindIndex(name);
            if (existing >= 0) locations[existing] = saved;
            else locations.Add(saved);

            try
            {
                Persist();
            }
            catch
            {
                locations.Clear();
                locations.AddRange(previous);
                throw;
            }

            message = (existing >= 0 ? "Updated" : "Saved") + " '" + name + "' permanently";
            MelonLogger.Msg("Teleport location " + message + ": " + saved.Position);
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            message = "Could not save location: " + ex.Message;
            MelonLogger.Warning("teleport save failed: " + ex.Message);
            return false;
        }
    }

    public static bool Teleport(SavedTeleportLocation location, out string message)
    {
        if (location == null)
        {
            message = "That saved location is no longer available";
            return false;
        }
        if (!IsFinite(location.Position) || !IsFinite(location.Forward))
        {
            message = "That saved location has invalid coordinates";
            return false;
        }

        try
        {
            PlayerController current = PlayerController.Current;
            if ((Object)(object)current == (Object)null)
            {
                message = "You need to be in a world to teleport";
                return false;
            }
            if (!current.IsLocalPlayer)
            {
                message = "You can only teleport your local player";
                return false;
            }
            LocomotionController controller = current.LocomotionController;
            if (controller == null)
            {
                message = "No local locomotion controller was found";
                return false;
            }
            Vector3 forward = location.Forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            else forward.Normalize();
            controller.MoveToAndFace(location.Position, forward);
            current.MarkMovedForViewComfort();
            message = "Teleported to '" + location.Name + "'";
            MelonLogger.Msg("Teleport location: " + message + " at " + location.Position);
            return true;
        }
        catch (Exception ex)
        {
            message = "Teleport failed: " + ex.Message;
            MelonLogger.Warning("teleport failed: " + ex.Message);
            return false;
        }
    }

    private static int FindIndex(string name)
    {
        for (int i = 0; i < locations.Count; i++)
        {
            if (string.Equals(locations[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private static void EnsurePath()
    {
        if (filePath != null) return;
        filePath = Path.Combine(MelonEnvironment.UserDataDirectory, "TavernCheats", "teleport-locations.tsv");
    }

    private static void Persist()
    {
        EnsurePath();
        string directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var lines = new List<string>();
        lines.Add("# TavernCheats named teleport locations v1");
        CultureInfo invariant = CultureInfo.InvariantCulture;
        foreach (SavedTeleportLocation location in locations)
        {
            string encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(location.Name));
            lines.Add(string.Join("\t", new[]
            {
                encodedName,
                location.Position.x.ToString("R", invariant),
                location.Position.y.ToString("R", invariant),
                location.Position.z.ToString("R", invariant),
                location.Forward.x.ToString("R", invariant),
                location.Forward.y.ToString("R", invariant),
                location.Forward.z.ToString("R", invariant)
            }));
        }

        string temporary = filePath + ".tmp";
        try
        {
            File.WriteAllLines(temporary, lines.ToArray(), new UTF8Encoding(false));
            File.Copy(temporary, filePath, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static SavedTeleportLocation Parse(string line)
    {
        string[] fields = line.Split('\t');
        if (fields.Length != 7) throw new FormatException("expected seven fields");
        string name = Encoding.UTF8.GetString(Convert.FromBase64String(fields[0])).Trim();
        if (name.Length == 0 || name.Length > MaxNameLength) throw new FormatException("invalid name");

        CultureInfo invariant = CultureInfo.InvariantCulture;
        var values = new float[6];
        for (int i = 0; i < values.Length; i++)
        {
            if (!float.TryParse(fields[i + 1], NumberStyles.Float, invariant, out values[i]))
                throw new FormatException("invalid number");
            if (float.IsNaN(values[i]) || float.IsInfinity(values[i]))
                throw new FormatException("non-finite number");
        }
        return new SavedTeleportLocation(name,
            new Vector3(values[0], values[1], values[2]),
            new Vector3(values[3], values[4], values[5]));
    }

    private static bool IsFinite(Vector3 value)
    {
        return !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsNaN(value.z) &&
            !float.IsInfinity(value.x) && !float.IsInfinity(value.y) && !float.IsInfinity(value.z);
    }
}
