#if DEBUG
using System.Collections;
using System.Globalization;
using HarmonyLib;
using DooDesch.Compat;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.FX;
using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Weather;
using MapExpansions.Lifecycle;
using MapExpansions.Regions;
using MapExpansions.Source;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MapExpansions.Debug
{
    /// <summary>
    /// Dev console commands for testing expansions. Compiled out of Release.
    ///
    /// mxstate                         state of every expansion, its connections, regions and navigation links
    /// mxcontacts [region]             the phone's contacts app on a region's tab (default 6); take the phone out first
    /// mxpacing                        replay a worker's seam crossings and a pacing NPC's through the pacing warning
    /// mxjoin hold seconds             host: a joining peer's snapshot acknowledgement counts only this long after its
    ///                                 join began, as on a slow client (0 = off)
    /// mxjoin quiet seconds            host: drop a joining peer after this long without word (0 = release value)
    /// mxwhere                         player position, region and the expansion under it
    /// mxtp x y z | id:location        teleport the player to a world point or to a named place of an expansion
    /// mxcam ex ey ez tx ty tz | off   park the camera at a world position looking at a world point
    /// mxframe [seconds]               frame time statistics over a sample window
    /// mxfind name [main|exp]          renderers whose name contains name
    /// mxfog [feature|volumetric] on|off the screen fog render feature, the volumetric fog, or both
    /// mxcover [sound on|off|enclosures] weather cover at the camera and its sound; sound off compares the unmuffled
    ///                                 rain, enclosures lists the game's enclosure boxes nearby
    /// mxcover log on|off              log every roof change of the camera, or only the first of each kind (default)
    /// mxcover mask x z                the game's rain mask and its CPU copy at x, z, and the world states written into it
    /// mxcover mask off|on             the game's baked rain mask only, or with the world states' roofs (default)
    /// mxcover mask spoil &lt;owner|off&gt;  overwrites a state's probe texel before each read-back, as an unseen writer would
    /// mxcover mask audit              per written world state, mask texels whose roof a fresh ray no longer finds, or finds higher
    /// mxcover audio                   every audio zone and the colliders it cached, destroyed ones named
    /// mxcoplanar x1 y1 z1 x2 y2 z2 [filter] surfaces in one plane that overlap and flicker against each other; a filter
    ///                                    ("a|b") also lists the vanilla pairs among its renderers
    /// mxtangents x1 y1 z1 x2 y2 z2    our own meshes in a world box without tangents (normal maps draw frayed on them)
    /// mxgrid code [check]             a property's grids with their tiles' extent; check probes every outer edge
    /// mxgrid code at x y z            which tile of each grid lies under a world point
    /// mxgrid code tiles               per grid: tiles their coordinate does not find, tiles with a wall or fixture in them
    /// mxsave code [use]               the property's save points; use presses the first one
    /// mxbox x0 y0 z0 x1 y1 z1 [filter] renderers and colliders whose bounds meet a world box, with their paths
    /// mxwall x0 y0 z0 x1 y1 z1 [loose] | off  a Default-layer box no property owns (loose: with a free Rigidbody)
    /// mxline ax az bx bz [step] [y]   every surface a ray down from height y (80) meets, sampled along a line
    /// mxray ax ay az bx by bz         every collider a ray from a to b meets, nearest first
    /// mxedges x0 y0 z0 x1 y1 z1 filter open mesh edges inside a world box, as chains, of renderers whose path contains filter
    /// mxlayercheck                    synthetic renderer substitutions and no-op cut safety (no save/real geometry edits)
    /// mxlight                         directional lights, shadow distance and the render pipeline's light layers
    /// mxhover [use]                   what the player's interaction cast hits now, with layers, and what it hovers;
    ///                                 use presses interact on the hovered object
    /// mxlight x y z [radius]          point and spot lights near a point, and how the renderers there are lit (lightmap, probes)
    /// mxlod x y z [radius]            LOD groups near a point: levels, their renderers, which draw this frame
    /// mxlodwatch [frames] [radius] [filter] LOD groups in view of the parked camera: the level each should draw against
    ///                                 the one it draws, per frame; flicker and wrong levels are listed
    /// mxmats x y z [radius]           renderers whose bounds reach within radius of a point: mesh, materials, mirroring
    /// mxocc on|off                    occlusion culling of every camera
    /// mxforcelod x y z radius level   forces the LOD groups near a point to one level, -1 to let them choose
    /// mxviews [on|off]                which world the camera's side draws, or separate the views on and off
    /// mxhide filter [on]              stop (or resume) drawing renderers and terrains whose path contains filter
    /// mxterrain filter [pixelError]   render settings of terrains whose name contains filter, optionally a new pixel error
    /// mxterrainlod filter [fix]        compare stored terrain LOD error with a fresh computation; fix keeps the fresh data
    /// mxsplat x z [gpu]               paint layer weights under a point, from the CPU copy or from what the GPU draws
    /// mxquality [level]               the quality level, or switch to a level by index or name
    /// mxproperty code                 ownership, grids, loading docks, idle points and employees of a property
    /// mxdock squat code [name] | free code | skipped [expansion]  take a property's next dock slot with a copy, free it, or
    ///                                 list the parts extensions had to leave out
    /// mxheat code [on]                compare a property's tiles with its heatmap mask, and show or hide the temperature view
    /// mxagents                        NavMesh agents that are enabled but off the NavMesh
    /// mxarrest                        arrest the local player where they stand, as the police would
    /// mxshop [id|close]               list the shops, pick a shop's seller choice, or close every shop screen
    /// mxbuy code                      buy a listing through Ray's dialogue handler, as his confirmation would
    /// mxdoors x y z [radius] [open|close]   working doors, knock doors and door renderers near a point; open or close uses each working door's outside handle as the player
    /// mxswitch x y z [radius] [on|off]   wall switches near a point with their state and lamps; on or off flips each of them
    /// mxnav ...                       NPC navigation tests, see NavTest
    /// mxveh ...                       vehicle navigation tests, see VehicleTest
    /// mxpayphone [ring|answer|end]    pay phones and their call state, see PayPhoneTest
    /// mxfixtures [count|aim|hide|show|release|unrelease id]  tile fixtures and whether their object stands, see FixturesTest
    /// </summary>
    internal static class DevConsole
    {
        private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        private static int _lastFrame = -1;
        private static string _lastSig = "";

        internal static float F(string s) => float.Parse(s, Ci);

        internal static Vector3 V(string[] p, int i) => new(F(p[i]), F(p[i + 1]), F(p[i + 2]));

        internal static bool TryHandle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return Dispatch(raw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }

        internal static bool TryHandle(Il2CppSystem.Collections.Generic.List<string> args)
        {
            if (args == null || args.Count == 0) return false;
            var parts = new string[args.Count];
            for (int i = 0; i < args.Count; i++) parts[i] = args[i];
            return Dispatch(parts);
        }

        private static bool Dispatch(string[] parts)
        {
            if (parts.Length == 0) return false;
            string cmd = parts[0].ToLowerInvariant();
            if (!cmd.StartsWith("mx", StringComparison.Ordinal)) return false;

            // The string overload calls the list overload, so one submission can reach both prefixes.
            string sig = string.Join(" ", parts);
            if (Time.frameCount == _lastFrame && sig == _lastSig) return true;
            _lastFrame = Time.frameCount;
            _lastSig = sig;

            try
            {
                switch (cmd)
                {
                    case "mxstate": State(); break;
                    case "mxcontacts": Regions.ContactsRegions.DevOpen(parts.Length > 1 ? (int)F(parts[1]) : 6); break;
                    case "mxpacing": NavLinks.PacingSelfTest(); break;
                    case "mxjoin" when parts.Length > 2 && parts[1] == "hold":
                        WorldStateReplication.DebugMinHold = F(parts[2]);
                        Core.Log.Msg($"mxjoin: a join's acknowledgement counts {WorldStateReplication.DebugMinHold:0} s after the join began at the earliest");
                        break;
                    case "mxjoin" when parts.Length > 2 && parts[1] == "quiet":
                        WorldStateReplication.DebugQuietLimit = F(parts[2]);
                        Core.Log.Msg($"mxjoin: a joining peer is dropped after {(WorldStateReplication.DebugQuietLimit > 0 ? WorldStateReplication.DebugQuietLimit : PeerWorldStateAck.TimeoutSeconds):0} s without word");
                        break;
                    case "mxwhere": Where(); break;
                    case "mxnpc" when parts.Length > 1: Npc(parts[1]); break;
                    case "mxtp": Tp(parts); break;
                    case "mxcam": Cam(parts); break;
                    case "mxframe": MelonCoroutines.Start(Frame(parts.Length > 1 ? F(parts[1]) : 3f)); break;
                    case "mxfind" when parts.Length > 1: Find(parts[1], parts.Length > 2 ? parts[2] : ""); break;
                    case "mxfog" when parts.Length > 2 && parts[1] == "tunnel":
                        Connections.TunnelFog.Enabled = parts[2] == "on";
                        Core.Log.Msg($"[dev] mxfog tunnel: fog pass off in tunnels {Connections.TunnelFog.Enabled}");
                        break;
                    case "mxfog" when parts.Length > 2: Fog(parts[1], parts[2] == "on"); break;
                    case "mxfog" when parts.Length > 1: Fog("all", parts[1] == "on"); break;
                    case "mxbox" when parts.Length > 6: Box(V(parts, 1), V(parts, 4), parts.Length > 7 ? parts[7] : ""); break;
                    case "mxwall" when parts.Length > 1 && parts[1] == "off": WallOff(); break;
                    case "mxwall" when parts.Length > 6: Wall(V(parts, 1), V(parts, 4), parts.Length > 7 && parts[7] == "loose"); break;
                    case "mxhover": Hover(parts.Length > 1 && parts[1] == "use"); break;
                    case "mxlayercheck": LightingLayerTest.Run(); break;
                    case "mxlight" when parts.Length > 3: LightsNear(V(parts, 1), parts.Length > 4 ? F(parts[4]) : 8f); break;
                    case "mxlight": Lights(); break;
                    case "mxlod" when parts.Length > 3: Lods(V(parts, 1), parts.Length > 4 ? F(parts[4]) : 3f); break;
                    case "mxlodwatch":
                        MelonCoroutines.Start(LodWatch(parts.Length > 1 ? (int)F(parts[1]) : 30, parts.Length > 2 ? F(parts[2]) : 250f,
                                                       parts.Length > 3 ? parts[3] : ""));
                        break;
                    case "mxocc" when parts.Length > 1:
                        foreach (var cam in Camera.allCameras) cam.useOcclusionCulling = parts[1] == "on";
                        Core.Log.Msg($"[dev] mxocc: occlusion culling {(parts[1] == "on" ? "on" : "off")} for {Camera.allCamerasCount} cameras; scene has occlusion data: {Camera.main != null && Camera.main.useOcclusionCulling}");
                        break;
                    case "mxforcelod" when parts.Length > 5:
                    {
                        var at = V(parts, 1);
                        int level = int.Parse(parts[5], CultureInfo.InvariantCulture), forced = 0;
                        foreach (var g in Object.FindObjectsOfType<LODGroup>(false))
                            if (g != null && (g.transform.position - at).magnitude <= F(parts[4])) { g.ForceLOD(level); forced++; }
                        Core.Log.Msg($"[dev] mxforcelod: {forced} LOD groups within {parts[4]} m of {at} forced to level {level} (-1 lets them choose)");
                        break;
                    }
                    case "mxmats" when parts.Length > 3: Mats(V(parts, 1), parts.Length > 4 ? F(parts[4]) : 0.5f); break;
                    case "mxanchor" when parts.Length > 7: Anchor(V(parts, 1), F(parts[4]), V(parts, 5)); break;
                    case "mxviews" when parts.Length > 1:
                        World.SeparateViews.Enabled = parts[1] == "on";
                        Core.Log.Msg($"[dev] mxviews: views separated {World.SeparateViews.Enabled}");
                        break;
                    case "mxviews": Core.Log.Msg(World.SeparateViews.Describe(Camera.main != null ? Camera.main.transform.position : Vector3.zero)); break;
                    case "mxmap" when parts.Length > 4: World.PhoneMap.Focus(V(parts, 1), parts.Length > 4 ? F(parts[4]) : 1f); break;
                    case "mxmap": Core.Log.Msg(World.PhoneMap.Describe()); break;
                    case "mxphone":
                        if (Il2CppScheduleOne.UI.Phone.Phone.ActiveApp == null) Core.Log.Msg("[dev] mxphone: no app is open");
                        else
                        {
                            Il2CppScheduleOne.UI.Phone.Phone.Instance.RequestCloseApp();
                            Core.Log.Msg("[dev] mxphone: the open app was asked to close");
                        }
                        break;
                    case "mxcover" when parts.Length > 1 && parts[1] == "enclosures": Enclosures(); break;
                    case "mxcover" when parts.Length > 1 && parts[1] == "audio": AudioZones(); break;
                    case "mxcover" when parts.Length == 3 && parts[1] == "mask" && parts[2] == "audit": World.RainMask.Audit(); break;
                    case "mxcover" when parts.Length == 4 && parts[1] == "mask" && parts[2] == "spoil": World.RainMask.Spoil(parts[3]); break;
                    case "mxcover" when parts.Length == 3 && parts[1] == "mask" && (parts[2] == "on" || parts[2] == "off"): World.RainMask.SetEnabled(parts[2] == "on"); break;
                    case "mxcover" when parts.Length == 3 && parts[1] == "mask": Core.Log.Warning($"[dev] mxcover mask {parts[2]}: usage 'mxcover mask <x> <z>', 'mxcover mask on|off' or 'mxcover mask audit'"); break;
                    case "mxcover" when parts.Length > 3 && parts[1] == "mask": Core.Log.Msg(World.RainMask.Describe(F(parts[2]), F(parts[3]))); break;
                    case "mxcoplanar" when parts.Length > 6: Coplanar(V(parts, 1), V(parts, 4), parts.Length > 7 ? parts[7] : ""); break;
                    case "mxtangents" when parts.Length > 6: Tangents(V(parts, 1), V(parts, 4)); break;
                    case "mxgrid" when parts.Length > 4 && parts[2] == "at": GridAt(parts[1], V(parts, 3)); break;
                    case "mxgrid" when parts.Length > 2 && parts[2] == "tiles": GridTiles(parts[1]); break;
                    case "mxsave" when parts.Length > 1: SavePoints(parts[1], parts.Length > 2 && parts[2] == "use"); break;
                    case "mxgrid" when parts.Length > 1: GridEdges(parts[1], parts.Length > 2 && parts[2] == "check"); break;
                    case "mxcover" when parts.Length > 2 && parts[1] == "log":
                        World.WeatherCover.LogEveryChange = parts[2] == "on";
                        Core.Log.Msg($"[dev] mxcover log: every roof change {(World.WeatherCover.LogEveryChange ? "logged" : "counted, the first of each kind logged")}");
                        break;
                    case "mxcover" when parts.Length > 2 && parts[1] == "sound":
                        World.WeatherCover.MuffleSound = parts[2] == "on";
                        Core.Log.Msg($"[dev] mxcover sound: muffling under a roof {(World.WeatherCover.MuffleSound ? "on" : "off")}");
                        break;
                    case "mxcover": Core.Log.Msg(World.WeatherCover.Describe(Camera.main != null ? Camera.main.transform.position : Vector3.zero)); break;
                    case "mxhide" when parts.Length > 1:
                        bool on = parts.Length > 2 && parts[^1] == "on";
                        Hide(string.Join(" ", parts, 1, parts.Length - (on ? 2 : 1)), on);
                        break;
                    case "mxsplat" when parts.Length > 2: Splat(F(parts[1]), F(parts[2]), parts.Length > 3 && parts[3] == "gpu"); break;
                    case "mxquality": Quality(parts.Length > 1 ? parts[1] : null); break;
                    case "mxterrain" when parts.Length > 1: TerrainInfo(parts[1], parts.Length > 2 ? F(parts[2]) : -1f); break;
                    case "mxterrainlod" when parts.Length > 1: TerrainLod(parts[1], parts.Length > 2 && parts[2] == "fix"); break;
                    case "mxwalk" when parts.Length > 2: MelonCoroutines.Start(Walk(F(parts[1]), F(parts[2]))); break;
                    case "mxray" when parts.Length > 6: Ray(V(parts, 1), V(parts, 4)); break;
                    case "mxcollider" when parts.Length > 2: Colliders(string.Join(" ", parts, 1, parts.Length - 2), parts[^1] == "on"); break;
                    case "mxedges" when parts.Length > 7: Edges(V(parts, 1), V(parts, 4), string.Join(" ", parts, 7, parts.Length - 7)); break;
                    case "mxline" when parts.Length > 4: Line(F(parts[1]), F(parts[2]), F(parts[3]), F(parts[4]), parts.Length > 5 ? F(parts[5]) : 4f, parts.Length > 6 ? F(parts[6]) : 80f); break;
                    case "mxproperty" when parts.Length > 1: PropertyInfo(parts[1]); break;
                    case "mxdock": DockSquat.Execute(parts); break;
                    case "mxheat" when parts.Length > 1: Heat(parts[1], parts.Length > 2 && parts[2] == "on"); break;
                    case "mxagents": Agents(); break;
                    case "mxarrest": Arrest(); break;
                    case "mxshop": World.Shops.Choose(parts.Length > 1 ? parts[1] : ""); break;
                    case "mxdeal" when parts.Length > 2: Deal(parts[1], string.Join(" ", parts, 2, parts.Length - 2)); break;
                    case "mxdealcheck" when parts.Length > 1: DealCheck(parts[1]); break;
                    case "mxbuy" when parts.Length > 1: World.RealtorListings.Buy(parts[1]); break;
                    case "mxdoors" when parts.Length > 3: Doors(V(parts, 1), parts.Length > 4 ? F(parts[4]) : 8f, parts.Length > 5 ? parts[5] : ""); break;
                    case "mxswitch" when parts.Length > 3: Switches(V(parts, 1), parts.Length > 4 ? F(parts[4]) : 3f, parts.Length > 5 ? parts[5] : ""); break;
                    case "mxnav": NavTest.Handle(parts); break;
                    case "mxreach": ReachTest.Handle(parts); break;
                    case "mxveh": VehicleTest.Handle(parts); break;
                    case "mxpayphone": PayPhoneTest.Handle(parts); break;
                    case "mxfixtures": FixturesTest.Handle(parts); break;
                    default:
                        Core.Log.Warning($"[dev] unknown command '{cmd}'");
                        return false;
                }
            }
            catch (Exception e)
            {
                Core.Log.Error($"[dev] {cmd} failed: {e}");
            }
            return true;
        }

        private static void State()
        {
            foreach (var id in MapExpansionsApi.Expansions)
            {
                var b = BuildPipeline.Get(id);
                string conns = b == null ? "not built" : string.Join(", ", b.Connections.Select(c =>
                {
                    var (from, to) = c.BuiltRange;
                    return $"{c.Name} {c.Curve.Length:0} m, built {from:0}..{to:0} m, {c.Interior.Count} boxes";
                }));
                Core.Log.Msg($"[dev] mxstate: '{id}' {MapExpansionsApi.GetState(id)}; {conns}");
            }
            foreach (var r in RegionRegistry.All)
                Core.Log.Msg($"[dev] mxstate: region {(int)r.Region} '{r.Definition.Name}' of '{r.ExpansionId}', stand-in {r.StandIn}, " +
                             $"zone {(r.Zone != null ? "present" : "missing")}");
            Core.Log.Msg($"[dev] mxstate: {NavLinks.Count} NavMesh links, {NavLinks.Describe()}, vehicle graph mask extra {Navigation.VehicleNavigation.ExtraMask}");
        }

        /// <summary>Lists what a save of the property refers to: grid and dock GUIDs in the order the game keeps them.</summary>
        private static void PropertyInfo(string code)
        {
            Il2CppScheduleOne.Property.Property p = null;
            foreach (var x in Il2CppScheduleOne.Property.Property.Properties)
                if (x != null && string.Equals(x.PropertyCode, code, StringComparison.OrdinalIgnoreCase)) { p = x; break; }
            if (p == null)
            {
                Core.Log.Warning($"[dev] mxproperty: no property has the code '{code}'");
                return;
            }
            Core.Log.Msg($"[dev] mxproperty: '{p.PropertyCode}' '{p.PropertyName}' at {p.transform.position}, owned {p.IsOwned}, " +
                         $"{p.Employees.Count} of {p.EmployeeCapacity} employees, {p.EmployeeIdlePoints?.Length ?? 0} idle points");
            for (int i = 0; i < p.Grids.Count; i++)
            {
                var g = p.Grids[i];
                Core.Log.Msg($"[dev] mxproperty: grid {i} '{g.name}' guid {g.GUID}, {g.Tiles.Count} tiles, at {g.transform.position}, " +
                             $"determinant {g.transform.localToWorldMatrix.determinant:0.##}");
            }
            for (int i = 0; i < p.LoadingDocks.Length; i++)
            {
                var d = p.LoadingDocks[i];
                Core.Log.Msg($"[dev] mxproperty: dock {i} '{d.name}' guid {d.GUID}, at {d.transform.position}");
            }
            if (p.EmployeeIdlePoints != null)
                for (int i = 0; i < p.EmployeeIdlePoints.Length; i++)
                    Core.Log.Msg($"[dev] mxproperty: idle point {i} at {p.EmployeeIdlePoints[i].position}");
            foreach (var e in p.Employees)
                Core.Log.Msg($"[dev] mxproperty: employee '{e.ID}' at {e.transform.position}");
        }

        /// <summary>Shows or hides a property's temperature view and compares each grid's tiles with the heatmap's mask.</summary>
        private static void Heat(string code, bool show)
        {
            var manager = Il2CppScheduleOne.DevUtilities.Singleton<Il2CppScheduleOne.Heatmap.HeatmapManager>.Instance;
            if (manager == null || manager._propertyGridMasks == null || !manager._propertyGridMasks.ContainsKey(code))
            {
                Core.Log.Warning($"[dev] mxheat: the heatmap has no property '{code}'");
                return;
            }
            var data = manager._propertyGridMasks[code];
            for (int i = 0; i < data.Property.Grids.Count && i < 16; i++)
            {
                int marked = 0;
                for (int n = 16384 * i; n < 16384 * (i + 1); n++) marked += data.MaskData[n];
                Core.Log.Msg($"[dev] mxheat: grid {i} of '{code}' has {data.Property.Grids[i].Tiles.Count} tiles, the mask marks {marked}");
            }
            manager.SetHeatmapActive(code, show);
            Core.Log.Msg($"[dev] mxheat: view of '{code}' {(show ? "on" : "off")}");
        }

        private static void Npc(string idPart)
        {
            int found = 0;
            foreach (var npc in Il2CppScheduleOne.NPCs.NPCManager.NPCRegistry)
            {
                if (npc == null || npc.ID == null || npc.ID.IndexOf(idPart, StringComparison.OrdinalIgnoreCase) < 0) continue;
                found++;
                var pos = npc.transform.position;
                var sm = npc.GetComponentInChildren<Il2CppScheduleOne.NPCs.NPCScheduleManager>(true);
                var action = sm != null && sm.ActiveAction != null ? $"{sm.ActiveAction.GetIl2CppType().Name} '{sm.ActiveAction.name}'" : "none";
                var car = npc.IsInVehicle && npc.CurrentVehicle != null ? $"in '{npc.CurrentVehicle.name}' at {npc.CurrentVehicle.transform.position}" : "on foot";
                string exp = MapExpansionsApi.ExpansionAt(pos) ?? "main world";
                var customer = npc.GetComponent<Il2CppScheduleOne.Economy.Customer>();
                var regionData = Singleton<Map>.Instance?.GetRegionData(npc.Region);
                string deal = customer == null ? "not a customer" : $"customer, {regionData?.RegionDeliveryLocations?.Length ?? 0} deal places in the region";
                Core.Log.Msg($"[dev] mxnpc: '{npc.ID}' at {pos} ({exp}), region {(int)npc.Region}, visible {npc.isVisible}, action {action}, {car}, {deal}");
            }
            if (found == 0) Core.Log.Warning($"[dev] mxnpc: no NPC id contains '{idPart}'");
        }

        /// <summary>Every enabled NavMesh agent that is not on the NavMesh, with its NPC, position and nearest NavMesh point.</summary>
        private static void Agents()
        {
            var agents = UnityEngine.Object.FindObjectsOfType<UnityEngine.AI.NavMeshAgent>();
            int off = 0;
            foreach (var a in agents)
            {
                if (a == null || !a.enabled || !a.gameObject.activeInHierarchy || a.isOnNavMesh) continue;
                off++;
                var pos = a.transform.position;
                var npc = a.GetComponentInParent<Il2CppScheduleOne.NPCs.NPC>();
                string near = UnityEngine.AI.NavMesh.SamplePosition(pos, out var hit, 10f, UnityEngine.AI.NavMesh.AllAreas)
                    ? $"NavMesh {Vector3.Distance(hit.position, pos):F2} m away at {hit.position}"
                    : "no NavMesh within 10 m";
                string exp = MapExpansionsApi.ExpansionAt(pos) ?? "main world";
                Core.Log.Msg($"[dev] mxagents: '{(npc != null ? npc.ID : a.name)}' at {pos} ({exp}), agent type {a.agentTypeID}, {near}");
            }
            Core.Log.Msg($"[dev] mxagents: {off} of {agents.Length} agents are enabled but off the NavMesh");
        }

        /// <summary>
        /// Gives a customer a contract at the named deal location, as if the player had accepted a deal there, so the
        /// customer walks to its stand point. Host only. The product is a stand-in; the deal is for the walk.
        /// </summary>
        private static void Deal(string npcId, string place)
        {
            var npc = Il2CppScheduleOne.NPCs.NPCManager.GetNPC(npcId);
            if (npc == null)
            {
                Core.Log.Warning($"[dev] mxdeal: no NPC '{npcId}'");
                return;
            }
            var customer = npc.GetComponent<Il2CppScheduleOne.Economy.Customer>();
            if (customer == null)
            {
                Core.Log.Warning($"[dev] mxdeal: '{npcId}' is no customer");
                return;
            }
            if (customer.CurrentContract != null)
            {
                Core.Log.Warning($"[dev] mxdeal: '{npcId}' has a contract already");
                return;
            }
            Il2CppScheduleOne.Economy.DeliveryLocation loc = null;
            foreach (var l in Object.FindObjectsOfType<Il2CppScheduleOne.Economy.DeliveryLocation>())
                if (l != null && (string.Equals(l.LocationName, place, StringComparison.OrdinalIgnoreCase) || string.Equals(l.gameObject.name, place, StringComparison.OrdinalIgnoreCase)))
                    loc = l;
            if (loc == null)
            {
                Core.Log.Warning($"[dev] mxdeal: no deal location named '{place}'");
                return;
            }
            var tm = NetworkSingleton<Il2CppScheduleOne.GameTime.TimeManager>.Instance;
            var qm = NetworkSingleton<Il2CppScheduleOne.Quests.QuestManager>.Instance;
            if (tm == null || qm == null)
            {
                Core.Log.Warning($"[dev] mxdeal: time manager {tm != null}, quest manager {qm != null}; no deal");
                return;
            }
            // A customer from across the map would walk for hours of game time; it starts 20 m away instead.
            var standAt = loc.CustomerStandPoint != null ? loc.CustomerStandPoint.position : loc.transform.position;
            if (Vector3.Distance(npc.transform.position, standAt) > 40f)
            {
                var near = standAt + loc.transform.forward * 20f;
                if (UnityEngine.AI.NavMesh.SamplePosition(near, out var hit, 15f, UnityEngine.AI.NavMesh.AllAreas))
                {
                    npc.Movement.Warp(hit.position);
                    Core.Log.Msg($"[dev] mxdeal: '{npcId}' warped to {hit.position}, {Vector3.Distance(hit.position, standAt):0.0} m from the stand point");
                }
                else Core.Log.Warning($"[dev] mxdeal: no NavMesh near {near}; '{npcId}' walks from {npc.transform.position}");
            }
            var products = new Il2CppScheduleOne.Product.ProductList();
            products.entries.Add(new Il2CppScheduleOne.Product.ProductList.Entry("ogkush", Il2CppScheduleOne.ItemFramework.EQuality.Standard, 1));
            var window = new Il2CppScheduleOne.Quests.QuestWindowConfig
            {
                IsEnabled = true,
                WindowStartTime = Il2CppScheduleOne.GameTime.TimeManager.AddMinutesTo24HourTime(tm.CurrentTime, -15),
                WindowEndTime = Il2CppScheduleOne.GameTime.TimeManager.AddMinutesTo24HourTime(tm.CurrentTime, 240),
            };
            var info = new Il2CppScheduleOne.Quests.ContractInfo(50f, products, loc.GUID.ToString(), window, true, 1, 0, false);
            var contract = qm.ContractAccepted(customer, info, true, Il2Cpp.GUIDManager.GenerateUniqueGUID().ToString(), null);
            Core.Log.Msg($"[dev] mxdeal: '{npcId}' at {npc.transform.position} has contract {(contract != null ? contract.name : "none")} at '{loc.LocationName}', " +
                         $"stand point {loc.CustomerStandPoint?.position}");
        }

        private static void DealCheck(string npcId)
        {
            var npc = Il2CppScheduleOne.NPCs.NPCManager.GetNPC(npcId);
            var customer = npc?.GetComponent<Il2CppScheduleOne.Economy.Customer>();
            if (customer == null)
            {
                Core.Log.Warning($"[dev] mxdealcheck: '{npcId}' is no customer");
                return;
            }
            var c = customer.CurrentContract;
            var stand = c?.DeliveryLocation?.CustomerStandPoint;
            float dist = stand == null ? -1f : Vector3.Distance(npc.transform.position, stand.position);
            Core.Log.Msg($"[dev] mxdealcheck: '{npcId}' at {npc.transform.position}, contract {(c != null ? c.name : "none")}, " +
                         $"location '{c?.DeliveryLocation?.LocationName}', {dist:0.0} m from the stand point, at deal location {customer.IsAtDealLocation()}");
        }

        private static void Arrest()
        {
            var p = Player.Local;
            if (p == null)
            {
                Core.Log.Warning("[dev] mxarrest: no local player");
                return;
            }
            Core.Log.Msg($"[dev] mxarrest: arresting '{p.PlayerName}' at {p.transform.position} ({MapExpansionsApi.ExpansionAt(p.transform.position) ?? "main world"})");
            p.Arrest_Server();
        }

        private static void Where()
        {
            var p = Player.Local;
            if (p == null)
            {
                Core.Log.Warning("[dev] mxwhere: no local player");
                return;
            }
            var pos = p.transform.position;
            var map = Singleton<Map>.Instance;
            string region = map != null ? ((int)map.GetRegionFromPosition(pos)).ToString(Ci) : "no map";
            string exp = MapExpansionsApi.ExpansionAt(pos) ?? "-";
            string local = exp != "-" && MapExpansionsApi.TryToLocal(exp, pos, out var l) ? $", local {l}" : "";
            Core.Log.Msg($"[dev] mxwhere: {pos}, region {region}, player region {(int)p.CurrentRegion}, expansion {exp}{local}");
        }

        private static void Tp(string[] parts)
        {
            Vector3 pos;
            if (parts.Length == 2 && parts[1].Contains(':'))
            {
                var bits = parts[1].Split(':');
                if (!MapExpansionsApi.TryResolve(new LocationRef(bits[0], bits[1]), out pos, out _))
                {
                    Core.Log.Warning($"[dev] mxtp: location '{parts[1]}' is unknown or not placed");
                    return;
                }
            }
            else if (parts.Length >= 4) pos = V(parts, 1);
            else
            {
                Core.Log.Warning("[dev] mxtp x y z | id:location");
                return;
            }
            var mv = PlayerSingleton<PlayerMovement>.Instance;
            if (mv == null)
            {
                Core.Log.Warning("[dev] mxtp: no PlayerMovement");
                return;
            }
            mv.Teleport(pos, false);
            Core.Log.Msg($"[dev] mxtp: teleported to {pos}");
        }

        private static void Cam(string[] parts)
        {
            var cam = PlayerSingleton<PlayerCamera>.Instance;
            if (cam == null)
            {
                Core.Log.Warning("[dev] mxcam: no PlayerCamera");
                return;
            }
            if (parts.Length > 1 && parts[1] == "off")
            {
                cam.StopTransformOverride(0f, true, true);
                Core.Log.Msg("[dev] mxcam: camera back on the player");
                return;
            }
            if (parts.Length < 7)
            {
                Core.Log.Warning("[dev] mxcam ex ey ez tx ty tz | off");
                return;
            }
            var eye = V(parts, 1);
            var at = V(parts, 4);
            cam.OverrideTransform(eye, Quaternion.LookRotation(at - eye), 0f, false);
            Core.Log.Msg($"[dev] mxcam: eye {eye} looking at {at}");
        }

        /// <summary>
        /// Pushes the player's CharacterController along a compass yaw like walking forward, and names the
        /// collider it stops at: the player-side view of an "invisible wall" that rays from the camera miss.
        /// </summary>
        private static IEnumerator Walk(float yaw, float metres)
        {
            var mv = PlayerSingleton<PlayerMovement>.Instance;
            var cc = mv != null ? mv.Controller : null;
            if (cc == null)
            {
                Core.Log.Warning("[dev] mxwalk: no PlayerMovement or CharacterController");
                yield break;
            }
            var dir = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            var start = cc.transform.position;
            int stuck = 0, pushes = 0, traced = 0;
            var after = start;
            for (int frame = 0; frame < 600; frame++)
            {
                yield return null;
                var before = cc.transform.position;
                // Something between our Move and this frame moved the player: name what overlaps them at that moment.
                var pushed = before - after;
                if (frame > 0 && pushed.magnitude > 0.002f && pushes++ < 6)
                {
                    Core.Log.Warning($"[dev] mxwalk: frame {frame} the player was moved by {pushed} ({Vector3.Dot(pushed, dir):0.00} m along the walk) from {after} to {before}");
                    float h = Math.Max(0f, cc.height * 0.5f - cc.radius);
                    var seen = new HashSet<IntPtr>();
                    foreach (var dy in new[] { -h, 0f, h })
                    foreach (var c in Physics.OverlapSphere(after + cc.center + Vector3.up * dy, cc.radius + 0.1f, ~0, QueryTriggerInteraction.Collide))
                    {
                        if (c == null || c.transform.IsChildOf(cc.transform) || !seen.Add(c.Pointer)) continue;
                        Core.Log.Msg($"[dev] mxwalk   overlapping '{PathOf(c.transform, 6)}' {c.GetIl2CppType().Name} layer {LayerMask.LayerToName(c.gameObject.layer)} " +
                                     $"trigger {c.isTrigger}, enabled {c.enabled}, bounds {B(c.bounds)}");
                    }
                }
                float step = 2.5f * Time.deltaTime;
                cc.Move(dir * step + Vector3.down * step);
                float moved = Vector3.Dot(cc.transform.position - before, dir);
                after = cc.transform.position;
                // Frame by frame once the walk slows down, to see how the player stops where nothing is in the way.
                if (moved < step * 0.5f && traced++ < 25)
                    Core.Log.Msg($"[dev] mxwalk   frame {frame}: {before.x:0.000},{before.y:0.000},{before.z:0.000} -> {after.x:0.000},{after.y:0.000},{after.z:0.000}, " +
                                 $"moved {moved:0.0000} of {step:0.0000}, pushed before {(frame > 0 ? Vector3.Dot(pushed, dir) : 0f):0.0000}, flags {cc.collisionFlags}, grounded {cc.isGrounded}");
                if (Vector3.Dot(cc.transform.position - start, dir) >= metres)
                {
                    Core.Log.Msg($"[dev] mxwalk: walked {metres:0.0} m from {start} to {cc.transform.position}, nothing in the way");
                    yield break;
                }
                stuck = moved < step * 0.2f ? stuck + 1 : 0;
                if (stuck < 15) continue;

                var pos = cc.transform.position;
                // Rays at knee, hip and head height; the IL2CPP build strips the capsule casts.
                var centre = pos + cc.center;
                float half = Math.Max(0f, cc.height * 0.5f - cc.radius);
                var hits = new[] { -half, 0f, half }
                    .SelectMany(dy => Physics.RaycastAll(centre + Vector3.up * dy, dir, cc.radius + 0.3f, ~0, QueryTriggerInteraction.Ignore).ToArray())
                    .Where(h => h.collider != null && !h.collider.transform.IsChildOf(cc.transform)).OrderBy(h => h.distance).ToList();
                Core.Log.Warning($"[dev] mxwalk: stuck at {pos} after {Vector3.Dot(pos - start, dir):0.00} m, flags {cc.collisionFlags}, radius {cc.radius:0.00}, " +
                                 $"height {cc.height:0.00}, centre {cc.center}, skin {cc.skinWidth:0.00}, step {cc.stepOffset:0.00}, slope {cc.slopeLimit:0}, {hits.Count} collider(s) ahead");
                foreach (var h in hits)
                    Core.Log.Msg($"[dev] mxwalk   {h.distance:0.00} m at {h.point} '{PathOf(h.collider.transform, 6)}' {h.collider.GetIl2CppType().Name} layer {LayerMask.LayerToName(h.collider.gameObject.layer)} trigger {h.collider.isTrigger}");
                // Solid colliders the capsule would touch one step further on, whichever way their faces point.
                var near = new HashSet<IntPtr>();
                foreach (var dy in new[] { -half, 0f, half })
                    foreach (var c in Physics.OverlapSphere(centre + Vector3.up * dy + dir * 0.1f, cc.radius + cc.skinWidth + 0.05f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        if (c == null || c.transform.IsChildOf(cc.transform) || !near.Add(c.Pointer)) continue;
                        bool ignored = Physics.GetIgnoreCollision(cc, c) || Physics.GetIgnoreLayerCollision(cc.gameObject.layer, c.gameObject.layer);
                        Core.Log.Msg($"[dev] mxwalk   touching '{PathOf(c.transform, 6)}' {c.GetIl2CppType().Name} layer {LayerMask.LayerToName(c.gameObject.layer)} " +
                                     $"enabled {c.enabled}, ignored by the player {ignored}, bounds {B(c.bounds)}");
                    }
                yield break;
            }
            Core.Log.Warning($"[dev] mxwalk: gave up after 600 frames at {cc.transform.position}, {pushes} frames moved the player outside the walk");
        }

        private static IEnumerator Frame(float seconds)
        {
            var samples = new List<float>();
            float end = Time.realtimeSinceStartup + seconds;
            yield return null;
            while (Time.realtimeSinceStartup < end)
            {
                samples.Add(Time.unscaledDeltaTime * 1000f);
                yield return null;
            }
            if (samples.Count == 0)
            {
                Core.Log.Warning("[dev] mxframe: no frames sampled");
                yield break;
            }
            samples.Sort();
            float P(float q) => samples[Math.Min(samples.Count - 1, (int)(q * samples.Count))];
            Core.Log.Msg($"[dev] mxframe: {samples.Count} frames in {seconds:0.#} s, avg {samples.Average():0.00} ms, p50 {P(0.5f):0.00}, " +
                         $"p95 {P(0.95f):0.00}, max {samples[samples.Count - 1]:0.00}");
        }

        private static void Find(string part, string scope)
        {
            int n = 0;
            foreach (var r in Object.FindObjectsOfType<Renderer>(true))
            {
                if (r.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string exp = BuildPipeline.All.FirstOrDefault(b => b.IsOurs(r.transform))?.Id;
                if ((scope == "exp" && exp == null) || (scope == "main" && exp != null)) continue;
                var b = r.bounds;
                var t = r.transform;
                Core.Log.Msg($"[dev] mxfind {exp ?? "main"} '{r.name}' under '{(t.parent != null ? t.parent.name : "-")}' enabled {r.enabled}: " +
                             $"x {b.min.x:0}..{b.max.x:0} y {b.min.y:0}..{b.max.y:0} z {b.min.z:0}..{b.max.z:0}");
                if (++n >= 25) break;
            }
            Core.Log.Msg($"[dev] mxfind '{part}' {scope}: {n} renderers listed");
        }

        /// <summary>
        /// Every working door, knock door and door renderer within a radius, so doubled, dead or unreachable doors show.
        /// With open, each working door the player may use is opened from outside the way its handle does.
        /// </summary>
        private static void Doors(Vector3 c, float radius, string action)
        {
            int n = 0;
            foreach (var d in Object.FindObjectsOfType<Il2CppScheduleOne.Doors.DoorController>(true))
            {
                if (d == null || Vector3.Distance(d.transform.position, c) > radius) continue;
                n++;
                bool can = d.CanPlayerAccess(Il2CppScheduleOne.Doors.EDoorSide.Exterior, out var reason);
                int ints = (d.ExteriorIntObjs?.Length ?? 0) + (d.InteriorIntObjs?.Length ?? 0);
                Core.Log.Msg($"[dev] mxdoors working '{PathOf(d.transform, 6)}' {d.GetIl2CppType().Name} at {d.transform.position}: active {d.gameObject.activeInHierarchy}, " +
                             $"enabled {d.enabled}, spawned {d.IsSpawned}, access {d.PlayerAccess}, player may open {can}{(can ? "" : $" ({reason})")}, open {d.IsOpen}, handles {ints}, " +
                             $"player blocker {(d.PlayerBlocker == null ? "none" : d.PlayerBlocker.enabled ? "up" : "down")}");
                bool wantOpen = action == "open";
                if ((wantOpen || action == "close") && d.IsOpen != wantOpen)
                {
                    // A networked copy's registered template waits inactive; only the door in the world is used.
                    if (!d.gameObject.activeInHierarchy)
                        Core.Log.Msg($"[dev] mxdoors leaves the inactive '{d.name}' alone");
                    else if (!can)
                        Core.Log.Warning($"[dev] mxdoors cannot {action} '{d.name}': the player may not use it ({reason})");
                    else
                    {
                        d.ExteriorHandleInteracted();
                        Core.Log.Msg($"[dev] mxdoors used the outside handle of '{d.name}' to {action} it: open {d.IsOpen}");
                    }
                }
            }
            foreach (var s in Object.FindObjectsOfType<Il2CppScheduleOne.Doors.StaticDoor>(true))
            {
                if (s == null || Vector3.Distance(s.transform.position, c) > radius) continue;
                n++;
                Core.Log.Msg($"[dev] mxdoors knock '{PathOf(s.transform, 6)}' at {s.transform.position}: active {s.gameObject.activeInHierarchy}, usable {s.Usable}, " +
                             $"knock {s.CanKnock}, building '{(s.Building != null ? NameCompat.BuildingName(s.Building) : "none")}', interactable {(s.IntObj != null && s.IntObj.enabled)}");
            }
            foreach (var r in Object.FindObjectsOfType<Renderer>(false))
            {
                if (r == null || !r.enabled || r.name.IndexOf("door", StringComparison.OrdinalIgnoreCase) < 0 && PathOf(r.transform, 3).IndexOf("door", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (Vector3.Distance(r.bounds.center, c) > radius) continue;
                Core.Log.Msg($"[dev] mxdoors renderer '{PathOf(r.transform, 6)}': {B(r.bounds)}");
            }
            Core.Log.Msg($"[dev] mxdoors {n} doors within {radius} m of {c}");
        }

        private static void Switches(Vector3 c, float radius, string action)
        {
            int n = 0;
            foreach (var w in Object.FindObjectsOfType<Il2CppScheduleOne.Misc.ModularSwitch>(true))
            {
                if (w == null || Vector3.Distance(w.transform.position, c) > radius) continue;
                n++;
                // How many of its lamps are lit tells whether another circuit's switch reached them.
                int lit = 0;
                if (w.LightsToControl != null)
                    foreach (var lamp in w.LightsToControl)
                        if (lamp != null && lamp.isOn) lit++;
                // A vanilla room switch like Unit 1's drives its lamps through saved listeners (FluroBar.TurnOn), not
                // LightsToControl; their lamps count separately. A copy turns such listeners off, but the targets stay listed.
                int listenerLamps = 0, listenerLit = 0;
                if (w.switchedOn != null)
                    for (int i = 0; i < w.switchedOn.GetPersistentEventCount(); i++)
                    {
                        var target = w.switchedOn.GetPersistentTarget(i);
                        if (target == null) continue;
                        var light = target.TryCast<Il2CppScheduleOne.Misc.ToggleableLight>();
                        if (light == null)
                        {
                            var component = target.TryCast<Component>();
                            var obj = component != null ? component.gameObject : target.TryCast<GameObject>();
                            if (obj != null) light = obj.GetComponent<Il2CppScheduleOne.Misc.ToggleableLight>();
                        }
                        if (light == null) continue;
                        listenerLamps++;
                        if (light.isOn) listenerLit++;
                    }
                Core.Log.Msg($"[dev] mxswitch '{PathOf(w.transform, 6)}' at {w.transform.position}: active {w.gameObject.activeInHierarchy}, spawned {w.IsSpawned}, " +
                             $"on {w.isOn}, lamps {w.LightsToControl?.Length ?? -1}, lit {lit}, linked switches {w.SwitchesToSyncWith?.Count ?? -1}, " +
                             $"saved listeners on {w.switchedOn?.GetPersistentEventCount() ?? -1} off {w.switchedOff?.GetPersistentEventCount() ?? -1}, " +
                             $"listener lamps {listenerLamps} lit {listenerLit}");
                if (action != "on" && action != "off") continue;
                if (!w.gameObject.activeInHierarchy)
                {
                    // A networked copy's registered template waits inactive; only the switch in the world is clicked.
                    Core.Log.Msg($"[dev] mxswitch leaves the inactive '{w.name}' alone");
                    continue;
                }
                if (w.isOn == (action == "on"))
                {
                    Core.Log.Msg($"[dev] mxswitch '{w.name}' is {action} already");
                    continue;
                }
                // The player's click: a server RPC that switches it on every peer.
                w.Interacted();
                Core.Log.Msg($"[dev] mxswitch clicked '{w.name}' {action}: on {w.isOn}");
            }
            if (action != "" && action != "on" && action != "off")
                Core.Log.Warning($"[dev] mxswitch: '{action}' is neither on nor off; nothing was switched");
            Core.Log.Msg($"[dev] mxswitch {n} switches within {radius} m of {c}");
        }

        private static string PathOf(Transform t, int depth = 5)
        {
            var names = new List<string>();
            for (var p = t; p != null && names.Count < depth; p = p.parent) names.Add(p.name);
            names.Reverse();
            return string.Join("/", names);
        }

        private static string B(Bounds b) => $"x {b.min.x:0.0}..{b.max.x:0.0} y {b.min.y:0.0}..{b.max.y:0.0} z {b.min.z:0.0}..{b.max.z:0.0}";

        private static readonly List<GameObject> _walls = new();

        // A collider on the Default layer that no property owns, as another mod's object or a loose prop would be.
        private static void Wall(Vector3 a, Vector3 c, bool loose)
        {
            var box = new Bounds();
            box.SetMinMax(Vector3.Min(a, c), Vector3.Max(a, c));
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "MapExpansions.DevWall" + (loose ? ".Loose" : "");
            go.layer = LayerMask.NameToLayer("Default");
            go.transform.position = box.center;
            go.transform.localScale = box.size;
            if (loose)
            {
                var body = go.AddComponent<Rigidbody>();
                body.isKinematic = false;
                body.constraints = RigidbodyConstraints.FreezeAll;
            }
            Physics.SyncTransforms();
            _walls.Add(go);
            Core.Log.Msg($"[dev] mxwall placed {(loose ? "loose" : "static")} wall {B(box)}; {_walls.Count} dev walls");
        }

        /// <summary>
        /// Every audio zone modifier and the box colliders it cached at Start. A cached collider that was destroyed since
        /// makes the game's Refresh throw four times a second; this names the modifier and which of its entries died.
        /// </summary>
        private static void AudioZones()
        {
            int n = 0, dead = 0;
            foreach (var m in Object.FindObjectsOfType<Il2CppScheduleOne.Audio.AudioZoneModifierVolume>(true))
            {
                if (m == null) continue;
                n++;
                var cached = m._colliders;
                var parts = new List<string>();
                int gone = 0;
                if (cached != null)
                    for (int i = 0; i < cached.Length; i++)
                    {
                        var c = cached[i];
                        if (c == null) { gone++; parts.Add($"#{i} destroyed"); }
                        else parts.Add($"#{i} '{PathOf(c.transform)}' {(c.gameObject.activeInHierarchy ? "active" : "inactive")}");
                    }
                dead += gone;
                var log = $"[dev] mxcover audio '{PathOf(m.transform, 8)}' active {m.gameObject.activeInHierarchy}, id {m.GetInstanceID()}, cached {(cached == null ? "none (Start not run)" : cached.Length.ToString())}, destroyed {gone}: {string.Join("; ", parts)}";
                if (gone > 0) Core.Log.Warning(log); else Core.Log.Msg(log);
            }
            Core.Log.Msg($"[dev] mxcover audio: {n} modifiers, {dead} destroyed cached colliders");
        }

        private struct Tri
        {
            public Vector3 A, B, C, N;
            public float D;
            public int R;
            public Bounds Box;
        }

        /// <summary>
        /// Pairs of triangles of enabled mesh renderers in a world box that lie in one plane, face the same way and overlap
        /// by more than 2 mm: the surfaces that flicker against each other. One line per pair of renderers.
        /// </summary>
        private static void Coplanar(Vector3 a, Vector3 c, string filter)
        {
            const float planeGap = .004f, inset = .002f;
            // "a|b" takes the renderers whose path holds any of the parts.
            var filters = filter.Split('|', StringSplitOptions.RemoveEmptyEntries);
            var box = new Bounds();
            box.SetMinMax(Vector3.Min(a, c), Vector3.Max(a, c));
            var names = new List<string>();
            var lodOf = new List<IntPtr>();
            var partOf = new List<IntPtr>();
            var tris = new List<Tri>();
            foreach (var mr in Object.FindObjectsOfType<MeshRenderer>(false))
            {
                if (mr == null || !mr.enabled || mr.forceRenderingOff || !mr.bounds.Intersects(box)) continue;
                if (mr.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;
                var path = PathOf(mr.transform, 8);
                if (filters.Length > 0 && !filters.Any(f => path.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                var mesh = World.MeshCarver.BuildBack(mr, "mxcoplanar");
                if (mesh == null)
                {
                    Core.Log.Warning($"[dev] mxcoplanar '{path}': no triangles could be read");
                    continue;
                }
                int r = names.Count;
                names.Add(path);
                var lod = World.LodGroups.Of(mr);
                lodOf.Add(lod != null ? lod.Pointer : IntPtr.Zero);
                var part = PartOf(mr.transform);
                partOf.Add(part != null ? part.Pointer : IntPtr.Zero);
                var verts = mesh.vertices;
                var toWorld = mr.transform.localToWorldMatrix;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var idx = mesh.GetTriangles(s);
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        var p = toWorld.MultiplyPoint3x4(verts[idx[t]]);
                        var q = toWorld.MultiplyPoint3x4(verts[idx[t + 1]]);
                        var w = toWorld.MultiplyPoint3x4(verts[idx[t + 2]]);
                        var n = Vector3.Cross(q - p, w - p);
                        if (n.sqrMagnitude < 1e-10f) continue;
                        n.Normalize();
                        var tb = new Bounds(p, Vector3.zero);
                        tb.Encapsulate(q);
                        tb.Encapsulate(w);
                        if (!tb.Intersects(box)) continue;
                        tris.Add(new Tri { A = p, B = q, C = w, N = n, D = Vector3.Dot(n, p), R = r, Box = tb });
                    }
                }
                Object.Destroy(mesh);
            }
            // Facing the same way within about 1.5 degrees.
            var groups = tris.GroupBy(t => (Mathf.RoundToInt(t.N.x * 40), Mathf.RoundToInt(t.N.y * 40), Mathf.RoundToInt(t.N.z * 40)));
            var pairs = new Dictionary<(int, int), (int count, Tri sample)>();
            foreach (var g in groups)
            {
                var list = g.OrderBy(t => t.D).ToList();
                for (int i = 0; i < list.Count; i++)
                    for (int j = i + 1; j < list.Count && list[j].D - list[i].D < planeGap; j++)
                    {
                        var u = list[i];
                        var v = list[j];
                        if (Vector3.Dot(u.N, v.N) < .9995f) continue;
                        var ub = u.Box;
                        ub.Expand(planeGap);
                        if (!ub.Intersects(v.Box)) continue;
                        if (u.R == v.R) continue;
                        // LOD levels of one object never draw together, and the faces inside one placed part are the
                        // model's own.
                        if (lodOf[u.R] != IntPtr.Zero && lodOf[u.R] == lodOf[v.R]) continue;
                        if (partOf[u.R] != IntPtr.Zero && partOf[u.R] == partOf[v.R]) continue;
                        if (!Overlap(u, v, inset)) continue;
                        var key = (Math.Min(u.R, v.R), Math.Max(u.R, v.R));
                        pairs[key] = pairs.TryGetValue(key, out var had) ? (had.count + 1, had.sample) : (1, u);
                    }
            }
            int ours = 0, logged = 0;
            foreach (var kv in pairs.OrderByDescending(kv => kv.Value.count))
            {
                string first = names[kv.Key.Item1], second = names[kv.Key.Item2];
                bool mine = first.Contains("MapExpansions") || second.Contains("MapExpansions");
                // Vanilla against vanilla is the map's own and only counted, unless a filter asks for those renderers.
                if (!mine && filters.Length == 0) continue;
                if (mine) ours++;
                if (logged++ >= 80) continue;
                var s = kv.Value.sample;
                var centre = (s.A + s.B + s.C) / 3f;
                string line = $"triangle pairs, normal {s.N.ToString("0.00")} at {centre.ToString("0.000")}: '{first}' | '{second}'";
                if (mine) Core.Log.Warning($"[dev] mxcoplanar ours {kv.Value.count} {line}");
                else Core.Log.Msg($"[dev] mxcoplanar vanilla {kv.Value.count} {line}");
            }
            Core.Log.Msg($"[dev] mxcoplanar {B(box)} '{filter}': {names.Count} renderers, {tris.Count} triangles, {pairs.Count} overlapping pairs, {ours} with a MapExpansions part");
        }

        // The placed part a renderer belongs to: a panel, a lining or a cut piece by its own name, a copy as the child of
        // its expansion's Copies node, a moved or added part as the child of a MapExpansions node. Null for the map's own.
        private static Transform PartOf(Transform t)
        {
            for (var c = t; c != null; c = c.parent)
            {
                if (c.name.StartsWith("MapExpansions.Panel", StringComparison.Ordinal) || c.name.StartsWith("MapExpansions.Lining", StringComparison.Ordinal)) return c;
                var parent = c.parent;
                if (parent != null && (parent.name == "Copies" || parent.name.StartsWith("MapExpansions.", StringComparison.Ordinal))) return c;
            }
            return null;
        }

        // Two triangles in one plane overlap by more than the inset when no edge direction of either separates them.
        private static bool Overlap(Tri u, Tri v, float inset)
        {
            var axisU = (u.B - u.A).normalized;
            var axisV = Vector3.Cross(u.N, axisU);
            Vector2 P(Vector3 x) => new(Vector3.Dot(x - u.A, axisU), Vector3.Dot(x - u.A, axisV));
            var first = new[] { P(u.A), P(u.B), P(u.C) };
            var second = new[] { P(v.A), P(v.B), P(v.C) };
            foreach (var poly in new[] { first, second })
                for (int e = 0; e < 3; e++)
                {
                    var edge = poly[(e + 1) % 3] - poly[e];
                    var normal = new Vector2(-edge.y, edge.x).normalized;
                    float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
                    foreach (var p in first) { float d = Vector2.Dot(p, normal); minA = Mathf.Min(minA, d); maxA = Mathf.Max(maxA, d); }
                    foreach (var p in second) { float d = Vector2.Dot(p, normal); minB = Mathf.Min(minB, d); maxB = Mathf.Max(maxB, d); }
                    if (maxA - inset <= minB || maxB - inset <= minA) return false;
                }
            return true;
        }

        // The game's tile edge; the interop type exposes it as a property, not a constant.
        private const float GridTile = .5f;

        private static Il2CppScheduleOne.Property.Property PropertyByCode(string code)
        {
            foreach (var x in Il2CppScheduleOne.Property.Property.Properties)
                if (x != null && string.Equals(x.PropertyCode, code, StringComparison.OrdinalIgnoreCase)) return x;
            Core.Log.Warning($"[dev] mxgrid: no property has the code '{code}'");
            return null;
        }

        /// <summary>The property's save points with place and state; with use, the first one is pressed as by the player.</summary>
        private static void SavePoints(string code, bool use)
        {
            var p = PropertyByCode(code);
            if (p == null) return;
            var points = p.GetComponentsInChildren<Il2CppScheduleOne.Persistence.SavePoint>(true);
            Core.Log.Msg($"[dev] mxsave '{p.PropertyCode}': {points.Length} save point(s)");
            foreach (var sp in points)
                Core.Log.Msg($"[dev] mxsave '{p.PropertyCode}': '{sp.name}' at {sp.transform.position.ToString("0.00")}, active={sp.gameObject.activeInHierarchy}, interactable={(sp.IntObj != null)}");
            if (!use) return;
            if (points.Length == 0 || points[0].IntObj == null) { Core.Log.Warning($"[dev] mxsave '{p.PropertyCode}': nothing to press"); return; }
            points[0].Interacted();
            Core.Log.Msg($"[dev] mxsave '{p.PropertyCode}': pressed '{points[0].name}'");
        }

        /// <summary>
        /// Each grid's tiles as building sees them: whether the coordinate of a tile's place leads back to that tile, and
        /// how many tiles have a wall or fixture standing in them (something solid 0.4 to 1.2 m above the tile that is
        /// not a placed item). A copy of a property should show the same counts as its original. One line per grid,
        /// up to 8 failing tiles listed.
        /// </summary>
        private static void GridTiles(string code)
        {
            var p = PropertyByCode(code);
            if (p == null) return;
            for (int gi = 0; gi < p.Grids.Count; gi++)
            {
                var g = p.Grids[gi];
                int lost = 0, blocked = 0;
                var listed = new List<string>();
                foreach (var tile in g.Tiles)
                {
                    if (tile == null) continue;
                    var pos = tile.transform.position;
                    var local = g.transform.InverseTransformPoint(pos);
                    var coord = new Il2CppScheduleOne.Tiles.Coordinate(Mathf.RoundToInt(local.x / GridTile), Mathf.RoundToInt(local.z / GridTile));
                    var found = g.GetTile(coord);
                    if (found == null || found.Pointer != tile.Pointer)
                    {
                        lost++;
                        if (listed.Count < 8) listed.Add($"lost {tile.x},{tile.y} at {pos.ToString("0.0")}");
                    }
                    var up = g.transform.up;
                    foreach (var c in Physics.OverlapCapsule(pos + up * .4f, pos + up * 1.2f, .1f, ~0, QueryTriggerInteraction.Ignore))
                        if (c != null && c.GetComponentInParent<Il2CppScheduleOne.EntityFramework.GridItem>() == null)
                        {
                            blocked++;
                            if (listed.Count < 8) listed.Add($"blocked {tile.x},{tile.y} by '{c.name}'");
                            break;
                        }
                }
                Core.Log.Msg($"[dev] mxgrid tiles '{p.PropertyCode}' grid {gi} '{g.name}': {g.Tiles.Count} tiles, {lost} not found by their coordinate, " +
                             $"{blocked} with a wall or fixture in them, mirrored={g.transform.localToWorldMatrix.determinant < 0f}" +
                             (listed.Count > 0 ? " (" + string.Join("; ", listed) + ")" : ""));
            }
        }

        /// <summary>Which tile of each of the property's grids lies under a world point, and whether it exists.</summary>
        private static void GridAt(string code, Vector3 point)
        {
            var p = PropertyByCode(code);
            if (p == null) return;
            for (int i = 0; i < p.Grids.Count; i++)
            {
                var g = p.Grids[i];
                var local = g.transform.InverseTransformPoint(point);
                int x = Mathf.RoundToInt(local.x / GridTile), y = Mathf.RoundToInt(local.z / GridTile);
                var tile = g.GetTile(new Il2CppScheduleOne.Tiles.Coordinate(x, y));
                Core.Log.Msg($"[dev] mxgrid at {point.ToString("0.00")}: grid {i} '{g.name}' tile {x},{y} {(tile != null ? "exists" : "missing")}, height above grid {local.y:0.00}");
            }
        }

        /// <summary>
        /// Each grid of a property with its tiles' world extent. With check, every outer edge of every grid's tiles is
        /// probed: a wall or railing must stand on the grid line (from 2 cm into the tile to 1 cm outside), and an edge
        /// without one must be where the floor ends or where another grid's tiles go on. One line per failing edge and a
        /// PASS or FAIL line per grid.
        /// </summary>
        private static void GridEdges(string code, bool check)
        {
            const float size = GridTile, inside = .2f, reach = .45f, wallHeight = .3f;
            var p = PropertyByCode(code);
            if (p == null) return;
            int failedGrids = 0;
            for (int gi = 0; gi < p.Grids.Count; gi++)
            {
                var g = p.Grids[gi];
                var t = g.transform;
                var set = new HashSet<(int, int)>();
                foreach (var tile in g.Tiles) if (tile != null) set.Add((tile.x, tile.y));
                var extent = new Bounds(t.position, Vector3.zero);
                foreach (var (x, y) in set)
                {
                    // A tile is centred on its coordinate.
                    extent.Encapsulate(t.TransformPoint(new Vector3((x - .5f) * size, 0, (y - .5f) * size)));
                    extent.Encapsulate(t.TransformPoint(new Vector3((x + .5f) * size, 0, (y + .5f) * size)));
                }
                var firstTile = g.Tiles.Count > 0 ? g.Tiles[0] : null;
                var firstCollider = firstTile != null ? firstTile.GetComponentInChildren<Collider>() : null;
                Core.Log.Msg($"[dev] mxgrid {code} grid {gi} '{g.name}': {set.Count} tiles, origin {t.position.ToString("0.000")}, yaw {t.eulerAngles.y:0}, " +
                             $"tiles x {extent.min.x:0.000}..{extent.max.x:0.000} z {extent.min.z:0.000}..{extent.max.z:0.000}" +
                             (firstCollider != null ? $", tile {firstTile.x},{firstTile.y} collider x {firstCollider.bounds.min.x:0.000}..{firstCollider.bounds.max.x:0.000} z {firstCollider.bounds.min.z:0.000}..{firstCollider.bounds.max.z:0.000}" : ""));
                if (!check) continue;
                int edges = 0, failed = 0, walls = 0, shared = 0, open = 0;
                foreach (var (x, y) in set)
                    foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        if (set.Contains((x + dx, y + dy))) continue;
                        edges++;
                        var localMid = new Vector3((x + dx * .5f) * size, 0, (y + dy * .5f) * size);
                        var mid = t.TransformPoint(localMid);
                        var outward = t.TransformDirection(new Vector3(dx, 0, dy)).normalized;
                        string where = $"tile {x},{y} edge {(dx != 0 ? (dx > 0 ? "+x" : "-x") : (dy > 0 ? "+y" : "-y"))} at {mid.ToString("0.000")}";
                        if (CoveredByOtherGrid(p, gi, mid + outward * (size / 2f)))
                        {
                            shared++;
                            continue;
                        }
                        var from = mid - outward * inside + Vector3.up * wallHeight;
                        if (Physics.Raycast(from, outward, out var hit, reach, ~0, QueryTriggerInteraction.Ignore))
                        {
                            walls++;
                            float off = hit.distance - inside;
                            if (off > .01f || off < -.02f)
                            {
                                failed++;
                                Core.Log.Warning($"[dev] mxgrid {code} grid {gi} {where}: wall '{PathOf(hit.collider.transform, 6)}' {off * 100f:0.0} cm {(off > 0 ? "beyond" : "inside")} the grid line");
                            }
                            continue;
                        }
                        open++;
                        var probe = mid + outward * .05f + Vector3.up * .5f;
                        if (Physics.Raycast(probe, Vector3.down, out var floor, .7f, ~0, QueryTriggerInteraction.Ignore) && Mathf.Abs(floor.point.y - mid.y) < .08f)
                        {
                            failed++;
                            Core.Log.Warning($"[dev] mxgrid {code} grid {gi} {where}: floor '{PathOf(floor.collider.transform, 6)}' goes on past the grid line without a wall");
                        }
                    }
                bool pass = failed == 0;
                if (!pass) failedGrids++;
                Core.Log.Msg($"[dev] mxgrid {code} grid {gi} '{g.name}' {(pass ? "PASS" : "FAIL")}: {edges} outer edges, {walls} at a wall, {shared} shared with another grid, {open} open, {failed} off the line");
            }
            if (check) Core.Log.Msg($"[dev] mxgrid {code} check: {p.Grids.Count} grids, {failedGrids} failed");
        }

        private static bool CoveredByOtherGrid(Il2CppScheduleOne.Property.Property p, int own, Vector3 point)
        {
            for (int i = 0; i < p.Grids.Count; i++)
            {
                if (i == own) continue;
                var g = p.Grids[i];
                var local = g.transform.InverseTransformPoint(point);
                if (Mathf.Abs(local.y) > .1f) continue;
                int x = Mathf.RoundToInt(local.x / GridTile), y = Mathf.RoundToInt(local.z / GridTile);
                if (g.GetTile(new Il2CppScheduleOne.Tiles.Coordinate(x, y)) != null) return true;
            }
            return false;
        }

        /// <summary>The game's weather enclosure boxes within 40 m of the camera, and whether the camera is inside each.</summary>
        private static void Enclosures()
        {
            var cam = Camera.main;
            if (cam == null) { Core.Log.Warning("[dev] mxcover enclosures: no main camera"); return; }
            var p = cam.transform.position;
            int n = 0;
            foreach (var e in Object.FindObjectsOfType<Il2CppScheduleOne.Core.Weather.BasicEnclosure>())
            {
                if (e == null || Vector3.Distance(e.transform.position, p) > 40f) continue;
                var t = e.transform;
                Core.Log.Msg($"[dev] mxcover enclosure '{PathOf(t)}' {(e.IsBlendZone ? "blend zone" : "box")} at {t.TransformPoint(e.GetCenter())} size {e.GetSize()} rot {t.eulerAngles.y:0}: camera {(e.WithinEnclosure(p) ? "inside" : "outside")}");
                n++;
            }
            Core.Log.Msg($"[dev] mxcover enclosures: {n} within 40 m of {p}");
        }

        private static void WallOff()
        {
            foreach (var go in _walls) if (go != null) Object.Destroy(go);
            Core.Log.Msg($"[dev] mxwall removed {_walls.Count} dev walls");
            _walls.Clear();
        }

        private static void Box(Vector3 a, Vector3 c, string filter)
        {
            var box = new Bounds();
            box.SetMinMax(Vector3.Min(a, c), Vector3.Max(a, c));
            bool Match(Transform t) => filter.Length == 0 || PathOf(t, 8).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            int r = 0, col = 0;
            foreach (var x in Object.FindObjectsOfType<Renderer>(false))
            {
                if (x == null || !x.bounds.Intersects(box) || !Match(x.transform)) continue;
                var m = x.sharedMaterial;
                Core.Log.Msg($"[dev] mxbox renderer '{PathOf(x.transform)}' {x.GetIl2CppType().Name} enabled {x.enabled} layer {LayerMask.LayerToName(x.gameObject.layer)}: " +
                             $"{B(x.bounds)}, material '{(m != null ? m.name : "-")}' shader '{(m != null && m.shader != null ? m.shader.name : "-")}'");
                if (++r >= 80) break;
            }
            foreach (var x in Physics.OverlapBox(box.center, box.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Collide))
            {
                if (x == null || !Match(x.transform)) continue;
                Core.Log.Msg($"[dev] mxbox collider '{PathOf(x.transform)}' {x.GetIl2CppType().Name} trigger {x.isTrigger} layer {LayerMask.LayerToName(x.gameObject.layer)}: {B(x.bounds)}");
                if (++col >= 80) break;
            }
            Core.Log.Msg($"[dev] mxbox {B(box)} '{filter}': {r} renderers, {col} enabled colliders listed (80 each at most)");
        }

        /// <summary>
        /// The open edges (used by one triangle only) of matching mesh renderers inside a world box, chained, with a
        /// point every few metres. Vertices are welded by position, so seams of split normals do not count as open.
        /// </summary>
        private static void Edges(Vector3 a, Vector3 c, string filter)
        {
            var box = new Bounds();
            box.SetMinMax(Vector3.Min(a, c), Vector3.Max(a, c));
            int renderers = 0;
            foreach (var mr in Object.FindObjectsOfType<MeshRenderer>(false))
            {
                if (mr == null || !mr.bounds.Intersects(box)) continue;
                if (PathOf(mr.transform, 8).IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var mesh = World.MeshCarver.BuildBack(mr, "mxedges");
                if (mesh == null)
                {
                    Core.Log.Warning($"[dev] mxedges '{PathOf(mr.transform)}': no triangles could be read");
                    continue;
                }
                renderers++;
                var verts = mesh.vertices;
                var toWorld = mr.transform.localToWorldMatrix;
                var ids = new Dictionary<Vector3Int, int>();
                var points = new List<Vector3>();
                var weld = new int[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                {
                    var w = toWorld.MultiplyPoint3x4(verts[i]);
                    var key = Vector3Int.RoundToInt(w * 100f);
                    if (!ids.TryGetValue(key, out int id))
                    {
                        id = points.Count;
                        ids[key] = id;
                        points.Add(w);
                    }
                    weld[i] = id;
                }
                // Per edge: how often it is used, and the third corner of the last triangle using it.
                var uses = new Dictionary<long, int>();
                var thirds = new Dictionary<long, int>();
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var tris = mesh.GetTriangles(s);
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                        for (int e = 0; e < 3; e++)
                        {
                            int p = weld[tris[t + e]], q = weld[tris[t + (e + 1) % 3]];
                            long k = p < q ? ((long)p << 32) | (uint)q : ((long)q << 32) | (uint)p;
                            uses[k] = uses.TryGetValue(k, out int n) ? n + 1 : 1;
                            thirds[k] = weld[tris[t + (e + 2) % 3]];
                        }
                }
                Object.Destroy(mesh);
                var next = new Dictionary<int, List<int>>();
                int open = 0;
                foreach (var kv in uses)
                {
                    if (kv.Value != 1) continue;
                    int p = (int)(kv.Key >> 32), q = (int)(kv.Key & 0xffffffff);
                    if (!box.Contains((points[p] + points[q]) * 0.5f)) continue;
                    open++;
                    if (!next.TryGetValue(p, out var lp)) next[p] = lp = new List<int>();
                    if (!next.TryGetValue(q, out var lq)) next[q] = lq = new List<int>();
                    lp.Add(q);
                    lq.Add(p);
                }
                Core.Log.Msg($"[dev] mxedges '{PathOf(mr.transform)}': {points.Count} welded vertices, {open} open edges in {B(box)}");
                var seen = new HashSet<int>();
                int chains = 0;
                // Chains start at an end (one neighbour) first, then at whatever is left (closed loops).
                foreach (var start in next.Keys.OrderBy(k => next[k].Count == 1 ? 0 : 1).ToList())
                {
                    if (seen.Contains(start)) continue;
                    var chain = new List<int> { start };
                    seen.Add(start);
                    int cur = start;
                    while (true)
                    {
                        int nxt = -1;
                        foreach (var n in next[cur])
                            if (!seen.Contains(n)) { nxt = n; break; }
                        if (nxt < 0) break;
                        seen.Add(nxt);
                        chain.Add(nxt);
                        cur = nxt;
                    }
                    float len = 0f;
                    for (int i = 1; i < chain.Count; i++) len += Vector3.Distance(points[chain[i - 1]], points[chain[i]]);
                    if (len < 2f) continue;
                    var sb = new System.Text.StringBuilder();
                    float acc = 0f;
                    for (int i = 0; i < chain.Count; i++)
                    {
                        if (i > 0) acc += Vector3.Distance(points[chain[i - 1]], points[chain[i]]);
                        if (i == 0 || i == chain.Count - 1 || acc >= 3f)
                        {
                            var p = points[chain[i]];
                            sb.Append($" ({p.x:0.0},{p.y:0.0},{p.z:0.0})");
                            acc = 0f;
                        }
                    }
                    Core.Log.Msg($"[dev] mxedges chain {++chains}: {chain.Count} points, {len:0.0} m:{sb}");
                    // Per edge: its midpoint's x, how far the triangle's third corner stands above the edge where it
                    // stands over it, and how far the triangle faces up or down (0 for a wall, 1 for flat).
                    var eb = new System.Text.StringBuilder();
                    for (int i = 1; i < chain.Count; i++)
                    {
                        int p = chain[i - 1], q = chain[i];
                        long k = p < q ? ((long)p << 32) | (uint)q : ((long)q << 32) | (uint)p;
                        if (!thirds.TryGetValue(k, out int o)) continue;
                        Vector3 e0 = points[p], e1 = points[q], e2 = points[o];
                        var d = new Vector2(e1.x - e0.x, e1.z - e0.z);
                        float u = d.sqrMagnitude < 1e-8f ? 0.5f : Mathf.Clamp01(Vector2.Dot(new Vector2(e2.x - e0.x, e2.z - e0.z), d) / d.sqrMagnitude);
                        float dy = e2.y - Mathf.Lerp(e0.y, e1.y, u);
                        float ny = Mathf.Abs(Vector3.Cross(e1 - e0, e2 - e0).normalized.y);
                        eb.Append($" {(e0.x + e1.x) * 0.5f:0}:{dy:0.0}/{ny:0.00}");
                    }
                    Core.Log.Msg($"[dev] mxedges chain {chains} edges x:rise/normal-up:{eb}");
                    if (chains >= 30) break;
                }
            }
            Core.Log.Msg($"[dev] mxedges '{filter}' {B(box)}: {renderers} renderers read");
        }

        /// <summary>Switches drawing of every renderer and terrain whose path contains the filter, to find what draws where.</summary>
        private static void Hide(string filter, bool show)
        {
            bool Match(Transform t) => PathOf(t, 8).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            int r = 0, t = 0;
            foreach (var x in Object.FindObjectsOfType<Renderer>(true))
            {
                if (x == null || !Match(x.transform)) continue;
                x.forceRenderingOff = !show;
                r++;
            }
            foreach (var x in Object.FindObjectsOfType<Terrain>(true))
            {
                if (x == null || !Match(x.transform)) continue;
                x.drawHeightmap = show;
                t++;
            }
            Core.Log.Msg($"[dev] mxhide '{filter}' {(show ? "on" : "off")}: {r} renderers, {t} terrains");
        }

        /// <summary>Switches every collider whose path contains the filter on or off.</summary>
        private static void Colliders(string filter, bool on)
        {
            int n = 0;
            foreach (var c in Object.FindObjectsOfType<Collider>(true))
            {
                if (c == null || PathOf(c.transform, 8).IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                c.enabled = on;
                n++;
                Core.Log.Msg($"[dev] mxcollider '{PathOf(c.transform, 6)}' {c.GetIl2CppType().Name} {(on ? "on" : "off")}");
            }
            Core.Log.Msg($"[dev] mxcollider '{filter}' {(on ? "on" : "off")}: {n} colliders");
        }

        /// <summary>Lists the render settings of terrains whose name contains the filter; a pixel error of 0 or more is set.</summary>
        // The weight of every paint layer of the terrains under a point, to match a painted strip to the ground beside it.
        // Without "gpu" the weights come from the texture's CPU copy. With "gpu" they come from the texture the GPU holds,
        // which under a quality level's texture mipmap limit is a lower mip: that is what the terrain draws.
        private static void Splat(float x, float z, bool gpu = false)
        {
            int n = 0;
            foreach (var t in Object.FindObjectsOfType<Terrain>(true))
            {
                var td = t != null ? t.terrainData : null;
                if (td == null) continue;
                var p = t.transform.position;
                float u = (x - p.x) / td.size.x, v = (z - p.z) / td.size.z;
                if (u < 0f || u > 1f || v < 0f || v > 1f) continue;
                n++;
                var layers = td.terrainLayers;
                var weights = new List<string>();
                for (int i = 0; i < td.alphamapTextureCount; i++)
                {
                    Color c;
                    try
                    {
                        var tex = td.GetAlphamapTexture(i);
                        if (gpu)
                        {
                            c = GpuTexel(tex, u, v);
                            Core.Log.Msg($"[dev] mxsplat gpu '{t.name}' texture {i}: global mipmap limit {QualitySettings.globalTextureMipmapLimit}, " +
                                         $"ignores limit {tex.ignoreMipmapLimit}, mips {tex.mipmapCount}, size {tex.width}x{tex.height}");
                        }
                        else c = tex.GetPixelBilinear(u, v);
                    }
                    catch (Exception e) { Core.Log.Warning($"[dev] mxsplat '{t.name}': reading splat texture {i} failed: {e.Message}"); continue; }
                    float[] w = { c.r, c.g, c.b, c.a };
                    for (int k = 0; k < 4 && i * 4 + k < layers.Length; k++)
                        weights.Add($"{layers[i * 4 + k]?.name} {w[k]:0.00}");
                }
                Core.Log.Msg($"[dev] mxsplat{(gpu ? " gpu" : "")} ({x:0.0}, {z:0.0}) on '{t.name}': {string.Join(", ", weights)}");
            }
            if (n == 0) Core.Log.Warning($"[dev] mxsplat: no terrain under ({x:0.0}, {z:0.0})");
        }

        private static void Quality(string level)
        {
            var raw = QualitySettings.names;
            var names = new string[raw.Length];
            for (int k = 0; k < raw.Length; k++) names[k] = raw[k];
            if (level != null)
            {
                int index = int.TryParse(level, out int i) ? i : Array.FindIndex(names, n => n.Equals(level, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || index >= names.Length)
                {
                    Core.Log.Warning($"[dev] mxquality: no level '{level}' (levels: {string.Join(", ", names)})");
                    return;
                }
                QualitySettings.SetQualityLevel(index, true);
            }
            Core.Log.Msg($"[dev] mxquality: '{names[QualitySettings.GetQualityLevel()]}' ({QualitySettings.GetQualityLevel()} of {string.Join(", ", names)}), " +
                         $"texture mipmap limit {QualitySettings.globalTextureMipmapLimit}");
        }

        // One texel of what the GPU holds: a full-size blit samples the highest mip the GPU has, which the mipmap limit sets.
        private static Color GpuTexel(Texture2D src, float u, float v)
        {
            var rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            Texture2D px = null;
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                px = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
                int tx = Mathf.Clamp(Mathf.FloorToInt(u * src.width), 0, src.width - 1), ty = Mathf.Clamp(Mathf.FloorToInt(v * src.height), 0, src.height - 1);
                px.ReadPixels(new Rect(tx, ty, 1, 1), 0, 0, false);
                px.Apply(false);
                return px.GetPixel(0, 0);
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (px != null) Object.Destroy(px);
            }
        }

        private static void TerrainInfo(string filter, float pixelError)
        {
            int n = 0;
            foreach (var t in Object.FindObjectsOfType<Terrain>(true))
            {
                if (t == null || t.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                n++;
                if (pixelError >= 0f) t.heightmapPixelError = pixelError;
                var td = t.terrainData;
                Core.Log.Msg($"[dev] mxterrain '{t.name}' at {t.transform.position}: pixel error {t.heightmapPixelError:0.##}, max LOD {t.heightmapMaximumLOD}, " +
                             $"instanced {t.drawInstanced}, basemap distance {t.basemapDistance:0}, heightmap res {td?.heightmapResolution}, " +
                             $"holes res {td?.holesResolution}, holes compressed {td?.enableHolesTextureCompression}, size {td?.size}, drawn {t.isActiveAndEnabled}");
            }
            if (n == 0) Core.Log.Warning($"[dev] mxterrain: no terrain name contains '{filter}'");
            // A quality level can override every terrain's own pixel error.
            if (pixelError >= 0f && (QualitySettings.terrainQualityOverrides & TerrainQualityOverrides.PixelError) != 0)
                QualitySettings.terrainPixelError = pixelError;
            Core.Log.Msg($"[dev] mxterrain: quality '{QualitySettings.names[QualitySettings.GetQualityLevel()]}' overrides " +
                         $"{QualitySettings.terrainQualityOverrides}, pixel error {QualitySettings.terrainPixelError:0.##}");
        }

        /// <summary>
        /// Compares a terrain's per-patch level-of-detail error with a fresh computation from its heightmap. The
        /// engine picks a coarser mesh for a patch whose stored error is too small, so stale error data makes the
        /// ground jump when the patch finally refines. Without "fix" the stored error is put back after the measurement.
        /// </summary>
        private static void TerrainLod(string filter, bool fix)
        {
            int n = 0;
            foreach (var t in Object.FindObjectsOfType<Terrain>(true))
            {
                if (t == null || t.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var td = t.terrainData;
                if (td == null)
                {
                    Core.Log.Warning($"[dev] mxterrainlod '{t.name}': no terrain data");
                    continue;
                }
                n++;
                float[] before = Copy(td.GetMaximumHeightError());
                int res = td.heightmapResolution;
                td.DirtyHeightmapRegion(new RectInt(0, 0, res, res), TerrainHeightmapSyncControl.HeightAndLod);
                float[] after = Copy(td.GetMaximumHeightError());
                int changed = 0, tooSmall = 0;
                float maxDiff = 0f, maxBefore = 0f, maxAfter = 0f;
                for (int i = 0; i < Math.Min(before.Length, after.Length); i++)
                {
                    float d = after[i] - before[i];
                    maxBefore = Math.Max(maxBefore, before[i]);
                    maxAfter = Math.Max(maxAfter, after[i]);
                    if (Math.Abs(d) <= 1e-5f) continue;
                    changed++;
                    if (d > 0f) tooSmall++;
                    maxDiff = Math.Max(maxDiff, Math.Abs(d));
                }
                if (!fix && before.Length == after.Length) td.OverrideMaximumHeightError(before);
                Core.Log.Msg($"[dev] mxterrainlod '{t.name}' at {t.transform.position}: {changed} of {after.Length} patch errors differ from a fresh " +
                             $"computation ({tooSmall} stored too small), largest difference {maxDiff:0.###}, largest error stored {maxBefore:0.###} " +
                             $"fresh {maxAfter:0.###}; {(fix ? "fresh data kept" : "stored data put back")}");
            }
            if (n == 0) Core.Log.Warning($"[dev] mxterrainlod: no terrain name contains '{filter}'");

            static float[] Copy(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> a)
            {
                var r = new float[a?.Length ?? 0];
                for (int i = 0; i < r.Length; i++) r[i] = a[i];
                return r;
            }
        }

        private static void Line(float ax, float az, float bx, float bz, float step, float fromY)
        {
            var a = new Vector2(ax, az);
            var b = new Vector2(bx, bz);
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / Mathf.Max(0.25f, step)));
            for (int i = 0; i <= n; i++)
            {
                var p = Vector2.Lerp(a, b, (float)i / n);
                var hits = Physics.RaycastAll(new Vector3(p.x, fromY, p.y), Vector3.down, 200f, ~0, QueryTriggerInteraction.Ignore);
                var sorted = hits.ToArray().OrderByDescending(h => h.point.y).Take(4)
                    .Select(h => $"{h.point.y:0.00} '{PathOf(h.collider.transform, 3)}' {h.collider.GetIl2CppType().Name}");
                Core.Log.Msg($"[dev] mxline ({p.x:0.0}, {p.y:0.0}): {string.Join(" | ", sorted)}");
            }
        }

        private static void Ray(Vector3 a, Vector3 b)
        {
            var d = b - a;
            // Back faces count too: a character controller stops at a mesh face from either side, a plain ray only at its front.
            bool backfaces = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = true;
            List<RaycastHit> hits;
            try { hits = Physics.RaycastAll(a, d.normalized, d.magnitude, ~0, QueryTriggerInteraction.Ignore).ToArray().OrderBy(h => h.distance).ToList(); }
            finally { Physics.queriesHitBackfaces = backfaces; }
            foreach (var h in hits)
            {
                string side = Vector3.Dot(h.normal, d) > 0f ? "back face" : "front face";
                Core.Log.Msg($"[dev] mxray {h.distance:0.00} m at {h.point} normal {h.normal} ({side}) '{PathOf(h.collider.transform, 5)}' {h.collider.GetIl2CppType().Name} layer {LayerMask.LayerToName(h.collider.gameObject.layer)}");
                var mc = h.collider.TryCast<MeshCollider>();
                if (mc != null) RayTriangle(mc, h.triangleIndex);
            }
            Core.Log.Msg($"[dev] mxray {a} -> {b}: {hits.Count} hits");
        }

        /// <summary>The mesh a hit collider uses and whether any clearance box of a built connection meets the hit triangle.</summary>
        private static void RayTriangle(MeshCollider mc, int triangle)
        {
            var mesh = mc.sharedMesh;
            if (mesh == null) { Core.Log.Msg("[dev] mxray   no mesh on the collider"); return; }
            string about = $"mesh '{mesh.name}' readable {mesh.isReadable}, convex {mc.convex}, {mesh.vertexCount} vertices, triangle {triangle}";
            if (!mesh.isReadable || triangle < 0) { Core.Log.Msg($"[dev] mxray   {about}"); return; }
            var tris = mesh.triangles;
            var verts = mesh.vertices;
            if (triangle * 3 + 2 >= tris.Length) { Core.Log.Msg($"[dev] mxray   {about} is past the {tris.Length / 3} triangles"); return; }
            var m = mc.transform.localToWorldMatrix;
            Vector3 p0 = m.MultiplyPoint3x4(verts[tris[triangle * 3]]);
            Vector3 p1 = m.MultiplyPoint3x4(verts[tris[triangle * 3 + 1]]);
            Vector3 p2 = m.MultiplyPoint3x4(verts[tris[triangle * 3 + 2]]);
            Core.Log.Msg($"[dev] mxray   {about}: {p0} {p1} {p2}");
            var centre = (p0 + p1 + p2) / 3f;
            foreach (var id in MapExpansionsApi.Expansions)
            {
                var built = BuildPipeline.Get(id);
                if (built == null) continue;
                foreach (var c in built.Connections)
                {
                    int meets = -1, nearest = -1;
                    float best = float.MaxValue;
                    for (int i = 0; i < c.Interior.Count; i++)
                    {
                        if (meets < 0 && c.Interior[i].Intersects(p0, p1, p2)) meets = i;
                        float dist = Vector3.Distance(c.Interior[i].Center, centre);
                        if (dist < best) { best = dist; nearest = i; }
                    }
                    string near = nearest < 0 ? "no boxes" : $"nearest {nearest} {c.Interior[nearest]} {best:0.0} m away";
                    Core.Log.Msg($"[dev] mxray   {c.Name}: {(meets >= 0 ? $"clearance box {meets} meets it" : "no clearance box meets it")}, {near}");
                }
            }
        }

        private static void Lights()
        {
            foreach (var l in Object.FindObjectsOfType<Light>(false))
            {
                if (l.type != LightType.Directional) continue;
                Core.Log.Msg($"[dev] mxlight '{PathOf(l.transform)}' enabled {l.enabled} intensity {l.intensity:0.00} shadows {l.shadows} " +
                             $"cullingMask {l.cullingMask} renderingLayerMask {l.renderingLayerMask}");
            }
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var urp = rp != null ? rp.TryCast<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>() : null;
            string layers = urp == null ? $"pipeline {(rp != null ? rp.GetIl2CppType().Name : "none")}" :
                $"URP shadowDistance {urp.shadowDistance:0} cascades {urp.shadowCascadeCount} lightLayers {urp.useRenderingLayers}";
            Core.Log.Msg($"[dev] mxlight: quality shadowDistance {QualitySettings.shadowDistance:0}; {layers}");
        }

        private static void Hover(bool use)
        {
            var im = Singleton<Il2CppScheduleOne.Interaction.InteractionManager>.Instance;
            var cam = PlayerSingleton<PlayerCamera>.Instance;
            if (im == null || cam == null)
            {
                Core.Log.Warning($"[dev] mxhover: no {(im == null ? "InteractionManager" : "PlayerCamera")}");
                return;
            }
            int mask = GameCompat.Get<LayerMask>(im, "InteractionMask", "_interactionMask", "Interaction_SearchMask").value;
            var layers = new List<string>();
            for (int l = 0; l < 32; l++)
                if ((mask & (1 << l)) != 0) layers.Add(LayerMask.LayerToName(l));
            var o = cam.transform.position;
            var f = cam.transform.forward;
            Core.Log.Msg($"[dev] mxhover camera {o} forward {f}; search mask {string.Join(", ", layers)}; " +
                         $"hovered '{(im.HoveredInteractableObject != null ? PathOf(im.HoveredInteractableObject.transform, 5) : "none")}', " +
                         $"blocked {im.IsAnythingBlockingInteraction()}");
            var hits = Physics.RaycastAll(o, f, 4f, ~0, QueryTriggerInteraction.Collide).ToArray().OrderBy(h => h.distance).ToList();
            foreach (var h in hits)
            {
                var io = h.collider.GetComponentInParent<Il2CppScheduleOne.Interaction.InteractableObject>();
                int layer = h.collider.gameObject.layer;
                Core.Log.Msg($"[dev] mxhover hit {h.distance:0.00} m '{PathOf(h.collider.transform, 5)}' {h.collider.GetIl2CppType().Name} trigger {h.collider.isTrigger}, " +
                             $"layer {LayerMask.LayerToName(layer)} in mask {(mask & (1 << layer)) != 0}, interactable '{(io != null ? io.name : "none")}'");
            }
            Core.Log.Msg($"[dev] mxhover {hits.Count} hits within 4 m");
            if (!use) return;
            var hovered = im.HoveredInteractableObject;
            if (hovered == null)
            {
                Core.Log.Warning("[dev] mxhover use: nothing is hovered");
                return;
            }
            hovered.StartInteract();
            hovered.EndInteract();
            Core.Log.Msg($"[dev] mxhover use: interacted with '{PathOf(hovered.transform, 5)}', state {hovered._interactionState}");
        }

        private static void Lods(Vector3 c, float radius)
        {
            int groups = 0;
            var cam = Camera.main;
            foreach (var g in Object.FindObjectsOfType<LODGroup>(false))
            {
                if (g == null || (g.transform.position - c).magnitude > radius) continue;
                groups++;
                float dist = cam != null ? (cam.transform.position - g.transform.TransformPoint(g.localReferencePoint)).magnitude : -1f;
                Core.Log.Msg($"[dev] mxlod '{PathOf(g.transform, 6)}' at {g.transform.position}: enabled {g.enabled}, size {g.size:0.00}, " +
                             $"reference {g.localReferencePoint}, lossy scale {g.transform.lossyScale}, fade {g.fadeMode}, camera {dist:0.0} m away, bias {QualitySettings.lodBias:0.00}");
                var lods = g.GetLODs();
                for (int i = 0; i < lods.Length; i++)
                {
                    var rs = lods[i].renderers;
                    var names = new List<string>();
                    if (rs != null)
                        foreach (var r in rs)
                            names.Add(r == null ? "null" : $"'{PathOf(r.transform, 2)}' enabled {r.enabled} visible {r.isVisible} batched {r.isPartOfStaticBatch} " +
                                                       $"bounds {r.bounds.center}/{r.bounds.size} root {(r.staticBatchRootTransform == null ? "none" : PathOf(r.staticBatchRootTransform, 3))}");
                    Core.Log.Msg($"[dev] mxlod   level {i} below {lods[i].screenRelativeTransitionHeight:0.000}: {string.Join("; ", names)}");
                }
            }
            foreach (var r in Object.FindObjectsOfType<Renderer>(false))
            {
                if (r == null || (r.bounds.center - c).magnitude > radius || World.LodGroups.Of(r) != null) continue;
                Core.Log.Msg($"[dev] mxlod no group: '{PathOf(r.transform, 4)}' enabled {r.enabled} visible {r.isVisible} batched {r.isPartOfStaticBatch}");
            }
            Core.Log.Msg($"[dev] mxlod: {groups} LOD groups within {radius} m of {c}");
        }

        /// <summary>
        /// Watches the LOD groups within <paramref name="radius"/> of the parked camera for <paramref name="frames"/>
        /// frames. Per group it computes the level Unity should draw (screen height of the group's world size at its
        /// world reference point, times the LOD bias) and reads which level's own renderers were drawn each frame. A group
        /// whose drawn level changes while the camera stands still flickers; one that draws another level than the
        /// computed one, or two levels at once, is wrong. Only groups whose renderers lie in the camera's view count.
        /// </summary>
        private static IEnumerator LodWatch(int frames, float radius, string filter)
        {
            var cam = Camera.main;
            if (cam == null)
            {
                Core.Log.Warning("[dev] mxlodwatch: no main camera");
                yield break;
            }
            var watched = new List<(LODGroup Group, string Path, List<Renderer>[] Own, int Expected, float Height, float Distance, List<int> Seen)>();
            int inRange = 0;
            var planes = UnityEngine.GeometryUtility.CalculateFrustumPlanes(cam);
            float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            foreach (var g in Object.FindObjectsOfType<LODGroup>(false))
            {
                if (g == null || !g.enabled || (g.transform.position - cam.transform.position).magnitude > radius) continue;
                string path = PathOf(g.transform, 8);
                if (filter.Length > 0 && path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                inRange++;
                var lods = g.GetLODs();
                if (lods.Length == 0) continue;
                var counts = new Dictionary<IntPtr, int>();
                foreach (var lod in lods)
                    if (lod.renderers != null)
                        foreach (var r in lod.renderers)
                            if (r != null) counts[r.Pointer] = counts.TryGetValue(r.Pointer, out int c) ? c + 1 : 1;
                var own = new List<Renderer>[lods.Length];
                bool any = false, inView = false;
                for (int i = 0; i < lods.Length; i++)
                {
                    own[i] = new List<Renderer>();
                    if (lods[i].renderers == null) continue;
                    foreach (var r in lods[i].renderers)
                    {
                        if (r == null || counts[r.Pointer] != 1 || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy) continue;
                        own[i].Add(r);
                        any = true;
                        if (UnityEngine.GeometryUtility.TestPlanesAABB(planes, r.bounds)) inView = true;
                    }
                }
                if (!any || !inView) continue;
                var s = g.transform.lossyScale;
                float size = g.size * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
                float distance = (g.transform.TransformPoint(g.localReferencePoint) - cam.transform.position).magnitude;
                float height = size * 0.5f / (Mathf.Max(distance, 0.001f) * tanHalf) * QualitySettings.lodBias;
                int expected = -1;
                for (int i = 0; i < lods.Length; i++)
                    if (height >= lods[i].screenRelativeTransitionHeight) { expected = i; break; }
                watched.Add((g, path, own, expected, height, distance, new List<int>()));
            }
            var eye = cam.transform.position;
            for (int f = 0; f < frames; f++)
            {
                yield return null;
                if (cam == null || (cam.transform.position - eye).sqrMagnitude > 0.0001f)
                {
                    Core.Log.Warning($"[dev] mxlodwatch: the camera moved after {f} frames; park it with mxcam first");
                    yield break;
                }
                foreach (var w in watched)
                {
                    int mask = 0;
                    for (int i = 0; i < w.Own.Length; i++)
                        foreach (var r in w.Own[i])
                            if (r != null && r.isVisible) { mask |= 1 << i; break; }
                    w.Seen.Add(mask);
                }
            }
            int flicker = 0, wrong = 0, culledOk = 0;
            foreach (var w in watched)
            {
                bool flickers = w.Seen.Distinct().Count() > 1;
                int last = w.Seen.Count > 0 ? w.Seen[w.Seen.Count - 1] : 0;
                int expectedMask = w.Expected < 0 ? 0 : 1 << w.Expected;
                // Nothing drawn is fine when the expected level has no renderer of its own in view or is hidden by
                // something in front; another level drawn instead is not.
                bool isWrong = last != 0 && last != expectedMask;
                if (last == 0) culledOk++;
                if (flickers) flicker++;
                if (isWrong) wrong++;
                if (!flickers && !isWrong) continue;
                Core.Log.Msg($"[dev] mxlodwatch {(flickers ? "FLICKER" : "WRONG")} '{w.Path}': expected level {w.Expected} at height {w.Height:0.000} " +
                             $"({w.Distance:0.0} m), drawn levels per frame {string.Join(",", w.Seen.Select(Levels))}");
            }
            Core.Log.Msg($"[dev] mxlodwatch: camera {eye}, fov {cam.fieldOfView:0.0}, bias {QualitySettings.lodBias:0.00}, {frames} frames; " +
                         $"{inRange} groups within {radius:0} m{(filter.Length > 0 ? $" matching '{filter}'" : "")}, {watched.Count} in view; " +
                         $"{flicker} flicker, {wrong} draw another level than computed, {culledOk} drew nothing");
        }

        private static string Levels(int mask)
        {
            if (mask == 0) return "-";
            var l = new List<string>();
            for (int i = 0; i < 31; i++)
                if ((mask & (1 << i)) != 0) l.Add(i.ToString(Ci));
            return string.Join("+", l);
        }

        /// <summary>
        /// Our own meshes in a world box that have no tangents. A normal-mapped material on such a mesh bends its normals
        /// at random on faces along z and drops the relief on faces along x.
        /// </summary>
        private static void Tangents(Vector3 a, Vector3 c)
        {
            var box = new Bounds();
            box.SetMinMax(Vector3.Min(a, c), Vector3.Max(a, c));
            int ours = 0, missing = 0, unreadable = 0;
            foreach (var mr in Object.FindObjectsOfType<MeshRenderer>(false))
            {
                if (mr == null || !mr.enabled || !mr.bounds.Intersects(box) || PartOf(mr.transform) == null) continue;
                var path = PathOf(mr.transform, 8);
                var mf = mr.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null)
                {
                    Core.Log.Warning($"[dev] mxtangents '{path}': no mesh");
                    continue;
                }
                ours++;
                if (!mesh.isReadable)
                {
                    unreadable++;
                    Core.Log.Msg($"[dev] mxtangents '{path}': mesh '{mesh.name}' is not readable");
                    continue;
                }
                var tangents = mesh.tangents;
                bool none = tangents == null || tangents.Length == 0 || tangents.All(t => t.x == 0f && t.y == 0f && t.z == 0f);
                if (!none) continue;
                var uv = mesh.uv;
                if (uv == null || uv.Length == 0)
                {
                    // Tangents follow the texture coordinates; a mesh without them samples one texel and has no ribs to fray.
                    Core.Log.Msg($"[dev] mxtangents '{path}': mesh '{mesh.name}' has no texture coordinates");
                    continue;
                }
                missing++;
                Core.Log.Warning($"[dev] mxtangents none '{path}': mesh '{mesh.name}', {mesh.vertexCount} vertices");
            }
            Core.Log.Msg($"[dev] mxtangents {B(box)}: {ours} renderers of ours, {missing} without tangents, {unreadable} not readable");
        }

        private static void Mats(Vector3 c, float radius)
        {
            int n = 0;
            foreach (var r in Object.FindObjectsOfType<Renderer>(false))
            {
                if (r == null || (r.bounds.ClosestPoint(c) - c).magnitude > radius) continue;
                n++;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null && mf.sharedMesh != null ? $"{mf.sharedMesh.name} ({mf.sharedMesh.subMeshCount} submeshes)" : "no mesh";
                var mats = r.sharedMaterials.Select(m => m == null ? "null" : $"{m.name} [{(m.shader != null ? m.shader.name : "no shader")}" +
                                                         $"{(m.HasProperty("_Cull") ? $", cull {m.GetFloat("_Cull"):0}" : "")}]");
                var s = r.transform.lossyScale;
                Core.Log.Msg($"[dev] mxmats '{PathOf(r.transform, 6)}': enabled {r.enabled}, forced off {r.forceRenderingOff}, visible {r.isVisible}, mesh {mesh}, " +
                             $"scale {s}{(s.x * s.y * s.z < 0f ? " MIRRORED" : "")}, bounds {r.bounds.center}/{r.bounds.size}, materials {string.Join(", ", mats)}");
            }
            Core.Log.Msg($"[dev] mxmats: {n} renderers within {radius} m of {c}");
        }

        private static void LightsNear(Vector3 c, float radius)
        {
            int lights = 0;
            foreach (var l in Object.FindObjectsOfType<Light>(true))
            {
                if (l == null || l.type == LightType.Directional || (l.transform.position - c).magnitude > radius) continue;
                lights++;
                Core.Log.Msg($"[dev] mxlight near '{PathOf(l.transform, 6)}' {l.type} at {l.transform.position}: active {l.gameObject.activeInHierarchy}, " +
                             $"enabled {l.enabled}, intensity {l.intensity:0.00}, range {l.range:0.0}, culling {l.cullingMask}");
            }
            var byKind = new Dictionary<string, int>();
            foreach (var r in Object.FindObjectsOfType<MeshRenderer>(false))
            {
                if (r == null || (r.bounds.center - c).magnitude > radius) continue;
                var root = r.transform.root.name;
                var side = root.StartsWith("MapExpansions.", StringComparison.Ordinal) ? (PathOf(r.transform, 99).Contains("/Copies/") ? "copy" : "expansion") : "main";
                var anchor = r.probeAnchor == null ? "own place" : $"anchor '{PathOf(r.probeAnchor, 3)}' at {r.probeAnchor.position}";
                var key = $"{side} lightmap {(r.lightmapIndex is >= 0 and < 65534 ? "baked" : "none")} probes {r.lightProbeUsage} reflections {r.reflectionProbeUsage} from {anchor}";
                byKind[key] = byKind.TryGetValue(key, out var n) ? n + 1 : 1;
            }
            foreach (var kv in byKind) Core.Log.Msg($"[dev] mxlight near renderers {kv.Key}: {kv.Value}");
            Core.Log.Msg($"[dev] mxlight near: {lights} point/spot lights within {radius} m of {c}; ambient {RenderSettings.ambientMode} {RenderSettings.ambientLight}");
        }

        /// <summary>
        /// Lights every renderer within <paramref name="radius"/> of <paramref name="c"/> by the light and reflection
        /// probes at <paramref name="at"/>, to compare a building's look under another place's probes.
        /// </summary>
        private static void Anchor(Vector3 c, float radius, Vector3 at)
        {
            var anchor = new GameObject("MapExpansions.DevProbeAnchor").transform;
            anchor.position = at;
            int n = 0;
            foreach (var r in Object.FindObjectsOfType<Renderer>(false))
            {
                if (r == null || (r.bounds.center - c).magnitude > radius) continue;
                r.probeAnchor = anchor;
                n++;
            }
            Core.Log.Msg($"[dev] mxanchor: {n} renderers within {radius} m of {c} now take their probes at {at}");
        }

        /// <summary>Switches the fog pass ("feature"), the volumetric fog ("volumetric") or both ("all").</summary>
        private static void Fog(string which, bool on)
        {
            var env = NetworkSingleton<EnvironmentManager>.Instance;
            string feature;
            if (which == "volumetric") feature = "fog feature untouched";
            else if (env == null) feature = "no EnvironmentManager";
            else if (env._fogFeature == null) feature = "no fog feature";
            else
            {
                env._fogFeature.SetActive(on);
                feature = $"fog feature active {env._fogFeature.isActive}";
            }
            var fx = Singleton<EnvironmentFX>.Instance;
            string volumetric;
            if (which == "feature") volumetric = "volumetric fog untouched";
            else if (fx == null) volumetric = "no EnvironmentFX";
            else if (fx.VolumetricFog == null) volumetric = "no volumetric fog";
            else
            {
                fx.VolumetricFog.enabled = on;
                volumetric = $"volumetric fog enabled {fx.VolumetricFog.enabled}";
            }
            Core.Log.Msg($"[dev] mxfog {which} {(on ? "on" : "off")}: {feature}; {volumetric}");
        }
    }

    [HarmonyPatch(typeof(Il2CppScheduleOne.Console), nameof(Il2CppScheduleOne.Console.SubmitCommand), new[] { typeof(string) })]
    internal static class SubmitCommandStringPatch
    {
        private static bool Prefix(string args) => !DevConsole.TryHandle(args);
    }

    [HarmonyPatch(typeof(Il2CppScheduleOne.Console), nameof(Il2CppScheduleOne.Console.SubmitCommand), new[] { typeof(Il2CppSystem.Collections.Generic.List<string>) })]
    internal static class SubmitCommandListPatch
    {
        private static bool Prefix(Il2CppSystem.Collections.Generic.List<string> args) => !DevConsole.TryHandle(args);
    }
}
#endif
