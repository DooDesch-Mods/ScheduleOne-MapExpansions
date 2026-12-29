using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.Persistence.Datas;
using Il2CppScheduleOne.Persistence.Loaders;
using MapExpansions.Navigation;
using MapExpansions.World;
using UnityEngine;

namespace MapExpansions.Lifecycle
{
    internal static class WorldStates
    {
        /// <summary>What stands in the world for one expansion's state. <see cref="Active"/> always holds it, also half built.</summary>
        private sealed class Applied
        {
            internal BuiltExpansion Expansion;
            internal WorldStateDefinition State;
            internal readonly List<ObjectRule> Rules = new();
            internal readonly List<StateCuts.Lease> Cuts = new();
            internal readonly List<StateDetails.Lease> Details = new();
            internal readonly List<StateHoles.Lease> Holes = new();
            internal readonly List<StatePaint.Lease> Paints = new();
            internal readonly List<ObjectMoves.Lease> Moves = new();
            internal readonly List<MainCopies.Placed> Copies = new();
            internal readonly List<PropertyExtensionLease> Properties = new();
            internal readonly HashSet<IntPtr> DetachedColliders = new();
            internal PropertyNavigation.StateBake Navigation;
            /// <summary>
            /// The state is not whole: its build has not finished or its removal has started. It never counts as applied,
            /// and the next apply of any id first removes what is left of it.
            /// </summary>
            internal bool Broken;
            internal string Timing = "";

            internal void CheckRemovable(Carried carry)
            {
                var leaving = Properties.Where(p => !carry.Properties.Contains(p)).ToList();
                foreach (var p in leaving) p.CheckRemovable();
                foreach (var (lease, def) in carry.Reshapes) lease.CheckReshape(def);
                PropertyDocks.CheckRemovalOrder(leaving.SelectMany(p => p.Docks));
            }

            /// <summary>
            /// Removes everything except what <paramref name="carry"/> keeps. Each part leaves its list once it is gone,
            /// so a removal that fails can be repeated and resumes where it stopped.
            /// </summary>
            internal void Remove(Carried carry)
            {
                var errors = new List<Exception>();
                try { World.WeatherCover.RemoveState(CoverOwner(Expansion, State)); }
                catch (Exception e) { errors.Add(e); }
                try
                {
                    Navigation?.Dispose();
                    Navigation = null;
                }
                catch (Exception e) { errors.Add(e); }
                for (int i = Properties.Count - 1; i >= 0; i--)
                {
                    if (carry.Properties.Contains(Properties[i])) continue;
                    try
                    {
                        Properties[i].Dispose();
                        Properties.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                // A surface of a lease that could not go still stands on its copy, so the geometry waits for the retry.
                if (errors.Count > 0) throw new AggregateException($"state '{State.Id}' could not remove its property effects", errors);
                for (int i = Copies.Count - 1; i >= 0; i--)
                {
                    if (carry.Copies.Contains(Copies[i])) continue;
                    try
                    {
                        MainCopies.Revert(Copies[i]);
                        Copies.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                for (int i = Moves.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        Moves[i].Dispose();
                        Moves.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                for (int i = Details.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        Details[i].Dispose();
                        Details.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                for (int i = Holes.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        Holes[i].Dispose();
                        Holes.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                for (int i = Paints.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        Paints[i].Dispose();
                        Paints.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                for (int i = Cuts.Count - 1; i >= 0; i--)
                {
                    if (carry.Cuts.Contains(Cuts[i])) continue;
                    try
                    {
                        Cuts[i].Dispose();
                        Cuts.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                for (int i = Rules.Count - 1; i >= 0; i--)
                {
                    if (carry.Rules.Any(k => ReferenceEquals(k.Current, Rules[i]))) continue;
                    try
                    {
                        // Only reversible rules pass validation, so -1 means this rule has nothing left to take back.
                        if (ObjectRules.Revert(Expansion, Rules[i]) < 0)
                            Core.Log.Warning($"world state: '{Expansion.Id}/{State.Id}' rule '{Rules[i].Key}' was not applied; nothing to revert");
                        Rules.RemoveAt(i);
                    }
                    catch (Exception e) { errors.Add(e); }
                }
                // A kept cut still holds its source colliders off, so they stay out of their groups for the next state.
                DetachedColliders.ExceptWith(carry.HeldColliders);
                try { ColliderKeepAlive.Restore(DetachedColliders); }
                catch (Exception e) { errors.Add(e); }
                Physics.SyncTransforms();
                if (errors.Count > 0) throw new AggregateException($"state '{State.Id}' could not remove all its effects", errors);
            }
        }

        /// <summary>What a transition keeps standing, in the order of the state it comes from.</summary>
        private sealed class Carried
        {
            internal static readonly Carried Nothing = new();
            internal readonly List<PropertyExtensionLease> Properties = new();
            /// <summary>Kept extensions that the next state changes in their tiles or own surfaces, with that definition.</summary>
            internal readonly List<(PropertyExtensionLease lease, PropertyExtensionDefinition def)> Reshapes = new();
            internal readonly List<MainCopies.Placed> Copies = new();
            internal readonly List<StateCuts.Lease> Cuts = new();
            /// <summary>Hiding rules whose holds pass to the equal rule of the next state.</summary>
            internal readonly List<KeptRule> Rules = new();
            /// <summary>Source colliders the kept cuts and rules switched off.</summary>
            internal readonly HashSet<IntPtr> HeldColliders = new();
            /// <summary>The main-world sources of the next state's new copies, when the plan already looked them up.</summary>
            internal MainCopies.MainLookup Lookup;
            /// <summary>The state <see cref="Lookup"/> was made for; a rollback to the previous state looks up its own.</summary>
            internal WorldStateDefinition LookupState;
        }

        private sealed class KeptRule
        {
            internal string Signature;
            /// <summary>The rule that holds the objects now; it changes when a state takes the holds over.</summary>
            internal ObjectRule Current;
        }

        private static readonly ObjectEffect[] HoldingEffects = { ObjectEffect.Hide, ObjectEffect.NoCollision, ObjectEffect.Remove };

        private static readonly Dictionary<string, string> Selections = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Applied> Active = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> Failures = new(StringComparer.Ordinal);
        private static readonly Dictionary<(string expansion, string state), WorldStateDefinition> Definitions = new();
        private static readonly HashSet<string> UnplacedDormantLogged = new(StringComparer.Ordinal);

        /// <summary>The property extensions of every known state, built or not.</summary>
        internal static IEnumerable<(string expansion, PropertyExtensionDefinition extension)> AllPropertyExtensions() =>
            Definitions.SelectMany(d => d.Value.PropertyExtensions.Select(p => (d.Key.expansion, p)));

        internal static string Desired(string id) => Selections.TryGetValue(id, out var value) ? value : null;
        internal static bool IsApplied(string id) => BuildPipeline.Get(id) != null && !Failures.ContainsKey(id) &&
            (Desired(id) == null ? !Active.ContainsKey(id) : Active.TryGetValue(id, out var a) && !a.Broken && a.State.Id == Desired(id));

        /// <summary>The state as it is built now: code, its embedded layer and the expansion layer's section.</summary>
        internal static WorldStateDefinition Definition(string id, string stateId) =>
            stateId != null && Definitions.TryGetValue((id, stateId), out var d) ? d : null;

        /// <summary>The id of the state that stands whole in the world, or null.</summary>
        internal static string ActiveState(string id) => Active.TryGetValue(id, out var a) && !a.Broken ? a.State.Id : null;

        /// <summary>
        /// Resolves every state of <paramref name="def"/> again with its section in <paramref name="root"/> and records
        /// the section's entries in <paramref name="record"/>. A state whose section breaks a rule keeps its previous
        /// form; the section stays in the layer as it is written. What stands in the world changes only on the next apply.
        /// </summary>
        /// <param name="live">The world stands already, so networked parts were reserved with the previous forms.</param>
        /// <returns>How many states kept their previous form because their section broke a rule.</returns>
        internal static int Reresolve(ExpansionDefinition def, JsonNode root, Layers.State record, string why, bool live = false)
        {
            var sectionIds = Layers.StateSectionIds(root).ToList();
            if (def.WorldStates.Count == 0)
            {
                if (sectionIds.Count > 0)
                    Core.Log.Warning($"layer ({why}): '{def.Id}' has sections for states {string.Join(", ", sectionIds)} but no world states; they are left out");
                return 0;
            }
            var known = new HashSet<string>(def.WorldStates.Where(s => s != null).Select(s => s.Id), StringComparer.Ordinal);
            foreach (var unknown in sectionIds.Where(x => !known.Contains(x)))
            {
                Core.Log.Warning($"layer ({why}): '{def.Id}' has a section for state '{unknown}', which the expansion does not have; it stays in the layer unused");
                if (record != null) record.RawStates[unknown] = Layers.CloneSection(Layers.StateSection(root, unknown));
            }
            var permanentDocks = new Dictionary<(string extension, string dock), (string property, int index)>();
            int laid = 0, kept = 0;
            foreach (var source in def.WorldStates)
            {
                if (source == null) continue;
                if (!Definitions.TryGetValue((def.Id, source.Id), out var previous))
                {
                    Core.Log.Warning($"layer ({why}): '{def.Id}' state '{source.Id}' did not pass validation; its section is not read");
                    continue;
                }
                var section = Layers.StateSection(root, source.Id);
                if (record != null) Layers.ForgetState(record, source.Id);
                var got = new Layers.State();
                var problems = new List<string>();
                WorldStateDefinition state = null;
                try
                {
                    state = Layers.ResolveState(def, source, section, got);
                    CheckState(def, state, problems, permanentDocks);
                }
                catch (Exception e) { problems.Add(e.Message); }
                if (problems.Count > 0)
                {
                    kept++;
                    Core.Log.Error($"layer ({why}): '{def.Id}' state '{source.Id}' with its layer section breaks the rules of a state, so it keeps its previous form: {string.Join("; ", problems)}");
                    if (section != null && record != null) record.RawStates[source.Id] = Layers.CloneSection(section);
                    continue;
                }
                if (live) WarnNetworkChange(def.Id, state);
                Definitions[(def.Id, source.Id)] = state;
                if (record != null) Layers.Merge(record, got);
                if (section != null) laid++;
            }
            if (laid > 0 || kept > 0 || sectionIds.Count > 0)
                Core.Log.Msg($"layer ({why}): '{def.Id}' states resolved, {laid} with a layer section, {kept} kept their previous form");
            return kept;
        }

        /// <summary>Key scopes of the networked state copies reserved at the last world build, per expansion.</summary>
        private static readonly Dictionary<string, HashSet<string>> ReservedScopes = new(StringComparer.Ordinal);

        /// <summary>
        /// A networked state copy whose form changed gets a key no peer reserved when the world was built. The host and
        /// its clients agree on it again only after each of them builds the world with the same layer.
        /// </summary>
        private static void WarnNetworkChange(string id, WorldStateDefinition next)
        {
            ReservedScopes.TryGetValue(id, out var reserved);
            foreach (var c in next.Copies)
            {
                if (c.VisualOnly || !string.IsNullOrEmpty(c.Prefab)) continue;
                if (reserved != null && reserved.Contains(World.MainCopies.StateKeyScope(c))) continue;
                Core.Log.Warning($"world state: '{id}/{next.Id}' networked copy '{c.Id}' changed while the world stands; in co-op every peer needs the same layer and a new world build before its parts match");
            }
        }

        /// <summary>
        /// Lays the state sections of <paramref name="json"/> over the expansion's states and builds the standing state
        /// again from them. Entries outside the sections are not read here; they wait for the next world build.
        /// </summary>
        internal static bool Restate(string id, string json, string from, string why, out string error)
        {
            error = null;
            var b = BuildPipeline.Get(id);
            if (b == null)
            {
                error = $"world state ({why}): '{id}' is not built";
                Core.Log.Error(error);
                return false;
            }
            var root = Layers.Parse(b.Definition, json, from);
            if (root == null)
            {
                error = $"world state ({why}): the layer of '{id}' from {from} cannot be read; the states stay as they are";
                Core.Log.Error(error);
                return false;
            }
            int kept = Reresolve(b.Definition, root, Layers.StateOf(id), why, live: true);
            string broken = kept > 0 ? $"{kept} states kept their previous form, see the error above" : null;
            if (!Active.ContainsKey(id))
            {
                Core.Log.Msg($"world state ({why}): '{id}' is dormant; the new forms are built when a state is applied");
                error = broken;
                return broken == null;
            }
            if (!Reapply(id, why, out error)) return false;
            error = broken;
            return broken == null;
        }

        internal static IEnumerable<string> Validate(ExpansionDefinition def)
        {
            var errors = new List<string>();
            if (def.WorldStates.Count > 0 && def.HasSource) errors.Add("switchable world states require Source=null");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var permanentDocks = new Dictionary<(string extension, string dock), (string property, int index)>();
            foreach (var source in def.WorldStates)
            {
                if (source == null || string.IsNullOrWhiteSpace(source.Id) || !ids.Add(source.Id))
                { errors.Add("world state has a missing or repeated id"); continue; }
                try
                {
                    var state = Layers.ResolveState(def, source);
                    CheckState(def, state, errors, permanentDocks);
                    Definitions[(def.Id, state.Id)] = state;
                }
                catch (Exception e) { errors.Add($"state '{source.Id}' cannot be resolved: {e.Message}"); }
            }
            return errors;
        }

        /// <summary>Checks one resolved state; each problem goes into <paramref name="errors"/>.</summary>
        /// <param name="permanentDocks">Dock slots of the states checked before; a dock keeps its slot in every state.</param>
        private static void CheckState(ExpansionDefinition def, WorldStateDefinition state, List<string> errors,
            Dictionary<(string extension, string dock), (string property, int index)> permanentDocks)
        {
            var ruleIds = new HashSet<string>();
            foreach (var rule in state.Rules)
            {
                if (!ObjectRules.CanRevert(rule.Effect) && rule.Effect is not (ObjectEffect.Cut or ObjectEffect.CutCollision or ObjectEffect.ClearDetails or ObjectEffect.Paint or ObjectEffect.CutHoles)) errors.Add($"state '{state.Id}' uses irreversible rule {rule.Effect}");
                if (rule.Side != WorldSide.Main) errors.Add($"state '{state.Id}' rule must select the main world");
                rule.Key = string.IsNullOrEmpty(rule.Id) ? rule.MadeId() : rule.Id;
                if (!ruleIds.Add(rule.Key)) errors.Add($"state '{state.Id}' repeats rule '{rule.Key}'");
            }
            var copyIds = new HashSet<string>();
            foreach (var copy in state.Copies)
            {
                if (string.IsNullOrEmpty(copy.Id) || !copyIds.Add(copy.Id)) errors.Add($"state '{state.Id}' has a missing or repeated copy id");
                if (!string.IsNullOrEmpty(copy.Resource) && !copy.VisualOnly) errors.Add($"state '{state.Id}' resource copies require VisualOnly=true");
                if (!string.IsNullOrEmpty(copy.Prefab)) errors.Add($"state '{state.Id}' prefabs require a network lifecycle and cannot be switched locally");
                if (copy.TemplateSide != WorldSide.Main) errors.Add($"state '{state.Id}' copy must use the main world");
            }
            var moveIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var move in state.Moves)
            {
                if (move == null || string.IsNullOrEmpty(move.Id) || !moveIds.Add(move.Id)) errors.Add($"state '{state.Id}' has a missing or repeated move id");
                else if (string.IsNullOrEmpty(move.Path)) errors.Add($"state '{state.Id}' move '{move.Id}' needs a path");
            }
            // Box id to "is a block", per copy a surface can stand on. A state's copy goes before the expansion's.
            var bindable = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
            foreach (var copy in state.Copies.Concat(def.Copies))
                if (!string.IsNullOrEmpty(copy.Id) && !bindable.ContainsKey(copy.Id))
                    bindable[copy.Id] = copy.Boxes.GroupBy(x => x.Id ?? "").ToDictionary(g => g.Key, g => g.First().Kind == BoxKind.Block);
            var extensions = new HashSet<string>();
            var dockSlots = new HashSet<(string property, int index)>();
            foreach (var p in state.PropertyExtensions)
            {
                if (string.IsNullOrEmpty(p.Id) || !extensions.Add(p.Id) || string.IsNullOrEmpty(p.PropertyCode))
                    errors.Add($"state '{state.Id}' property extension needs unique id and property code");
                if (p.GridIndex < 0) errors.Add($"state '{state.Id}' grid index is negative");
                if (p.GridOrigin is Vector3 origin && !(float.IsFinite(origin.x) && float.IsFinite(origin.y) && float.IsFinite(origin.z)))
                    errors.Add($"state '{state.Id}' extension '{p.Id}' grid origin is not a finite point");
                if (p.Tiles.Select(x => (x.X, x.Y)).Distinct().Count() != p.Tiles.Count)
                    errors.Add($"state '{state.Id}' repeats tile coordinates");
                var fixtureIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var fixture in p.Fixtures)
                {
                    if (fixture == null || string.IsNullOrEmpty(fixture.Id) || !fixtureIds.Add(fixture.Id))
                        errors.Add($"state '{state.Id}' extension '{p.Id}' has a missing or repeated fixture id");
                    else if (string.IsNullOrEmpty(fixture.Path)) errors.Add($"state '{state.Id}' fixture '{fixture.Id}' needs a path");
                    else if (fixture.Tiles.Count == 0 || fixture.Tiles.Select(x => (x.X, x.Y)).Distinct().Count() != fixture.Tiles.Count)
                        errors.Add($"state '{state.Id}' fixture '{fixture.Id}' needs at least one tile and no repeated coordinate");
                }
                var surfaces = new HashSet<string>();
                foreach (var surface in p.Surfaces)
                {
                    if (string.IsNullOrEmpty(surface.Id) || !surfaces.Add(surface.Id) || surface.ValidFaces.Count == 0)
                        errors.Add($"state '{state.Id}' surface needs unique id and valid faces");
                    if (string.IsNullOrEmpty(surface.CopyId) && !ValidBounds(surface.Bounds))
                        errors.Add($"state '{state.Id}' standalone surface '{surface.Id}' has invalid bounds");
                    var binding = WorldStatePlan.SurfaceBindingError(surface.Id, surface.CopyId, surface.BoxId, bindable);
                    if (binding != null) errors.Add($"state '{state.Id}' {binding}");
                }
                foreach (var bounds in p.Bounds)
                    if (!ValidBounds(bounds)) errors.Add($"state '{state.Id}' has invalid property bounds");
                var dockIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var dock in p.Docks)
                {
                    foreach (var cause in PropertyDocks.Validate(dock)) errors.Add($"state '{state.Id}' property '{p.PropertyCode}': {cause}");
                    if (dock != null && !PropertyDocks.HasPlacement(dock))
                        Core.Log.Warning($"validate: '{def.Id}' state '{state.Id}' dock '{dock.Id}' has no At yet; applying the state fails until it is set");
                    if (dock != null && (!dockIds.Add(dock.Id ?? "") || !dockSlots.Add((p.PropertyCode, dock.Index))))
                        errors.Add($"state '{state.Id}' repeats a dock ID or permanent property slot");
                    if (dock != null && !string.IsNullOrEmpty(dock.Id))
                    {
                        var key = (p.Id, dock.Id);
                        var slot = (p.PropertyCode, dock.Index);
                        if (permanentDocks.TryGetValue(key, out var prior) && prior != slot)
                            errors.Add($"state '{state.Id}' changes the permanent slot of dock '{p.Id}/{dock.Id}'");
                        else permanentDocks[key] = slot;
                    }
                }
            }
            if (state.NavigationAgents.Any(string.IsNullOrWhiteSpace) || state.NavigationAgents.Distinct(StringComparer.Ordinal).Count() != state.NavigationAgents.Count)
                errors.Add($"state '{state.Id}' navigation agent names must be non-empty and unique");
            if (state.NavigationAgents.Count > 0 && !state.NavigationBounds.HasValue)
                errors.Add($"state '{state.Id}' declares navigation agents without a navigation volume");
            if (state.NavigationBounds.HasValue && (!ValidBounds(state.NavigationBounds.Value) || state.NavigationProbes.Count < 2))
                errors.Add($"state '{state.Id}' navigation needs valid bounds and at least two doorway probes");
            if (state.NavigationExistingFloor.Count > 0 && !state.NavigationBounds.HasValue)
                errors.Add($"state '{state.Id}' declares existing floor without a navigation volume");
            else if (state.NavigationExistingFloor.Any(f => !ValidBounds(f) || !f.Intersects(state.NavigationBounds.Value)))
                errors.Add($"state '{state.Id}' existing floor boxes must be valid and lie in the navigation volume");
            if (state.WeatherCover.Any(c => !ValidBounds(c)))
                errors.Add($"state '{state.Id}' weather cover boxes must be valid");
        }

        private static bool ValidBounds(Bounds b) => b.size.x > 0f && b.size.y > 0f && b.size.z > 0f &&
            float.IsFinite(b.center.x) && float.IsFinite(b.center.y) && float.IsFinite(b.center.z) &&
            float.IsFinite(b.size.x) && float.IsFinite(b.size.y) && float.IsFinite(b.size.z);

        internal static bool TrySet(string id, string stateId, out string error)
        {
            error = null;
            var def = Registry.GetDefinition(id);
            if (def == null || Registry.GetState(id) == ExpansionState.Rejected)
            { error = $"expansion '{id}' is unknown or rejected"; Core.Log.Error(error); return false; }
            if (string.IsNullOrEmpty(stateId)) stateId = null;
            if (stateId != null && !Definitions.ContainsKey((id, stateId)))
            { error = $"expansion '{id}' has no state '{stateId}'"; Core.Log.Error(error); return false; }
            if (BuildPipeline.Get(id) == null)
            {
                Selections[id] = stateId;
                Core.Log.Msg($"world state: '{id}' selected '{stateId ?? "dormant"}', waiting for world placement");
                return true;
            }
            return Apply(id, stateId, out error);
        }

        /// <summary>Which parts of <paramref name="previous"/> stand unchanged in <paramref name="next"/>.</summary>
        private static Carried PlanCarry(Applied previous, WorldStateDefinition next)
        {
            if (previous == null || next == null) return Carried.Nothing;
            var plan = WorldStatePlan.Plan(
                // A half-built state reshapes nothing: its leases may stand half changed.
                previous.Properties.Select(p => new WorldStatePlan.Extension(p.ExtensionId, p.Signature, p.CarrierCopies, p.Damaged, previous.Broken ? null : p.Frame)),
                previous.Copies.Where(c => c.Built.Local != null).Select(c => new WorldStatePlan.Copy(c.Built.Def.Id, c.StateSignature)),
                next.PropertyExtensions.Select(p => new WorldStatePlan.Extension(p.Id, WorldStateSignatures.Of(p), WorldStateSignatures.Carriers(p), frame: WorldStateSignatures.Frame(p))),
                next.Copies.Select(c => new WorldStatePlan.Copy(c.Id, WorldStateSignatures.Of(c))));
            var carry = new Carried();
            carry.Properties.AddRange(previous.Properties.Where(p => plan.Extensions.Contains(p.ExtensionId)));
            foreach (var p in carry.Properties.Where(p => plan.Reshaped.Contains(p.ExtensionId)))
                carry.Reshapes.Add((p, next.PropertyExtensions.First(d => d.Id == p.ExtensionId)));
            carry.Copies.AddRange(previous.Copies.Where(c => plan.Copies.Contains(c.Built.Def.Id)));
            // Cutting the same walls again took about half a second per rule on every night of a build stage. A cut
            // touches only main-world geometry and hangs its replacements on the expansion root, so it can stay.
            // A half-built state keeps nothing of its cuts.
            if (!previous.Broken)
            {
                var wanted = next.Rules.Where(r => r.Effect is ObjectEffect.Cut or ObjectEffect.CutCollision)
                    .Select(WorldStateSignatures.OfCut).ToList();
                foreach (var lease in previous.Cuts)
                {
                    if (lease.Signature == null || !wanted.Remove(lease.Signature)) continue;
                    carry.Cuts.Add(lease);
                    foreach (var (collider, _, _, _) in lease.Colliders)
                        if (collider != null) carry.HeldColliders.Add(collider.Pointer);
                }
                KeepHoldingRules(previous, next, plan.Copies, carry);
            }
            return carry;
        }

        // Switching the same trees and walls on and off again cost about a second on every night between two build
        // stages. A hiding rule that the next state has unchanged keeps its holds, unless a new copy of the next state
        // copies an object it holds off: copies are taken from the main world as it stands.
        private static void KeepHoldingRules(Applied previous, WorldStateDefinition next, IReadOnlyCollection<string> keptCopies, Carried carry)
        {
            var wanted = next.Rules.Where(r => HoldingEffects.Contains(r.Effect)).Select(WorldStateSignatures.OfHold).ToList();
            if (wanted.Count == 0) return;
            var fresh = next.Copies.Where(c => !keptCopies.Contains(c.Id)).ToList();
            var dropped = previous.Cuts.Where(c => !carry.Cuts.Contains(c)).ToList();
            HashSet<IntPtr> sources = null;
            foreach (var rule in previous.Rules)
            {
                if (!HoldingEffects.Contains(rule.Effect)) continue;
                string signature = WorldStateSignatures.OfHold(rule);
                if (!wanted.Contains(signature)) continue;
                var held = ObjectRules.Held(previous.Expansion.Id, rule);
                // A cut that ran first switched the target off, so the rule only counts it (it does not hold it off itself).
                // When that cut goes, it switches the target on again; the rule has to switch it off in the next state. A
                // target the rule switched off before the cut stays off when the cut goes, so the rule keeps it.
                var underDropped = held.FirstOrDefault(h => !ObjectRules.HoldsOff(h.Key) && dropped.Any(lease => lease.Holds(h.Key)));
                if (underDropped.Key != IntPtr.Zero)
                {
                    Core.Log.Msg($"world state: '{previous.Expansion.Id}' rule '{rule.Key}' is applied again: a cut that goes with '{previous.State.Id}' holds " +
                                 $"'{(underDropped.Target != null ? MeshCarver.Path(underDropped.Target.transform) : "a removed object")}' off");
                    continue;
                }
                if (fresh.Count > 0)
                {
                    if (carry.Lookup == null)
                    {
                        carry.Lookup = MainCopies.LookupFor(fresh);
                        carry.LookupState = next;
                    }
                    sources ??= new HashSet<IntPtr>(MainCopies.MainSources(fresh, carry.Lookup).Select(t => t.Pointer));
                    var copied = held.FirstOrDefault(h => h.Target != null && UnderAny(h.Target.transform, sources)).Target;
                    if (copied != null)
                    {
                        Core.Log.Msg($"world state: '{previous.Expansion.Id}' rule '{rule.Key}' is applied again: a new copy of '{next.Id}' copies '{MeshCarver.Path(copied.transform)}', which it holds off");
                        continue;
                    }
                }
                wanted.Remove(signature);
                carry.Rules.Add(new KeptRule { Signature = signature, Current = rule });
                foreach (var (key, _) in held)
                    if (previous.DetachedColliders.Contains(key)) carry.HeldColliders.Add(key);
            }
        }

        private static bool UnderAny(Transform t, HashSet<IntPtr> roots)
        {
            for (var p = t; p != null; p = p.parent)
                if (roots.Contains(p.Pointer)) return true;
            return false;
        }

        // Each kept rule's holds pass to the first equal rule of the state, before anything else is built, so a failed
        // build removes them with the rest.
        private static HashSet<ObjectRule> TakeKeptRules(Applied result, Carried carry)
        {
            var taken = new HashSet<ObjectRule>();
            var b = result.Expansion;
            foreach (var kept in carry.Rules)
            {
                var rule = result.State.Rules.FirstOrDefault(r => !taken.Contains(r) && HoldingEffects.Contains(r.Effect) &&
                                                                  WorldStateSignatures.OfHold(r) == kept.Signature);
                if (rule == null) throw new InvalidOperationException($"state '{result.State.Id}' has no rule for the kept rule '{kept.Current.Key}'");
                if (!ObjectRules.Rekey(b.Id, kept.Current, rule))
                    throw new InvalidOperationException($"state '{result.State.Id}': the kept rule '{kept.Current.Key}' holds nothing any more");
                kept.Current = rule;
                taken.Add(rule);
                result.Rules.Add(rule);
            }
            return taken;
        }

        /// <summary>Fills a new state around what stands already. On an exception the caller removes what got built.</summary>
        private static void Populate(Applied result, Carried carry)
        {
            var b = result.Expansion;
            var state = result.State;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string owner = "state:" + state.Id;
            foreach (var kept in carry.Copies)
            {
                kept.LayerOwner = owner;
                kept.Built.Def = state.Copies.First(c => c.Id == kept.Built.Def.Id);
                result.Copies.Add(kept);
            }
            // Kept extensions stay ahead of new ones: removal runs backwards, which frees appended dock slots first.
            result.Properties.AddRange(carry.Properties);
            var takenRules = TakeKeptRules(result, carry);

            // Copy the original source state before rules hide or cut it. Rules use the existing main-world index.
            var fresh = state.Copies.Where(c => carry.Copies.All(k => k.Built.Def.Id != c.Id)).ToList();
            var lookup = fresh.Count == 0 ? null
                : carry.Lookup != null && ReferenceEquals(carry.LookupState, state) ? carry.Lookup : MainCopies.LookupFor(fresh);
            long lookupMs = clock.ElapsedMilliseconds;
            // The slow parts of a transition, for the split line after it.
            var slow = new List<string>();
            foreach (var c in fresh)
            {
                long copyAt = clock.ElapsedMilliseconds;
                var placed = MainCopies.ApplyOne(b, c, $"state '{state.Id}'", owner, lookup);
                if (placed == null) throw new InvalidOperationException($"state '{state.Id}' copy '{c.Id}' was not built; see copy error above");
                placed.StateSignature = WorldStateSignatures.Of(c);
                result.Copies.Add(placed);
                long copyMs = clock.ElapsedMilliseconds - copyAt;
                if (copyMs >= 15) slow.Add($"copy {c.Id} {copyMs}");
            }
            long copiesMs = clock.ElapsedMilliseconds;

            var offColliders = new HashSet<IntPtr>();
            // The kept cuts' colliders are still held from the previous state; the lease takes them over without a new scan.
            result.DetachedColliders.UnionWith(carry.HeldColliders);
            var keptCuts = new List<StateCuts.Lease>(carry.Cuts);
            // A full pass over the world for every rule would stall the game for seconds on each state change.
            var mainNearby = state.Rules.Count > 0 && BuildPipeline.Index != null ? BuildPipeline.Index.MainSnapshot() : null;
            slow.Add($"bounds snapshot {clock.ElapsedMilliseconds - copiesMs}");
            foreach (var r in state.Rules)
            {
                long ruleAt = clock.ElapsedMilliseconds;
                try { ApplyRule(r); }
                finally
                {
                    long ruleMs = clock.ElapsedMilliseconds - ruleAt;
                    if (ruleMs >= 15) slow.Add($"{r.Effect} {r.Key} {ruleMs}");
                }
            }
            long rulesOnlyMs = clock.ElapsedMilliseconds;

            void ApplyRule(ObjectRule r)
            {
                if (takenRules.Contains(r)) return;
                if (r.Effect is ObjectEffect.Cut or ObjectEffect.CutCollision)
                {
                    string signature = WorldStateSignatures.OfCut(r);
                    var kept = keptCuts.FirstOrDefault(k => k.Signature == signature);
                    if (kept != null)
                    {
                        keptCuts.Remove(kept);
                        result.Cuts.Add(kept);
                        return;
                    }
                    var lease = StateCuts.Apply(b, BuildPipeline.Index, r, offColliders, mainNearby);
                    lease.Signature = signature;
                    result.Cuts.Add(lease);
                    return;
                }
                if (r.Effect == ObjectEffect.ClearDetails)
                {
                    result.Details.Add(StateDetails.Apply(b, BuildPipeline.Index, r, $"'{b.Id}/{state.Id}' rule '{r.Key}'"));
                    return;
                }
                if (r.Effect == ObjectEffect.CutHoles)
                {
                    StateHoles.Apply(b, BuildPipeline.Index, r, $"'{b.Id}/{state.Id}' rule '{r.Key}'", result.Holes);
                    return;
                }
                if (r.Effect == ObjectEffect.Paint)
                {
                    result.Paints.Add(StatePaint.Apply(b, BuildPipeline.Index, r, $"'{b.Id}/{state.Id}' rule '{r.Key}'"));
                    return;
                }
                result.Rules.Add(r);
                ObjectRules.ApplyState(b, BuildPipeline.Index, r, offColliders, mainNearby);
                if (ObjectRules.AppliedTargets(b.Id, r) == 0)
                    throw new InvalidOperationException($"state '{state.Id}' rule '{r.Key}' matched no applicable targets");
            }
            ColliderKeepAlive.DetachForState(offColliders, result.DetachedColliders);
            // Before the bake, so that navigation sees a moved object where it now stands.
            foreach (var move in state.Moves)
            {
                var moved = ObjectMoves.Apply(b.Id + "/" + state.Id, move);
                if (moved != null) result.Moves.Add(moved);
            }
            Physics.SyncTransforms();
            long rulesMs = clock.ElapsedMilliseconds;
            slow.Add($"detach, moves and sync {rulesMs - rulesOnlyMs}");

            foreach (var p in state.PropertyExtensions)
            {
                var standing = carry.Properties.FirstOrDefault(k => k.ExtensionId == p.Id);
                if (standing == null) result.Properties.Add(PropertyExtensions.Apply(b.Id, p));
                // A kept lease built from another form of this extension changes in place; a rollback changes it back.
                else if (standing.Signature != WorldStateSignatures.Of(p)) PropertyExtensions.Reshape(b.Id, standing, p);
            }
            long propertiesMs = clock.ElapsedMilliseconds;

            if (state.NavigationBounds.HasValue)
            {
                // Native NPCMovement disables agents on pure clients; the host owns routes and movement.
                // Every peer still completes the same geometry and property-effect checks before its ACK.
                if (Il2CppFishNet.InstanceFinder.IsClient && !Il2CppFishNet.InstanceFinder.IsServer)
                    Core.Log.Msg($"world state: '{b.Id}/{state.Id}' geometry and property effects applied; NPC navigation is server-owned on this client");
                else
                    result.Navigation = PropertyNavigation.BakeState(b.Id + "/" + state.Id, state.NavigationBounds.Value, state.NavigationProbes, b.Root.transform, state.NavigationAgents, state.NavigationExistingFloor);
            }
            // The game's rain and its cover queries read a mask baked without this state's roofs; the world's own
            // colliders answer over the state's volume instead.
            Bounds? cover = state.NavigationBounds;
            foreach (var box in state.PropertyExtensions.SelectMany(p => p.Bounds).Concat(state.WeatherCover))
            {
                var grown = cover ?? box;
                grown.Encapsulate(box);
                cover = grown;
            }
            if (cover.HasValue) World.WeatherCover.AddState(CoverOwner(b, state), cover.Value);
            result.Timing = $"lookup {lookupMs} ms, {fresh.Count} copies {copiesMs - lookupMs} ms, {state.Rules.Count} rules {rulesMs - copiesMs} ms, " +
                            $"properties {propertiesMs - rulesMs} ms, navigation {clock.ElapsedMilliseconds - propertiesMs} ms; kept {carry.Copies.Count} copies, {carry.Cuts.Count} cuts, {carry.Rules.Count} rules, {carry.Properties.Count} extensions";
            Core.Log.Msg($"world state: '{b.Id}/{state.Id}' time split (ms): {string.Join(", ", slow)}");
        }

        /// <summary>
        /// Reserves the prefab slots of every networked copy any of the expansion's states can build, in definition order,
        /// so that host and clients give them the same ids whichever states they apply in which order.
        /// </summary>
        internal static void ReserveNetworkParts(BuiltExpansion b)
        {
            var copies = new List<CopyDefinition>();
            var scopes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in b.Definition.WorldStates)
            {
                if (source == null || !Definitions.TryGetValue((b.Id, source.Id), out var state))
                {
                    Core.Log.Warning($"world state: '{b.Id}' state '{source?.Id}' is not resolved; its networked copies get no reserved slot");
                    continue;
                }
                foreach (var c in state.Copies)
                    if (!c.VisualOnly && string.IsNullOrEmpty(c.Prefab) && scopes.Add(World.MainCopies.StateKeyScope(c))) copies.Add(c);
            }
            ReservedScopes[b.Id] = scopes;
            if (copies.Count == 0) return;
            World.MainCopies.Reserve(b, copies);
        }

        private static string CoverOwner(BuiltExpansion b, WorldStateDefinition state) => $"'{b.Id}' world state {state.Id}";

        private static bool Fail(string id, string stateId, Exception cause, out string error)
        {
            error = $"world state '{id}/{stateId ?? "dormant"}' failed: {cause}";
            Failures[id] = error;
            Core.Log.Error(error);
            return false;
        }

        /// <param name="force">Builds the state again also when it stands already, after its definition changed.</param>
        private static bool Apply(string id, string stateId, out string error, bool force = false)
        {
            error = null;
            Active.TryGetValue(id, out var previous);
            if (!force && (previous == null ? stateId == null : !previous.Broken && previous.State.Id == stateId))
            {
                Selections[id] = stateId;
                Failures.Remove(id);
                if (stateId == null) MapExpansionsApi.RaiseWorldStateApplied(id, null);
                return true;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var b = BuildPipeline.Get(id);
            var next = stateId == null ? null : Definitions[(id, stateId)];
            if (next != null && b == null)
                return Fail(id, stateId, new InvalidOperationException("the expansion has no placed world"), out error);
            var carry = PlanCarry(previous, next);
            try
            {
                if (previous != null)
                {
                    // A refusal here leaves the old state whole. From the next line on it counts as broken until it is gone.
                    if (!previous.Broken) previous.CheckRemovable(carry);
                    previous.Broken = true;
                    previous.Remove(carry);
                    Active.Remove(id);
                }
            }
            catch (Exception e) { return Fail(id, stateId, e, out error); }
            long removeMs = clock.ElapsedMilliseconds;

            Applied building = null;
            try
            {
                if (next != null)
                {
                    building = new Applied { Expansion = b, State = next, Broken = true };
                    Active[id] = building;
                    Populate(building, carry);
                    building.Broken = false;
                }
            }
            catch (Exception e)
            {
                Fail(id, stateId, e, out error);
                Recover(id, building, previous, carry, ref error);
                return false;
            }
            Selections[id] = stateId;
            Failures.Remove(id);
            Core.Log.Msg($"world state: '{id}' applied '{stateId ?? "dormant"}' in {clock.ElapsedMilliseconds} ms (remove {removeMs} ms{(building == null ? "" : ", " + building.Timing)})");
            MapExpansionsApi.RaiseWorldStateApplied(id, stateId);
            return true;
        }

        /// <summary>
        /// Takes a failed build out and puts the previous state back around what the transition kept. Whatever cannot be
        /// removed stays in <see cref="Active"/> as broken, so the next apply removes it first. The failure stays recorded.
        /// </summary>
        private static void Recover(string id, Applied building, Applied previous, Carried carry, ref string error)
        {
            try
            {
                building.Remove(carry);
                Active.Remove(id);
            }
            catch (Exception cleanup)
            {
                error += $"; cleanup failed, the state stays broken: {cleanup}";
                Failures[id] = error;
                Core.Log.Error(error);
                return;
            }
            if (previous == null) return;
            var rollback = new Applied { Expansion = previous.Expansion, State = previous.State, Broken = true };
            Active[id] = rollback;
            try
            {
                Populate(rollback, carry);
                rollback.Broken = false;
                Core.Log.Warning($"world state: '{id}' restored previous state '{previous.State.Id}' after the failed transition");
            }
            catch (Exception failed)
            {
                error += $"; previous state restoration failed, the state stays broken: {failed}";
                Failures[id] = error;
                Core.Log.Error(error);
            }
        }

        /// <summary>
        /// Takes the standing state down and builds it from its current definition. Copies and extensions whose form did
        /// not change stay, as in any transition. Nothing an extension mod registered needs to be registered again.
        /// </summary>
        internal static bool Reapply(string id, string why, out string error)
        {
            if (!Active.TryGetValue(id, out var standing))
            {
                error = $"world state ({why}): '{id}' has no applied state to rebuild";
                Core.Log.Error(error);
                return false;
            }
            string stateId = standing.State.Id;
            Core.Log.Msg($"world state ({why}): rebuilding '{id}/{stateId}' from its current definition");
            return Apply(id, stateId, out error, force: true);
        }

        /// <summary>A copy the editor added to a standing state: it leaves with the state.</summary>
        internal static void TrackCopy(MainCopies.Placed p)
        {
            var stateId = Layers.StateOfOwner(p?.LayerOwner);
            if (stateId == null) return;
            if (!Active.TryGetValue(p.Expansion.Id, out var a) || a.State.Id != stateId)
            {
                Core.Log.Warning($"world state: copy '{p.Built.Def.Id}' of '{p.Expansion.Id}/{stateId}' was built while that state does not stand; a state change does not remove it");
                return;
            }
            if (a.Copies.Contains(p)) return;
            p.StateSignature = WorldStateSignatures.Of(p.Built.Def);
            a.Copies.Add(p);
        }

        /// <summary>A copy the editor took out of a standing state: the state no longer removes it.</summary>
        internal static void UntrackCopy(MainCopies.Placed p)
        {
            if (Layers.StateOfOwner(p?.LayerOwner) == null) return;
            if (Active.TryGetValue(p.Expansion.Id, out var a)) a.Copies.Remove(p);
        }

        /// <summary>A state copy was built again in place: the state holds the new one.</summary>
        internal static void ReplaceCopy(MainCopies.Placed old, MainCopies.Placed now)
        {
            var stateId = Layers.StateOfOwner(old?.LayerOwner);
            if (stateId == null || !Active.TryGetValue(old.Expansion.Id, out var a)) return;
            int i = a.Copies.IndexOf(old);
            if (i < 0) return;
            if (now == null)
            {
                a.Copies.RemoveAt(i);
                return;
            }
            now.StateSignature = old.StateSignature;
            a.Copies[i] = now;
        }

        internal static bool ApplyPending()
        {
            bool applied = true;
            foreach (var entry in Selections.ToArray())
                if (!Apply(entry.Key, entry.Value, out _)) applied = false;
            return applied;
        }

        private static void RequireApplied()
        {
            if (Selections.Count > 0 && Selections.Any(x => BuildPipeline.Get(x.Key) == null)) BuildPipeline.OnMainInitialized();
            foreach (var entry in Selections.ToArray())
            {
                if (IsApplied(entry.Key)) continue;
                if (BuildPipeline.Get(entry.Key) == null)
                {
                    // Dormant asks for nothing, so an expansion that failed to place cannot break property loading.
                    if (entry.Value == null)
                    {
                        if (UnplacedDormantLogged.Add(entry.Key))
                            Core.Log.Warning($"world state: '{entry.Key}' is dormant and has no placed expansion; property objects load without it");
                        continue;
                    }
                    var cause = $"world state '{entry.Key}/{entry.Value}' has no placed expansion before property objects load";
                    Failures[entry.Key] = cause;
                    Core.Log.Error(cause);
                    throw new InvalidOperationException(cause);
                }
                if (!Apply(entry.Key, entry.Value, out var error)) throw new InvalidOperationException(error);
            }
            if (Failures.Count > 0) throw new InvalidOperationException(string.Join("; ", Failures.Values));
        }

        internal static void ResetSelections()
        {
            Selections.Clear();
            Failures.Clear();
            SavedItemGuard.Reset();
            WorldStateReplication.Reset();
            Core.Log.Msg("world state: save selections reset in menu");
        }

        internal static void Teardown()
        {
            foreach (var item in Active.Values)
            {
                try { item.Navigation?.Dispose(); }
                catch (Exception e) { Core.Log.Error($"world state '{item.Expansion.Id}' navigation teardown failed: {e}"); }
                World.WeatherCover.RemoveState(CoverOwner(item.Expansion, item.State));
                // The objects go with the scene; their entries in the static GUIDManager do not.
                foreach (var property in item.Properties) property.ReleaseGuids();
            }
            Active.Clear();
            SkippedParts.Reset();
            UnplacedDormantLogged.Clear();
            StateCuts.Reset();
            StateDetails.Reset();
            StateHoles.Reset();
            StatePaint.Reset();
            ColliderKeepAlive.Reset();
        }

        // Both legacy folder saves and current dynamic saves must see the state before any object loader runs.
        [HarmonyPatch(typeof(PropertyLoader), nameof(PropertyLoader.Load), new[] { typeof(string) })]
        private static class BeforeLegacyPropertyObjects { private static void Prefix() => RequireApplied(); }

        [HarmonyPatch(typeof(PropertyLoader), nameof(PropertyLoader.Load), new[] { typeof(PropertyData), typeof(string) })]
        private static class BeforePropertyObjects { private static void Prefix() => RequireApplied(); }

        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save), new[] { typeof(string) })]
        private static class KeepFailedLoadSave
        {
            private static bool Prefix()
            {
                if (Failures.Count == 0) return !SavedItemGuard.BlockSave();
                Core.Log.Error("save blocked: required world state failed, preserving existing property object data: " + string.Join("; ", Failures.Values));
                return false;
            }
        }
    }
}
