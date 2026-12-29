using System.Text.Json.Nodes;
using DooDesch.Localization;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.UI;
using MapExpansions.World;
using UnityEngine;

namespace MapExpansions.Lifecycle
{
    /// <summary>
    /// Keeps the save as it is when something saved on a property extension is missing after the load. Saving then would
    /// drop it for good. The host checks once per load, against the property files the load read. Saving stays off for
    /// the load that found the loss first and made a copy of the save; a later load with the same loss may save.
    /// </summary>
    internal static class SavedItemGuard
    {
        // The loading screen is still fading out when the game counts as loaded.
        private const float NoticeDelay = 5f, NoticeRepeat = 10f;

        private static bool _checked;
        private static int _missing;
        private static readonly List<Guid> MissingIds = new();
        private static bool _allowed, _unchecked;
        private static string _backup;
        private static Sprite _icon;
        private static float _noticeAt = -1f, _lastNotice = float.MinValue;

        internal static void Tick()
        {
            var load = Singleton<LoadManager>.InstanceExists ? Singleton<LoadManager>.Instance : null;
            if (load == null || !load.IsGameLoaded || load.IsLoading)
            {
                // Only a new load or the menu starts over: a second check of the same load would find the copy it just
                // made and let the save through.
                if (load != null && load.IsLoading) Reset();
                return;
            }
            if (!_checked)
            {
                _checked = true;
                if (!Il2CppFishNet.InstanceFinder.IsServer) return;
                try { Check(load.LoadedGameFolderPath); }
                catch (Exception e) { Core.Log.Error($"saved items: the check after the load failed: {e}"); }
            }
            if (_noticeAt >= 0f && Time.unscaledTime >= _noticeAt) Notify();
        }

        internal static void Reset()
        {
            _checked = false;
            _missing = 0;
            MissingIds.Clear();
            _allowed = _unchecked = false;
            _backup = null;
            _icon = null;
            _noticeAt = -1f;
            _lastNotice = float.MinValue;
        }

        /// <summary>True while a save must not be written; tells the player and the log each time.</summary>
        internal static bool BlockSave()
        {
            if (_missing == 0 || _allowed) return false;
            Core.Log.Error($"save blocked: {_missing} saved items on property extensions are missing since the load; the save files stay as they are (see the 'saved items' lines above)");
            Notify();
            return true;
        }

        private static void Notify()
        {
            if (Time.unscaledTime - _lastNotice < NoticeRepeat) { _noticeAt = -1f; return; }
            var notifications = Singleton<NotificationsManager>.InstanceExists ? Singleton<NotificationsManager>.Instance : null;
            if (notifications == null)
            {
                Core.Log.Warning("saved items: the notice is not shown, the notification manager is not ready");
                _noticeAt = -1f;
                return;
            }
            notifications.SendNotification(L10n.T(_allowed ? "Saving works again" : "Saving is off"),
                L10n.T("Build items are missing"), _icon, 15f, true);
            if (_allowed) notifications.SendNotification(L10n.T("Backup in UserData"), "MapExpansions", _icon, 15f, false);
            else if (_backup != null)
                notifications.SendNotification(L10n.T("Backup is ready"), L10n.T("Reload from main menu"), _icon, 15f, false);
            Core.Log.Msg($"saved items: notice '{(_allowed ? "saving works again" : "saving is off")}' shown");
            _lastNotice = Time.unscaledTime;
            _noticeAt = -1f;
        }

        private sealed class Area
        {
            internal readonly Dictionary<Guid, string> Grids = new();
            internal readonly Dictionary<Guid, string> Surfaces = new();
            /// <summary>Tiles an extension adds to a grid the property already has.</summary>
            internal readonly List<(string expansion, PropertyExtensionDefinition extension)> Added = new();
        }

        // Every state counts, the built ones and the others: the save can hold items of a state that is not built now.
        private static Area Areas()
        {
            var area = new Area();
            foreach (var (expansion, extension) in WorldStates.AllPropertyExtensions())
            {
                if (extension.GridOrigin.HasValue)
                    area.Grids[Places.StableGuid(expansion, "grid", extension.Id)] = $"{expansion}/{extension.Id}";
                else if (extension.Tiles.Count > 0 || extension.Fixtures.Count > 0)
                    area.Added.Add((expansion, extension));
                foreach (var surface in extension.Surfaces)
                    area.Surfaces[Places.StableGuid(expansion, "surface", extension.Id + "/" + surface.Id)] = $"{expansion}/{extension.Id}";
            }
            return area;
        }

        private static void Check(string folder)
        {
            var area = Areas();
            if (area.Grids.Count + area.Surfaces.Count + area.Added.Count == 0)
            {
                Core.Log.Msg("saved items: no property extension is registered, nothing to check");
                return;
            }
            var world = PropertyCodes();
            int checkedItems = 0;
            foreach (var kind in new[] { "Properties", "Businesses" })
            {
                string dir = Path.Combine(folder, kind);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                {
                    try { checkedItems += CheckFile(area, world, file, kind); }
                    catch (Exception e)
                    {
                        _unchecked = true;
                        Core.Log.Error($"saved items: '{file}' cannot be checked: {e}");
                    }
                }
            }
            if (_missing == 0)
            {
                Core.Log.Msg($"saved items: all {checkedItems} saved items on property extensions are there");
                if (!_unchecked) SaveBackup.Forget(folder);
                return;
            }
            string found = $"saved items: {_missing} of {checkedItems} saved items on property extensions are missing";
            _noticeAt = Time.unscaledTime + NoticeDelay;
            try
            {
                _backup = SaveBackup.Covering(folder, MissingIds);
                _allowed = _backup != null;
                if (_allowed)
                {
                    Core.Log.Warning($"{found} again; saving is on, the save was copied before to '{_backup}'");
                    return;
                }
                _backup = SaveBackup.Create(folder, MissingIds);
                Core.Log.Error($"{found}; saving is off until the save is loaded again, a copy of the save is in '{_backup}'");
            }
            catch (Exception e) { Core.Log.Error($"{found}; the backup of the save failed, saving stays off: {e}"); }
        }

        // A file of a property the world does not have is kept by the save as it is (see World/Properties.cs).
        private static HashSet<string> PropertyCodes()
        {
            var codes = new HashSet<string>();
            var properties = Il2CppScheduleOne.Property.Property.Properties;
            for (int i = 0; properties != null && i < properties.Count; i++)
                if (properties[i] != null) codes.Add(properties[i].PropertyCode);
            var businesses = Il2CppScheduleOne.Property.Business.Businesses;
            for (int i = 0; businesses != null && i < businesses.Count; i++)
                if (businesses[i] != null) codes.Add(businesses[i].PropertyCode);
            return codes;
        }

        private static int CheckFile(Area area, HashSet<string> world, string file, string kind)
        {
            var root = JsonNode.Parse(File.ReadAllText(file));
            // The game skips business data in the property folder, so nothing of it is expected in the world.
            if (kind == "Properties" && (string)root?["DataType"] == "BusinessData") return 0;
            if (root?["Objects"] is not JsonArray objects) return 0;
            string property = (string)root["PropertyCode"];
            if (property == null || !world.Contains(property))
            {
                Core.Log.Msg($"saved items: the property '{property}' of '{file}' is not in the world; its file is kept and not checked");
                return 0;
            }
            int count = 0;
            foreach (var entry in objects)
            {
                if (entry?["BaseData"] is not JsonNode raw) continue;
                var data = JsonNode.Parse((string)raw);
                string where = null, grid = (string)data?["GridGUID"], surface = (string)data?["ParentSurfaceGUID"];
                if (Guid.TryParse(grid, out var gridId))
                {
                    if (!area.Grids.TryGetValue(gridId, out where)) where = AddedTile(area, property, gridId, data);
                }
                else if (Guid.TryParse(surface, out var surfaceId)) area.Surfaces.TryGetValue(surfaceId, out where);
                if (where == null) continue;

                if (!Guid.TryParse((string)data["GUID"], out var itemGuid))
                {
                    Core.Log.Warning($"saved items: an item of '{where}' has no readable GUID in '{file}'; it is not checked");
                    continue;
                }
                string itemString = (string)data["ItemString"];
                string itemId = string.IsNullOrEmpty(itemString) ? null : (string)JsonNode.Parse(itemString)?["ID"];
                var definition = string.IsNullOrEmpty(itemId) ? null : Il2CppScheduleOne.Registry.GetItem(itemId);
                if (definition == null)
                {
                    Core.Log.Msg($"saved items: item '{itemId}' of '{where}' is unknown to the game (its mod is gone); it does not stop saving");
                    continue;
                }
                count++;
                if (Il2Cpp.GUIDManager.GetObject<BuildableItem>(new Il2CppSystem.Guid(itemGuid.ToString())) != null) continue;
                _missing++;
                MissingIds.Add(itemGuid);
                if (_icon == null) _icon = definition.Icon;
                Core.Log.Error($"saved items: '{itemId}' ({itemGuid}) of '{property}' is missing; grid '{grid ?? surface}', expansion '{where}'");
            }
            return count;
        }

        private static string AddedTile(Area area, string property, Guid gridId, JsonNode data)
        {
            if (data["OriginCoordinate"] is not JsonNode origin) return null;
            int x = Mathf.RoundToInt((float)origin["x"]), y = Mathf.RoundToInt((float)origin["y"]);
            foreach (var (expansion, extension) in area.Added)
            {
                if (extension.PropertyCode != property) continue;
                if (!extension.Tiles.Any(t => t.X == x && t.Y == y) && !extension.Fixtures.Any(f => f.Tiles.Any(t => t.X == x && t.Y == y))) continue;
                var target = Il2CppScheduleOne.Property.Property.Properties.ToArray().FirstOrDefault(p => p.PropertyCode == property);
                if (target == null || extension.GridIndex >= target.Grids.Count) continue;
                if (Guid.TryParse(target.Grids[extension.GridIndex].GUID.ToString(), out var id) && id == gridId)
                    return $"{expansion}/{extension.Id}";
            }
            return null;
        }
    }
}
