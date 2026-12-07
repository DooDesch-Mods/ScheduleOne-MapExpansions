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

            /// <summary>
            /// Closes the opened cells again, terrain by terrain. A terrain whose write failed stays in the lease, which
            /// stays active, so a repeated removal or the reset at teardown closes its cells.
            /// </summary>
            public void Dispose()
            {
                var errors = new List<string>();
                var mask = new TerrainOps.HoleMask(Expansion);
                var closedOn = new int[Opened.Count];
                for (int i = Opened.Count - 1; i >= 0; i--)
                {
                    var (terrain, name, cells) = Opened[i];
                    if (terrain == null)
                    {
                        // The terrain went with its scene; its cloned data, and with it the holes, went too.
                        Core.Log.Msg($"terrain holes: {Owner}: '{name}' is gone, its {cells.Count} cells went with it");
                        continue;
                    }
                    int closed = closedOn[i] = mask.CloseCells(terrain, cells, Owner);
                    if (closed != cells.Count) errors.Add($"'{name}' closed {closed} of {cells.Count} cells");
                }
                mask.Apply();
                var unwritten = new List<(Terrain Terrain, string Name, List<int> Cells)>();
                for (int i = 0; i < Opened.Count; i++)
                {
                    var (terrain, name, cells) = Opened[i];
                    if (terrain == null || closedOn[i] == 0) continue;
                    if (mask.Written(terrain)) Core.Log.Msg($"terrain holes: {Owner}: {closedOn[i]} cells closed again on '{name}'");
                    else
                    {
                        unwritten.Add(Opened[i]);
                        errors.Add($"writing the {closedOn[i]} closed cells of '{name}' failed; they stay open until the removal is repeated");
                    }
                }
                Opened.Clear();
                Opened.AddRange(unwritten);
                if (unwritten.Count == 0) Active.Remove(this);
                if (errors.Count > 0) throw new InvalidOperationException($"terrain holes: {Owner}: not every cell closed ({string.Join("; ", errors)})");
            }
        }

        /// <summary>
        /// Opens the cells of every main terrain the rule's name selects whose ground lies in the rule's area. The lease
        /// goes into <paramref name="into"/> before its write is checked, so the state's removal closes what stays open
        /// when the write fails and closing the written cells fails too.
        /// </summary>
        internal static Lease Apply(BuiltExpansion b, SceneIndex index, ObjectRule rule, string owner, List<Lease> into)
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
            into.Add(lease);
            var failed = lease.Opened.Where(o => o.Cells.Count > 0 && !mask.Written(o.Terrain)).Select(o => o.Name).ToList();
            if (failed.Count == 0) return lease;
            // The unwritten terrains' cells never opened.
            lease.Opened.RemoveAll(o => o.Cells.Count > 0 && !mask.Written(o.Terrain));
            string names = string.Join(", ", failed.Select(n => $"'{n}'"));
            if (Il2CppFishNet.InstanceFinder.IsClient && !Il2CppFishNet.InstanceFinder.IsServer)
            {
                // The host decides the world state; a client that rolled back would not acknowledge it and be kicked.
                Core.Log.Error($"terrain holes: {owner}: writing the holes of {names} failed on this client; the state stands without them until the next transition");
                return lease;
            }
            // The state would stand without its opening. The cells of the terrains that were written close again, and
            // the transition fails, so the state rolls back. Cells that do not close stay in the lease, which the state's
            // removal disposes again.
            try { lease.Dispose(); }
            catch (Exception e) { Core.Log.Error($"terrain holes: {owner}: closing the written cells after the failed write failed; the state's removal tries again: {e}"); }
            throw new InvalidOperationException($"{owner}: writing the terrain holes of {names} failed");
        }

        /// <summary>Before the world goes: closes every open lease, so cloned terrain data that outlives the scene stays whole.</summary>
        internal static void Reset()
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var lease = Active[i];
                try { lease.Dispose(); }
                catch (Exception e) { Core.Log.Error($"terrain holes: closing the cells of {lease.Owner} before the world goes failed; the cloned terrain keeps them open: {e}"); }
            }
            Active.Clear();
        }
    }
}
