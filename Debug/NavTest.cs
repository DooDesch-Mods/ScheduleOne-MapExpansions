#if DEBUG
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppScheduleOne.NPCs;
using Il2CppScheduleOne.PlayerScripts;
using MapExpansions.Navigation;
using MelonLoader;
using UnityEngine;
using UnityEngine.AI;
using static MapExpansions.Debug.DevConsole;
using NpcBehaviour = Il2CppScheduleOne.NPCs.Behaviour.Behaviour;

namespace MapExpansions.Debug
{
    /// <summary>
    /// NPC navigation tests, all under <c>mxnav</c>:
    ///
    /// mxnav sample x y z                   nearest NavMesh point per agent type
    /// mxnav path ax ay az bx by bz         path status and length for the Humanoid agent
    /// mxnav walk id|nearest x y z          walk an NPC there with its schedule off, watching for warps
    /// mxnav watch x y z [r] | watch off    list the bake-layer colliders at a point in the frame of each state bake
    /// mxnav carve x y z sx sy sz | carve off   cut a box out of the walking map, as a placed machine does
    /// </summary>
    internal static class NavTest
    {
        /// <summary>Set by "mxnav watch x y z [r]": a state bake logs the bake-layer colliders there just before it builds.</summary>
        internal static Vector3? BakeWatch;
        internal static float BakeWatchRadius = 0.6f;
        internal static NPC Watched;
        internal static int WatchedWarps;

        private static GameObject _carve;

        private static void Carve(Vector3 centre, Vector3 size)
        {
            CarveOff();
            _carve = new GameObject("MapExpansions.DevCarve");
            _carve.transform.position = centre;
            var obstacle = _carve.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Box;
            obstacle.size = size;
            obstacle.carving = true;
            Core.Log.Msg($"[dev] mxnav carve on at {centre}, size {size}");
        }

        private static void CarveOff()
        {
            if (_carve != null) UnityEngine.Object.Destroy(_carve);
            _carve = null;
        }

        internal static void Handle(string[] parts)
        {
            string sub = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
            switch (sub)
            {
                case "sample" when parts.Length > 4: Sample(V(parts, 2)); break;
                case "path" when parts.Length > 7: Path(V(parts, 2), V(parts, 5)); break;
                case "walk" when parts.Length > 5: Walk(parts[2], V(parts, 3)); break;
                case "watch" when parts.Length > 2 && parts[2] == "off":
                    BakeWatch = null;
                    Core.Log.Msg("[dev] mxnav watch off");
                    break;
                case "watch" when parts.Length > 4:
                    BakeWatch = V(parts, 2);
                    BakeWatchRadius = parts.Length > 5 ? F(parts[5]) : 0.6f;
                    Core.Log.Msg($"[dev] mxnav watch: every state bake lists its source colliders within {BakeWatchRadius} m of {BakeWatch}");
                    break;
                case "carve" when parts.Length > 2 && parts[2] == "off":
                    CarveOff();
                    Core.Log.Msg("[dev] mxnav carve off");
                    break;
                case "carve" when parts.Length > 7: Carve(V(parts, 2), V(parts, 5)); break;
                default:
                    Core.Log.Warning("[dev] mxnav sample|path|walk|watch|carve (see NavTest docs)");
                    break;
            }
        }

        private static void Sample(Vector3 pos)
        {
            foreach (int id in NpcNavigation.AgentTypes())
            {
                var filter = new NavMeshQueryFilter { agentTypeID = id, areaMask = NavMesh.AllAreas };
                bool ok = NavMesh.SamplePosition(pos, out NavMeshHit hit, 20f, filter);
                Core.Log.Msg($"[dev] mxnav sample {pos} {NavMesh.GetSettingsNameFromID(id)}: {(ok ? $"{hit.position} ({hit.distance:0.0} m)" : "none within 20 m")}");
            }
        }

        private static void Path(Vector3 a, Vector3 b)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = 0, areaMask = NavMesh.AllAreas };
            var path = new NavMeshPath();
            var t = System.Diagnostics.Stopwatch.StartNew();
            bool ok = NavMesh.CalculatePath(a, b, filter, path);
            var corners = path.corners;
            float len = 0f;
            for (int i = 1; i < corners.Length; i++) len += Vector3.Distance(corners[i - 1], corners[i]);
            string last = corners.Length > 0 ? corners[corners.Length - 1].ToString() : "-";
            Core.Log.Msg($"[dev] mxnav path {a} -> {b}: ok={ok} status={path.status} corners={corners.Length} length={len:0} m end={last} ({t.ElapsedMilliseconds} ms)");
        }

        private static void Walk(string who, Vector3 target)
        {
            NPC npc = null;
            var me = Player.Local;
            float best = float.MaxValue;
            var reg = NPCManager.NPCRegistry;
            for (int i = 0; i < reg.Count; i++)
            {
                var n = reg[i];
                if (n == null || n.Movement == null || !n.gameObject.activeInHierarchy) continue;
                if (who != "nearest")
                {
                    if (string.Equals(n.ID, who, StringComparison.OrdinalIgnoreCase)) { npc = n; break; }
                    continue;
                }
                if (me == null) break;
                float d = Vector3.Distance(n.transform.position, me.transform.position);
                if (d < best) { best = d; npc = n; }
            }
            if (npc == null)
            {
                Core.Log.Warning($"[dev] mxnav walk: no NPC '{who}'");
                return;
            }
            var sched = npc.GetComponentInChildren<NPCScheduleManager>(true);
            if (sched != null) sched.DisableSchedule();
            else Core.Log.Warning($"[dev] mxnav walk: {npc.ID} has no schedule manager; its behaviour may override the walk");
            // Behaviours run beside the schedule: an employee's wait behaviour sends him back to his place whenever he is not
            // moving, and after five failed path requests it warps him there. The walk switches every enabled behaviour off
            // and back on when it ends.
            var paused = new List<NpcBehaviour>();
            foreach (var b in npc.GetComponentsInChildren<NpcBehaviour>(true))
            {
                if (b == null || !b.Enabled) continue;
                b.Disable_Networked(null);
                paused.Add(b);
            }
            Watched = npc;
            WatchedWarps = 0;
            Core.Log.Msg($"[dev] mxnav walk: {npc.ID} from {npc.transform.position} to {target}, schedule off, {paused.Count} behaviour(s) off");
            MelonCoroutines.Start(Watch(npc, target, paused));
        }

        private static void Resume(NPC npc, List<NpcBehaviour> paused)
        {
            int resumed = 0;
            foreach (var b in paused)
            {
                if (b == null) continue;
                b.Enable_Networked();
                resumed++;
            }
            Core.Log.Msg($"[dev] mxnav walk: {(npc != null ? npc.ID : "NPC gone")}, {resumed} of {paused.Count} behaviour(s) back on");
        }

        private static string AgentDetail(NPC npc)
        {
            var agent = npc.Movement._agent;
            if (agent == null) return "no agent";
            var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
            bool sampled = NavMesh.SamplePosition(npc.transform.position, out NavMeshHit hit, 1f, filter);
            return $"onLink={agent.isOnOffMeshLink} path={agent.pathStatus} hasPath={agent.hasPath} pending={agent.pathPending} " +
                   $"next={agent.nextPosition} mesh={(sampled ? $"{hit.distance:0.00} m" : "none within 1 m")} moving={npc.Movement.IsMoving}";
        }

        private static IEnumerator Watch(NPC npc, Vector3 target, List<NpcBehaviour> paused)
        {
            // The behaviour that was active pauses on the next frame and stops the agent; the walk starts after that.
            yield return null;
            yield return null;
            if (npc == null)
            {
                Core.Log.Warning("[dev] mxnav walk: NPC gone before the walk started");
                Resume(null, paused);
                yield break;
            }
            npc.Movement.SetDestination(target);
            Core.Log.Msg($"[dev] mxnav walk: {npc.ID} destination set, {AgentDetail(npc)}");
            Vector3 last = npc.transform.position;
            float start = Time.time, lastLog = 0f, maxStep = 0f, travelled = 0f;
            while (npc != null && Watched == npc && Time.time - start < 600f)
            {
                yield return null;
                if (npc == null) break;
                Vector3 p = npc.transform.position;
                float step = Vector3.Distance(p, last);
                travelled += step;
                if (step > maxStep) maxStep = step;
                if (step > 3f) Core.Log.Warning($"[dev] mxnav walk: {npc.ID} jumped {step:0.0} m in one frame at {last} -> {p}");
                last = p;
                if (Time.time - lastLog > 3f)
                {
                    lastLog = Time.time;
                    Core.Log.Msg($"[dev] mxnav walk: {npc.ID} at {p}, {Vector3.Distance(p, target):0} m left, {AgentDetail(npc)}");
                }
                if (Vector3.Distance(p, target) < 2f)
                {
                    Core.Log.Msg($"[dev] mxnav walk: {npc.ID} arrived after {Time.time - start:0} s, {travelled:0} m, largest step {maxStep:0.00} m, warps {WatchedWarps}, {AgentDetail(npc)}");
                    // A walk that is over stops reporting warps; later warps of this NPC belong to its own routine.
                    if (Watched == npc) Watched = null;
                    Resume(npc, paused);
                    yield break;
                }
            }
            if (Watched == npc) Watched = null;
            Core.Log.Warning($"[dev] mxnav walk: watch ended without arrival after {Time.time - start:0} s, {travelled:0} m, largest step {maxStep:0.00} m, warps {WatchedWarps}" +
                             (npc != null ? ", " + AgentDetail(npc) : ", NPC gone"));
            Resume(npc, paused);
        }
    }

    /// <summary>Reports every warp of the NPC that mxnav walk watches.</summary>
    [HarmonyPatch]
    internal static class WatchWarpPatch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(NPCMovement)))
                if (m.Name == "Warp") yield return m;
        }

        private static void Prefix(NPCMovement __instance)
        {
            var w = NavTest.Watched;
            if (w == null || __instance == null || w.Movement == null || w.Movement.Pointer != __instance.Pointer) return;
            NavTest.WatchedWarps++;
            Core.Log.Warning($"[dev] mxnav walk: {w.ID} warped (NPCMovement.Warp) at {__instance.transform.position}");
        }
    }
}
#endif
