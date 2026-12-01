using System.Text;
using Il2CppScheduleOne.Delivery;
using UnityEngine;
using Property = Il2CppScheduleOne.Property.Property;

namespace MapExpansions.World
{
    /// <summary>
    /// Names what sits in a property's loading dock slot: its place in the scene and, where the names allow it, the
    /// loaded mod that put it there. A vanilla dock lives under the property itself, so a name from a mod in the path is
    /// the only trace a foreign dock leaves.
    /// </summary>
    internal static class DockSlotHolder
    {
        private const string OwnPrefix = "MapExpansions.";
        // Words that appear in many mod and object names and say nothing about who made the object, plus the vanilla
        // place and hierarchy names a dock's path runs through: a mod named "Storage Tweaks" is no trace of a dock
        // under "Storage Unit".
        private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
        {
            "expansion", "expansions", "extended", "loading", "property", "properties", "schedule", "building", "better",
            "fixed", "fixes", "improved", "custom", "dock", "docks", "delivery", "deliveries", "addon", "addons", "plugin",
            "sweatshop", "storage", "warehouse", "bungalow", "barn", "motel", "laundromat", "carwash", "manor", "hotel",
            "region", "northtown", "westville", "downtown", "suburbia", "uptown", "district", "parking", "garage",
            "container", "containers", "unit", "units", "room", "rooms", "shop", "store", "office", "house", "apartment"
        };

        /// <summary>Where the dock in the slot sits, and the mod name that matches it or empty.</summary>
        internal static (string where, string holder) Describe(Property property, int index)
        {
            var docks = property?.LoadingDocks;
            if (docks == null || index < 0 || index >= docks.Length) return ($"slot {index} is free", "");
            LoadingDock dock = docks[index];
            if (dock == null) return ($"slot {index} holds a destroyed dock", "");
            string path = PathOf(dock.transform);
            return ($"slot {index} holds '{path}'", HolderOf(path));
        }

        internal static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (int depth = 0; t != null && depth < 8; depth++, t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string HolderOf(string path)
        {
            int own = path.IndexOf(OwnPrefix, StringComparison.Ordinal);
            if (own >= 0)
            {
                // MapExpansions names a dock root "MapExpansions.<expansion>.<extension>.Dock.<id>".
                string rest = path.Substring(own + OwnPrefix.Length);
                int dot = rest.IndexOf('.');
                return "map expansion '" + (dot > 0 ? rest.Substring(0, dot) : rest) + "'";
            }
            string flatPath = Flat(path);
            foreach (var melon in MelonLoader.MelonBase.RegisteredMelons)
            {
                string name = melon?.Info?.Name;
                if (string.IsNullOrWhiteSpace(name) || name == "MapExpansions") continue;
                string flatName = Flat(name);
                // A name made only of generic words ("Loading Dock") would match every vanilla dock.
                bool onlyGeneric = Words(name).All(w => Generic.Contains(w));
                if (!onlyGeneric && flatName.Length >= 4 && flatPath.Contains(flatName)) return name;
                if (Words(name).Any(w => w.Length >= 5 && !Generic.Contains(w) && flatPath.Contains(w))) return name;
            }
            return "";
        }

        private static string Flat(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (char c in s)
                if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c));
            return b.ToString();
        }

        // "SerenaFlatsExpansion" and "Serena Flats Expansion" both give serena, flats, expansion.
        private static IEnumerable<string> Words(string name)
        {
            var word = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool split = !char.IsLetterOrDigit(c) || char.IsUpper(c) && i > 0 && char.IsLower(name[i - 1]);
                if (split && word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }
                if (char.IsLetterOrDigit(c)) word.Append(char.ToLowerInvariant(c));
            }
            if (word.Length > 0) yield return word.ToString();
        }
    }
}
