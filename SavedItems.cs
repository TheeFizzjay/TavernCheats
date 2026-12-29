using System;
using System.IO;
using System.Text;
using MelonLoader;
using MelonLoader.Utils;

namespace TavernCheats
{
    /// <summary>
    /// Permanently saved item-name queries. The saved names are deliberately an
    /// array, not a List: the menu uses the array directly to build its buttons.
    /// </summary>
    public static class SavedItems
    {
        private static string[] names = new string[0];
        private static string filePath;

        public static event Action Changed;

        public static int Count { get { return names.Length; } }

        // Return a copy so a caller cannot change the saved array without saving it.
        public static string[] Names { get { return (string[])names.Clone(); } }

        public static string Get(int index)
        {
            return index >= 0 && index < names.Length ? names[index] : "";
        }

        public static void Initialize()
        {
            EnsurePath();
            names = new string[0];
            if (!File.Exists(filePath))
            {
                MelonLogger.Msg("Saved items: no saved file yet; ready to save");
                Changed?.Invoke();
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
                        string name = Encoding.UTF8.GetString(Convert.FromBase64String(line)).Trim();
                        if (name.Length == 0 || IndexOf(name) >= 0) continue;
                        Array.Resize(ref names, names.Length + 1);
                        names[names.Length - 1] = name;
                    }
                    catch (Exception ex)
                    {
                        MelonLogger.Warning("Saved items: skipped line " + (i + 1) + ": " + ex.Message);
                    }
                }
                MelonLogger.Msg("Saved items: loaded " + names.Length + " saved name(s) from " + filePath);
            }
            catch (Exception ex)
            {
                names = new string[0];
                MelonLogger.Warning("Saved items: could not read " + filePath + ": " + ex.Message);
            }
            Changed?.Invoke();
        }

        public static bool Add(string name, out string message)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0)
            {
                message = "Enter an item name to save";
                return false;
            }
            if (IndexOf(name) >= 0)
            {
                message = "That item name is already saved";
                return false;
            }
            string[] previous = (string[])names.Clone();
            Array.Resize(ref names, names.Length + 1);
            names[names.Length - 1] = name;
            try
            {
                Persist();
            }
            catch (Exception ex)
            {
                names = previous;
                message = "Could not save item: " + ex.Message;
                MelonLogger.Warning("Saved items: " + message);
                return false;
            }

            message = "Saved '" + name + "' (" + names.Length + " saved)";
            MelonLogger.Msg("Saved items: " + message);
            Changed?.Invoke();
            return true;
        }

        public static bool Remove(string name, out string message)
        {
            name = (name ?? "").Trim();
            int index = IndexOf(name);
            if (index < 0)
            {
                message = "That saved item name was not found";
                return false;
            }

            string[] previous = (string[])names.Clone();
            string[] updated = new string[names.Length - 1];
            for (int i = 0, j = 0; i < names.Length; i++)
            {
                if (i == index) continue;
                updated[j++] = names[i];
            }
            names = updated;
            try
            {
                Persist();
            }
            catch (Exception ex)
            {
                names = previous;
                message = "Could not remove item: " + ex.Message;
                MelonLogger.Warning("Saved items: " + message);
                return false;
            }

            message = "Removed '" + previous[index] + "'";
            MelonLogger.Msg("Saved items: " + message);
            Changed?.Invoke();
            return true;
        }

        private static int IndexOf(string name)
        {
            if (name == null) return -1;
            for (int i = 0; i < names.Length; i++)
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static void EnsurePath()
        {
            if (filePath != null) return;
            filePath = Path.Combine(MelonEnvironment.UserDataDirectory, "TavernCheats", "saved-items.txt");
        }

        private static void Persist()
        {
            EnsurePath();
            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            // Base64 keeps each name on one line, including names with spaces or
            // punctuation. This is still just a string array on disk.
            string[] lines = new string[names.Length + 1];
            lines[0] = "# TavernCheats saved item names v1 (base64)";
            for (int i = 0; i < names.Length; i++)
                lines[i + 1] = Convert.ToBase64String(Encoding.UTF8.GetBytes(names[i]));

            string temporary = filePath + ".tmp";
            try
            {
                File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
                File.Copy(temporary, filePath, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
