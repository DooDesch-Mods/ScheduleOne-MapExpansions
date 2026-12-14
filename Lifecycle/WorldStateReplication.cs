using HarmonyLib;
using Il2CppFishNet;
using Il2CppFishNet.Connection;
using Il2CppScheduleOne.Networking;

namespace MapExpansions.Lifecycle
{
    internal static class WorldStateReplication
    {
        private sealed class Gate
        {
            internal NetworkConnection Connection;
            internal PeerWorldStateAck Ack;
            /// <summary>
            /// Native tasks of this peer, in their original order. They stay out of the queue until the acknowledgement;
            /// requestsByConnection keeps them counted, so vanilla cannot signal replication complete.
            /// </summary>
            internal readonly List<ReplicationQueue.ReplicationRequest> Held = new();
            internal int Requests;
            internal string LastFailure;
            internal double NextKeepAlive;
            internal int KeepAlives;
            internal bool KeepAliveFailed;
#if DEBUG
            internal long DeferredConfirm = -1;
#endif
        }
#if DEBUG
        /// <summary>`mxjoin hold`: a join's acknowledgement counts only this long after the join began, as on a slow client.</summary>
        internal static double DebugMinHold;
        /// <summary>`mxjoin quiet`: the limit without word from a joining peer, for a before/after test; 0 = the release value.</summary>
        internal static double DebugQuietLimit;
#endif
        private static double QuietLimit
        {
            get
            {
#if DEBUG
                if (DebugQuietLimit > 0) return DebugQuietLimit;
#endif
                return PeerWorldStateAck.TimeoutSeconds;
            }
        }
        // A joining client stops waiting 45 s after its replication began (JoinWindow). While its tasks are held, the
        // host names this task every KeepAliveSeconds; ClientJoinWindow restarts the client's window on each name.
        // Vanilla names its tasks after their type, so the loading screen reads "Syncing MapExpansions...".
        private const string KeepAliveTask = "MapExpansions";
        private const double KeepAliveSeconds = 2;
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static readonly Dictionary<int, Gate> Gates = new();
        // Requests of connections that are gone. Vanilla drops an invalid request and cleans its bookkeeping.
        private static readonly List<ReplicationQueue.ReplicationRequest> Orphaned = new();
        // Reused between frames, so an update with nothing to do allocates nothing.
        private static readonly List<ReplicationQueue.ReplicationRequest> Released = new();
        private static readonly List<int> Dead = new();
        private static readonly List<int> Expired = new();
        private static readonly List<int> Due = new();
        private static double Now => Clock.Elapsed.TotalSeconds;

        private static Gate For(NetworkConnection connection)
        {
            int peer = connection.ClientId;
            if (Gates.TryGetValue(peer, out var gate) && gate.Connection.Pointer == connection.Pointer) return gate;
            if (gate != null) Orphaned.AddRange(gate.Held);
            Gates[peer] = gate = new Gate { Connection = connection, Ack = new PeerWorldStateAck(Now) };
            return gate;
        }
        internal static bool Require(int peerId, long revision)
        {
            if (!Registry.HasWorldStates || !InstanceFinder.IsServer || revision < 0 ||
                !InstanceFinder.ServerManager.Clients.TryGetValue(peerId, out var connection) || connection.IsHost)
            { Core.Log.Error($"world state replication: cannot require revision {revision} for remote peer {peerId}"); return false; }
            var gate = For(connection);
            if (!gate.Ack.Require(revision, Now))
            { Core.Log.Error($"world state replication: rejected peer {peerId} revision {revision}, current {gate.Ack.Revision}, timedOut={gate.Ack.TimedOut}"); return false; }
            return true;
        }
        internal static bool Confirm(int peerId, long revision)
        {
#if DEBUG
            if (Gates.TryGetValue(peerId, out var slow) && !slow.Ack.EverConfirmed && revision == slow.Ack.Revision && Now - slow.Ack.Started < DebugMinHold)
            {
                slow.DeferredConfirm = revision;
                Core.Log.Msg($"world state replication: mxjoin hold defers peer {peerId}'s acknowledgement of revision {revision} " +
                             $"to {DebugMinHold:0} s after its join began ({Now - slow.Ack.Started:0.0} s now)");
                return true;
            }
#endif
            if (!Gates.TryGetValue(peerId, out var gate) || !gate.Ack.Confirm(revision))
            { Core.Log.Warning($"world state replication: peer {peerId} acknowledgement {revision} does not match a pending live revision"); return false; }
            Core.Log.Msg($"world state replication: peer {peerId} confirmed revision {revision}; native replication released");
            return true;
        }
        internal static bool Progress(int peerId, long revision)
        {
            if (!Gates.TryGetValue(peerId, out var gate))
            { Core.Log.Warning($"world state replication: progress {revision} from peer {peerId} without a join gate"); return false; }
            bool first = gate.Ack.LastProgress < 0;
            if (!gate.Ack.Progress(revision, Now))
            {
                Core.Log.Msg($"world state replication: progress {revision} from peer {peerId} ignored (pending {gate.Ack.Revision}, confirmed={gate.Ack.Confirmed}, timedOut={gate.Ack.TimedOut})");
                return false;
            }
            if (first) Core.Log.Msg($"world state replication: peer {peerId} is applying revision {gate.Ack.Revision}; its join wait restarts with each report");
            return true;
        }
        internal static void Reset()
        {
            int held = Gates.Values.Sum(g => g.Held.Count) + Orphaned.Count + Released.Count;
            if (held > 0) Core.Log.Msg($"world state replication: {held} held native tasks dropped with the session");
            Gates.Clear();
            Orphaned.Clear();
            Released.Clear();
        }

        private static void Sweep(ReplicationQueue native)
        {
            var queue = native.queue;
            double now = Now;
            Dead.Clear();
            Expired.Clear();
            Due.Clear();
            foreach (var pair in Gates)
            {
                var gate = pair.Value;
                if (!gate.Connection.IsValid)
                {
                    Orphaned.AddRange(gate.Held);
                    gate.Held.Clear();
                    Dead.Add(pair.Key);
                }
#if DEBUG
                else if (gate.DeferredConfirm >= 0)
                {
                    if (now - gate.Ack.Started < DebugMinHold) continue;
                    long revision = gate.DeferredConfirm;
                    gate.DeferredConfirm = -1;
                    Core.Log.Msg($"world state replication: mxjoin hold ends for peer {pair.Key} after {now - gate.Ack.Started:0.0} s");
                    if (!gate.Ack.Confirm(revision)) Core.Log.Error($"world state replication: deferred acknowledgement {revision} of peer {pair.Key} no longer matches revision {gate.Ack.Revision}");
                    else Core.Log.Msg($"world state replication: peer {pair.Key} confirmed revision {revision}; native replication released");
                }
#endif
                else if (gate.Ack.Confirmed)
                {
                    Released.AddRange(gate.Held);
                    gate.Held.Clear();
                }
                else if (gate.Ack.Expire(now, QuietLimit)) Expired.Add(pair.Key);
            }
            foreach (int peer in Dead)
            {
                Gates.Remove(peer);
                Core.Log.Msg($"world state replication: peer {peer} left; its gate is closed");
            }
            InsertAtFront(queue, Released);
            InsertAtFront(queue, Orphaned);
            foreach (int peer in Expired) Kick(peer, Gates[peer], now);

            for (int i = 0; i < queue.Count;)
            {
                var request = queue[i];
                var target = request?.Target;
                if (target == null || !target.IsValid || target.IsHost) { i++; continue; }
                var gate = For(target);
                if (gate.Ack.Confirmed) { i++; continue; }
                gate.Held.Add(request);
                queue.RemoveAt(i);
            }

            foreach (var pair in Gates)
            {
#if DEBUG
                // The peer already acknowledged; another request would only make it apply the same state again.
                if (pair.Value.DeferredConfirm >= 0) continue;
#endif
                if (pair.Value.Ack.ShouldRequest(now)) Due.Add(pair.Key);
            }
            foreach (int peer in Due) RequestSnapshot(peer, Gates[peer], now);

            foreach (var pair in Gates)
            {
                var gate = pair.Value;
                // Only a join waits on the window; after the first acknowledgement the client is already in the world.
                if (gate.Ack.EverConfirmed || gate.Ack.Confirmed || gate.Ack.TimedOut || gate.Held.Count == 0 || now < gate.NextKeepAlive) continue;
                gate.NextKeepAlive = now + KeepAliveSeconds;
                KeepAlive(native, pair.Key, gate, now);
            }
        }

        private static void KeepAlive(ReplicationQueue native, int peer, Gate gate, double now)
        {
            try
            {
                native.SetReplicationTask(gate.Connection, KeepAliveTask);
                if (++gate.KeepAlives == 1)
                    Core.Log.Msg($"world state replication: peer {peer}'s loading screen waits for its snapshot ACK ({gate.Held.Count} native tasks held); " +
                                 $"a keepalive every {KeepAliveSeconds:0} s keeps vanilla's 45 s join limit from closing it");
            }
            catch (Exception e)
            {
                if (gate.KeepAliveFailed) return;
                gate.KeepAliveFailed = true;
                Core.Log.Warning($"world state replication: keepalive to peer {peer} failed after {now - gate.Ack.Started:0.0}s; " +
                                 $"its load can finish 45 s after it began, with its world half replicated: {e}");
            }
        }

        /// <summary>Earlier tasks go before new ones and keep their order. Each is taken off the list once it is back.</summary>
        private static void InsertAtFront(Il2CppSystem.Collections.Generic.List<ReplicationQueue.ReplicationRequest> queue, List<ReplicationQueue.ReplicationRequest> requests)
        {
            for (int i = requests.Count - 1; i >= 0; i--)
            {
                queue.Insert(0, requests[i]);
                requests.RemoveAt(i);
            }
        }

        private static void RequestSnapshot(int peer, Gate gate, double now)
        {
            gate.Requests++;
            if (gate.Requests == 1)
                Core.Log.Msg($"world state replication: withholding peer {peer}'s native tasks until its snapshot ACK ({gate.Held.Count} held)");
            else
                Core.Log.Warning($"world state replication: peer {peer} has not acknowledged revision {gate.Ack.Revision} after {now - gate.Ack.Started:0.0}s; " +
                                 $"snapshot request {gate.Requests}, {gate.Held.Count} native tasks held, last request: {gate.LastFailure ?? "delivered to the consumer"}");
            gate.LastFailure = MapExpansionsApi.RaisePeerWorldStateRequested(peer);
        }

        private static void Kick(int peer, Gate gate, double now)
        {
            string cause = gate.LastFailure ?? (gate.Ack.Revision < 0 ? "the consumer never required a revision for this peer" : "the peer did not acknowledge the snapshot");
            Core.Log.Error($"world state replication: disconnecting peer {peer} during its join: no acknowledgement of revision {gate.Ack.Revision} after " +
                           $"{now - gate.Ack.Started:0.00}s (limit {QuietLimit}s without word, {PeerWorldStateAck.JoinCapSeconds}s in total), " +
                           $"last progress {(gate.Ack.LastProgress < 0 ? "never" : $"{now - gate.Ack.LastProgress:0.0}s ago")}, {gate.Requests} snapshot requests, {gate.Held.Count} native tasks held; cause: {cause}");
            gate.Connection.Disconnect(true);
        }

        [HarmonyPatch(typeof(ReplicationQueue), nameof(ReplicationQueue.Update))]
        private static class BeforeNativeReplication
        {
            private static void Prefix(ReplicationQueue __instance)
            {
                // Runs every frame: installs without world states and idle hosts leave here without allocating.
                if (!Registry.HasWorldStates || !InstanceFinder.IsServer) return;
                if (Gates.Count == 0 && __instance.queue.Count == 0) return;
                try { Sweep(__instance); }
                catch (Exception e)
                {
                    Core.Log.Error($"world state replication: failed to withhold native tasks; original update will not execute: {e}");
                    throw;
                }
            }
        }
    }
}
