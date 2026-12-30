using System.Collections;
using Il2CppFishNet;
using Il2CppFishNet.Object;
using Il2CppFishNet.Observing;
using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.Misc;
using MapExpansions.Connections;
using MapExpansions.Lifecycle;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace MapExpansions.World
{
    /// <summary>
    /// Copies main-world objects into expansions. Each peer builds the plain part of a copy itself. Networked objects
    /// below a template, such as doors, are taken out of it and registered as spawnable prefabs; the host spawns them
    /// where they belong, so their state is shared like the original's.
    /// </summary>
    internal static class MainCopies
    {
        /// <summary>A networked object of a copy: registered on every peer, spawned by the host, found on each peer once it exists.</summary>
        internal sealed class Part
        {
            public string Key;
            /// <summary>Expansion, owner and copy id the part belongs to; lamps find their copied switch by these.</summary>
            public string Expansion, Owner, CopyId;
            public GameObject Template;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
            public NetworkObject Instance;
            /// <summary>The part stands for its copy as a whole and carves the NavMesh once it arrives, see <see cref="Obstacles"/>.</summary>
            public CopyDefinition ObstacleOf;
            /// <summary>From where the part stands to where its original stands in the main world.</summary>
            public Matrix4x4 ToMain;
            /// <summary>Holder of the expansion's probe anchors, see <see cref="AnchorProbes"/>.</summary>
            public Transform Anchors;
            /// <summary>A game prefab spawned as it is: no original in the main world, nothing batched, nothing to light from there.</summary>
            public bool Fresh;
            /// <summary>The copy's batched renderers were replaced by independent meshes and stay off; they claim no part of a batch.</summary>
            public bool Independent;
        }

        /// <summary>What one definition became on this peer.</summary>
        internal sealed class Built
        {
            public CopyDefinition Def;
            /// <summary>Takes a point of the template to the same point of the copy, in world space; boxes stand by it.</summary>
            public Matrix4x4 Move;
            public GameObject Local;
            public readonly List<Part> Parts = new();
            /// <summary>
            /// Lamps whose original the access zone of its main-world building switches with the opening hours. The
            /// zone is not part of the copy, so the owner of the copy switches these.
            /// </summary>
            public readonly List<ToggleableLight> ZoneLights = new();

            /// <summary>
            /// Assets made for this copy alone, such as extracted and tiled meshes. They leave the expansion's owned
            /// assets when the copy is taken out, so repeated state switches do not pile them up.
            /// </summary>
            public readonly List<Object> Assets = new();

            /// <summary>
            /// What stands for the copy in the world: its local object, or for a copy networked as a whole its first
            /// spawned part. Null while nothing of it exists on this peer.
            /// </summary>
            public Transform Handle =>
                Local != null ? Local.transform : Parts.Count > 0 && Parts[0].Instance != null ? Parts[0].Instance.transform : null;
        }

        /// <summary>A built copy with what a map editor needs to find it and write it back.</summary>
        internal sealed class Placed
        {
            public BuiltExpansion Expansion;
            /// <summary>Owner name in the expansion's layer: "expansion" or "shop:&lt;id&gt;".</summary>
            public string LayerOwner;
            public Built Built;
            /// <summary>For a world state's copy: the definition it was built from, see <see cref="Lifecycle.WorldStateSignatures"/>.</summary>
            public string StateSignature;
        }

        /// <summary>
        /// Scene lookups for a batch of copies, made once for the whole batch: the walk over the main scene and the search
        /// for access zones cost far more than building one copy. Valid only while the caller applies that batch.
        /// </summary>
        internal sealed class MainLookup
        {
            public Dictionary<string, Transform> Found;
            public HashSet<int> ZoneLights;
            private readonly Dictionary<string, GameObject> _resources = new(StringComparer.Ordinal);

            public GameObject Resource(string path)
            {
                if (!_resources.TryGetValue(path, out var prefab)) _resources[path] = prefab = Resources.Load<GameObject>(path);
                return prefab;
            }
        }

        /// <summary>The lookups the given copies need. Visual-only copies follow no opening hours, so they skip the zone search.</summary>
        internal static MainLookup LookupFor(IReadOnlyCollection<CopyDefinition> defs) => new()
        {
            Found = FindInMain(MainNames(defs)),
            ZoneLights = defs.All(d => d.VisualOnly) ? new HashSet<int>() : ZoneLightsOfMain(),
        };

        /// <summary>Every copy built in the loaded world, in build order.</summary>
        internal static readonly List<Placed> All = new();

        private static readonly List<Part> Parts = new();
        private static object _spawnRoutine;
        private static float _nextFind;

        /// <summary>Builds the copies under the expansion's root. Failed copies are logged and left out.</summary>
        public static List<Built> Build(BuiltExpansion b, IReadOnlyList<CopyDefinition> defs, string owner, string layerOwner)
        {
            var result = new List<Built>();
            if (defs.Count == 0) return result;
            var lookup = LookupFor(defs.ToList());
            var (templates, holder) = Holders(b);

            foreach (var d in defs)
            {
                try
                {
                    var built = BuildOne(b, d, owner, lookup, templates, holder);
                    if (built != null)
                    {
                        if (built.Local != null) Obstacles.Apply(built, $"'{b.Id}' {owner} '{d.Id}'");
                        result.Add(built);
                        All.Add(new Placed { Expansion = b, LayerOwner = layerOwner, Built = built });
                    }
                }
                catch (Exception e)
                {
                    Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}' of {d.Source} failed: {e}");
                }
            }
            Core.Log.Msg($"copies: '{b.Id}' {owner}: {result.Count}/{defs.Count} copies built, {result.Sum(x => x.Parts.Count)} networked parts");
            if (Parts.Count > 0 && _spawnRoutine == null) _spawnRoutine = MelonCoroutines.Start(SpawnWhenNetworked());
            return result;
        }

        private static HashSet<string> MainNames(IEnumerable<CopyDefinition> defs)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in defs)
            {
                if (d.TemplateSide != WorldSide.Main || string.IsNullOrEmpty(d.Template)) continue;
                names.Add(FirstSegment(d.Template));
                if (!string.IsNullOrEmpty(d.Frame)) names.Add(FirstSegment(d.Frame));
            }
            return names;
        }

        /// <summary>The inactive holder of the expansion's copy templates, made on first use.</summary>
        internal static Transform TemplateHolder(BuiltExpansion b) => Holders(b).templates;

        private static (Transform templates, Transform holder) Holders(BuiltExpansion b)
        {
            var templates = b.Root.transform.Find("Copy Templates")?.gameObject;
            if (templates == null)
            {
                templates = new GameObject("Copy Templates");
                templates.SetActive(false);
                templates.transform.SetParent(b.Root.transform, false);
            }
            var holder = b.Root.transform.Find("Copies")?.gameObject;
            if (holder == null)
            {
                holder = new GameObject("Copies");
                holder.transform.SetParent(b.Root.transform, false);
            }
            return (templates.transform, holder.transform);
        }

        /// <summary>
        /// Builds one copy into a world that is already built, as a map editor adds or rebuilds it. Its networked parts
        /// are spawned at once when this peer is the host.
        /// </summary>
        /// <param name="lookup">Lookups shared by a batch of copies, from <see cref="LookupFor"/>. Null makes them for this copy alone.</param>
        internal static Placed ApplyOne(BuiltExpansion b, CopyDefinition d, string owner, string layerOwner, MainLookup lookup = null)
        {
            if (b?.Root == null)
            {
                Core.Log.Error($"copies: apply '{d?.Id}': the expansion is not built");
                return null;
            }
            var (templates, holder) = Holders(b);
            Built built;
            try
            {
                string keyScope = layerOwner.StartsWith("state:", StringComparison.Ordinal) ? StateKeyScope(d) : null;
                built = BuildOne(b, d, owner, lookup ?? LookupFor(new[] { d }), templates, holder, keyScope);
            }
            catch (Exception e)
            {
                Core.Log.Error($"copies: apply '{b.Id}' {owner} '{d.Id}' failed: {e}");
                return null;
            }
            if (built == null) return null;
            if (built.Local != null) Obstacles.Apply(built, $"'{b.Id}' {owner} '{d.Id}'");
            var placed = new Placed { Expansion = b, LayerOwner = layerOwner, Built = built };
            if (layerOwner.StartsWith("state:", StringComparison.Ordinal))
            {
                foreach (var box in d.Boxes)
                {
                    var child = built.Local?.transform.Find(BoxName(box));
                    bool present = child != null && (box.Kind == BoxKind.Panel
                        ? child.GetComponent<MeshRenderer>()?.sharedMaterial != null
                        : child.GetComponent<BoxCollider>() != null);
                    if (present) continue;
                    Core.Log.Error($"copies: apply '{b.Id}' {owner} '{d.Id}' required {box.Kind} '{box.Id}' was not built; state copy rejected, see original box error above");
                    Revert(placed);
                    return null;
                }
            }
            All.Add(placed);
            // The host spawns them once its network runs, which during a load is later than this; a client finds them as
            // they arrive from the host.
            if (built.Parts.Count > 0 && _spawnRoutine == null) _spawnRoutine = MelonCoroutines.Start(SpawnWhenNetworked());
            Core.Log.Msg($"copies: apply '{b.Id}' {owner} '{d.Id}': built, {built.Parts.Count} networked parts");
            return placed;
        }

        /// <summary>Takes a built copy out of the world: its local object, its spawned parts and its place in <see cref="All"/>.</summary>
        internal static void Revert(Placed p)
        {
            if (p == null) return;
            var d = p.Built.Def;
            int parts = 0, toHost = 0;
            foreach (var part in p.Built.Parts)
            {
                Parts.Remove(part);
                if (part.Instance == null) continue;
                try
                {
                    // The interop wrapper reads the despawn type as an object; null throws, an empty Nullable means "default".
                    if (InstanceFinder.IsServer && part.Instance.IsSpawned) InstanceFinder.ServerManager.Despawn(part.Instance.gameObject, new Il2CppSystem.Nullable<DespawnType>());
                    // On a client the part belongs to the host, whose despawn takes it out here as well.
                    else if (part.Instance.IsSpawned) toHost++;
                    else Object.Destroy(part.Instance.gameObject);
                    parts++;
                }
                catch (Exception e)
                {
                    Core.Log.Error($"copies: revert '{p.Expansion.Id}' {p.LayerOwner} '{d.Id}': removing part '{part.Key}' failed: {e}");
                }
                part.Instance = null;
            }
            int released = 0;
            if (p.Built.Local != null)
            {
                foreach (var drag in p.Built.Local.GetComponentsInChildren<Il2CppScheduleOne.Dragging.SceneDraggable>(true))
                    GuidLeases.Release(drag, $"copy '{d.Id}' draggable '{drag.name}'");
                released = StaticBatches.Release(p.Built.Local.transform);
                p.Built.Local.SetActive(false);
                Object.Destroy(p.Built.Local);
            }
            p.Built.Local = null;
            All.Remove(p);
            int assets = p.Built.Assets.Count;
            if (p.Built.Parts.Count == 0) ReleaseAssets(p.Expansion, p.Built.Assets);
            else if (assets > 0) Core.Log.Msg($"copies: revert '{p.Expansion.Id}' {p.LayerOwner} '{d.Id}': {assets} assets stay until teardown; the registered part templates may still draw them");
            Core.Log.Msg($"copies: revert '{p.Expansion.Id}' {p.LayerOwner} '{d.Id}': taken out, {parts} networked parts removed ({toHost} left to the host's despawn), {released} batch parts released, {assets - p.Built.Assets.Count} assets released");
        }

        private static void ReleaseAssets(BuiltExpansion b, List<Object> assets)
        {
            foreach (var asset in assets)
            {
                b.Owned.Remove(asset);
                if (asset != null) Object.Destroy(asset);
            }
            assets.Clear();
        }

        /// <param name="keyScope">Middle of the networked parts' keys; null keys them by owner and copy id.</param>
        /// <param name="reserve">Only the networked parts are wanted: a copy without any is not built, and its lamps follow nothing.</param>
        private static Built BuildOne(BuiltExpansion b, CopyDefinition d, string owner, MainLookup lookup, Transform templates, Transform holder,
                                      string keyScope = null, bool reserve = false)
        {
            var assets = new List<Object>();
            int partsBefore = Parts.Count;
            try
            {
                var built = BuildCopy(b, d, owner, lookup, templates, holder, assets, keyScope, reserve);
                if (built != null) built.Assets.AddRange(assets);
                else ReleaseAssets(b, assets);
                return built;
            }
            catch
            {
                // A part registered before the failure may draw these meshes from its template.
                if (Parts.Count == partsBefore) ReleaseAssets(b, assets);
                else Core.Log.Warning($"copies: '{b.Id}' {owner} '{d.Id}' failed after registering networked parts; its {assets.Count} assets stay until teardown");
                throw;
            }
        }

        private static Built BuildCopy(BuiltExpansion b, CopyDefinition d, string owner, MainLookup lookup, Transform templates, Transform holder, List<Object> assets,
                                       string keyScope, bool reserve)
        {
            bool model = !string.IsNullOrEmpty(d.Model), prefab = !string.IsNullOrEmpty(d.Prefab), resource = !string.IsNullOrEmpty(d.Resource);
            if (string.IsNullOrEmpty(d.Id) || (!model && !prefab && !resource && string.IsNullOrEmpty(d.Template)))
            {
                Core.Log.Error($"copies: '{b.Id}' {owner} has a copy without id or template ('{d.Id}', '{d.Template}'); it is not built");
                return null;
            }
            if (prefab) return BuildPrefab(b, d, owner);
            if (resource && !d.VisualOnly) throw new InvalidOperationException("resource copies require VisualOnly=true");
            bool fromMain = !model && !resource && d.TemplateSide == WorldSide.Main;
            string world = model ? "the expansion's models" : fromMain ? "the main world" : "the expansion";
            var resourcePrefab = resource ? lookup.Resource(d.Resource) : null;
            var resourceTransform = resourcePrefab == null ? null : string.IsNullOrEmpty(d.ResourceRoot) ? resourcePrefab.transform : resourcePrefab.transform.Find(d.ResourceRoot);
            var src = resource ? resourceTransform : model ? Models.Template(b, d.Model, d.Collider, templates)
                : fromMain ? Resolve(lookup.Found, d.Template) : FindInExpansion(b, d.Template);
            if (src == null)
            {
                Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}': {d.Source} is not in {world}; it is not built");
                return null;
            }
            var frame = string.IsNullOrEmpty(d.Frame) || model ? src : resource ? src.Find(d.Frame) : fromMain ? Resolve(lookup.Found, d.Frame) : FindInExpansion(b, d.Frame);
            if (frame == null)
            {
                Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}': frame '{d.Frame}' is not in {world}; it is not built");
                return null;
            }
            if (reserve && src.GetComponentInChildren<NetworkObject>(true) == null) return new Built { Def = d };

            if (!At(b, d, owner, out var at)) return null;
            var frameM = Matrix4x4.TRS(frame.position, frame.rotation, Vector3.one);
            var move = at * frameM.inverse;
            var pose = move * src.localToWorldMatrix;
            var toMain = move.inverse;
            // A template of the expansion has no baked light in the main world to borrow.
            var anchors = fromMain ? AnchorHolder(b) : null;
            if (fromMain && !string.IsNullOrEmpty(d.Onto))
            {
                // The building the copy goes into is the counterpart of the original's, so its walls light like those.
                var onto = FindInExpansion(b, d.Onto);
                var (shell, shellAnchors) = AnchorProbes(anchors, onto.gameObject, toMain);
                if (shell > 0) Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {shell} renderers of '{d.Onto}' take their light probes in the main world at {shellAnchors} points");
            }

            // Built inactive, so nothing of the copy wakes before its networked parts are out and it stands in place.
            var go = Object.Instantiate(src.gameObject, templates);
            go.name = src.name;
            try
            {
                CulledShadows.Restore(src, go, $"'{b.Id}' {owner} '{d.Id}'");
                WakeColliders(b, d, owner, src, go);
                WakeRenderers(b, d, owner, src, go);
                if (d.VisualOnly && !InstanceFinder.IsServer) WakeUnspawned(b, d, owner, src, go);
                // The lamp's own switch also sets its glowing material, which stripping would freeze at the original's current state.
                if (d.LightsOn.HasValue)
                    foreach (var lamp in go.GetComponentsInChildren<ToggleableLight>(true)) lamp.isOn = d.LightsOn.Value;
                // Stripping takes the lamp scripts along, and with them the list of what glows.
                var surfaces = string.IsNullOrEmpty(d.LightSwitch) ? null : SwitchedLamps.Capture(go);
                if (d.VisualOnly) Source.SourceCapture.StripVisual(go);
                if (d.LightsOn.HasValue)
                {
                    var lights = go.GetComponentsInChildren<Light>(true);
                    if (d.LightsOn.Value && lights.Length == 0)
                        throw new InvalidOperationException($"copy '{d.Id}' requests lighting but contains no native Light");
                    foreach (var light in lights) light.enabled = d.LightsOn.Value;
                    Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {lights.Length} native lights {(d.LightsOn.Value ? "on" : "off")}");
                }
                if (d.LightRange.HasValue || d.LightIntensity.HasValue)
                {
                    var lights = go.GetComponentsInChildren<Light>(true);
                    if (lights.Length == 0)
                        throw new InvalidOperationException($"copy '{d.Id}' sets light range or intensity but contains no native Light");
                    foreach (var light in lights)
                    {
                        if (d.LightRange.HasValue) light.range = d.LightRange.Value;
                        if (d.LightIntensity.HasValue) light.intensity = d.LightIntensity.Value;
                    }
                    Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {lights.Length} native lights, range {d.LightRange?.ToString() ?? "kept"}, intensity {d.LightIntensity?.ToString() ?? "kept"}");
                }
                if (d.IndependentMesh) IndependentCopies.Extract(b, src, go, d.OwnMesh, assets);
                if (surfaces != null && !reserve) SwitchedLamps.Follow($"'{b.Id}' {owner} '{d.Id}'", b.Id, owner, go, d.LightSwitch, surfaces);
                if (!d.VisualOnly) LocalSwitches(b, d, owner, go);
                if (!d.VisualOnly) Draggables(b, d, owner, keyScope, go);
                if (!d.VisualOnly) DropSurfaces(b, d, owner, go);
            }
            catch { Object.DestroyImmediate(go); throw; }
            go.transform.SetPositionAndRotation(pose.GetColumn(3), pose.rotation);
            go.transform.localScale = pose.lossyScale;
            if (!d.VisualOnly) HoldWhileSourceOff(b, d, owner, src, go);
            var built = new Built { Def = d, Move = move };
            // A fresh copy has the original's hierarchy, so its lamps pair up with the original's in order.
            var srcLights = src.GetComponentsInChildren<ToggleableLight>(true);
            var copyLights = go.GetComponentsInChildren<ToggleableLight>(true);
            if (!d.VisualOnly && srcLights.Length == copyLights.Length)
            {
                for (int i = 0; i < srcLights.Length; i++)
                    if (srcLights[i] != null && lookup.ZoneLights.Contains(srcLights[i].GetInstanceID())) built.ZoneLights.Add(copyLights[i]);
            }
            else if (!d.VisualOnly)
                Core.Log.Error($"copies: '{b.Id}' {owner} '{d.Id}': {copyLights.Length} lamps in the copy against {srcLights.Length} in {d.Source}; " +
                               "no lamp of it follows opening hours");
            Trim(b, d, owner, go);
            CutLook(b, d, owner, go, move, assets);
            AddPanels(b, d, owner, go, move, assets);
            CountMeshUsers(b, d, owner, go);
            built.ZoneLights.RemoveAll(l => l == null);
            var nobs = go.GetComponentsInChildren<NetworkObject>(true);
            // Outermost first; a networked object inside another one goes along with it.
            var roots = nobs.Where(n => n != null && !HasNetworkedAncestor(n, go.transform)).ToList();
            for (int i = 0; i < roots.Count; i++)
            {
                var nob = roots[i];
                // Copies of different owners may share an id ("door"); the owner keeps their prefab slots apart.
                var key = $"copy:{b.Id}/{keyScope ?? KeyOf(owner) + "/" + d.Id}/{i}";
                var t = nob.transform;
                var part = new Part { Key = key, Expansion = b.Id, Owner = owner, CopyId = d.Id, Template = nob.gameObject, Position = t.position, Rotation = t.rotation, Scale = t.lossyScale, ToMain = toMain, Anchors = anchors, Independent = d.IndependentMesh };
                t.SetParent(templates, true);
                int nested = SpawnablePrefabs.Detach(nob);
                SpawnablePrefabs.OpenObserver(nob.GetComponent<NetworkObserver>());
                if (!SpawnablePrefabs.Register(key, nob, "copies"))
                {
                    Object.Destroy(nob.gameObject);
                    continue;
                }
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}' networked part '{nob.name}' ({nested} nested) stands at {part.Position}");
                built.Parts.Add(part);
                Parts.Add(part);
            }

            if (nobs.Length == 1 && roots.Count == 1 && roots[0].gameObject == go)
            {
                // The template is a networked object itself; nothing is left to build locally.
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}' is networked as a whole");
                if (built.Parts.Count == 1) built.Parts[0].ObstacleOf = d;
                return built;
            }

            go.transform.SetParent(holder, true);
            go.SetActive(true);
            var (batched, batchRoots, _) = StaticBatches.Follow(go.transform, move, $"{owner} {d.Id}", d.IndependentMesh);
            var (anchored, points) = anchors != null ? AnchorProbes(anchors, go, toMain) : (0, 0);
            built.Local = go;
            Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}' from {d.Source} stands at {go.transform.position}, " +
                         $"{go.GetComponentsInChildren<Renderer>(true).Length} renderers, {batched} batched over {batchRoots} roots, " +
                         $"{anchored} take their light probes at {points} points of the main world, {built.ZoneLights.Count} lamps follow opening hours");
            return built;
        }

        /// <summary>Where the copy's frame stands, scaled: at <see cref="CopyDefinition.At"/> or on <see cref="CopyDefinition.Onto"/>.</summary>
        private static bool At(BuiltExpansion b, CopyDefinition d, string owner, out Matrix4x4 at)
        {
            at = Matrix4x4.identity;
            if (string.IsNullOrEmpty(d.Onto))
            {
                at = Matrix4x4.TRS(b.Root.transform.TransformPoint(d.At.Position), AtRotation(b, d), Vector3.one * d.Scale);
                return true;
            }
            var onto = FindInExpansion(b, d.Onto);
            if (onto == null)
            {
                Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}': '{d.Onto}' is not in the expansion; it is not built");
                return false;
            }
            at = Matrix4x4.TRS(onto.position, onto.rotation, Vector3.one)
                 * Matrix4x4.TRS(d.OntoOffset, Quaternion.Euler(d.OntoRotation), Vector3.one * d.Scale);
            return true;
        }

        /// <summary>
        /// A buildable game item: nothing is built locally, the host spawns the item's own prefab where the frame stands
        /// and every peer knows it by its prefab id, as for a networked part.
        /// </summary>
        private static Built BuildPrefab(BuiltExpansion b, CopyDefinition d, string owner)
        {
            var template = GamePrefabs.Template(d.Prefab);
            if (template == null)
            {
                Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}': prefab '{d.Prefab}' is not available; it is not built");
                return null;
            }
            if (template.GetComponent<NetworkObject>() == null)
            {
                Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}': prefab '{d.Prefab}' has no network object on its root; it is not built");
                return null;
            }
            if (!At(b, d, owner, out var at)) return null;
            var t = template.transform;
            var move = at * Matrix4x4.TRS(t.position, t.rotation, Vector3.one).inverse;
            var pose = move * Matrix4x4.TRS(t.position, t.rotation, t.localScale);
            var part = new Part
            {
                Key = $"prefab:{b.Id}/{KeyOf(owner)}/{d.Id}", Template = template, Position = pose.GetColumn(3), Rotation = pose.rotation,
                Scale = pose.lossyScale, ToMain = Matrix4x4.identity, Fresh = true, ObstacleOf = d,
            };
            var built = new Built { Def = d, Move = move };
            built.Parts.Add(part);
            Parts.Add(part);
            Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}' is prefab '{d.Prefab}' ('{template.name}'), to stand at {part.Position}");
            return built;
        }

        /// <summary>The definition's panels and blocks as boxes below the copy, moved from the main world like it.</summary>
        private static void AddPanels(BuiltExpansion b, CopyDefinition d, string owner, GameObject go, Matrix4x4 move, List<Object> assets)
        {
            foreach (var box in d.Boxes) AddBox(b, d, owner, go.transform, move, box, assets);
        }

        /// <summary>Name of a box's object below its copy; a map editor finds the box by it.</summary>
        internal static string BoxName(BoxDefinition box) => $"MapExpansions.{box.Kind}.{box.Id}";

        /// <param name="assets">Gets the box's own mesh, which goes with the copy.</param>
        internal static GameObject AddBox(BuiltExpansion b, CopyDefinition d, string owner, Transform copy, Matrix4x4 move, BoxDefinition box, List<Object> assets)
        {
            var bounds = box.Box;
            GameObject go;
            if (box.Kind == BoxKind.Panel)
            {
                var mat = ObjectRules.LoadedMaterial(box.Material);
                if (mat == null)
                {
                    Core.Log.Error($"copies: '{b.Id}' {owner} '{d.Id}' panel '{box.Id}': no loaded material '{box.Material}'; the panel at {bounds.center} is left out");
                    return null;
                }
                go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                // The copy's own colliders already stand around the panel.
                Object.Destroy(go.GetComponent<Collider>());
                go.layer = copy.gameObject.layer;
                go.GetComponent<MeshRenderer>().sharedMaterial = mat;
                if (box.TileMetres > 0f)
                {
                    var filter = go.GetComponent<MeshFilter>();
                    var tiled = TiledCube(b, filter.sharedMesh, bounds, box.TileMetres, box.Id);
                    filter.sharedMesh = tiled;
                    assets.Add(tiled);
                }
            }
            else
            {
                go = new GameObject();
                go.AddComponent<BoxCollider>();
            }
            go.name = BoxName(box);
            go.transform.SetPositionAndRotation(move.MultiplyPoint3x4(bounds.center), move.rotation);
            go.transform.localScale = Vector3.Scale(bounds.size, move.lossyScale);
            go.transform.SetParent(copy, true);
            Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {box.Kind.ToString().ToLowerInvariant()} '{box.Id}' of {bounds.size}" +
                         $"{(box.Kind == BoxKind.Panel ? $" in '{box.Material}'" : "")} stands at {go.transform.position}");
            return go;
        }

        /// <summary>
        /// A copy of the unit cube whose UVs follow the box's main-world position: each face projects along its normal,
        /// one UV unit per <paramref name="tile"/> metres, so a pattern keeps its size and runs across neighbouring boxes.
        /// </summary>
        private static Mesh TiledCube(BuiltExpansion b, Mesh cube, Bounds bounds, float tile, string id)
        {
            var vertices = cube.vertices;
            var normals = cube.normals;
            var uv = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                var world = Vector3.Scale(vertices[i], bounds.size) + bounds.center;
                var n = normals[i];
                float ax = Mathf.Abs(n.x), ay = Mathf.Abs(n.y), az = Mathf.Abs(n.z);
                uv[i] = (ax >= ay && ax >= az ? new Vector2(world.z, world.y)
                    : ay >= az ? new Vector2(world.x, world.z)
                    : new Vector2(world.x, world.y)) / tile;
            }
            var mesh = new Mesh { name = "MapExpansions.Panel." + id };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.tangents = cube.tangents;
            mesh.uv = uv;
            mesh.triangles = cube.triangles;
            mesh.RecalculateBounds();
            b.Own(mesh);
            return mesh;
        }

        /// <summary>Side of the cells in which renderers share one probe anchor, in metres.</summary>
        private const float AnchorCell = 0.5f;

        private static readonly Dictionary<IntPtr, Dictionary<Vector3Int, Transform>> AnchorCells = new();

        private static Transform AnchorHolder(BuiltExpansion b)
        {
            var holder = b.Root.transform.Find("Probe Anchors");
            if (holder != null) return holder;
            holder = new GameObject("Probe Anchors").transform;
            holder.SetParent(b.Root.transform, false);
            return holder;
        }

        /// <summary>
        /// The expansion has no baked light probes, so its renderers light like the open air, inside a building too.
        /// Each renderer below <paramref name="go"/> takes its probes where its counterpart stands in the main world
        /// instead; renderers in one cell share an anchor. Renderers that already have an anchor keep it. Returns the
        /// renderers anchored and the anchors they use.
        /// </summary>
        private static (int renderers, int anchors) AnchorProbes(Transform holder, GameObject go, Matrix4x4 toMain)
        {
            if (!AnchorCells.TryGetValue(holder.Pointer, out var cells)) AnchorCells[holder.Pointer] = cells = new Dictionary<Vector3Int, Transform>();
            int anchored = 0, inactive = 0;
            var used = new HashSet<Vector3Int>();
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.lightProbeUsage == UnityEngine.Rendering.LightProbeUsage.Off || r.probeAnchor != null) continue;
                Vector3 here;
                if (r.gameObject.activeInHierarchy) here = r.bounds.center;
                else { here = r.transform.position; inactive++; }
                var at = toMain.MultiplyPoint3x4(here);
                var cell = Vector3Int.FloorToInt(at / AnchorCell);
                if (!cells.TryGetValue(cell, out var anchor) || anchor == null)
                {
                    anchor = new GameObject("Probe Anchor").transform;
                    anchor.SetParent(holder, false);
                    anchor.position = ((Vector3)cell + Vector3.one * 0.5f) * AnchorCell;
                    cells[cell] = anchor;
                }
                r.probeAnchor = anchor;
                used.Add(cell);
                anchored++;
            }
            if (inactive > 0)
                Core.Log.Msg($"copies: {inactive} inactive renderers below '{go.name}' take their light probes from their pivot, not their bounds");
            return (anchored, used.Count);
        }

        /// <summary>Instance ids of the main world's lamps that an access zone switches.</summary>
        private static HashSet<int> ZoneLightsOfMain()
        {
            var ids = new HashSet<int>();
            int zones = 0;
            foreach (var z in Object.FindObjectsOfType<AccessZone>(true))
            {
                if (z == null || z.Lights == null) continue;
                zones++;
                foreach (var l in z.Lights)
                    if (l != null) ids.Add(l.GetInstanceID());
            }
            if (zones == 0) Core.Log.Warning("copies: the main world has no access zone; no copied lamp follows opening hours");
            return ids;
        }

        /// <summary>
        /// Counts the copy's meshes as users in the scene index. A part the copy shares with the original draws the
        /// original's mesh, and a later expansion's build-time cut or clearing carves a mesh in place when the index counts
        /// one user; counted, it clones the mesh first, so the hole stays out of the copy.
        /// </summary>
        private static void CountMeshUsers(BuiltExpansion b, CopyDefinition d, string owner, GameObject go)
        {
            var users = BuildPipeline.Index?.MeshUsers;
            if (users == null)
            {
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': no scene index; its meshes are not counted as users");
                return;
            }
            foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null) continue;
                users.TryGetValue(mesh.Pointer, out int n);
                users[mesh.Pointer] = n + 1;
            }
        }

        /// <summary>
        /// Cuts <see cref="CopyDefinition.Cuts"/> out of the placed copy's drawn meshes. A mesh the copy shares with the
        /// original is cloned first, so the original keeps its triangles.
        /// </summary>
        private static void CutLook(BuiltExpansion b, CopyDefinition d, string owner, GameObject go, Matrix4x4 move, List<Object> assets)
        {
            var areas = d.Cuts.Where(c => c.size != Vector3.zero).ToList();
            if (areas.Count == 0) return;
            var scale = move.lossyScale;
            var boxes = areas.Select(a => new OrientedBox(move.MultiplyPoint3x4(a.center), move.rotation, Vector3.Scale(a.extents, scale))).ToArray();
            var boxBounds = boxes.Select(box => WorldBounds(new Bounds(Vector3.zero, box.Half * 2f), Matrix4x4.TRS(box.Center, box.Rotation, Vector3.one))).ToArray();
            var reach = new int[boxes.Length];
            // Only the meshes made for this copy (independent meshes) are cut in place. Any other mesh can also be drawn by
            // the original or by another copy, so the carver clones it.
            var ownMeshes = new HashSet<IntPtr>(assets.Where(a => a != null).Select(a => a.Pointer));
            int ownedBefore = b.Owned.Count, carved = 0, triangles = 0, batched = 0, meshless = 0, outside = 0;
            foreach (var mr in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                if (mr.isPartOfStaticBatch) { batched++; continue; }
                var filter = mr.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) { meshless++; continue; }
                // A part no cut box reaches keeps its mesh: the carver would clone it before it finds nothing to cut.
                var world = WorldBounds(mesh.bounds, mr.transform.localToWorldMatrix);
                bool hits = false;
                for (int i = 0; i < boxes.Length; i++)
                    if (world.Intersects(boxBounds[i])) { reach[i]++; hits = true; }
                if (!hits) { outside++; continue; }
                var outcome = MeshCarver.CarveRenderer(mr, boxes, null, b, out int cut, mr.transform, ownMeshes);
                if (outcome == MeshCarver.Outcome.Failed)
                    Core.Log.Error($"copies: '{b.Id}' {owner} copy '{d.Id}': cutting '{mr.name}' failed; see the carver line above");
                if (outcome != MeshCarver.Outcome.Carved) continue;
                carved++;
                triangles += cut;
            }
            assets.AddRange(b.Owned.Skip(ownedBefore));
            if (batched > 0)
                Core.Log.Warning($"copies: '{b.Id}' {owner} copy '{d.Id}': {batched} parts drawn from a static batch are not cut; set independentMesh on the copy");
            for (int i = 0; i < areas.Count; i++)
                if (reach[i] == 0)
                    Core.Log.Warning($"copies: '{b.Id}' {owner} copy '{d.Id}': cut {i} ({areas[i].min} to {areas[i].max}) reaches no drawn part of the copy");
            // The copy is still inactive here, and physics reports no bounds for an inactive collider; its shape gives them.
            int colliders = go.GetComponentsInChildren<Collider>(true).Count(c => c != null && !c.isTrigger &&
                                                                                 boxBounds.Any(box => SceneIndex.ColliderBounds(c).Intersects(box)));
            if (colliders > 0)
                Core.Log.Warning($"copies: '{b.Id}' {owner} copy '{d.Id}': {colliders} colliders reach into the cuts and stay whole");
            Core.Log.Msg($"copies: '{b.Id}' {owner} copy '{d.Id}': {areas.Count} cuts took {triangles} triangles out of {carved} parts; " +
                         $"{outside} parts lie outside every cut, {meshless} parts have no mesh");
        }

        private static Bounds WorldBounds(Bounds local, Matrix4x4 toWorld)
        {
            var c = toWorld.MultiplyPoint3x4(local.center);
            var e = local.extents;
            var x = toWorld.MultiplyVector(new Vector3(e.x, 0, 0));
            var y = toWorld.MultiplyVector(new Vector3(0, e.y, 0));
            var z = toWorld.MultiplyVector(new Vector3(0, 0, e.z));
            var half = new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            return new Bounds(c, half * 2f);
        }

        private static void Trim(BuiltExpansion b, CopyDefinition d, string owner, GameObject go)
        {
            foreach (var path in d.Exclude)
            {
                var t = string.IsNullOrEmpty(path) ? null : go.transform.Find(path);
                if (t == null)
                {
                    Core.Log.Warning($"copies: '{b.Id}' {owner} copy '{d.Id}': '{path}' to leave out is not below '{d.Template}'");
                    continue;
                }
                Object.DestroyImmediate(t.gameObject);
            }
            if (d.OwnMesh) return;
            int removed = 0;
            foreach (var c in go.GetComponents<Collider>()) { Object.DestroyImmediate(c); removed++; }
            var r = go.GetComponent<Renderer>();
            if (r != null) { Object.DestroyImmediate(r); removed++; }
            var f = go.GetComponent<MeshFilter>();
            if (f != null) { Object.DestroyImmediate(f); removed++; }
            Core.Log.Msg($"copies: '{b.Id}' {owner} copy '{d.Id}' leaves the template's own mesh behind ({removed} components)");
        }

        /// <summary>
        /// A copied wall switch still lists the original's lamps and the switches it toggles along with; clicking the
        /// copy would switch the original room. Every reference that leaves the copy is dropped before the copy wakes,
        /// so the switch only drives what stands inside it, or the lamps that follow it by <see cref="CopyDefinition.LightSwitch"/>.
        /// </summary>
        private static void LocalSwitches(BuiltExpansion b, CopyDefinition d, string owner, GameObject go)
        {
            foreach (var modular in go.GetComponentsInChildren<ModularSwitch>(true))
            {
                int lamps = 0, linked = 0;
                var lights = modular.LightsToControl;
                if (lights != null)
                {
                    var kept = new List<ToggleableLight>();
                    foreach (var light in lights)
                    {
                        if (light != null && light.transform.IsChildOf(go.transform)) kept.Add(light);
                        else lamps++;
                    }
                    if (lamps > 0) modular.LightsToControl = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ToggleableLight>(kept.ToArray());
                }
                else modular.LightsToControl = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ToggleableLight>(0);
                var sync = modular.SwitchesToSyncWith;
                if (sync != null)
                    for (int i = sync.Count - 1; i >= 0; i--)
                        if (sync[i] == null || !sync[i].transform.IsChildOf(go.transform)) { sync.RemoveAt(i); linked++; }
                // Unit 1's switch drives its lamps through listeners saved in the scene, not through LightsToControl; a
                // copy carries those listeners along and would switch the original room's lamps.
                var events = new List<string>();
                events.AddRange(OutsideListenersOff(modular.switchedOn, go.transform, "on"));
                events.AddRange(OutsideListenersOff(modular.switchedOff, go.transform, "off"));
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': switch '{modular.name}' lets go of {lamps} lamps, {linked} linked switches and {events.Count} saved listeners outside the copy" +
                             (events.Count > 0 ? $" ({string.Join(", ", events)})" : ""));
            }
        }

        /// <summary>
        /// A copied loose prop (crate, trash can) keeps the original's baked GUID, and the game drags and syncs these props
        /// by GUID: a drag on the copy would move the original on every other peer. Each draggable of the copy gets a GUID
        /// made from the expansion, the copy and its place in the copy, the same on every peer, before the copy wakes and
        /// registers it.
        /// </summary>
        private static void Draggables(BuiltExpansion b, CopyDefinition d, string owner, string keyScope, GameObject go)
        {
            var drags = go.GetComponentsInChildren<Il2CppScheduleOne.Dragging.SceneDraggable>(true);
            for (int i = 0; i < drags.Length; i++)
            {
                var guid = Places.StableGuid(b.Id, "draggable", $"{keyScope ?? KeyOf(owner) + "/" + d.Id}/{i}");
                GuidLeases.RequireFree(new Il2CppSystem.Guid(guid.ToString()), $"copy '{d.Id}' draggable '{drags[i].name}'");
                drags[i].BakedGUID = guid.ToString();
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': draggable '{drags[i].name}' gets GUID {guid}");
            }
        }

        /// <summary>
        /// A copied wall or collider block keeps the building surfaces of the original, with the original's baked GUID. The
        /// copy's Awake registers that GUID again and takes it over, so items mounted on the original wall would load onto
        /// the copy, and the copy has no parent property to place on. The copy drops these surfaces before it wakes; an
        /// expansion declares the walls it wants to be placeable as PropertySurfaceDefinitions.
        /// </summary>
        private static void DropSurfaces(BuiltExpansion b, CopyDefinition d, string owner, GameObject go)
        {
            var surfaces = go.GetComponentsInChildren<Il2CppScheduleOne.Building.Surface>(true);
            if (surfaces.Length == 0) return;
            var names = new List<string>();
            foreach (var surface in surfaces)
            {
                names.Add(surface.name);
                Object.DestroyImmediate(surface);
            }
            Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': drops {surfaces.Length} copied building surfaces ({string.Join(", ", names)}); declare a PropertySurfaceDefinition to place on the copy");
        }

        /// <summary>
        /// A loose copy (crate, trash can) rests on the main world's ground, which the game switches off together with the
        /// original's top object while a joining player watches the intro (IntroManager.DisableDuringIntro, back on when the
        /// character creator opens). The original sleeps with it;
        /// the copy hangs outside that hierarchy and would fall forever. Each moving rigidbody of the copy stays kinematic in
        /// place until the original's top object is active again.
        /// </summary>
        private static void HoldWhileSourceOff(BuiltExpansion b, CopyDefinition d, string owner, Transform src, GameObject go)
        {
            var root = src.root.gameObject;
            if (root.activeInHierarchy) return;
            var bodies = new List<Rigidbody>();
            foreach (var body in go.GetComponentsInChildren<Rigidbody>(true))
                if (!body.isKinematic) { body.isKinematic = true; bodies.Add(body); }
            if (bodies.Count == 0) return;
            var label = $"'{b.Id}' {owner} '{d.Id}'";
            Core.Log.Msg($"copies: {label}: {bodies.Count} rigidbodies held in place while '{root.name}' is off (a joining player is still in the intro)");
            MelonCoroutines.Start(ReleaseWhenOn(label, root, bodies));
        }

        private static IEnumerator ReleaseWhenOn(string label, GameObject root, List<Rigidbody> bodies)
        {
            while (root != null && !root.activeInHierarchy) yield return null;
            if (root == null)
            {
                Core.Log.Msg($"copies: {label}: the scene closed while its rigidbodies were held");
                yield break;
            }
            int released = 0;
            foreach (var body in bodies)
            {
                if (body == null) continue;
                body.isKinematic = false;
                body.WakeUp();
                released++;
            }
            Core.Log.Msg($"copies: {label}: '{root.name}' is on, {released} of {bodies.Count} held rigidbodies move again");
        }

        /// <summary>Turns off every saved listener of an event whose target lies outside the copy; returns what it turned off.</summary>
        private static List<string> OutsideListenersOff(UnityEngine.Events.UnityEvent evt, Transform root, string which)
        {
            var off = new List<string>();
            if (evt == null) return off;
            int count = evt.GetPersistentEventCount();
            for (int i = 0; i < count; i++)
            {
                var target = evt.GetPersistentTarget(i);
                Transform t = null;
                if (target != null)
                {
                    var component = target.TryCast<Component>();
                    if (component != null) t = component.transform;
                    else
                    {
                        var obj = target.TryCast<GameObject>();
                        if (obj != null) t = obj.transform;
                    }
                }
                if (t != null && t.IsChildOf(root)) continue;
                evt.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
                off.Add($"{which} {(target != null ? target.name : "missing target")}.{evt.GetPersistentMethodName(i)}");
            }
            return off;
        }

        /// <summary>
        /// A property door wakes locked to the outside and opens only when its property is bought. A copy spawned into
        /// a property its player already owns missed that moment, so it is unlocked here, on every peer, as the game's
        /// own doors are once their property is owned. A copy in a property not yet bought still unlocks on purchase.
        /// </summary>
        private static void UnlockOwnedDoors(Part p)
        {
            foreach (var door in p.Instance.GetComponentsInChildren<Il2CppScheduleOne.Building.Doors.PropertyDoorController>(true))
            {
                var property = door.Property;
                if (property == null)
                {
                    Core.Log.Warning($"copies: networked part '{p.Key}': door '{door.name}' has no property; it opens from inside only");
                    continue;
                }
                if (!property.IsOwned)
                {
                    Core.Log.Msg($"copies: networked part '{p.Key}': door '{door.name}' stays locked until '{property.PropertyCode}' is bought");
                    continue;
                }
                door.Unlock();
                Core.Log.Msg($"copies: networked part '{p.Key}': door '{door.name}' unlocked, '{property.PropertyCode}' is owned");
            }
        }

        /// <summary>
        /// The wall switch of a networked copy, once the host has spawned it and it stands on this peer. Only one state of
        /// an expansion stands at a time, and a copy carried into the next state keeps the owner it was built under, so
        /// the owner does not take part.
        /// </summary>
        internal static ModularSwitch SwitchOfCopy(string expansion, string copyId)
        {
            foreach (var p in Parts)
            {
                if (p.Instance == null || p.Expansion != expansion || p.CopyId != copyId) continue;
                var modular = p.Instance.GetComponentInChildren<ModularSwitch>(true);
                if (modular != null) return modular;
            }
            return null;
        }

        /// <summary>
        /// The prefab slots of a world state's networked parts belong to the copy's definition, not to the state: a copy
        /// carried into the next state and the same copy built fresh there share one slot.
        /// </summary>
        internal static string StateKeyScope(CopyDefinition d) => $"states/{KeyOf(d.Id)}/{StableHash(WorldStateSignatures.Of(d))}";

        /// <summary>FNV-1a over the text: the same on every peer and every run, unlike <see cref="string.GetHashCode()"/>.</summary>
        private static string StableHash(string text)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in text)
            {
                h ^= c;
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        /// <summary>
        /// Registers the networked parts of world-state copies before any state is applied. A prefab id is the order of
        /// registration, and peers apply states in different orders (a client joins straight into the last one).
        /// Registered here in definition order, each part has the same slot on every peer; applying its state later
        /// only puts the fresh template into that slot. Nothing is spawned and nothing stays built.
        /// </summary>
        internal static int Reserve(BuiltExpansion b, IReadOnlyList<CopyDefinition> defs)
        {
            if (defs.Count == 0) return 0;
            var lookup = LookupFor(defs.ToList());
            var (templates, holder) = Holders(b);
            int reserved = 0, copies = 0;
            foreach (var d in defs)
            {
                Built built;
                try
                {
                    built = BuildOne(b, d, "states", lookup, templates, holder, StateKeyScope(d), reserve: true);
                }
                catch (Exception e)
                {
                    Core.Log.Error($"copies: '{b.Id}' reserving the networked parts of state copy '{d.Id}' failed: {e}");
                    continue;
                }
                if (built == null)
                {
                    Core.Log.Error($"copies: '{b.Id}' state copy '{d.Id}' could not be built; its networked parts have no reserved slot");
                    continue;
                }
                if (built.Parts.Count == 0 && built.Local == null) continue;
                reserved += built.Parts.Count;
                copies++;
                Revert(new Placed { Expansion = b, LayerOwner = "reserve", Built = built });
            }
            Core.Log.Msg($"copies: '{b.Id}' reserved {reserved} prefab slots for the networked parts of {copies} of {defs.Count} world-state copies");
            return reserved;
        }

        private static string KeyOf(string owner) =>
            new string(owner.Select(c => char.IsLetterOrDigit(c) || c == '-' ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');

        /// The original's colliders can be off for reasons that do not belong to the copy: the game's collider groups
        /// switch them off while the player is more than 30 m away, and a world state's rule or cut holds them off where
        /// its replacement stands. A copy taken in that moment would keep them off for good (an upper floor without a
        /// ceiling to stop the rain and without walls), so every such collider of the copy is switched on.
        private static void WakeColliders(BuiltExpansion b, CopyDefinition d, string owner, Transform src, GameObject go)
        {
            var from = src.GetComponentsInChildren<Collider>(true);
            var to = go.GetComponentsInChildren<Collider>(true);
            if (from.Length != to.Length)
            {
                Core.Log.Warning($"copies: '{b.Id}' {owner} '{d.Id}': {from.Length} colliders on the original, {to.Length} on the copy; colliders the original has off stay off");
                return;
            }
            HashSet<IntPtr> groups = null;
            int off = 0, group = 0, rule = 0, cut = 0;
            for (int i = 0; i < from.Length; i++)
            {
                if (from[i] == null || to[i] == null || to[i].enabled) continue;
                off++;
                var key = from[i].Pointer;
                if (ObjectRules.HoldsOff(key)) rule++;
                else if (StateCuts.HoldsOff(key)) cut++;
                else if ((groups ??= GroupMembersThisFrame()).Contains(key)) group++;
                else continue;
                to[i].enabled = true;
            }
            int woke = group + rule + cut;
            Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {from.Length} colliders, {off} off on the original, {woke} switched on in the copy (collider group {group}, rule {rule}, cut {cut}), {off - woke} off in vanilla stay off");
        }

        private static int _groupFrame = -1;
        private static HashSet<IntPtr> _groupMembers;

        // The scan finds every collider group of the scene and cost about 100 ms; a state change builds a dozen copies
        // in one frame, and the groups do not change in between.
        private static HashSet<IntPtr> GroupMembersThisFrame()
        {
            if (_groupMembers == null || _groupFrame != Time.frameCount)
            {
                _groupMembers = ColliderKeepAlive.GroupMembers();
                _groupFrame = Time.frameCount;
            }
            return _groupMembers;
        }

        /// Another world state's rule or cut can hold the original's renderers off where its replacement stands (a porch
        /// roof that gives way to a balcony, the outer walls cut at the floor line of a storey built on them). A copy taken
        /// in that moment would stay invisible for good (a carport roof built from that porch roof, an upper storey whose
        /// window frames stand without their wall), so every renderer the copy has off only because of such a rule or
        /// cut is switched on.
        private static void WakeRenderers(BuiltExpansion b, CopyDefinition d, string owner, Transform src, GameObject go)
        {
            var from = src.GetComponentsInChildren<Renderer>(true);
            var to = go.GetComponentsInChildren<Renderer>(true);
            if (from.Length != to.Length)
            {
                Core.Log.Warning($"copies: '{b.Id}' {owner} '{d.Id}': {from.Length} renderers on the original, {to.Length} on the copy; renderers a rule or cut holds off on the original stay off");
                return;
            }
            int off = 0, rule = 0, cut = 0;
            for (int i = 0; i < from.Length; i++)
            {
                if (from[i] == null || to[i] == null || to[i].enabled) continue;
                off++;
                var key = from[i].Pointer;
                if (ObjectRules.HoldsOff(key)) rule++;
                else if (StateCuts.HoldsRendererOff(key)) cut++;
                else continue;
                to[i].enabled = true;
            }
            if (off > 0)
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {from.Length} renderers, {off} off on the original, {rule + cut} switched on in the copy (rule {rule}, cut {cut}), {off - rule - cut} off in vanilla stay off");
        }

        /// FishNet holds a scene object inactive on a client until the host's spawn message for it arrives. A visual copy
        /// taken before that would keep the part switched off for good (a house's sliding door copied while the client
        /// joins), so the copy wakes every part that is off only because its original has not been spawned yet.
        private static void WakeUnspawned(BuiltExpansion b, CopyDefinition d, string owner, Transform src, GameObject go)
        {
            var originals = src.GetComponentsInChildren<NetworkObject>(true);
            var copies = go.GetComponentsInChildren<NetworkObject>(true);
            if (originals.Length == 0) return;
            if (originals.Length != copies.Length)
            {
                Core.Log.Warning($"copies: '{b.Id}' {owner} '{d.Id}': {copies.Length} networked objects in the copy against {originals.Length} in the original; " +
                                 "parts the client has not spawned yet stay as they are");
                return;
            }
            int woken = 0;
            for (int i = 0; i < originals.Length; i++)
            {
                var o = originals[i];
                if (o == null || o.IsSpawned || o.gameObject.activeSelf || copies[i] == null) continue;
                copies[i].gameObject.SetActive(true);
                woken++;
            }
            if (woken > 0)
                Core.Log.Msg($"copies: '{b.Id}' {owner} '{d.Id}': {woken} parts of the original wait for their spawn on this client; switched on in the copy");
        }

        private static bool HasNetworkedAncestor(NetworkObject n, Transform top)
        {
            for (var p = n.transform.parent; p != null && p != top.parent; p = p.parent)
                if (p.GetComponent<NetworkObject>() != null) return true;
            return false;
        }

        private static string FirstSegment(string path)
        {
            int i = path.IndexOf('/');
            return i < 0 ? path : path.Substring(0, i);
        }

        /// <summary>A main-world object by path, as in <see cref="CopyDefinition.Template"/>.</summary>
        public static Transform FindMain(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return Resolve(FindInMain(new HashSet<string>(StringComparer.Ordinal) { FirstSegment(path) }), path);
        }

        /// <summary>
        /// An object of the expansion's source by path: the first object named like the first segment, depth first,
        /// then its children along the rest. The framework's own holders of copies are skipped.
        /// </summary>
        public static Transform FindInExpansion(BuiltExpansion b, string path)
        {
            if (b.Root == null || string.IsNullOrEmpty(path)) return null;
            string first = FirstSegment(path);
            var stack = new Stack<Transform>();
            stack.Push(b.Root.transform);
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                if (t != b.Root.transform && t.name == first)
                {
                    int i = path.IndexOf('/');
                    var hit = i < 0 ? t : t.Find(path.Substring(i + 1));
                    if (hit != null) return hit;
                }
                for (int c = t.childCount - 1; c >= 0; c--)
                {
                    var child = t.GetChild(c);
                    if (t == b.Root.transform && (child.name == "Copies" || child.name == "Copy Templates")) continue;
                    stack.Push(child);
                }
            }
            return null;
        }

        /// <summary>The main-world objects these copies take as template or frame, as far as the lookup finds them.</summary>
        internal static List<Transform> MainSources(IEnumerable<CopyDefinition> defs, MainLookup lookup)
        {
            var sources = new List<Transform>();
            foreach (var d in defs)
            {
                if (d.TemplateSide != WorldSide.Main || string.IsNullOrEmpty(d.Template)) continue;
                var src = Resolve(lookup.Found, d.Template);
                if (src != null) sources.Add(src);
                var frame = string.IsNullOrEmpty(d.Frame) ? null : Resolve(lookup.Found, d.Frame);
                if (frame != null) sources.Add(frame);
            }
            return sources;
        }

        private static Transform Resolve(Dictionary<string, Transform> found, string path)
        {
            if (!found.TryGetValue(FirstSegment(path), out var t) || t == null) return null;
            int i = path.IndexOf('/');
            return i < 0 ? t : t.Find(path.Substring(i + 1));
        }

        /// <summary>
        /// The first object of each name in the main scene, depth first in hierarchy order. Roots of expansions and the
        /// copies made from main-world objects are skipped.
        /// </summary>
        /// <summary>
        /// Objects found by earlier walks. A world state's transition asks for the same templates every night, and the walk
        /// over the main scene took a quarter of a transition. An entry whose object is gone or renamed is searched again.
        /// </summary>
        private static readonly Dictionary<string, Transform> FoundInMain = new(StringComparer.Ordinal);

        private static Dictionary<string, Transform> FindInMain(HashSet<string> names)
        {
            var found = new Dictionary<string, Transform>(StringComparer.Ordinal);
            var scene = SceneManager.GetSceneByName("Main");
            if (!scene.IsValid())
            {
                Core.Log.Error("copies: the main scene is not loaded; no main-world object can be copied");
                return found;
            }
            foreach (var n in names)
                if (FoundInMain.TryGetValue(n, out var known) && known != null && known.name == n && known.gameObject.scene.handle == scene.handle)
                    found[n] = known;
            if (found.Count == names.Count) return found;
            var stack = new Stack<Transform>();
            foreach (var root in scene.GetRootGameObjects().Reverse())
            {
                if (root == null || root.name.StartsWith("MapExpansions.", StringComparison.Ordinal)) continue;
                stack.Push(root.transform);
            }
            int visited = 0;
            while (stack.Count > 0 && found.Count < names.Count)
            {
                var t = stack.Pop();
                visited++;
                string n = t.name;
                if (names.Contains(n) && !found.ContainsKey(n)) found[n] = FoundInMain[n] = t;
                for (int i = t.childCount - 1; i >= 0; i--) stack.Push(t.GetChild(i));
            }
            foreach (var n in names.Where(n => !found.ContainsKey(n)))
                Core.Log.Error($"copies: no object '{n}' in the main scene ({visited} objects searched)");
            return found;
        }

        private static IEnumerator SpawnWhenNetworked()
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!InstanceFinder.IsServer && !InstanceFinder.IsClient)
            {
                if (wait.Elapsed.TotalMinutes > 3)
                {
                    Core.Log.Error("copies: the network did not start within 3 minutes; no networked part is spawned");
                    _spawnRoutine = null;
                    yield break;
                }
                yield return null;
            }
            _spawnRoutine = null;
            if (!InstanceFinder.IsServer)
            {
                Core.Log.Msg($"copies: client; {Parts.Count} networked parts arrive from the host");
                yield break;
            }
            int spawned = 0, standing = 0;
            foreach (var p in Parts.ToList())
            {
                // Every Build call starts this routine; parts of earlier calls already stand.
                if (p.Instance != null) { standing++; continue; }
                try
                {
                    var go = Object.Instantiate(p.Template, p.Position, p.Rotation);
                    go.name = p.Template.name;
                    go.transform.localScale = p.Scale;
                    go.SetActive(true);
                    // A copied wall switch takes its kept state before the spawn: OnSpawnServer sends the state it has
                    // then to every peer, the host's own client included, and would switch back a state set afterwards.
                    var keptSwitch = go.GetComponentInChildren<ModularSwitch>(true);
                    if (keptSwitch != null)
                        CopySwitchStates.BeforeSpawn(p.Key, p.Expansion, p.CopyId, keptSwitch);
                    var nob = go.GetComponent<NetworkObject>();
                    InstanceFinder.ServerManager.Spawn(nob, null, default(Scene));
                    SpawnablePrefabs.RebuildObservers(nob);
                    p.Instance = nob;
                    SettlePart(p);
                    spawned++;
                }
                catch (Exception e)
                {
                    Core.Log.Error($"copies: spawning '{p.Key}' failed: {e}");
                }
            }
            Core.Log.Msg($"copies: host spawned {spawned}/{Parts.Count - standing} new networked parts, {standing} already stand");
        }

        /// <summary>On a client the parts arrive from the host; each is matched to its definition by prefab id and place.</summary>
        public static void Tick()
        {
            if (Parts.Count == 0 || Time.unscaledTime < _nextFind) return;
            _nextFind = Time.unscaledTime + 1f;
            List<Part> open = null;
            foreach (var p in Parts)
                if (p.Instance == null) (open ??= new List<Part>()).Add(p);
            if (open == null) return;
            var spawned = InstanceFinder.ClientManager?.Objects?.Spawned;
            if (spawned == null) return;
            foreach (var kv in spawned)
            {
                var nob = kv.Value;
                if (nob == null) continue;
                foreach (var p in open)
                {
                    if (p.Instance != null) continue;
                    var tn = p.Template.GetComponent<NetworkObject>();
                    if (tn == null || nob.PrefabId != tn.PrefabId) continue;
                    if ((nob.transform.position - p.Position).sqrMagnitude > 0.25f) continue;
                    p.Instance = nob;
                    Core.Log.Msg($"copies: networked part '{p.Key}' arrived at {nob.transform.position}");
                    SettlePart(p);
                }
            }
        }

        /// <summary>
        /// A spawned part is an instance of its template, so its batched meshes still draw at the original and its
        /// renderers still sample the expansion's empty light probes. Both are pointed at the main world here.
        /// </summary>
        private static void SettlePart(Part p)
        {
            UnlockOwnedDoors(p);
            if (p.ObstacleOf != null)
            {
                var what = $"networked part '{p.Key}'";
                if (Obstacles.Wanted(p.ObstacleOf)) Obstacles.Fit(p.Instance.gameObject, what);
                else Obstacles.Remove(p.Instance.gameObject, what);
            }
            if (p.Fresh)
            {
                Core.Log.Msg($"copies: prefab '{p.Key}' stands at {p.Instance.transform.position}");
                return;
            }
            var (batched, roots, own) = StaticBatches.Follow(p.Instance.transform, p.ToMain.inverse, p.Key, p.Independent);
            if (batched + own > 0)
                Core.Log.Msg($"copies: networked part '{p.Key}': {batched} batched renderers draw where the part stands, over {roots} roots; {own} had their root in the part");
            if (p.Anchors == null)
            {
                Core.Log.Warning($"copies: networked part '{p.Key}' has no probe anchors; it lights like the open air");
                return;
            }
            var (anchored, points) = AnchorProbes(p.Anchors, p.Instance.gameObject, p.ToMain);
            Core.Log.Msg($"copies: networked part '{p.Key}': {anchored} renderers take their light probes at {points} points of the main world");
        }

        /// <summary>
        /// Moves a built copy by a world offset and writes the move into its definition, so the next build puts it
        /// there too. Networked parts that exist on this peer move along.
        /// </summary>
        internal static void Shift(Placed p, Vector3 delta)
        {
            var d = p.Built.Def;
            var b = p.Expansion;
            if (string.IsNullOrEmpty(d.Onto))
                d.At = new LocalPoint(d.At.Position + b.Root.transform.InverseTransformVector(delta), d.At.Yaw);
            else
            {
                var onto = FindInExpansion(b, d.Onto);
                if (onto == null)
                {
                    Core.Log.Error($"copies: '{b.Id}' {p.LayerOwner} '{d.Id}': '{d.Onto}' is gone; the move is not written into the definition");
                    return;
                }
                // The frame stands on the onto object's position and rotation, without its scale.
                d.OntoOffset += Quaternion.Inverse(onto.rotation) * delta;
            }
            if (p.Built.Local != null) p.Built.Local.transform.position += delta;
            p.Built.Move = Matrix4x4.Translate(delta) * p.Built.Move;
            foreach (var part in p.Built.Parts)
            {
                part.Position += delta;
                if (part.Instance != null) part.Instance.transform.position += delta;
            }
        }

        /// <summary>
        /// Where the copy's frame stands in the world, as <see cref="BuildOne"/> places it: from <see cref="CopyDefinition.At"/>
        /// or on <see cref="CopyDefinition.Onto"/>. False when the onto object is gone.
        /// </summary>
        internal static bool FramePose(BuiltExpansion b, CopyDefinition d, out Vector3 pos, out Quaternion rot)
        {
            if (string.IsNullOrEmpty(d.Onto))
            {
                pos = b.Root.transform.TransformPoint(d.At.Position);
                rot = AtRotation(b, d);
                return true;
            }
            var onto = FindInExpansion(b, d.Onto);
            if (onto == null)
            {
                pos = Vector3.zero;
                rot = Quaternion.identity;
                return false;
            }
            pos = onto.position + onto.rotation * d.OntoOffset;
            rot = onto.rotation * Quaternion.Euler(d.OntoRotation);
            return true;
        }

        /// <summary>The frame's rotation at <see cref="CopyDefinition.At"/>: its yaw, then its tilt in its own axes.</summary>
        private static Quaternion AtRotation(BuiltExpansion b, CopyDefinition d) =>
            b.Root.transform.rotation * Quaternion.Euler(0f, d.At.Yaw, 0f) * Quaternion.Euler(d.Tilt);

        /// <summary>
        /// Writes a world pose of the frame into the definition. A copy placed by <see cref="CopyDefinition.At"/> keeps
        /// its turn around the vertical axis in <see cref="LocalPoint"/> and the rest in <see cref="CopyDefinition.Tilt"/>.
        /// </summary>
        internal static bool SetFramePose(BuiltExpansion b, CopyDefinition d, Vector3 pos, Quaternion rot, float scale)
        {
            if (string.IsNullOrEmpty(d.Onto))
            {
                var local = Quaternion.Inverse(b.Root.transform.rotation) * rot;
                float yaw = Mathf.Repeat(local.eulerAngles.y, 360f);
                d.At = new LocalPoint(b.Root.transform.InverseTransformPoint(pos), yaw);
                var tilt = Quaternion.Inverse(Quaternion.Euler(0f, yaw, 0f)) * local;
                // An upright pose keeps Tilt at zero, so the layer file stays as it was.
                d.Tilt = Quaternion.Angle(tilt, Quaternion.identity) < .01f ? Vector3.zero : tilt.eulerAngles;
            }
            else
            {
                var onto = FindInExpansion(b, d.Onto);
                if (onto == null)
                {
                    Core.Log.Error($"copies: '{b.Id}' '{d.Id}': '{d.Onto}' is gone; the pose is not written into the definition");
                    return false;
                }
                d.OntoOffset = Quaternion.Inverse(onto.rotation) * (pos - onto.position);
                d.OntoRotation = (Quaternion.Inverse(onto.rotation) * rot).eulerAngles;
            }
            d.Scale = scale;
            return true;
        }

        /// <summary>Takes a copy out and builds it again from its definition, after a turn or a new scale.</summary>
        internal static Placed Rebuild(Placed p, string why)
        {
            var b = p.Expansion;
            var d = p.Built.Def;
            string owner = Lifecycle.Layers.OwnerLabel(p.LayerOwner);
            Revert(p);
            var placed = ApplyOne(b, d, owner, p.LayerOwner);
            if (placed == null) Core.Log.Error($"copies: rebuild ({why}) of '{b.Id}' '{d.Id}' failed; the copy is missing until the world is rebuilt");
            Lifecycle.WorldStates.ReplaceCopy(p, placed);
            return placed;
        }

        public static void Clear()
        {
            All.Clear();
            Parts.Clear();
            AnchorCells.Clear();
            Models.Clear();
            _nextFind = 0f;
        }
    }
}
