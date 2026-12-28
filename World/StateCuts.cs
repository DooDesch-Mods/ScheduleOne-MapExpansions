using MapExpansions.Connections;
using MapExpansions.Lifecycle;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MapExpansions.World
{
    /// <summary>Reversible cuts use independent selected geometry; shared original meshes are never changed.</summary>
    internal static class StateCuts
    {
        /// <summary>
        /// Cut renderers by original. States of different expansions may cut the same renderer (a room's walls opened by two
        /// extensions on two sides), so each cut is a layer built from the one below it, and only the top layer is drawn.
        /// The patch pieces of every layer stay drawn, since the layers above lack the triangles they stand in for. They are
        /// not cut by the layers above, so a cut that reaches a lower layer's patch piece fails: overlapping cuts of one
        /// renderer are not supported. When a layer goes, the layers above it are built again from the one below it.
        /// </summary>
        private static readonly Dictionary<IntPtr, Chain> Chains = new();
        private static readonly HashSet<IntPtr> CollidersInUse = new();
        /// <summary>Source colliders a cut switched off while they were on; replacements stand in for them.</summary>
        private static readonly HashSet<IntPtr> CutOff = new();

        /// <summary>Whether a state cut switched this collider off while it was on.</summary>
        internal static bool HoldsOff(IntPtr collider) => CutOff.Contains(collider);

        /// <summary>Whether a state cut switched this renderer off while it was on; a cut skips renderers that are off.</summary>
        internal static bool HoldsRendererOff(IntPtr renderer) => Chains.ContainsKey(renderer);

        private sealed class Chain
        {
            internal Renderer Original;
            internal bool OriginalEnabled;
            internal readonly List<Layer> Layers = new();
        }

        private sealed class Layer
        {
            /// <summary>
            /// The lease whose cut the layer draws. Null when that lease went but the layers above could not be built
            /// again: they still show its opening, so the layer stays for its patch pieces until it is the top.
            /// </summary>
            internal Lease Lease;
            internal BuiltExpansion Owner;
            internal OrientedBox[] Boxes;
            internal MeshRenderer Replacement;
            /// <summary>Takes the replacement out of the LOD group it joined, before it is destroyed.</summary>
            internal readonly List<Action> Undo = new();
            /// <summary>The meshes made for this layer: its copy of the mesh below and its patch pieces.</summary>
            internal readonly List<Object> Assets = new();
        }

        internal sealed class Lease : IDisposable
        {
            internal BuiltExpansion Owner;
            /// <summary>The rule's signature; the next state keeps the lease when it has a rule with the same one.</summary>
            internal string Signature;
            /// <summary>Originals whose chain holds a layer of this lease.</summary>
            internal readonly List<IntPtr> Renderers = new();
            internal readonly List<(Collider collider, bool enabled, Mesh mesh, bool convex)> Colliders = new();
            internal readonly List<GameObject> Objects = new();
            internal readonly List<Object> Assets = new();
            /// <summary>Takes the replacements out of the LOD groups they joined, before they are destroyed.</summary>
            internal readonly List<Action> Undo = new();

            /// <summary>Whether this lease switched off the renderer or collider with this pointer.</summary>
            internal bool Holds(IntPtr key) => Renderers.Contains(key) || Colliders.Any(c => c.collider != null && c.collider.Pointer == key);

            public void Dispose()
            {
                foreach (var undo in Undo)
                {
                    try { undo(); }
                    catch (Exception e) { Core.Log.Warning($"state cut: taking a replacement out of its LOD group failed: {e.Message}"); }
                }
                Undo.Clear();
                foreach (var go in Objects) if (go != null) { go.SetActive(false); Object.Destroy(go); }
                Objects.Clear();
                foreach (var key in Renderers) Unlayer(key, this);
                Renderers.Clear();
                foreach (var (c, enabled, mesh, convex) in Colliders)
                {
                    if (c == null) continue;
                    if (c.TryCast<MeshCollider>() is MeshCollider mc) { mc.sharedMesh = mesh; mc.convex = convex; }
                    c.enabled = enabled;
                    CollidersInUse.Remove(c.Pointer);
                    CutOff.Remove(c.Pointer);
                }
                Colliders.Clear();
                foreach (var asset in Assets)
                    if (asset != null) { Owner.Owned.Remove(asset); Object.Destroy(asset); }
                Assets.Clear();
                Physics.SyncTransforms();
            }
        }

        /// <param name="offColliders">Gets the source colliders the cut switched off; the caller takes them out of their groups once per transition.</param>
        /// <param name="mainNearby">The main world's cached boxes. Without them the cut tests every indexed part, which takes
        /// about a second per rule on the full map.</param>
        internal static Lease Apply(BuiltExpansion b, SceneIndex index, ObjectRule rule, HashSet<IntPtr> offColliders, SceneIndex.AreaSnapshot mainNearby = null)
        {
            if (index == null || rule.Area.size == Vector3.zero) throw new InvalidOperationException("state cut needs a scene index and area");
            var full = index.Of(WorldSide.Main, b);
            if (full == null) throw new InvalidOperationException("state cut has no main-world index");
            var lease = new Lease { Owner = b };
            int ownedBefore = b.Owned.Count, changed = 0, hidden = 0;
            // A renderer is cut once per state, so further areas of the same rule go into the same pass.
            var areas = new List<Bounds> { rule.Area };
            areas.AddRange(rule.Openings.Where(o => o.size != Vector3.zero));
            var part = mainNearby != null ? mainNearby.CutCandidates(areas) : full;
            int indexed = mainNearby?.Count ?? full.Renderers.Count + full.Colliders.Count;
            var boxes = areas.Select(a => new OrientedBox(a.center, Quaternion.identity, a.extents)).ToArray();
            // Visibility and runtime bounds are not scene geometry readiness. The independent cut tests the actual
            // selected mesh or local collider shape against the area, including inactive client scene objects.
            var selector = rule.Clone();
            selector.Area = default;
            // Where a cut's time goes, for the log line: the scan over the index, the copy of each mesh, its carving, its
            // LOD join and the colliders.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long copyMs = 0, carveMs = 0, lodMs = 0, collidersMs = 0;
            // Parts in the area whose mesh this machine cannot read; they count as handled, since nothing can change.
            int unreadRenderers = 0, unreadColliders = 0;
            int scanned = 0, matchedRenderers = 0, untouchedRenderers = 0, matchedColliders = 0, untouchedColliders = 0;
            var samples = new List<(Component Component, string Reason)>(8);
            void Sample(Component c, string reason)
            {
                // Only a bounded sample is needed when a named cut misses; do not dump the whole scene.
                if (samples.Count < 8) samples.Add((c, reason));
            }
            try
            {
                foreach (var r in rule.Effect == ObjectEffect.Cut ? part.Renderers : Enumerable.Empty<Renderer>())
                {
                    scanned++;
                    if (r == null || !SceneIndex.MatchesSelfOrAncestor(r.transform, selector, default)) continue;
                    matchedRenderers++;
                    var mr = r.TryCast<MeshRenderer>();
                    // A renderer another cut already replaced is cut again from the replacement on top, so both openings show.
                    Chains.TryGetValue(r.Pointer, out var chain);
                    if (chain == null)
                    {
                        // A switched-off renderer draws nothing, often a collision helper with a default material.
                        // Its replacement would show up as a plain wall in front of the real one.
                        if (!r.enabled) { hidden++; Sample(r, "renderer disabled"); continue; }
                        if (mr == null) throw new InvalidOperationException($"state cut renderer '{r.name}' is not a MeshRenderer");
                        // Nothing is drawn without a graphics device, so the renderer stays; every client cuts its own.
                        var filter = r.GetComponent<MeshFilter>();
                        if (filter != null && MeshCarver.OnlyOnMissingGpu(filter.sharedMesh))
                        {
                            if (areas.Any(a => a.Intersects(r.bounds))) { changed++; unreadRenderers++; }
                            continue;
                        }
                    }
                    else if (chain.Layers.Any(l => l.Lease == lease))
                        throw new InvalidOperationException($"state cut '{rule.Key}' reaches '{MeshCarver.Path(r.transform)}' twice");
                    var source = chain == null ? mr! : chain.Layers[^1].Replacement;
                    long at = clock.ElapsedMilliseconds;
                    int layerOwned = b.Owned.Count;
                    var mesh = b.Own(MeshCarver.BuildForward(source, $"MapExpansions.{b.Id}.{r.name}.StateCut"));
                    if (mesh == null) throw new InvalidOperationException($"state cut renderer '{r.name}' has no selected mesh");
                    var replacement = IndependentCopies.Renderer(source, b.Root.transform, mesh, "MapExpansions state cut " + r.name);
                    replacement.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
                    replacement.transform.localScale = source.transform.lossyScale;
                    replacement.enabled = true;
                    var layer = new Layer { Lease = lease, Owner = b, Boxes = boxes, Replacement = replacement };
                    MeshCarver.Outcome outcome;
                    int triangles;
                    copyMs += clock.ElapsedMilliseconds - at;
                    at = clock.ElapsedMilliseconds;
                    try { outcome = MeshCarver.CarveRenderer(replacement, boxes, index, b, out triangles, replacement.transform); }
                    catch { Object.Destroy(replacement.gameObject); throw; }
                    carveMs += clock.ElapsedMilliseconds - at;
                    if (outcome != MeshCarver.Outcome.Carved)
                    {
                        replacement.gameObject.SetActive(false);
                        Object.Destroy(replacement.gameObject);
                        if (outcome == MeshCarver.Outcome.Failed) throw new InvalidOperationException($"state cut renderer '{r.name}' failed; see carver cause above");
                        untouchedRenderers++;
                        Sample(r, "renderer has no triangle in cut");
                        // A layer this expansion left after a failed rebuild still shows its opening in the layers above,
                        // so the top has nothing to cut there. The new lease takes that layer over; its removal then
                        // builds the layers above again, which closes the opening.
                        var left = chain?.Layers.FirstOrDefault(l => l.Lease == null && l.Owner == b &&
                                                                     l.Boxes.Any(o => boxes.Any(n => o.WorldBounds.Intersects(n.WorldBounds))));
                        if (left != null)
                        {
                            left.Lease = lease;
                            left.Boxes = boxes;
                            lease.Renderers.Add(r.Pointer);
                            lease.Assets.AddRange(left.Assets);
                            changed++;
                            Core.Log.Warning($"state cut: '{b.Id}' '{r.name}' takes over the opening it left under '{chain.Layers[^1].Owner.Id}'s cut; " +
                                             "where its new area is smaller, the old opening shows until the layers above are built again");
                        }
                        continue;
                    }
                    if (chain != null)
                    {
                        // Lower layers' patch pieces stay drawn under this layer and are not cut again, so a part of
                        // them inside this cut would stand in its opening.
                        var reached = ReachedPatch(chain.Layers.Select(l => l.Replacement), boxes);
                        if (reached != null)
                        {
                            replacement.gameObject.SetActive(false);
                            Object.Destroy(replacement.gameObject);
                            throw new InvalidOperationException($"state cut '{rule.Key}' reaches the patch {reached} of a cut below it on '{MeshCarver.Path(r.transform)}'; " +
                                                                "overlapping cuts of one renderer are not supported");
                        }
                    }
                    layer.Assets.AddRange(b.Owned.Skip(layerOwned));
                    // The copy and its patch stand in for the original, so they are drawn only at the original's LOD
                    // distances; a far-distance proxy box would otherwise cover the building from close up.
                    var original = mr ?? source;
                    long lodAt = clock.ElapsedMilliseconds;
                    int levels = MeshPatch.JoinLod(original, replacement, b, layer.Undo);
                    foreach (var piece in replacement.GetComponentsInChildren<MeshRenderer>(true))
                        if (piece.Pointer != replacement.Pointer) MeshPatch.JoinLod(original, piece, b, layer.Undo);
                    lodMs += clock.ElapsedMilliseconds - lodAt;
                    if (chain == null) Chains[r.Pointer] = chain = new Chain { Original = r, OriginalEnabled = r.enabled };
                    source.enabled = false;
                    chain.Layers.Add(layer);
                    lease.Renderers.Add(r.Pointer);
                    changed++;
                    Core.Log.Msg($"state cut: '{b.Id}' '{r.name}' cut {triangles} triangles on independent geometry, original retained" +
                                 (chain.Layers.Count > 1 ? $", layer {chain.Layers.Count} over '{chain.Layers[^2].Owner.Id}'s cut" : "") +
                                 (levels > 0 ? $", drawn in {levels} LOD levels of its group" : ", no LOD group"));
                }
                long renderersMs = clock.ElapsedMilliseconds;
                foreach (var c in part.Colliders)
                {
                    scanned++;
                    if (c == null || c.isTrigger || !SceneIndex.MatchesSelfOrAncestor(c.transform, selector, default)) continue;
                    matchedColliders++;
                    if (CollidersInUse.Contains(c.Pointer)) throw new InvalidOperationException($"another active state already cuts collider '{MeshCarver.Path(c.transform)}'");
                    if (c.TryCast<BoxCollider>() is BoxCollider box)
                    {
                        // A box minus one box stays a set of boxes; minus two overlapping ones it would need a second pass.
                        var touched = areas.Where(a => Overlap(box, a, out _, out _)).ToList();
                        if (touched.Count > 1)
                            throw new InvalidOperationException($"state cut box '{MeshCarver.Path(box.transform)}' lies in {touched.Count} areas of '{rule.Key}'; a box collider can be cut by one area");
                        if (touched.Count == 1 && SubtractBox(box, touched[0], lease)) changed++;
                        else { untouchedColliders++; Sample(c, "box outside cut"); }
                    }
                    else if (c.TryCast<MeshCollider>() is MeshCollider mc)
                    {
                        if (mc.sharedMesh == null) { untouchedColliders++; Sample(c, "mesh collider has no mesh"); continue; }
                        if (mc.attachedRigidbody != null && !mc.attachedRigidbody.isKinematic)
                            throw new InvalidOperationException($"state cut collider '{c.name}' is attached to a moving body");
                        if (MeshCarver.OnlyOnMissingGpu(mc.sharedMesh))
                        {
                            var bounds = SceneIndex.ColliderBounds(mc);
                            if (!areas.Any(a => a.Intersects(bounds))) continue;
                            Core.Log.Warning($"state cut: '{b.Id}' '{MeshCarver.Path(mc.transform)}' stays solid on this machine; " +
                                             "its mesh cannot be read without a graphics device");
                            changed++;
                            unreadColliders++;
                            continue;
                        }
                        var go = IndependentFrame(b, mc.transform, "MapExpansions state cut collider");
                        lease.Objects.Add(go);
                        var replacement = go.AddComponent<MeshCollider>();
                        replacement.sharedMesh = mc.sharedMesh;
                        replacement.convex = mc.convex;
                        replacement.sharedMaterial = mc.sharedMaterial;
                        replacement.contactOffset = mc.contactOffset;
                        var outcome = MeshCarver.CarveCollider(replacement, boxes, b, out _);
                        if (outcome == MeshCarver.Outcome.Failed) throw new InvalidOperationException($"state cut collider '{c.name}' failed; see carver cause above");
                        if (outcome == MeshCarver.Outcome.Untouched)
                        { go.SetActive(false); Object.Destroy(go); untouchedColliders++; Sample(c, "mesh collider outside cut"); continue; }
                        lease.Colliders.Add((c, c.enabled, mc.sharedMesh, mc.convex));
                        CollidersInUse.Add(c.Pointer);
                        if (c.enabled) CutOff.Add(c.Pointer);
                        c.enabled = false;
                        changed++;
                    }
                    else throw new InvalidOperationException($"state cut collider '{c.name}' is neither box nor mesh");
                }
                collidersMs = clock.ElapsedMilliseconds - renderersMs;
                if (changed == 0)
                {
                    // A no-op remains a hard failure. Distinguish missing selector/area candidates from disabled
                    // graphics and nonintersecting mesh data so the next report can identify the bad source safely.
                    string outside = "";
                    if (mainNearby != null && matchedRenderers + matchedColliders == 0)
                    {
                        // A named source may have moved out of the cached/actual area, or disappeared altogether.
                        // Only on a rejected cut, check the full index; this scan never mutates geometry.
                        int nameMatches = 0;
                        if (rule.Effect == ObjectEffect.Cut)
                            foreach (var r in full.Renderers)
                                if (r != null && SceneIndex.MatchesSelfOrAncestor(r.transform, selector, default))
                                { nameMatches++; Sample(r, $"outside candidates, enabled {r.enabled}, bounds {r.bounds}"); }
                        foreach (var c in full.Colliders)
                            if (c != null && !c.isTrigger && SceneIndex.MatchesSelfOrAncestor(c.transform, selector, default))
                            { nameMatches++; Sample(c, $"outside candidates, enabled {c.enabled}, bounds {SceneIndex.ColliderBounds(c)}"); }
                        outside = $"full-index selector matches {nameMatches}; ";
                    }
                    string evidence = samples.Count == 0 ? "none" : string.Join("; ", samples.Select(s =>
                        s.Component == null ? $"gone ({s.Reason})" : $"{MeshCarver.Path(s.Component.transform)} ({s.Reason})"));
                    throw new InvalidOperationException($"state cut '{rule.Key}' changed no geometry in its area " +
                        $"(scanned {scanned} of {indexed}; renderers matched {matchedRenderers}, disabled {hidden}, untouched {untouchedRenderers}; " +
                        $"colliders matched {matchedColliders}, untouched {untouchedColliders}; " +
                        $"selector '{rule.Name}' parent '{rule.Parent}', area {rule.Area.min}..{rule.Area.max}; " +
                        $"{outside}samples: {evidence})");
                }
                lease.Assets.AddRange(b.Owned.Skip(ownedBefore));
                foreach (var (source, _, _, _) in lease.Colliders) offColliders.Add(source.Pointer);
                long syncAt = clock.ElapsedMilliseconds;
                Physics.SyncTransforms();
                long syncMs = clock.ElapsedMilliseconds - syncAt;
                long scanMs = renderersMs - copyMs - carveMs - lodMs;
                if (unreadRenderers + unreadColliders > 0)
                    Core.Log.Msg($"state cut: '{b.Id}' '{rule.Key}' left {unreadRenderers} renderers and {unreadColliders} colliders as they are (no graphics device)");
                Core.Log.Msg($"state cut: '{b.Id}' '{rule.Key}' applied {changed} geometry changes from selected source data; visibility-independent replacements active, {hidden} switched-off renderers stay off " +
                             $"({clock.ElapsedMilliseconds} ms: scan of {scanned} of {indexed} parts {scanMs},copy {copyMs}, carve {carveMs}, lod {lodMs}, colliders {collidersMs}, sync {syncMs})");
                return lease;
            }
            catch (Exception original)
            {
                lease.Assets.AddRange(b.Owned.Skip(ownedBefore));
                try { lease.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException("state cut and cleanup failed", original, cleanup); }
                throw;
            }
        }

        private static GameObject IndependentFrame(BuiltExpansion owner, Transform source, string name)
        {
            var go = new GameObject(name) { layer = source.gameObject.layer };
            go.transform.SetParent(owner.Root.transform, false);
            go.transform.SetPositionAndRotation(source.position, source.rotation);
            go.transform.localScale = source.lossyScale;
            return go;
        }

        // The part of the box inside the area, in the box frame.
        private static bool Overlap(BoxCollider source, Bounds area, out Vector3 lo, out Vector3 hi)
        {
            var t = source.transform;
            var local = new Bounds(t.InverseTransformPoint(area.min), Vector3.zero);
            for (int i = 0; i < 8; i++) local.Encapsulate(t.InverseTransformPoint(new Vector3(
                (i & 1) == 0 ? area.min.x : area.max.x, (i & 2) == 0 ? area.min.y : area.max.y, (i & 4) == 0 ? area.min.z : area.max.z)));
            lo = Vector3.Max(source.center - source.size * 0.5f, local.min);
            hi = Vector3.Min(source.center + source.size * 0.5f, local.max);
            // The area's corners in the box frame enclose the area for any rotation, so a box outside them is outside the
            // area. Such a box stays untouched, whatever its rotation; a selector by name also reaches boxes far away.
            return hi.x - lo.x > 0.0001f && hi.y - lo.y > 0.0001f && hi.z - lo.z > 0.0001f;
        }

        private static bool SubtractBox(BoxCollider source, Bounds area, Lease lease)
        {
            var t = source.transform;
            var min = source.center - source.size * 0.5f;
            var max = source.center + source.size * 0.5f;
            if (!Overlap(source, area, out var lo, out var hi)) return false;
            // An axis-aligned cut remains rectangular in the box frame only for cardinal rotations.
            foreach (var axis in new[] { t.right, t.up, t.forward })
                if (Mathf.Max(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)) < 0.9999f)
                    throw new InvalidOperationException($"state cut box '{MeshCarver.Path(t)}' is not cardinally rotated and lies in the cut area");
            lease.Colliders.Add((source, source.enabled, null, false));
            CollidersInUse.Add(source.Pointer);
            if (source.enabled) CutOff.Add(source.Pointer);
            void Slab(Vector3 a, Vector3 z)
            {
                var size = z - a;
                if (size.x <= 0.0001f || size.y <= 0.0001f || size.z <= 0.0001f) return;
                var go = IndependentFrame(lease.Owner, t, "MapExpansions state cut slab");
                lease.Objects.Add(go);
                var slab = go.AddComponent<BoxCollider>();
                slab.center = (a + z) * 0.5f;
                slab.size = size;
                slab.sharedMaterial = source.sharedMaterial;
                slab.contactOffset = source.contactOffset;
            }
            foreach (var slab in BoxDifference.Subtract(
                new(min.x, min.y, min.z, max.x, max.y, max.z),
                new(lo.x, lo.y, lo.z, hi.x, hi.y, hi.z)))
                Slab(new Vector3(slab.MinX, slab.MinY, slab.MinZ), new Vector3(slab.MaxX, slab.MaxY, slab.MaxZ));
            source.enabled = false;
            return true;
        }

        // Removes the lease's layer from the original's chain. The layers above it were built from it and lack the triangles
        // it cut, so they are built again from the layer below it: the removed opening closes and theirs stay. The top
        // layer is drawn, the original once no layer is left.
        private static void Unlayer(IntPtr key, Lease lease)
        {
            if (!Chains.TryGetValue(key, out var chain))
            {
                Core.Log.Warning($"state cut: '{lease.Owner.Id}' undoes a cut whose renderer has no chain; nothing to restore");
                return;
            }
            int i = chain.Layers.FindIndex(l => l.Lease == lease);
            if (i < 0)
            {
                Core.Log.Warning($"state cut: '{lease.Owner.Id}' undoes a cut of '{chain.Original?.name}' it holds no layer of; nothing to restore");
                return;
            }
            var layer = chain.Layers[i];
            bool top = i == chain.Layers.Count - 1;
            // A layer left below for a gone lease's opening shows that opening in every layer above it. Building again
            // from below the lowest such layer closes it too.
            int left = chain.Layers.FindIndex(l => l.Lease == null);
            if (left >= i) left = -1;
            if (!top || left >= 0)
            {
                bool rebuilt = left >= 0 && Rebuild(chain, layer, left);
                if (!rebuilt && left >= 0)
                    Core.Log.Warning($"state cut: the opening '{chain.Layers[left].Owner.Id}' left in '{chain.Original?.name}' stays; building the layers above it again failed" +
                                     (top ? "" : $"; only the layers above '{lease.Owner.Id}'s cut are built again"));
                if (!rebuilt && !top && !Rebuild(chain, layer, i))
                {
                    // The layers above still show this opening. The layer stays without its lease, so its patch pieces keep
                    // the opening's edge whole, and goes once it is the top or a later rebuild starts below it.
                    layer.Lease = null;
                    lease.Assets.RemoveAll(a => layer.Assets.Contains(a));
                    Core.Log.Error($"state cut: '{lease.Owner.Id}' undoes its cut of '{chain.Original?.name}' under '{chain.Layers[^1].Owner.Id}'s cut, " +
                                   "which could not be built again; the opening stays until every layer above it is gone or a later rebuild below it succeeds");
                    return;
                }
            }
            // The removed layer's meshes go with its lease.
            Discard(layer.Owner, layer.Replacement, layer.Undo, null);
            chain.Layers.Remove(layer);
            Expose(key, chain);
        }

        // Draws the chain's top layer, after layers that stayed only for the layers above them went; the original once no
        // layer is left.
        private static void Expose(IntPtr key, Chain chain)
        {
            while (chain.Layers.Count > 0 && chain.Layers[^1].Lease == null)
            {
                var ghost = chain.Layers[^1];
                chain.Layers.RemoveAt(chain.Layers.Count - 1);
                Discard(ghost.Owner, ghost.Replacement, ghost.Undo, ghost.Assets);
                Core.Log.Msg($"state cut: the opening '{ghost.Owner.Id}' left in '{chain.Original?.name}' closed with the layers above it");
            }
            for (int k = 0; k < chain.Layers.Count; k++)
                if (chain.Layers[k].Replacement != null) chain.Layers[k].Replacement.enabled = k == chain.Layers.Count - 1;
            if (chain.Layers.Count > 0) return;
            if (chain.Original != null) chain.Original.enabled = chain.OriginalEnabled;
            Chains.Remove(key);
        }

        /// <summary>A layer built again on a new source, before it takes the old one's place.</summary>
        private sealed class Rebuilt
        {
            internal Layer Layer;
            internal MeshRenderer Replacement;
            internal int Triangles;
            internal readonly List<Action> Undo = new();
            internal readonly List<Object> Assets = new();
        }

        // Builds the live layers from index start up again, each from the one below it, starting at the source of the layer
        // at start and leaving out the removed one. Layers kept only for a gone lease's opening are dropped from start up,
        // so their openings close too. Either every layer is replaced or none is.
        private static bool Rebuild(Chain chain, Layer removedLayer, int start)
        {
            var original = chain.Original != null ? chain.Original.TryCast<MeshRenderer>() : null;
            if (original == null)
            {
                Core.Log.Error($"state cut: the renderer under the cuts is gone; the layers above layer {start + 1} cannot be built again");
                return false;
            }
            var below = start == 0 ? original : chain.Layers[start - 1].Replacement;
            // Every replacement under the layer being built, whose patch pieces stay drawn under it.
            var lowers = chain.Layers.Take(start).Select(l => l.Replacement).ToList();
            var fresh = new List<Rebuilt>();
            var ghosts = new List<Layer>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int k = start; k < chain.Layers.Count; k++)
                {
                    var layer = chain.Layers[k];
                    if (layer == removedLayer) continue;
                    if (layer.Lease == null) { ghosts.Add(layer); continue; }
                    var made = new Rebuilt { Layer = layer };
                    fresh.Add(made);
                    Recut(original, below, made, lowers);
                    below = made.Replacement;
                    lowers.Add(made.Replacement);
                }
            }
            catch (Exception e)
            {
                foreach (var made in fresh) Discard(made.Layer.Owner, made.Replacement, made.Undo, made.Assets);
                Core.Log.Error($"state cut: building the cuts over '{original.name}' again from layer {start + 1} failed: {e}");
                return false;
            }
            foreach (var ghost in ghosts)
            {
                chain.Layers.Remove(ghost);
                Discard(ghost.Owner, ghost.Replacement, ghost.Undo, ghost.Assets);
            }
            foreach (var made in fresh)
            {
                var layer = made.Layer;
                layer.Lease.Assets.RemoveAll(a => layer.Assets.Contains(a));
                Discard(layer.Owner, layer.Replacement, layer.Undo, layer.Assets);
                layer.Replacement = made.Replacement;
                layer.Undo.AddRange(made.Undo);
                layer.Assets.AddRange(made.Assets);
                layer.Lease.Assets.AddRange(made.Assets);
                Core.Log.Msg($"state cut: '{layer.Owner.Id}' '{original.name}' built again on the layer below after a cut under it went, {made.Triangles} triangles cut");
            }
            Core.Log.Msg($"state cut: '{original.name}' rebuilt {fresh.Count} layers, dropped {ghosts.Count} left openings in {clock.ElapsedMilliseconds} ms");
            return true;
        }

        // Builds one layer's cut again on a new source. The meshes it makes go into made.Assets even when it throws.
        private static void Recut(MeshRenderer original, MeshRenderer below, Rebuilt made, List<MeshRenderer> lowers)
        {
            var b = made.Layer.Owner;
            if (b.Root == null) throw new InvalidOperationException($"'{b.Id}' has no root for the layer");
            // A layer under it built again can have new patch pieces: triangles the removed layer cut are cut by it now.
            var reached = ReachedPatch(lowers, made.Layer.Boxes);
            if (reached != null)
                throw new InvalidOperationException($"'{b.Id}'s cut reaches the patch {reached} of a cut below it; overlapping cuts of one renderer are not supported");
            int ownedBefore = b.Owned.Count;
            try
            {
                var mesh = b.Own(MeshCarver.BuildForward(below, $"MapExpansions.{b.Id}.{original.name}.StateCut"));
                if (mesh == null) throw new InvalidOperationException($"the layer under '{b.Id}'s cut has no selected mesh");
                var replacement = made.Replacement = IndependentCopies.Renderer(below, b.Root.transform, mesh, "MapExpansions state cut " + original.name);
                replacement.transform.SetPositionAndRotation(below.transform.position, below.transform.rotation);
                replacement.transform.localScale = below.transform.lossyScale;
                replacement.enabled = true;
                var outcome = MeshCarver.CarveRenderer(replacement, made.Layer.Boxes, null, b, out made.Triangles, replacement.transform, new HashSet<IntPtr> { mesh.Pointer });
                if (outcome != MeshCarver.Outcome.Carved)
                    throw new InvalidOperationException($"'{b.Id}'s cut " + (outcome == MeshCarver.Outcome.Failed ? "failed; see carver cause above" : "reaches nothing of the layer below"));
                MeshPatch.JoinLod(original, replacement, b, made.Undo);
                foreach (var piece in replacement.GetComponentsInChildren<MeshRenderer>(true))
                    if (piece.Pointer != replacement.Pointer) MeshPatch.JoinLod(original, piece, b, made.Undo);
            }
            finally { made.Assets.AddRange(b.Owned.Skip(ownedBefore)); }
        }

        /// <summary>How far a patch triangle may reach into a cut box: its clipped edge lies on the box face.</summary>
        private const float PatchTouch = 0.01f;

        /// <summary>
        /// The first patch piece under <paramref name="lowers"/> with a triangle inside one of the boxes, or null. Patch
        /// pieces of a layer stay drawn under the layers above it and are not cut again, so such a triangle would stand in
        /// the upper cut's opening.
        /// </summary>
        private static string ReachedPatch(IEnumerable<MeshRenderer> lowers, OrientedBox[] boxes)
        {
            var inner = boxes.Select(x => new OrientedBox(x.Center, x.Rotation, Vector3.Max(Vector3.zero, x.Half - Vector3.one * PatchTouch))).ToArray();
            foreach (var lower in lowers)
            {
                if (lower == null) continue;
                foreach (var piece in lower.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (piece == null || piece.gameObject.Pointer == lower.gameObject.Pointer) continue;
                    var mesh = piece.sharedMesh;
                    var shown = piece.GetComponent<Renderer>();
                    if (mesh == null || shown == null) continue;
                    var bounds = shown.bounds;
                    if (!inner.Any(x => x.Intersects(bounds))) continue;
                    // Patch meshes are built on the CPU and stay readable; one that is not counts as reaching by its bounds.
                    if (!mesh.isReadable) return $"'{MeshCarver.Path(piece.transform)}' (unreadable, by its bounds)";
                    var vertices = mesh.vertices;
                    var triangles = mesh.triangles;
                    var toWorld = piece.transform.localToWorldMatrix;
                    for (int t = 0; t + 2 < triangles.Length; t += 3)
                    {
                        if (MeshCarver.Hits(toWorld.MultiplyPoint3x4(vertices[triangles[t]]), toWorld.MultiplyPoint3x4(vertices[triangles[t + 1]]),
                                            toWorld.MultiplyPoint3x4(vertices[triangles[t + 2]]), inner))
                            return $"'{MeshCarver.Path(piece.transform)}'";
                    }
                }
            }
            return null;
        }

        // Takes a replacement out of its LOD groups and destroys it, with its patch pieces; and the given meshes.
        private static void Discard(BuiltExpansion owner, MeshRenderer replacement, List<Action> undo, List<Object> assets)
        {
            foreach (var step in undo)
            {
                try { step(); }
                catch (Exception e) { Core.Log.Warning($"state cut: taking a replacement out of its LOD group failed: {e.Message}"); }
            }
            undo.Clear();
            if (replacement != null) { replacement.gameObject.SetActive(false); Object.Destroy(replacement.gameObject); }
            if (assets == null) return;
            foreach (var asset in assets)
                if (asset != null) { owner.Owned.Remove(asset); Object.Destroy(asset); }
            assets.Clear();
        }

        internal static void Reset() { Chains.Clear(); CollidersInUse.Clear(); CutOff.Clear(); }
    }
}
