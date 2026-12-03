#if DEBUG
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.Delivery;
using MapExpansions.Lifecycle;
using MapExpansions.World;
using UnityEngine;
using Property = Il2CppScheduleOne.Property.Property;
using Object = UnityEngine.Object;

namespace MapExpansions.Debug
{
    /// <summary>
    /// Plays a foreign mod that appends a loading dock to a property, so the slot an expansion's dock needs is taken.
    ///
    /// mxdock squat code [name]   append an inactive copy of another property's dock to code's docks, under a root
    ///                            object called name (default DockSquatter); a mod name there is what the holder check reads
    /// mxdock free code           take the copy off again; only the last slot, and only a copy this command made
    /// mxdock skipped [expansion] parts that extensions had to leave out, with their reasons
    /// </summary>
    internal static class DockSquat
    {
        private const string Marker = ".SquatDock";

        internal static void Execute(string[] parts)
        {
            string sub = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
            switch (sub)
            {
                case "squat" when parts.Length > 2: Squat(parts[2], parts.Length > 3 ? parts[3] : "DockSquatter"); break;
                case "free" when parts.Length > 2: Free(parts[2]); break;
                case "skipped": Skipped(parts.Length > 2 ? parts[2] : null); break;
                default: Core.Log.Warning("[dev] mxdock: use 'mxdock squat <code> [name]', 'mxdock free <code>' or 'mxdock skipped [expansion]'"); break;
            }
        }

        private static Property Find(string code)
        {
            foreach (var p in Property.Properties)
                if (p != null && string.Equals(p.PropertyCode, code, StringComparison.OrdinalIgnoreCase)) return p;
            throw new InvalidOperationException($"no property has the code '{code}'");
        }

        private static void Squat(string code, string name)
        {
            var property = Find(code);
            LoadingDock source = null;
            foreach (var p in Property.Properties)
                if (p != null && p.Pointer != property.Pointer && p.LoadingDocks != null && p.LoadingDocks.Length > 0) { source = p.LoadingDocks[0]; break; }
            if (source == null) throw new InvalidOperationException("no other property has a loading dock to copy");
            // The root stays inactive, so the copy never wakes, registers no GUID and only takes the slot.
            var root = new GameObject(name + Marker);
            root.SetActive(false);
            root.transform.SetParent(property.transform, false);
            var copy = Object.Instantiate(source.gameObject, root.transform);
            copy.name = name + "Dock";
            var dock = copy.GetComponent<LoadingDock>() ?? throw new InvalidOperationException("the copied dock has no LoadingDock");
            var docks = property.LoadingDocks?.ToList() ?? new List<LoadingDock>();
            docks.Add(dock);
            property.LoadingDocks = new Il2CppReferenceArray<LoadingDock>(docks.ToArray());
            Core.Log.Msg($"[dev] mxdock: '{property.PropertyCode}' slot {docks.Count - 1} now holds '{DockSlotHolder.PathOf(dock.transform)}', " +
                         $"a copy of '{source.ParentProperty?.PropertyCode}' dock 0; {docks.Count} docks");
        }

        private static void Free(string code)
        {
            var property = Find(code);
            var docks = property.LoadingDocks?.ToList() ?? new List<LoadingDock>();
            if (docks.Count == 0) { Core.Log.Warning($"[dev] mxdock: '{property.PropertyCode}' has no dock to free"); return; }
            var last = docks[docks.Count - 1];
            var root = last?.transform.parent;
            if (root == null || !root.name.EndsWith(Marker, StringComparison.Ordinal))
            {
                Core.Log.Warning($"[dev] mxdock: '{property.PropertyCode}' last slot {docks.Count - 1} is not a squat copy; left alone");
                return;
            }
            docks.RemoveAt(docks.Count - 1);
            property.LoadingDocks = new Il2CppReferenceArray<LoadingDock>(docks.ToArray());
            Object.Destroy(root.gameObject);
            Core.Log.Msg($"[dev] mxdock: '{property.PropertyCode}' slot {docks.Count} freed; {docks.Count} docks");
        }

        private static void Skipped(string expansion)
        {
            var ids = expansion != null ? new[] { expansion } : Registry.Ids.ToArray();
            int total = 0;
            foreach (var id in ids)
                foreach (var part in SkippedParts.Of(id))
                {
                    total++;
                    Core.Log.Msg($"[dev] mxdock: skipped {part.Kind} '{part.ExpansionId}/{part.ExtensionId}/{part.PartId}' on '{part.PropertyCode}', " +
                                 $"holder '{part.Holder}': {part.Reason}");
                }
            Core.Log.Msg($"[dev] mxdock: {total} skipped part(s)");
        }
    }
}
#endif
