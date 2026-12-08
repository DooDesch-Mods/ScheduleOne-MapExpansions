using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Heatmap;
using Il2CppScheduleOne.Temperature;
using Il2CppScheduleOne.Tiles;
using UnityEngine;
using Object = UnityEngine.Object;
using Grid = Il2CppScheduleOne.Tiles.Grid;
using Property = Il2CppScheduleOne.Property.Property;

namespace MapExpansions.World
{
    /// <summary>
    /// The heatmap manager reads which tiles a grid has once, when it starts, and colours only those. Tiles a property
    /// extension adds or removes later have to reach its mask here, or the floor view keeps the old outline.
    ///
    /// The manager's mask covers tiles 0 to 127 of each grid, and its quad lies 1 mm above the grid's plane. An
    /// extension's tiles can lie at negative coordinates of a vanilla grid, and its floor can stand a little above the
    /// grid's plane; both left the floor uncoloured. Each grid's mask window therefore starts at its lowest tile, and
    /// the quad is lifted onto the floor when the view opens.
    /// </summary>
    internal static class HeatmapTiles
    {
        // The sizes HeatmapManager lays its mask out with.
        private const int TextureSize = 128;
        private const int MaxRegions = 16;

        // The quad's height above the grid's plane in vanilla, and the margin it keeps above a floor found under it.
        private const float VanillaLift = 0.001f;
        private const float FloorMargin = 0.02f;
        // How far above the grid's plane a floor under the tiles is looked for. Copied floors stand up to about 1 cm
        // above their grid; anything higher is furniture or a hidden collider (the Bungalow's ground-floor ceiling
        // lies 5 cm above the storey's grid), not floor.
        private const float FloorSearch = 0.03f;
        private const int FloorSamples = 48;
        // Share of sampled tiles that must find a floor; fewer means the floor colliders are switched off.
        private const float FloorQuorum = 0.6f;

        internal static void Set(Property property, Grid grid, IReadOnlyCollection<(int x, int y)> tiles, bool present)
        {
            if (tiles.Count == 0) return;
            // The whole layout is rebuilt: a tile can move a grid's mask window, and the rebuild costs one mask copy.
            Relayout(property, $"{tiles.Count} tiles {(present ? "added to" : "removed from")} grid '{grid.name}'");
        }

        /// <summary>
        /// Lays the property's heatmap out again for the grids it has now, the way the manager does at start: one
        /// mask slice, one matrix and one region quad per grid. Quads whose grid kept its index stay; the rest are
        /// rebuilt, so a grid that left takes its quad along and later grids keep matching texture slices.
        /// </summary>
        internal static void Relayout(Property property, string why)
        {
            try
            {
                var manager = Singleton<HeatmapManager>.Instance;
                if (manager == null || manager._propertyGridMasks == null || !manager._propertyGridMasks.ContainsKey(property.PropertyCode))
                {
                    Core.Log.Msg($"property extension: heatmap of '{property.PropertyCode}' not set up yet; it lays out the grids when it starts");
                    return;
                }
                var refs = manager._propertyRegionReferences;
                int refIndex = -1;
                for (int i = 0; i < refs.Count; i++) if (refs[i].PropertyCode == property.PropertyCode) { refIndex = i; break; }
                if (refIndex < 0)
                {
                    Core.Log.Warning($"property extension: heatmap of '{property.PropertyCode}' has no region reference; it keeps its old layout");
                    return;
                }
                var data = manager._propertyGridMasks[property.PropertyCode];
                var grids = property.Grids;
                int count = Math.Min(grids.Count, MaxRegions);
                if (grids.Count > MaxRegions)
                    Core.Log.Warning($"property extension: '{property.PropertyCode}' has {grids.Count} grids; the heatmap colours the first {MaxRegions}");
                var old = data.Regions;
                bool active = old != null && old.Count > 0 && old[0] != null && old[0].gameObject.activeSelf;
                var baseLocal = manager._heatmapRegionPrefab.transform.localPosition;

                var regions = new Il2CppSystem.Collections.Generic.List<HeatmapRegion>();
                var mask = new Il2CppStructArray<int>(TextureSize * TextureSize * grids.Count);
                var matrices = new Il2CppStructArray<Matrix4x4>(grids.Count);
                int kept = 0, built = 0, dropped = 0, marked = 0, shifted = 0;
                for (int i = 0; i < count; i++)
                {
                    var grid = grids[i];
                    var region = old != null && i < old.Count ? old[i] : null;
                    if (region != null && region.transform.parent != null && region.transform.parent.Pointer == grid.transform.Pointer)
                        kept++;
                    else
                    {
                        if (region != null) { Object.Destroy(region.gameObject); dropped++; }
                        region = Object.Instantiate(manager._heatmapRegionPrefab, grid.transform);
                        region.Create(grid, refIndex * MaxRegions + i, manager._heatmapMat);
                        region.gameObject.SetActive(active);
                        Subscribe(manager, grid);
                        built++;
                    }
                    regions.Add(region);

                    var (ox, oy) = Window(property, grid);
                    if (ox != 0 || oy != 0) shifted++;
                    var shift = new Vector3(ox * Grid.TileSize, 0f, oy * Grid.TileSize);
                    // The region's quad and the shader's texel positions both start at the window's first tile.
                    var local = region.transform.localPosition;
                    region.transform.localPosition = new Vector3(baseLocal.x + shift.x, local.y, baseLocal.z + shift.z);
                    matrices[i] = grid.transform.localToWorldMatrix * Matrix4x4.Translate(shift);
                    foreach (var tile in grid.Tiles)
                    {
                        if (tile == null) continue;
                        int x = tile.x - ox, y = tile.y - oy;
                        if (x < 0 || y < 0 || x >= TextureSize || y >= TextureSize) continue;
                        mask[x + TextureSize * (y + TextureSize * i)] = 1;
                        marked++;
                    }
                }
                for (int i = count; old != null && i < old.Count; i++)
                    if (old[i] != null) { Object.Destroy(old[i].gameObject); dropped++; }

                data.Regions = regions;
                data.MaskData = mask;
                data.Matrices = matrices;
                // The reference is a value type; the list hands out a copy, so the changed copy goes back in.
                var reference = refs[refIndex];
                reference.RegionAmount = grids.Count;
                refs[refIndex] = reference;
                if (active) Lift(property, data);
                if (data.InitialDispatched) manager.DispatchHeatmap(property.PropertyCode, null);
                Core.Log.Msg($"property extension: heatmap of '{property.PropertyCode}' laid out again for {grids.Count} grids ({why}): " +
                             $"{kept} regions kept, {built} built, {dropped} dropped, {marked} tiles marked, {shifted} windows shifted, redrawn {data.InitialDispatched}");
            }
            catch (Exception e)
            {
                Core.Log.Warning($"property extension: heatmap of '{property.PropertyCode}' keeps its old layout ({why}): {e}");
            }
        }

        /// <summary>
        /// The first tile of a grid's mask window: 0 on an axis whose tiles all lie at 0 or above (vanilla's window),
        /// else the lowest tile. Tiles still outside the 128-tile window are reported and stay uncoloured.
        /// </summary>
        private static (int ox, int oy) Window(Property property, Grid grid)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (var tile in grid.Tiles)
            {
                if (tile == null) continue;
                minX = Math.Min(minX, tile.x); minY = Math.Min(minY, tile.y);
                maxX = Math.Max(maxX, tile.x); maxY = Math.Max(maxY, tile.y);
            }
            if (minX == int.MaxValue) return (0, 0);
            int ox = Math.Min(0, minX), oy = Math.Min(0, minY);
            if (maxX - ox >= TextureSize || maxY - oy >= TextureSize)
                Core.Log.Warning($"property extension: grid '{grid.name}' of '{property.PropertyCode}' spans tiles {minX},{minY} to {maxX},{maxY}, " +
                                 $"more than the heatmap's {TextureSize}; tiles past {ox + TextureSize - 1},{oy + TextureSize - 1} stay uncoloured");
            return (ox, oy);
        }

        private static bool NeedsWindow(Grid grid)
        {
            foreach (var tile in grid.Tiles)
                if (tile != null && (tile.x < 0 || tile.y < 0 || tile.x >= TextureSize || tile.y >= TextureSize)) return true;
            return false;
        }

        /// <summary>
        /// Puts each region's quad on the floor under its grid's tiles. A floor whose top stands above the grid's plane
        /// (a copied platform or boards) would otherwise hide the quad. Floor colliders switch off while the player is
        /// far away, so this runs when the view opens; a grid with no floor found keeps its last height.
        /// </summary>
        private static void Lift(Property property, HeatmapManager.PropertyData data)
        {
            var grids = property.Grids;
            int count = Math.Min(Math.Min(grids.Count, data.Regions?.Count ?? 0), MaxRegions);
            for (int i = 0; i < count; i++)
            {
                var grid = grids[i];
                var region = data.Regions[i];
                if (grid == null || region == null) continue;
                float? top = FloorTop(grid);
                if (top == null)
                {
                    Core.Log.Msg($"heatmap: no floor found under most tiles of grid {i} '{grid.name}' of '{property.PropertyCode}'; its view keeps height {region.transform.localPosition.y:0.###}");
                    continue;
                }
                float lift = top.Value > VanillaLift ? top.Value + FloorMargin : VanillaLift;
                var p = region.transform.localPosition;
                if (Mathf.Abs(p.y - lift) < 0.0005f) continue;
                region.transform.localPosition = new Vector3(p.x, lift, p.z);
                Core.Log.Msg($"heatmap: grid {i} '{grid.name}' of '{property.PropertyCode}' has its floor {top.Value:0.###} above the grid; view lifted to {lift:0.###}");
            }
        }

        // The median over sampled tiles of the highest solid surface just above the grid's plane, in grid units.
        // The median keeps furniture standing on a few tiles from lifting the whole view.
        private static float? FloorTop(Grid grid)
        {
            var tiles = grid.Tiles;
            if (tiles == null || tiles.Count == 0) return null;
            int step = Math.Max(1, tiles.Count / FloorSamples);
            var tops = new List<float>();
            int sampled = 0;
            var t = grid.transform;
            for (int n = 0; n < tiles.Count; n += step)
            {
                var tile = tiles[n];
                if (tile == null) continue;
                sampled++;
                int tileLayer = tile.gameObject.layer;
                var local = tile.transform.localPosition;
                var from = t.TransformPoint(new Vector3(local.x, FloorSearch, local.z));
                var down = -t.up;
                float reach = t.TransformVector(new Vector3(0f, FloorSearch + 0.05f, 0f)).magnitude;
                var hits = Physics.RaycastAll(from, down, reach, ~0, QueryTriggerInteraction.Ignore);
                float best = float.NegativeInfinity;
                foreach (var hit in hits)
                {
                    var c = hit.collider;
                    if (c == null || c.gameObject.layer == tileLayer || c.attachedRigidbody != null) continue;
                    if (c.GetComponentInParent<Il2CppScheduleOne.EntityFramework.BuildableItem>() != null) continue;
                    float y = t.InverseTransformPoint(hit.point).y;
                    if (y < -0.05f || y > FloorSearch) continue;
                    if (y > best) best = y;
                }
                if (!float.IsNegativeInfinity(best)) tops.Add(best);
            }
            if (tops.Count == 0 || tops.Count < sampled * FloorQuorum) return null;
            tops.Sort();
            return tops[tops.Count / 2];
        }

        // The manager redraws a property when one of its grids reports changed heat sources; a grid built later
        // has to report the same way.
        private static void Subscribe(HeatmapManager manager, Grid grid)
        {
            Il2CppSystem.Action<string, Il2CppStructArray<TemperatureEmitterInfo>> handler =
                (Action<string, Il2CppStructArray<TemperatureEmitterInfo>>)((code, infos) => manager.DispatchHeatmap(code, infos));
            var current = grid.OnCosmeticTemperatureEmittersChanged;
            grid.OnCosmeticTemperatureEmittersChanged = current == null
                ? handler
                : Il2CppSystem.Delegate.Combine(current, handler).Cast<Il2CppSystem.Action<string, Il2CppStructArray<TemperatureEmitterInfo>>>();
        }

        // A property whose grids already hold tiles outside 0 to 127 when the manager starts (a world state applied
        // before it, or an expansion's own property) gets its window here.
        [HarmonyPatch(typeof(HeatmapManager), nameof(HeatmapManager.SetPropertyData))]
        private static class SetPropertyDataPatch
        {
            private static void Postfix()
            {
                try
                {
                    foreach (var property in Property.Properties)
                    {
                        if (property?.Grids == null) continue;
                        foreach (var grid in property.Grids)
                            if (grid != null && NeedsWindow(grid)) { Relayout(property, "tiles outside the vanilla window at start"); break; }
                    }
                }
                catch (Exception e)
                {
                    Core.Log.Warning($"heatmap: checking the grids at start failed; tiles outside 0 to {TextureSize - 1} stay uncoloured: {e}");
                }
            }
        }

        [HarmonyPatch(typeof(HeatmapManager), nameof(HeatmapManager.SetHeatmapActive), typeof(Property), typeof(bool))]
        private static class SetHeatmapActivePatch
        {
            private static void Postfix(HeatmapManager __instance, Property property, bool isActive)
            {
                if (!isActive || property == null) return;
                try
                {
                    if (__instance._propertyGridMasks == null || !__instance._propertyGridMasks.ContainsKey(property.PropertyCode)) return;
                    Lift(property, __instance._propertyGridMasks[property.PropertyCode]);
                }
                catch (Exception e)
                {
                    Core.Log.Warning($"heatmap: lifting the view of '{property.PropertyCode}' onto its floors failed; raised floors may hide it: {e}");
                }
            }
        }
    }
}
