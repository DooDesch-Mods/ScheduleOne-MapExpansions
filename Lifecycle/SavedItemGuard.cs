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
    /// drop it for good. The host checks once per load, against the property files the load read.
    /// </summary>
    internal static class SavedItemGuard
    {
        // The loading screen is still fading out when the game counts as loaded.
        private const float NoticeDelay = 5f, NoticeRepeat = 10f;

        private static bool _checked;
        private static int _missing;
        private static Sprite _icon;
        private static float _noticeAt = -1f, _lastNotice = float.MinValue;

        internal static void Tick()
        {
            var load = Singleton<LoadManager>.InstanceExists ? Singleton<LoadManager>.Instance : null;
            if (load == null || !load.IsGameLoaded || load.IsLoading)
            {
                if (load != null && load.IsLoading) Reset();
                _checked = false;
                return;
            }
            if (!_checked)
            {
                _checked = true;
                if (!Il2CppFishNet.InstanceFinder.IsServer) return;
                try { Check(load.LoadedGameFolderPath); }
                catch (Exception e) { Core.Log.Error($"saved items: the check after the load failed, saving stays on: {e}"); }
            }
            if (_noticeAt >= 0f && Time.unscaledTime >= _noticeAt) Notify();
        }

        internal static void Reset()
        {
            _checked = false;
            _missing = 0;
            _icon = null;
            _noticeAt = -1f;
            _lastNotice = float.MinValue;
        }

        /// <summary>True while a save must not be written; tells the player and the log each time.</summary>
        internal static bool BlockSave()
        {
            if (_missing == 0) return false;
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
            notifications.SendNotification(L10n.T("Saving is off"), L10n.T("Build items are missing"), _icon, 15f, true);
            Core.Log.Msg("saved items: notice 'saving is off' shown");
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
            int checkedItems = 0;
            foreach (var kind in new[] { "Properties", "Businesses" })
            {
                string dir = Path.Combine(folder, kind);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                {
                    try { checkedItems += CheckFile(area, file, kind); }
                    catch (Exception e) { Core.Log.Error($"saved items: '{file}' cannot be checked: {e}"); }
                }
            }
            if (_missing == 0)
            {
                Core.Log.Msg($"saved items: all {checkedItems} saved items on property extensions are there");
                return;
            }
            Core.Log.Error($"saved items: {_missing} of {checkedItems} saved items on property extensions are missing; saving is off until another save is loaded");
            _noticeAt = Time.unscaledTime + NoticeDelay;
        }

        private static int CheckFile(Area area, string file, string kind)
        {
            var root = JsonNode.Parse(File.ReadAllText(file));
            // The game skips business data in the property folder, so nothing of it is expected in the world.
            if (kind == "Properties" && (string)root?["DataType"] == "BusinessData") return 0;
            if (root?["Objects"] is not JsonArray objects) return 0;
            string property = (string)root["PropertyCode"];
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
