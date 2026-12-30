using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime;
using Il2CppScheduleOne.Building;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.Tiles;
using MapExpansions.Lifecycle;
using UnityEngine;
using Grid = Il2CppScheduleOne.Tiles.Grid;
using Property = Il2CppScheduleOne.Property.Property;
using Object = UnityEngine.Object;

namespace MapExpansions.World
{
    internal sealed class PropertyExtensionLease : IDisposable
    {
        internal Property Property;
        internal string ExpansionId;
        internal string ExtensionId;
        /// <summary>The definition this lease was built from, see <see cref="Lifecycle.WorldStateSignatures"/>.</summary>
        internal string Signature;
        /// <summary>The definition's frame, see <see cref="Lifecycle.WorldStateSignatures.Frame"/>.</summary>
        internal string Frame;
        /// <summary>Id and signature of each surface's definition, by the surface's pointer.</summary>
        internal readonly Dictionary<IntPtr, (string id, string signature)> SurfaceDefs = new();
        internal IReadOnlyCollection<string> CarrierCopies = Array.Empty<string>();
        /// <summary>Removal has started, so the lease no longer stands for its definition and a transition cannot keep it.</summary>
        internal bool Damaged;
        internal readonly List<(Grid grid, Tile tile)> Tiles = new();
        /// <summary>The grid this extension built for itself, see <see cref="PropertyExtensionDefinition.GridOrigin"/>.</summary>
        internal Grid OwnGrid;
        internal readonly List<BoxCollider> Boxes = new();
        internal readonly List<(Surface surface, bool ownObject)> Surfaces = new();
        internal readonly List<PropertyDockLease> Docks = new();
        internal readonly List<PropertyFixtures.Fixture> Fixtures = new();

        internal void CheckRemovable()
        {
            foreach (var dock in Docks) dock.CheckRemovable();
            if (Property?.BuildableItems != null)
                foreach (var item in Property.BuildableItems)
                    if (item?.TryCast<SurfaceItem>() is SurfaceItem mounted && mounted.ParentSurface != null &&
                        Surfaces.Any(x => x.surface != null && x.surface.Pointer == mounted.ParentSurface.Pointer))
                        throw new InvalidOperationException($"property '{Property.PropertyCode}' added surface '{mounted.ParentSurface.name}' has a mounted item");
            foreach (var (_, tile) in Tiles) CheckFree(tile);
        }

        private void CheckFree(Tile tile)
        {
            if (tile != null && ((tile.BuildableOccupants?.Count ?? 0) > 0 || (tile.OccupantTiles?.Count ?? 0) > 0))
                throw new InvalidOperationException($"property '{Property.PropertyCode}' added tile {tile.x},{tile.y} is occupied by {Occupants(tile)}");
        }

        private IEnumerable<SurfaceItem> MountedOn(Surface surface)
        {
            if (surface == null || Property?.BuildableItems == null) yield break;
            foreach (var item in Property.BuildableItems)
                if (item?.TryCast<SurfaceItem>() is SurfaceItem mounted && mounted.ParentSurface != null && mounted.ParentSurface.Pointer == surface.Pointer)
                    yield return mounted;
        }

        /// <summary>
        /// Refuses a reshape to <paramref name="def"/> while something stands on a tile or hangs on a surface that leaves,
        /// or hangs on a shortened surface outside its new stretch. Only what leaves has to be free; the rest stays as it is.
        /// </summary>
        internal void CheckReshape(PropertyExtensionDefinition def)
        {
            var plan = PropertyExtensions.ReshapePlan.Of(this, def);
            foreach (var tile in plan.LeavingTiles) CheckFree(tile);
            foreach (var surface in plan.LeavingSurfaces)
                if (MountedOn(surface).Any())
                    throw new InvalidOperationException($"property '{Property.PropertyCode}' added surface '{surface.name}' has a mounted item");
            foreach (var (surface, bounds) in plan.ResizedSurfaces)
                foreach (var mounted in MountedOn(surface))
                    if (!PropertyExtensions.Along(bounds, mounted.transform.position))
                        throw new InvalidOperationException($"property '{Property.PropertyCode}' added surface '{surface.name}' gets shorter, and " +
                            $"{mounted.ItemInstance?.Definition?.ID ?? mounted.name} at {mounted.transform.position} hangs outside its new stretch");
        }

        /// <summary>Takes one surface out: its GUID, and its own object or the component on a copy's block.</summary>
        internal void RemoveSurfaceAt(int i)
        {
            var (surface, ownObject) = Surfaces[i];
            GuidLeases.Release(surface, $"surface of '{ExtensionId}'");
            if (surface != null)
            {
                SurfaceDefs.Remove(surface.Pointer);
                if (ownObject) { surface.gameObject.SetActive(false); Object.Destroy(surface.gameObject); }
                else Object.DestroyImmediate(surface);
            }
            Surfaces.RemoveAt(i);
        }

        /// <summary>Takes one added tile out of its grid.</summary>
        internal void RemoveTileAt(int i)
        {
            var (grid, tile) = Tiles[i];
            if (grid != null && tile != null)
            {
                grid._coordinateToTile.Remove(new Coordinate(tile.x, tile.y));
                grid.DeregisterTile(tile);
                tile.gameObject.SetActive(false);
                Object.Destroy(tile.gameObject);
                grid.SetGridSize();
            }
            Tiles.RemoveAt(i);
        }

        // Names what stands on a tile, so a refused removal says which item to pick up.
        private static string Occupants(Tile tile)
        {
            var names = new List<string>();
            var seen = new HashSet<IntPtr>();
            void Add(BuildableItem item)
            {
                if (item == null || !seen.Add(item.Pointer)) return;
                names.Add($"{item.ItemInstance?.Definition?.ID ?? item.name} at {item.transform.position}");
            }
            foreach (var occupant in tile.BuildableOccupants?.ToArray() ?? Array.Empty<GridItem>()) Add(occupant);
            int bare = 0;
            foreach (var footprint in tile.OccupantTiles?.ToArray() ?? Array.Empty<FootprintTile>())
            {
                var owner = footprint?.GetComponentInParent<BuildableItem>();
                if (owner != null) Add(owner); else bare++;
            }
            if (bare > 0) names.Add($"{bare} footprint tile(s) without an item");
            return names.Count == 0 ? "nothing nameable" : string.Join(", ", names);
        }

        public void Dispose()
        {
            CheckRemovable();
            PropertyDocks.CheckRemovalOrder(Docks);
            Damaged = true;
            for (int i = Fixtures.Count - 1; i >= 0; i--)
            {
                PropertyFixtures.Unregister(Fixtures[i]);
                Fixtures.RemoveAt(i);
            }
            // Each part leaves its list once it is gone, so a removal that fails half way resumes on the next try.
            for (int i = Docks.Count - 1; i >= 0; i--)
            {
                Docks[i].Remove();
                Docks.RemoveAt(i);
            }
            for (int i = Surfaces.Count - 1; i >= 0; i--) RemoveSurfaceAt(i);
            if ((object)OwnGrid != null)
            {
                // The tiles go with their grid; the grid leaves the property's list, its GUID and its heatmap region.
                var own = OwnGrid;
                if (own != null && Property != null)
                {
                    Property.Grids?.Remove(own);
                    HeatmapTiles.Relayout(Property, $"'{ExtensionId}' removed its own grid");
                }
                Tiles.Clear();
                GuidLeases.Release(own, $"grid of '{ExtensionId}'");
                if (own != null) { own.gameObject.SetActive(false); Object.Destroy(own.gameObject); }
                OwnGrid = null;
                Core.Log.Msg($"property extension: '{ExtensionId}' removed its own grid");
            }
            Grid tilesGrid = null;
            var removedTiles = new List<(int x, int y)>();
            for (int i = Tiles.Count - 1; i >= 0; i--)
            {
                var (grid, tile) = Tiles[i];
                if (grid != null && tile != null)
                {
                    tilesGrid = grid;
                    removedTiles.Add((tile.x, tile.y));
                }
                RemoveTileAt(i);
            }
            if (Property != null && tilesGrid != null) HeatmapTiles.Set(Property, tilesGrid, removedTiles, false);
            if (Property != null && Property.propertyBoundsColliders != null)
            {
                var keep = Property.propertyBoundsColliders.Where(x => x != null && !Boxes.Any(b => b != null && b.Pointer == x.Pointer)).ToArray();
                Property.propertyBoundsColliders = new Il2CppReferenceArray<BoxCollider>(keep);
            }
            if (Property != null && Boxes.Count > 0) PropertyExtensions.RefreshAudioZones(Property, Boxes, $"'{ExtensionId}' removed its bounds");
            foreach (var box in Boxes)
                if (box != null) { box.gameObject.SetActive(false); Object.Destroy(box.gameObject); }
            Boxes.Clear();
            int skipped = SkippedParts.Clear(ExpansionId, ExtensionId);
            if (skipped > 0) Core.Log.Msg($"property extension: '{ExpansionId}/{ExtensionId}' removed; {skipped} skipped part(s) forgotten");
        }

        /// <summary>Deregisters the lease's GUIDs when the scene is gone and its objects cannot be removed one by one.</summary>
        internal void ReleaseGuids()
        {
            foreach (var (surface, _) in Surfaces) GuidLeases.Release(surface, $"surface of '{ExtensionId}'");
            foreach (var dock in Docks) dock.ReleaseGuids();
            if ((object)OwnGrid != null) GuidLeases.Release(OwnGrid, $"grid of '{ExtensionId}'");
            foreach (var fixture in Fixtures) PropertyFixtures.Unregister(fixture);
            Fixtures.Clear();
        }
    }

    internal static class PropertyExtensions
    {
        /// <summary>
        /// The game's audio zone on a property's bounding box caches the box colliders under it once, at its Start, and
        /// tests the camera against them four times a second. An extension's bounds hang under that box: a zone that
        /// started after they were added holds them, and throws on every test once they are destroyed; one that started
        /// before never covers the new rooms. Each change of the bounds sets the cache anew, without the boxes leaving.
        /// </summary>
        internal static void RefreshAudioZones(Property prop, ICollection<BoxCollider> leaving, string reason)
        {
            if (prop.BoundingBox == null)
            {
                Core.Log.Warning($"audio zones of '{prop.PropertyCode}': no bounding box, nothing refreshed ({reason})");
                return;
            }
            int refreshed = 0;
            foreach (var zone in prop.BoundingBox.GetComponentsInParent<Il2CppScheduleOne.Audio.AudioZoneModifierVolume>(true))
            {
                if (zone == null) continue;
                // A zone that has not started yet caches the colliders itself when it does.
                if (zone._colliders == null) continue;
                var colliders = zone.GetComponentsInChildren<BoxCollider>()
                    .Where(c => c != null && (leaving == null || !leaving.Any(l => l != null && l.Pointer == c.Pointer))).ToArray();
                zone._colliders = new Il2CppReferenceArray<BoxCollider>(colliders);
                refreshed++;
                Core.Log.Msg($"audio zone '{zone.name}' on '{prop.PropertyCode}': {colliders.Length} colliders cached ({reason})");
            }
            if (refreshed == 0) Core.Log.Msg($"audio zones of '{prop.PropertyCode}': none started under the bounding box ({reason})");
        }

        private static void AddSurface(string expansion, string extension, Property prop, PropertySurfaceDefinition def, PropertyExtensionLease lease)
        {
            var guid = new Il2CppSystem.Guid(Places.StableGuid(expansion, "surface", extension + "/" + def.Id).ToString());
            GuidLeases.RequireFree(guid, $"surface '{def.Id}'");
            GameObject go;
            bool ownObject = string.IsNullOrEmpty(def.CopyId);
            if (ownObject)
            {
                go = new GameObject($"MapExpansions.{expansion}.{extension}.Surface.{def.Id}");
                go.SetActive(false);
                go.transform.SetParent(prop.transform, true);
                go.transform.SetPositionAndRotation(def.Bounds.center, Quaternion.identity);
                var scale = go.transform.parent.lossyScale;
                go.transform.localScale = new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z);
                go.layer = LayerMask.NameToLayer("Default");
                go.AddComponent<BoxCollider>().size = def.Bounds.size;
            }
            else
            {
                var copy = MainCopies.All.LastOrDefault(x => x.Expansion.Id == expansion && x.Built.Def.Id == def.CopyId);
                var box = copy?.Built.Def.Boxes.FirstOrDefault(x => x.Id == def.BoxId);
                var target = box == null ? null : copy.Built.Local?.transform.Find(MainCopies.BoxName(box));
                if (target == null || target.GetComponent<Collider>() == null)
                    throw new InvalidOperationException($"surface '{def.Id}' has no copy block '{def.CopyId}/{def.BoxId}' collider");
                go = target.gameObject;
                if (go.GetComponent<Surface>() != null) throw new InvalidOperationException($"surface '{def.Id}' target already has a Surface");
                go.SetActive(false);
            }
            try
            {
                go.AddComponent(Il2CppType.Of<Surface>());
                var surface = go.GetComponent<Surface>();
                lease.Surfaces.Add((surface, ownObject));
                lease.SurfaceDefs[surface.Pointer] = (def.Id, Lifecycle.WorldStateSignatures.Of(def));
                surface.BakedGUID = guid.ToString();
                surface._ParentProperty_k__BackingField = prop;
                surface.SurfaceType = def.SurfaceType == PropertySurfaceKind.Roof ? Surface.ESurfaceType.Roof : Surface.ESurfaceType.Wall;
                surface.ValidFaces = new Il2CppSystem.Collections.Generic.List<Surface.EFace>();
                foreach (var face in def.ValidFaces) surface.ValidFaces.Add((Surface.EFace)(int)face);
                // Surface registers itself only in Awake, and a joining client builds this before the game switches the
                // property root on. An own surface object wakes at the scene root and then goes back under the property.
                if (ownObject && !prop.gameObject.activeInHierarchy)
                {
                    go.transform.SetParent(null, true);
                    go.SetActive(true);
                    go.transform.SetParent(prop.transform, true);
                    Core.Log.Msg($"property surface: '{expansion}/{extension}/{def.Id}' woke at the scene root; property '{prop.PropertyCode}' is inactive now");
                }
                else go.SetActive(true);
                var registered = Il2Cpp.GUIDManager.GetObject<Surface>(guid);
                if (registered == null || registered.Pointer != surface.Pointer || surface.ParentProperty?.Pointer != prop.Pointer)
                    throw new InvalidOperationException($"surface '{def.Id}' registration readback failed");
                Core.Log.Msg($"property surface: '{expansion}/{extension}/{def.Id}' registered GUID {guid}");
            }
            catch
            {
                if (!ownObject) go.SetActive(true);
                else if (lease.Surfaces.All(x => x.surface == null || x.surface.gameObject.Pointer != go.Pointer)) Object.Destroy(go);
                throw;
            }
        }

        /// <summary>
        /// Builds the extension's own grid, still inactive: vanilla's Grid.Awake adds it to the property's grids,
        /// registers its GUID and reads its tiles, so it runs only once the tiles are registered (ActivateGrid).
        /// </summary>
        private static Grid CreateGrid(string expansion, PropertyExtensionDefinition def, Property prop, Grid baseGrid)
        {
            var guid = new Il2CppSystem.Guid(Places.StableGuid(expansion, "grid", def.Id).ToString());
            GuidLeases.RequireFree(guid, $"grid of '{def.Id}'");
            var go = new GameObject($"MapExpansions.{expansion}.{def.Id}.Grid");
            go.SetActive(false);
            go.transform.SetParent(baseGrid.transform.parent, false);
            go.transform.localScale = baseGrid.transform.localScale;
            go.transform.SetPositionAndRotation(def.GridOrigin.Value, baseGrid.transform.rotation);
            go.layer = baseGrid.gameObject.layer;
            var grid = go.AddComponent<Grid>();
            grid._guid = guid.ToString();
            grid._parentProperty = prop;
            return grid;
        }

        private static void ActivateGrid(string expansion, PropertyExtensionDefinition def, Property prop, Grid grid, PropertyExtensionLease lease)
        {
            int before = prop.Grids.Count;
            // The property can be inactive here: a joining client gets the host's world states before the game switches
            // the property root on, and vanilla culling switches the base grid's parent off while the player is far away.
            // Under an inactive parent Grid.Awake would not run. Neither Grid.Awake nor Tile.Awake looks up the
            // hierarchy (the parent property is set), so the grid wakes at the scene root and then goes back under the
            // base grid's parent, where it is switched on and off with the base grid.
            var home = grid.transform.parent;
            bool asleep = home != null && !home.gameObject.activeInHierarchy;
            grid.transform.SetParent(null, true);
            grid.gameObject.SetActive(true);
            if (!grid.gameObject.activeInHierarchy)
                throw new InvalidOperationException($"grid of '{def.Id}' did not wake at the scene root");
            grid.transform.SetParent(home, true);
            if (asleep)
                Core.Log.Msg($"property extension: grid of '{expansion}/{def.Id}' woke at the scene root; its parent '{home.name}' is inactive now and wakes with the base grid");
            var guid = new Il2CppSystem.Guid(grid._guid);
            var registered = Il2Cpp.GUIDManager.GetObject<Grid>(guid);
            if (registered == null || registered.Pointer != grid.Pointer)
                throw new InvalidOperationException($"grid of '{def.Id}' GUID registration readback failed");
            if (prop.Grids.Count != before + 1 || prop.Grids[prop.Grids.Count - 1]?.Pointer != grid.Pointer)
                throw new InvalidOperationException($"grid of '{def.Id}' is not in the grids of '{def.PropertyCode}'");
            foreach (var (_, tile) in lease.Tiles)
                if (grid.GetTile(new Coordinate(tile.x, tile.y))?.Pointer != tile.Pointer)
                    throw new InvalidOperationException($"tile {tile.x},{tile.y} of the grid of '{def.Id}' registration readback failed");
            Core.Log.Msg($"property extension: '{expansion}/{def.Id}' built grid {prop.Grids.Count - 1} of '{def.PropertyCode}' at {def.GridOrigin.Value} " +
                         $"with {lease.Tiles.Count} tiles, GUID {guid}");
        }

        // A dock whose permanent slot another dock already holds costs only that dock: the rooms, bounds and workers of
        // the extension stand without it, and the skipped part names the cause for the mod that asked for the state.
        // Every other dock failure (template, placement, GUIDs, a missing earlier dock) fails the state as before.
        private static void ApplyDock(string expansion, PropertyExtensionDefinition def, Property prop, PropertyDockDefinition dock, PropertyExtensionLease lease)
        {
            int count = prop.LoadingDocks?.Length ?? 0;
            DockIndexPolicy.BuildUnlessTaken(count, dock.Index,
                () => lease.Docks.Add(PropertyDocks.Apply(expansion, def.Id, prop, dock)),
                () =>
                {
                    var (where, holder) = DockSlotHolder.Describe(prop, dock.Index);
                    string reason = $"dock '{dock.Id}' needs slot {dock.Index} of '{def.PropertyCode}', which another dock already holds " +
                                    $"({count} dock(s) on the property); {where}" +
                                    (holder.Length > 0 ? $", which matches {holder}" : ", which matches no loaded mod by name");
                    SkippedParts.Record(new SkippedPart(expansion, def.Id, "dock", dock.Id, def.PropertyCode, reason, holder));
                    Core.Log.Warning($"property extension: '{expansion}/{def.Id}' stands without its loading dock: {reason}. " +
                                     "Report this to the author of the mod that added the other dock.");
                });
        }

        /// <summary>Clones one tile into <paramref name="grid"/> for the lease. True when its collider had to be switched on.</summary>
        private static bool AddTile(string expansion, string extension, Grid grid, Tile template, GridCoordinate coord, bool own, PropertyExtensionLease lease)
        {
            var key = new Coordinate(coord.X, coord.Y);
            var go = Object.Instantiate(template.gameObject, grid.transform);
            go.name = $"MapExpansions.{expansion}.{extension}.Tile.{coord.X}.{coord.Y}";
            CulledShadows.Restore(template, go, go.name);
            go.transform.localPosition = new Vector3(coord.X * Grid.TileSize, 0f, coord.Y * Grid.TileSize);
            var tile = go.GetComponent<Tile>();
            if (tile == null) { Object.Destroy(go); throw new InvalidOperationException("cloned tile has no Tile component"); }
            // The template's collider is in the property's OptimizedColliderGroup, which switches it off while the
            // player is more than 30 m away; a clone made then starts switched off, belongs to no group and would
            // never come on, so no placement ghost could find the tile.
            int woken = 0;
            foreach (var c in go.GetComponentsInChildren<Collider>(true))
                if (!c.enabled) { c.enabled = true; woken++; }
            lease.Tiles.Add((grid, tile));
            tile.InitializePropertyTile(coord.X, coord.Y, template.AvailableOffset, grid);
            tile.BuildableOccupants.Clear();
            tile.OccupantTiles.Clear();
            grid.RegisterTile(tile);
            // An own grid is still inactive; its Awake fills the lookup from the registered pairs.
            if (!own) grid._coordinateToTile[key] = tile;
            go.SetActive(true);
            if (!own && grid.GetTile(key)?.Pointer != tile.Pointer)
                throw new InvalidOperationException($"tile {coord.X},{coord.Y} registration readback failed");
            return woken > 0;
        }

        /// <summary>
        /// Whether a point lies along a wall or roof box: inside it on the two long axes, at any distance on the short
        /// one, which is where a mounted item stands off the face.
        /// </summary>
        internal static bool Along(Bounds bounds, Vector3 point)
        {
            const float Slack = .01f;
            var size = bounds.size;
            int normal = size.x <= size.y && size.x <= size.z ? 0 : size.y <= size.z ? 1 : 2;
            for (int axis = 0; axis < 3; axis++)
                if (axis != normal && (point[axis] < bounds.min[axis] - Slack || point[axis] > bounds.max[axis] + Slack)) return false;
            return true;
        }

        /// <summary>What a reshape of a lease to a definition with the same frame takes out, adds and changes.</summary>
        internal sealed class ReshapePlan
        {
            internal readonly List<Tile> LeavingTiles = new();
            internal readonly List<GridCoordinate> NewTiles = new();
            internal readonly List<Surface> LeavingSurfaces = new();
            internal readonly List<PropertySurfaceDefinition> NewSurfaces = new();
            /// <summary>Own surfaces that keep their id, kind and faces and only change their box: they keep their GUID.</summary>
            internal readonly List<(Surface surface, Bounds bounds)> ResizedSurfaces = new();
            internal readonly List<(Surface surface, string signature)> ResizedSignatures = new();

            internal static ReshapePlan Of(PropertyExtensionLease lease, PropertyExtensionDefinition def)
            {
                var plan = new ReshapePlan();
                // A fixture's cells are tiles of the extension even when Tiles does not list them, as in Apply.
                var wanted = new HashSet<(int, int)>(def.Tiles.Select(c => (c.X, c.Y)));
                foreach (var fixture in def.Fixtures) foreach (var c in fixture.Tiles) wanted.Add((c.X, c.Y));
                var have = new HashSet<(int, int)>();
                foreach (var (_, tile) in lease.Tiles)
                {
                    if (tile == null) continue;
                    have.Add((tile.x, tile.y));
                    if (!wanted.Contains((tile.x, tile.y))) plan.LeavingTiles.Add(tile);
                }
                var listed = new HashSet<(int, int)>();
                foreach (var c in def.Tiles.Concat(def.Fixtures.SelectMany(f => f.Tiles)))
                    if (listed.Add((c.X, c.Y)) && !have.Contains((c.X, c.Y))) plan.NewTiles.Add(c);

                var byId = def.Surfaces.GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                var kept = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (surface, ownObject) in lease.Surfaces)
                {
                    if (surface == null || !lease.SurfaceDefs.TryGetValue(surface.Pointer, out var known)) continue;
                    if (!byId.TryGetValue(known.id, out var next)) { plan.LeavingSurfaces.Add(surface); continue; }
                    string signature = Lifecycle.WorldStateSignatures.Of(next);
                    kept.Add(known.id);
                    if (signature == known.signature) continue;
                    // Only the box of an own surface changes in place; a change of kind or faces, or a copy's block, builds it anew.
                    bool sameKind = ownObject && string.IsNullOrEmpty(next.CopyId) && SameKindAndFaces(known.signature, signature);
                    if (sameKind) { plan.ResizedSurfaces.Add((surface, next.Bounds)); plan.ResizedSignatures.Add((surface, signature)); }
                    else { plan.LeavingSurfaces.Add(surface); plan.NewSurfaces.Add(next); }
                }
                foreach (var next in def.Surfaces)
                    if (!kept.Contains(next.Id) && plan.NewSurfaces.All(x => x.Id != next.Id)) plan.NewSurfaces.Add(next);
                return plan;
            }

            // Fields of WorldStateSignatures.Of(surface): id, copy, box, bounds, kind, faces.
            private static bool SameKindAndFaces(string a, string b)
            {
                var x = a.Split('\u001f');
                var y = b.Split('\u001f');
                return x.Length == y.Length && x.Length >= 5 && x[0] == y[0] && x[1] == y[1] && x[2] == y[2] &&
                       x.Skip(4).SequenceEqual(y.Skip(4));
            }
        }

        /// <summary>
        /// Changes a standing lease to a definition with the same frame: tiles and surfaces that leave go (they must be free,
        /// see <see cref="PropertyExtensionLease.CheckReshape"/>), new ones are built, and an own surface whose box changes
        /// keeps its object and GUID with a new collider box. Everything else, and everything standing on it, stays.
        /// </summary>
        internal static void Reshape(string expansion, PropertyExtensionLease lease, PropertyExtensionDefinition def)
        {
            if (Lifecycle.WorldStateSignatures.Frame(def) != lease.Frame)
                throw new InvalidOperationException($"property extension '{def.Id}' cannot be reshaped: its grid, bounds, docks or fixtures change");
            lease.CheckReshape(def);
            var plan = ReshapePlan.Of(lease, def);
            var prop = lease.Property;
            Grid grid = (object)lease.OwnGrid != null ? lease.OwnGrid
                : prop.Grids != null && def.GridIndex >= 0 && def.GridIndex < prop.Grids.Count ? prop.Grids[def.GridIndex] : null;

            // From here on the lease no longer matches its old definition. Should a step throw, a rollback then sees a
            // different signature and reshapes it back from what actually stands, instead of keeping a half-changed lease.
            lease.Signature = null;
            var removed = new List<(int x, int y)>();
            foreach (var tile in plan.LeavingTiles)
            {
                int i = lease.Tiles.FindIndex(t => t.tile != null && t.tile.Pointer == tile.Pointer);
                if (i < 0) continue;
                removed.Add((tile.x, tile.y));
                lease.RemoveTileAt(i);
            }
            if (grid != null && removed.Count > 0) HeatmapTiles.Set(prop, grid, removed, false);

            int added = 0, reused = 0;
            if (plan.NewTiles.Count > 0)
            {
                if (grid == null) throw new InvalidOperationException($"property '{def.PropertyCode}' has no grid {def.GridIndex}");
                Tile template = null;
                foreach (var t in grid.Tiles) if (t != null) { template = t; break; }
                if (template == null) throw new InvalidOperationException($"property '{def.PropertyCode}' grid {def.GridIndex} has no tile template");
                var fresh = new List<(int x, int y)>();
                foreach (var coord in plan.NewTiles)
                {
                    if (grid.GetTile(new Coordinate(coord.X, coord.Y)) != null) { reused++; continue; }
                    // The grid stands already, so its lookup takes the tile directly.
                    AddTile(expansion, def.Id, grid, template, coord, own: false, lease);
                    fresh.Add((coord.X, coord.Y));
                    added++;
                }
                grid.SetGridSize();
                HeatmapTiles.Set(prop, grid, fresh, true);
            }

            foreach (var surface in plan.LeavingSurfaces)
            {
                int i = lease.Surfaces.FindIndex(x => x.surface != null && x.surface.Pointer == surface.Pointer);
                if (i >= 0) lease.RemoveSurfaceAt(i);
            }
            for (int i = 0; i < plan.ResizedSurfaces.Count; i++)
            {
                var (surface, bounds) = plan.ResizedSurfaces[i];
                // The object stays where it is, with the items on it; only its box moves, in the object's own axes.
                var box = surface.GetComponent<BoxCollider>();
                box.center = surface.transform.InverseTransformPoint(bounds.center);
                var scale = surface.transform.lossyScale;
                box.size = new Vector3(bounds.size.x / scale.x, bounds.size.y / scale.y, bounds.size.z / scale.z);
                lease.SurfaceDefs[surface.Pointer] = (lease.SurfaceDefs[surface.Pointer].id, plan.ResizedSignatures[i].signature);
            }
            foreach (var surface in plan.NewSurfaces) AddSurface(expansion, def.Id, prop, surface, lease);
            Physics.SyncTransforms();
            lease.Signature = Lifecycle.WorldStateSignatures.Of(def);
            Core.Log.Msg($"property extension: '{expansion}/{def.Id}' reshaped in place: {removed.Count} tiles removed, {added} added, {reused} existing reused, " +
                         $"{plan.LeavingSurfaces.Count} surfaces removed, {plan.ResizedSurfaces.Count} resized, {plan.NewSurfaces.Count} added; everything on the kept tiles stays");
        }

        internal static PropertyExtensionLease Apply(string expansion, PropertyExtensionDefinition def)
        {
            Property prop = null;
            foreach (var candidate in Property.Properties)
                if (candidate != null && candidate.PropertyCode == def.PropertyCode) { prop = candidate; break; }
            if (prop == null) throw new InvalidOperationException($"property '{def.PropertyCode}' is not in the loaded scene");
            Grid grid = null;
            Tile template = null;
            // A fixture's cells are tiles of the extension even when Tiles does not list them.
            var tiles = new List<GridCoordinate>(def.Tiles);
            var listed = new HashSet<(int, int)>(tiles.Select(c => (c.X, c.Y)));
            foreach (var fixture in def.Fixtures)
                foreach (var c in fixture.Tiles)
                    if (listed.Add((c.X, c.Y))) tiles.Add(c);
            Grid baseGrid = null;
            if (tiles.Count > 0 || def.GridOrigin.HasValue)
            {
                if (prop.Grids == null || def.GridIndex < 0 || def.GridIndex >= prop.Grids.Count)
                    throw new InvalidOperationException($"property '{def.PropertyCode}' has no grid {def.GridIndex}");
                baseGrid = grid = prop.Grids[def.GridIndex];
                if (grid?.Tiles != null) foreach (var t in grid.Tiles) if (t != null) { template = t; break; }
                if (template == null || grid._coordinateToTile == null)
                    throw new InvalidOperationException($"property '{def.PropertyCode}' grid {def.GridIndex} has no initialized tile template");
            }
            var lease = new PropertyExtensionLease
            {
                Property = prop,
                ExpansionId = expansion,
                ExtensionId = def.Id,
                Signature = Lifecycle.WorldStateSignatures.Of(def),
                Frame = Lifecycle.WorldStateSignatures.Frame(def),
                CarrierCopies = Lifecycle.WorldStateSignatures.Carriers(def),
            };
            int reusedTiles = 0, wokenTiles = 0;
            try
            {
                if (def.GridOrigin.HasValue) grid = lease.OwnGrid = CreateGrid(expansion, def, prop, baseGrid);
                bool own = (object)lease.OwnGrid != null;
                foreach (var coord in tiles)
                {
                    // The grid or another extension already has this tile, and it stays when this extension goes.
                    if (grid.GetTile(new Coordinate(coord.X, coord.Y)) != null) { reusedTiles++; continue; }
                    if (AddTile(expansion, def.Id, grid, template, coord, own, lease)) wokenTiles++;
                }
                if (own) ActivateGrid(expansion, def, prop, grid, lease);
                grid?.SetGridSize();
                if (grid != null) HeatmapTiles.Set(prop, grid, lease.Tiles.Select(t => (t.tile.x, t.tile.y)).ToList(), true);
                foreach (var bounds in def.Bounds)
                {
                    var go = new GameObject($"MapExpansions.{expansion}.{def.Id}.Bounds");
                    go.transform.SetParent(prop.BoundingBox.transform, true);
                    go.transform.SetPositionAndRotation(bounds.center, Quaternion.identity);
                    go.transform.localScale = new Vector3(1f / go.transform.parent.lossyScale.x, 1f / go.transform.parent.lossyScale.y, 1f / go.transform.parent.lossyScale.z);
                    go.layer = LayerMask.NameToLayer("Invisible");
                    var box = go.AddComponent<BoxCollider>();
                    box.isTrigger = true;
                    box.size = bounds.size;
                    lease.Boxes.Add(box);
                }
                foreach (var fixture in def.Fixtures) PropertyFixtures.Register(expansion, def, fixture, prop, grid, lease.Fixtures);
                foreach (var surface in def.Surfaces) AddSurface(expansion, def.Id, prop, surface, lease);
                foreach (var dock in def.Docks) ApplyDock(expansion, def, prop, dock, lease);
                var boxes = prop.propertyBoundsColliders?.Where(x => x != null).ToList() ?? new List<BoxCollider>();
                boxes.AddRange(lease.Boxes);
                prop.propertyBoundsColliders = new Il2CppReferenceArray<BoxCollider>(boxes.ToArray());
                if (lease.Boxes.Count > 0) RefreshAudioZones(prop, null, $"'{expansion}/{def.Id}' added its bounds");
                Physics.SyncTransforms();
                foreach (var bounds in def.Bounds)
                    if (!prop.DoBoundsContainPoint(bounds.center)) throw new InvalidOperationException("property bounds readback failed");
                Core.Log.Msg($"property extension: '{expansion}/{def.Id}' on '{def.PropertyCode}': {lease.Tiles.Count} added tiles, {reusedTiles} existing tiles reused, {wokenTiles} tiles cloned from a distance-culled template and switched on, {lease.Boxes.Count} bounds, {lease.Docks.Count} docks, grid GUID {grid?.GUID}");
                return lease;
            }
            catch (Exception original)
            {
                try { lease.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException("property extension and cleanup failed", original, cleanup); }
                throw;
            }
        }
    }
}
