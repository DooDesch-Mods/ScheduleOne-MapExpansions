using MapExpansions.Lifecycle;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MapExpansions.World
{
    /// <summary>
    /// The renderers, colliders and terrains of the main world and of each placed expansion, collected once per
    /// build. Inactive objects are included, so a rule still holds when the game switches an object on later.
    /// </summary>
    internal sealed class SceneIndex
    {
        public sealed class Part
        {
            public readonly List<Transform> Transforms = new();
            public readonly List<Renderer> Renderers = new();
            public readonly List<Collider> Colliders = new();
            public readonly List<Terrain> Terrains = new();
            public readonly List<Light> Lights = new();
        }

        /// <summary>
        /// Where each renderer, collider and light of one part stood when it was first read, as plain boxes. A rule with
        /// an area asks only the objects whose box then lay within <see cref="Margin"/> of the area for their live bounds,
        /// so a state change does not read the bounds of the whole map again. An object without bounds then (inactive) is
        /// always asked. An object below a non-kinematic rigidbody (bins, carts) can be pushed anywhere, so its box follows
        /// its body: each state change reads the body positions once and moves the boxes of the bodies that moved. Any
        /// other object that moved further than the margin since then is not found by its new place.
        /// </summary>
        public sealed class AreaSnapshot
        {
            private const float Margin = 2f;

            private struct Box
            {
                public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
                public bool Known;

                public static Box Of(Bounds b)
                {
                    Vector3 c = b.center, e = b.extents;
                    return new Box
                    {
                        MinX = c.x - e.x, MinY = c.y - e.y, MinZ = c.z - e.z,
                        MaxX = c.x + e.x, MaxY = c.y + e.y, MaxZ = c.z + e.z,
                        Known = e.x != 0f || e.y != 0f || e.z != 0f
                    };
                }

                public static Box At(Vector3 p) => new Box { MinX = p.x, MinY = p.y, MinZ = p.z, MaxX = p.x, MaxY = p.y, MaxZ = p.z, Known = true };

                /// <summary>A cube of half size <paramref name="r"/> around <paramref name="p"/>.</summary>
                public static Box Around(Vector3 p, float r) => new Box { MinX = p.x - r, MinY = p.y - r, MinZ = p.z - r, MaxX = p.x + r, MaxY = p.y + r, MaxZ = p.z + r, Known = true };

                public Vector3 Center => new((MinX + MaxX) * 0.5f, (MinY + MaxY) * 0.5f, (MinZ + MaxZ) * 0.5f);

                public float HalfDiagonal => new Vector3(MaxX - MinX, MaxY - MinY, MaxZ - MinZ).magnitude * 0.5f;

                /// <summary>Whether a box read then may touch the area now: unknown boxes always may.</summary>
                public bool MayTouch(in Box area) =>
                    !Known || (MinX <= area.MaxX + Margin && MaxX >= area.MinX - Margin &&
                               MinY <= area.MaxY + Margin && MaxY >= area.MinY - Margin &&
                               MinZ <= area.MaxZ + Margin && MaxZ >= area.MinZ - Margin);
            }

            private readonly Part _part;
            private readonly List<(Renderer Item, IntPtr Owner, Box Box)> _renderers = new();
            private readonly List<(Collider Item, IntPtr Owner, Box Box)> _colliders = new();
            private readonly List<(Light Item, IntPtr Owner, Box Box)> _lights = new();
            private readonly Dictionary<IntPtr, List<int>> _rendererOwners = new();
            private readonly Dictionary<IntPtr, List<int>> _colliderOwners = new();
            private int _unknown, _moving;

            /// <summary>
            /// A non-kinematic rigidbody and the entries below it, each with the radius around the body's position that
            /// held its box when it was read; a box of that radius around the body's new position holds it after any push
            /// or turn.
            /// </summary>
            private sealed class MovingBody
            {
                internal Rigidbody Body;
                internal Vector3 At;
                internal readonly List<(bool Collider, int Index, float Radius)> Entries = new();
            }

            private readonly List<MovingBody> _bodies = new();

            public AreaSnapshot(Part part)
            {
                _part = part;
                var moving = MovingParts();
                var byBody = new Dictionary<IntPtr, MovingBody>();
                foreach (var r in part.Renderers)
                {
                    if (r == null) continue;
                    var entry = (r, r.transform.Pointer, Box.Of(r.bounds));
                    if (moving.TryGetValue(r.Pointer, out var body)) { Follow(byBody, body, false, _renderers.Count, ref entry.Item3); _moving++; }
                    if (!entry.Item3.Known) _unknown++;
                    Group(_rendererOwners, entry.Pointer, _renderers.Count);
                    _renderers.Add(entry);
                }
                foreach (var c in part.Colliders)
                {
                    if (c == null) continue;
                    var entry = (c, c.transform.Pointer, Box.Of(ColliderBounds(c)));
                    if (moving.TryGetValue(c.Pointer, out var body)) { Follow(byBody, body, true, _colliders.Count, ref entry.Item3); _moving++; }
                    if (!entry.Item3.Known) _unknown++;
                    Group(_colliderOwners, entry.Pointer, _colliders.Count);
                    _colliders.Add(entry);
                }
                foreach (var l in part.Lights) if (l != null) _lights.Add((l, l.transform.Pointer, Box.At(l.transform.position)));
                _bodies.AddRange(byBody.Values);
            }

            // Ties an entry's box to its body. An entry without bounds, or below more than one moving body, is read live.
            private static void Follow(Dictionary<IntPtr, MovingBody> byBody, Rigidbody body, bool collider, int index, ref Box box)
            {
                if (body == null || !box.Known)
                {
                    box.Known = false;
                    return;
                }
                if (!byBody.TryGetValue(body.Pointer, out var mb)) byBody[body.Pointer] = mb = new MovingBody { Body = body, At = body.position };
                float radius = Vector3.Distance(mb.At, box.Center) + box.HalfDiagonal;
                mb.Entries.Add((collider, index, radius));
                box = Box.Around(mb.At, radius);
            }

            /// <summary>
            /// The renderers and colliders below a non-kinematic rigidbody, in every loaded scene, with that body; null for
            /// one below more than one such body.
            /// </summary>
            private static Dictionary<IntPtr, Rigidbody> MovingParts()
            {
                var parts = new Dictionary<IntPtr, Rigidbody>();
                void Add(Component part, Rigidbody body)
                {
                    if (part == null) return;
                    parts[part.Pointer] = parts.TryGetValue(part.Pointer, out var other) && (other == null || other.Pointer != body.Pointer) ? null : body;
                }
                foreach (var body in UnityEngine.Object.FindObjectsOfType<Rigidbody>(true))
                {
                    if (body == null || body.isKinematic) continue;
                    foreach (var r in body.GetComponentsInChildren<Renderer>(true)) Add(r, body);
                    foreach (var c in body.GetComponentsInChildren<Collider>(true)) Add(c, body);
                }
                return parts;
            }

            /// <summary>
            /// Moves the boxes of the entries below moving bodies to where their bodies stand now, with one position read per
            /// body. Called once per state change; nothing moves the bodies while its rules run.
            /// </summary>
            public void RefreshMoving()
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int moved = 0, gone = 0;
                for (int b = _bodies.Count - 1; b >= 0; b--)
                {
                    var mb = _bodies[b];
                    if (mb.Body == null)
                    {
                        // The body went; its entries are read live from now on, and a destroyed one is skipped there.
                        foreach (var (collider, index, _) in mb.Entries) Forget(collider, index);
                        _bodies.RemoveAt(b);
                        gone++;
                        continue;
                    }
                    var at = mb.Body.position;
                    if ((at - mb.At).sqrMagnitude < 1e-6f) continue;
                    mb.At = at;
                    moved++;
                    foreach (var (collider, index, radius) in mb.Entries)
                    {
                        if (collider) { var e = _colliders[index]; _colliders[index] = (e.Item, e.Owner, Box.Around(at, radius)); }
                        else { var e = _renderers[index]; _renderers[index] = (e.Item, e.Owner, Box.Around(at, radius)); }
                    }
                }
                Core.Log.Msg($"scene index: {_bodies.Count} moving bodies, {moved} moved since the boxes were read{(gone > 0 ? $", {gone} gone and read live" : "")}; boxes moved in {clock.ElapsedMilliseconds} ms");
            }

            private void Forget(bool collider, int index)
            {
                if (collider) { var e = _colliders[index]; if (!e.Box.Known) return; e.Box.Known = false; _colliders[index] = e; }
                else { var e = _renderers[index]; if (!e.Box.Known) return; e.Box.Known = false; _renderers[index] = e; }
                _unknown++;
            }

            private static void Group(Dictionary<IntPtr, List<int>> owners, IntPtr owner, int at)
            {
                if (!owners.TryGetValue(owner, out var list)) owners[owner] = list = new List<int>(1);
                list.Add(at);
            }

            public int Count => _renderers.Count + _colliders.Count;

            public string Describe() => $"{_renderers.Count} renderers, {_colliders.Count} colliders, {_lights.Count} lights, {_unknown} read live, {_moving} on {_bodies.Count} moving bodies";

            /// <summary>The part's objects a rule with this area can select; terrains are few and stay in.</summary>
            public Part Near(Bounds area)
            {
                var box = Box.Of(area);
                var owners = new HashSet<IntPtr>();
                foreach (var (item, owner, cached) in _renderers)
                    if (cached.MayTouch(box) && item != null && item.bounds.Intersects(area)) owners.Add(owner);
                foreach (var (item, owner, cached) in _colliders)
                    if (cached.MayTouch(box) && item != null && ColliderBounds(item).Intersects(area)) owners.Add(owner);
                var near = new Part();
                foreach (int i in Indices(_rendererOwners, owners)) if (_renderers[i].Item != null) near.Renderers.Add(_renderers[i].Item);
                foreach (int i in Indices(_colliderOwners, owners)) if (_colliders[i].Item != null) near.Colliders.Add(_colliders[i].Item);
                foreach (var (item, owner, cached) in _lights)
                    if (item != null && (owners.Contains(owner) || (cached.MayTouch(box) && area.Contains(item.transform.position)))) near.Lights.Add(item);
                near.Terrains.AddRange(_part.Terrains);
                return near;
            }

            // The objects of these owners, in index order.
            private static List<int> Indices(Dictionary<IntPtr, List<int>> byOwner, HashSet<IntPtr> owners)
            {
                var indices = new List<int>();
                foreach (var owner in owners)
                    if (byOwner.TryGetValue(owner, out var list)) indices.AddRange(list);
                indices.Sort();
                return indices;
            }

            /// <summary>
            /// The renderers and colliders a state cut with these areas can change: those whose own bounds touch one of
            /// the areas. An object without bounds (inactive, so Unity reports none) stays in, because the cut tests its
            /// mesh against the areas itself. An object outside every area would come back untouched from the carver.
            /// </summary>
            public Part CutCandidates(IReadOnlyList<Bounds> areas)
            {
                var boxes = areas.Select(Box.Of).ToArray();
                var near = new Part();
                foreach (var (item, _, cached) in _renderers)
                    if (MayTouchAny(cached, boxes) && item != null && Touches(item.bounds, areas)) near.Renderers.Add(item);
                foreach (var (item, _, cached) in _colliders)
                    if (MayTouchAny(cached, boxes) && item != null && Touches(ColliderBounds(item), areas)) near.Colliders.Add(item);
                return near;
            }

            private static bool MayTouchAny(in Box cached, Box[] areas)
            {
                foreach (var area in areas) if (cached.MayTouch(area)) return true;
                return false;
            }

            private static bool Touches(Bounds bounds, IReadOnlyList<Bounds> areas)
            {
                if (bounds.size == Vector3.zero) return true;
                bounds.Expand(0.02f);
                foreach (var area in areas) if (bounds.Intersects(area)) return true;
                return false;
            }
        }

        public readonly Part Main = new();
        private AreaSnapshot _mainSnapshot;

        /// <summary>
        /// The main world's boxes for rules with an area, read on the first state change after the build; on each later
        /// state change the boxes of moved bodies follow them.
        /// </summary>
        public AreaSnapshot MainSnapshot()
        {
            if (_mainSnapshot != null)
            {
                _mainSnapshot.RefreshMoving();
                return _mainSnapshot;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _mainSnapshot = new AreaSnapshot(Main);
            Core.Log.Msg($"scene index: main-world boxes read for {_mainSnapshot.Describe()} in {clock.ElapsedMilliseconds} ms");
            return _mainSnapshot;
        }
        private readonly Dictionary<string, Part> _expansions = new(StringComparer.Ordinal);

        /// <summary>How many renderers use each mesh, across every loaded scene and the capture cache.</summary>
        public readonly Dictionary<IntPtr, int> MeshUsers = new();

        public Part Expansion(string id) => _expansions.TryGetValue(id, out var p) ? p : null;

        public Part Of(WorldSide side, BuiltExpansion b) => side == WorldSide.Main ? Main : Expansion(b.Id);

        public static SceneIndex Build(Scene main, IEnumerable<BuiltExpansion> built)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var idx = new SceneIndex();
            var roots = built.Where(b => b.Root != null).ToList();
            foreach (var go in main.GetRootGameObjects())
            {
                if (roots.Any(b => b.Root.Pointer == go.Pointer)) continue;
                Fill(idx.Main, go);
            }
            foreach (var b in roots)
            {
                var part = new Part();
                Fill(part, b.Root);
                idx._expansions[b.Id] = part;
            }
            foreach (var o in UnityEngine.Object.FindObjectsOfType(Il2CppInterop.Runtime.Il2CppType.Of<MeshFilter>(), true))
            {
                var mf = o.TryCast<MeshFilter>();
                var m = mf?.sharedMesh;
                if (m == null) continue;
                idx.MeshUsers.TryGetValue(m.Pointer, out int n);
                idx.MeshUsers[m.Pointer] = n + 1;
            }
            Core.Log.Msg($"index: main {idx.Main.Transforms.Count} objects, {idx.Main.Renderers.Count} renderers, {idx.Main.Colliders.Count} colliders, " +
                         $"{idx.Main.Terrains.Count} terrains; {string.Join(", ", idx._expansions.Select(kv => $"'{kv.Key}' {kv.Value.Renderers.Count} renderers"))}; " +
                         $"{idx.MeshUsers.Count} meshes in use; {sw.ElapsedMilliseconds} ms");
            return idx;
        }

        private static void Fill(Part part, GameObject root)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) part.Transforms.Add(t);
            foreach (var r in root.GetComponentsInChildren<Renderer>(true)) part.Renderers.Add(r);
            foreach (var c in root.GetComponentsInChildren<Collider>(true)) part.Colliders.Add(c);
            foreach (var t in root.GetComponentsInChildren<Terrain>(true)) part.Terrains.Add(t);
            foreach (var l in root.GetComponentsInChildren<Light>(true)) part.Lights.Add(l);
        }

        public static bool HasAncestor(Transform t, string prefix)
        {
            for (var p = t.parent; p != null; p = p.parent)
                if (p.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static bool Matches(Transform t, string name, string parent) =>
            t.name.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (parent == null || HasAncestor(t, parent));

        /// <summary>
        /// True when the transform or one of its ancestors matches the rule by name and the transform stands in the
        /// area. For instanced world objects such as map trees, whose renderers report bounds tens of metres wide and
        /// would select every neighbour.
        /// </summary>
        public static bool MatchesByPosition(Transform t, ObjectRule rule, Bounds worldArea)
        {
            for (var p = t; p != null; p = p.parent)
                if (Matches(p, rule.Name, rule.Parent))
                    return rule.Area.size == Vector3.zero || worldArea.Contains(t.position);
            return false;
        }

        /// <summary>
        /// World bounds of a collider from its shape. Physics reports a zero-size box at the pivot for a collider that is
        /// not in the physics scene (its object inactive or the collider off), which is how a joining client sees a
        /// property's colliders while the world states apply: a wall box offset from its building's pivot then missed
        /// the rule area meant for it.
        /// </summary>
        public static Bounds ColliderBounds(Collider c)
        {
            var physics = c.bounds;
            if (physics.size != Vector3.zero) return physics;
            var t = c.transform;
            var box = c.TryCast<BoxCollider>();
            if (box != null) return Transformed(t, new Bounds(box.center, box.size));
            var mesh = c.TryCast<MeshCollider>();
            if (mesh != null && mesh.sharedMesh != null) return Transformed(t, mesh.sharedMesh.bounds);
            var sphere = c.TryCast<SphereCollider>();
            if (sphere != null) return Transformed(t, new Bounds(sphere.center, Vector3.one * (sphere.radius * 2f)));
            var capsule = c.TryCast<CapsuleCollider>();
            if (capsule != null)
            {
                var size = Vector3.one * (capsule.radius * 2f);
                size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                return Transformed(t, new Bounds(capsule.center, size));
            }
            return physics;
        }

        private static Bounds Transformed(Transform t, Bounds local)
        {
            var world = new Bounds(t.TransformPoint(local.min), Vector3.zero);
            for (int i = 1; i < 8; i++)
                world.Encapsulate(t.TransformPoint(new Vector3(
                    (i & 1) == 0 ? local.min.x : local.max.x,
                    (i & 2) == 0 ? local.min.y : local.max.y,
                    (i & 4) == 0 ? local.min.z : local.max.z)));
            return world;
        }

        /// <summary>True when the transform or one of its ancestors matches the rule.</summary>
        public static bool MatchesSelfOrAncestor(Transform t, ObjectRule rule, Bounds worldArea)
        {
            for (var p = t; p != null; p = p.parent)
            {
                if (!Matches(p, rule.Name, rule.Parent)) continue;
                if (rule.Area.size == Vector3.zero) return true;
                var r = t.GetComponent<Renderer>();
                var c = t.GetComponent<Collider>();
                // A switched-off renderer is not seen, so it says nothing about where the object is. The game's collider
                // cubes keep one with the mesh scale of the whole building and the collider as a box offset in it: the
                // motel room's front wall boxes matched a rule meant for its back wall through these bounds.
                if ((r != null && r.enabled && r.bounds.Intersects(worldArea)) || (c != null && ColliderBounds(c).Intersects(worldArea))) return true;
                // A lamp has no bounds of its own; it belongs to the area it shines from.
                if (r == null && c == null && t.GetComponent<Light>() != null && worldArea.Contains(t.position)) return true;
            }
            return false;
        }
    }
}
