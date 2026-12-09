namespace MapExpansions.Lifecycle
{
    /// <summary>
    /// The joining client's replication window. Vanilla finishes a client's load <see cref="VanillaSeconds"/> after its
    /// replication began, done or not (LoadManager waits for ReplicationDoneForLocalPlayer or
    /// LocalPlayerReplicationTimedOut). While the host holds the peer's native tasks for a world-state snapshot, that
    /// window runs out with the world half replicated. Each task the host names moves the window's start to that moment,
    /// so the client waits as long as the host is still working on it, but never past <see cref="MaxSeconds"/> after
    /// the first start.
    /// </summary>
    internal static class JoinWindow
    {
        internal const float VanillaSeconds = 45f;
        // The host gives a join PeerWorldStateAck.JoinCapSeconds (180 s) before it drops the peer, and vanilla
        // replication runs after the release; one more minute covers a large save.
        internal const float MaxSeconds = 240f;

        /// <summary>The window start for a task named at <paramref name="now"/>; never earlier than <paramref name="current"/>.</summary>
        internal static float Restart(float firstStart, float current, float now)
        {
            float latest = firstStart + MaxSeconds - VanillaSeconds;
            return System.Math.Max(current, System.Math.Min(now, latest));
        }

        /// <summary>True once the window would already have closed under vanilla's fixed limit.</summary>
        internal static bool PastVanilla(float firstStart, float now) => now - firstStart >= VanillaSeconds;

        /// <summary>True when <see cref="Restart"/> can no longer move the window.</summary>
        internal static bool Capped(float firstStart, float now) => now >= firstStart + MaxSeconds - VanillaSeconds;
    }
}
