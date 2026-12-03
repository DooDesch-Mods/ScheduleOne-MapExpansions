using MapExpansions.Lifecycle;
using UnityEngine;

namespace MapExpansions.World
{
    /// <summary>
    /// Hole cells a world state opens in the main terrain, such as for a cellar under a building. Each lease remembers
    /// the cells it opened, so leaving the state closes exactly those and leaves holes the terrain had before.
    /// </summary>
    internal static class StateHoles
    {
        private static readonly List<Lease> Active = new();

        internal sealed class Lease : IDisposable
        {
            internal string Owner;
            internal BuiltExpansion Expansion;
            internal readonly List<(Terrain Terrain, string Name, List<int> Cells)> Opened = new();

            /// <summary>Closes the opened cells again, terrain by terrain.</summary>
            public void Dispose()
            {
                var errors = new List<string>();
                var mask = new TerrainOps.HoleMask(Expansion);
                for (int i = Opened.Count - 1; i >= 0; i--)
                {
                    var (terrain, name, cells) = Opened[i];
                    if (terrain == null)
                    {
                        // The terrain went with its scene; its cloned data, and with it the holes, went too.
                        Core.Log.Msg($"terrain holes: {Owner}: '{name}' is gone, its {cells.Count} cells went with it");
                        continue;
                    }
                    int closed = mask.CloseCells(terrain, cells, Owner);
                    if (closed != cells.Count) errors.Add($"'{name}' closed {closed} of {cells.Count} cells");
                    else Core.Log.Msg($"terrain holes: {Owner}: {closed} cells closed again on '{name}'");
                }
                try { mask.Apply(); }
                catch (Exception e) { errors.Add("writing the holes failed: " + e.Message); }
                Opened.Clear();
                Active.Remove(this);
                if (errors.Count > 0) throw new InvalidOperationException($"terrain holes: {Owner}: not every cell closed ({string.Join("; ", errors)})");
            }
        }

        /// <summary>Opens the cells of every main terrain the rule's name selects whose ground lies in the rule's area.</summary>
        internal static Lease Apply(BuiltExpansion b, SceneIndex index, ObjectRule rule, string owner)
        {
            if (index == null || rule.Area.size == Vector3.zero) throw new InvalidOperationException($"{owner}: cutting holes needs a scene index and an area");
            var part = index.Of(WorldSide.Main, b) ?? throw new InvalidOperationException($"{owner}: cutting holes has no main-world index");
            var area = rule.Area;
            var rect = Rect.MinMaxRect(area.min.x, area.min.z, area.max.x, area.max.z);
            var lease = new Lease { Owner = owner, Expansion = b };
            var mask = new TerrainOps.HoleMask(b);
            int matched = 0, total = 0;
            foreach (var t in part.Terrains)
            {
                if (t == null || t.terrainData == null) continue;
                if (!SceneIndex.Matches(t.transform, rule.Name ?? "", rule.Parent)) continue;
                var tp = t.transform.position;
                var ts = t.terrainData.size;
                if (!rect.Overlaps(Rect.MinMaxRect(tp.x, tp.z, tp.x + ts.x, tp.z + ts.z))) continue;
                matched++;
                var cells = new List<int>();
                // The cell's centre must lie in the area, and some ground over the cell inside its height band.
                mask.Cut(t, rect, (x, z, h) => rect.Contains(new Vector2(x, z)) && h >= area.min.y && h <= area.max.y, owner, opened: cells);
                var size = TerrainOps.HoleMask.CellSize(t);
                Core.Log.Msg($"terrain holes: {owner}: {cells.Count} cells of {size.x:0.###} x {size.y:0.###} m opened on '{t.name}' over x {rect.xMin:0.##}..{rect.xMax:0.##} z {rect.yMin:0.##}..{rect.yMax:0.##}");
                lease.Opened.Add((t, t.name, cells));
                total += cells.Count;
            }
            if (matched == 0) throw new InvalidOperationException($"{owner}: no main terrain named '{rule.Name}' lies under the area");
            if (total == 0) Core.Log.Warning($"terrain holes: {owner}: the area holds no ground; no cell was opened");
            mask.Apply();
            Active.Add(lease);
            return lease;
        }

        /// <summary>Before the world goes: closes every open lease, so cloned terrain data that outlives the scene stays whole.</summary>
        internal static void Reset()
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var lease = Active[i];
                try { lease.Dispose(); }
                catch (Exception e) { Core.Log.Warning(e.Message); }
            }
            Active.Clear();
        }
    }
}
