using System.Reflection;
using HarmonyLib;
using Il2CppFishNet;
using Il2CppScheduleOne.Networking;
using UnityEngine;

namespace MapExpansions.Lifecycle
{
    /// <summary>
    /// Client side of <see cref="JoinWindow"/>. Each task name the host sends (vanilla's SetReplicationTask target RPC,
    /// including the host's keepalive while it holds this client's tasks) restarts vanilla's 45 s replication window.
    /// Without it the client finished loading while the host still held its tasks: stations without their data, the host
    /// player missing, and other mods' join handshakes sent into a half-loaded world.
    /// </summary>
    [HarmonyPatch]
    internal static class ClientJoinWindow
    {
        private const string ReaderPrefix = "RpcReader___Target_SetReplicationTask_";
        private static IntPtr _queue;
        private static float _firstStart;
        private static bool _pastVanilla, _capped;

        // The RPC reader is called through FishNet's delegate table, so the native build cannot inline it. Its name
        // carries a hash of the signature, which a game update can change.
        private static MethodBase Reader() => typeof(ReplicationQueue).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name.StartsWith(ReaderPrefix, StringComparison.Ordinal) && m.GetParameters().Length == 2);

        private static bool Prepare()
        {
            if (Reader() != null) return true;
            Core.Log.Warning($"join window: ReplicationQueue.{ReaderPrefix}* not found; a joining client keeps vanilla's 45 s limit " +
                             "and can finish loading while the host still holds its world");
            return false;
        }

        private static MethodBase TargetMethod() => Reader();

        private static void Postfix(ReplicationQueue __instance)
        {
            try { Restart(__instance); }
            catch (Exception e) { Core.Log.Error($"join window: could not restart the replication window: {e}"); }
        }

#if DEBUG
        // MX_JOIN_WINDOW=off in the client's environment keeps vanilla's fixed limit, for a before/after test of a join.
        private static readonly bool DebugOff = string.Equals(Environment.GetEnvironmentVariable("MX_JOIN_WINDOW"), "off", StringComparison.OrdinalIgnoreCase);
        private static bool _debugOffLogged;
#endif

        private static void Restart(ReplicationQueue queue)
        {
            if (queue == null || InstanceFinder.IsServer || queue.ReplicationDoneForLocalPlayer || !Registry.HasWorldStates) return;
#if DEBUG
            if (DebugOff)
            {
                if (!_debugOffLogged) Core.Log.Msg("join window: MX_JOIN_WINDOW=off, vanilla's 45 s limit stays");
                _debugOffLogged = true;
                return;
            }
#endif
            if (_queue != queue.Pointer)
            {
                _queue = queue.Pointer;
                _firstStart = queue.timeOnReplicationStart;
                _pastVanilla = _capped = false;
            }
            float now = Time.timeSinceLevelLoad;
            float start = JoinWindow.Restart(_firstStart, queue.timeOnReplicationStart, now);
            if (!_pastVanilla && JoinWindow.PastVanilla(_firstStart, now))
            {
                _pastVanilla = true;
                Core.Log.Msg($"join window: replication still running after {now - _firstStart:0} s (task '{queue.CurrentReplicationTask}'); " +
                             $"the load keeps waiting while the host sends, up to {JoinWindow.MaxSeconds:0} s");
            }
            if (!_capped && JoinWindow.Capped(_firstStart, now))
            {
                _capped = true;
                Core.Log.Warning($"join window: replication still running after {now - _firstStart:0} s; the load finishes " +
                                 $"{JoinWindow.VanillaSeconds:0} s after this without the rest of the host's world");
            }
            queue.timeOnReplicationStart = start;
        }
    }
}
