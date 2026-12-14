using MapExpansions.Lifecycle;

namespace MapExpansions.Tests
{
    public static class WorldStateSafetyTests
    {
        public static void OpeningPreservesExactlyTheRemainingSolidVolume()
        {
            var source = new BoxDifference.Box(0, 0, 0, 4, 3, 2);
            var opening = new BoxDifference.Box(1, 0, -1, 3, 2, 3);
            var slabs = BoxDifference.Subtract(source, opening);
            Check.Eq(16f, slabs.Sum(x => x.Volume));
            for (int i = 0; i < slabs.Count; i++)
                for (int j = i + 1; j < slabs.Count; j++)
                {
                    var a = slabs[i]; var b = slabs[j];
                    Check.False(MathF.Min(a.MaxX, b.MaxX) > MathF.Max(a.MinX, b.MinX) &&
                        MathF.Min(a.MaxY, b.MaxY) > MathF.Max(a.MinY, b.MinY) &&
                        MathF.Min(a.MaxZ, b.MaxZ) > MathF.Max(a.MinZ, b.MinZ), "solid slabs overlap");
                }
        }
        public static void AContainedOpeningLeavesSixSlabsAndNoSolidCenter()
        {
            var slabs = BoxDifference.Subtract(new(0, 0, 0, 3, 3, 3), new(1, 1, 1, 2, 2, 2));
            Check.Eq(6, slabs.Count);
            Check.Eq(26f, slabs.Sum(x => x.Volume));
            Check.False(slabs.Any(b => 1.5f > b.MinX && 1.5f < b.MaxX && 1.5f > b.MinY && 1.5f < b.MaxY && 1.5f > b.MinZ && 1.5f < b.MaxZ));
        }
        public static void ADisjointOpeningRetainsTheOriginalAndAFullOpeningLeavesNothing()
        {
            var source = new BoxDifference.Box(0, 0, 0, 2, 2, 2);
            Check.Eq(source, BoxDifference.Subtract(source, new(3, 0, 0, 4, 1, 1)).Single());
            Check.Eq(source, BoxDifference.Subtract(source, new(2, 0, 0, 3, 1, 1)).Single());
            Check.Eq(0, BoxDifference.Subtract(source, new(-1, -1, -1, 3, 3, 3)).Count);
        }
        public static void PendingReplicationNeedsAnExplicitMatchingRevision()
        {
            var gate = new PeerWorldStateAck(10);
            Check.False(gate.Confirmed);
            Check.False(gate.Confirm(0));
            Check.True(gate.Require(5, 11));
            Check.False(gate.Confirm(4));
            Check.False(gate.Confirm(6));
            Check.True(gate.Confirm(5));
            Check.True(gate.Confirmed);
            Check.True(gate.Require(5, 12));
            Check.True(gate.Confirmed);
            Check.True(gate.Require(6, 13));
            Check.False(gate.Confirmed);
            Check.False(gate.Require(5, 14));
        }
        public static void RepeatedRequestsCannotExtendTheTimeoutOrReleaseAfterIt()
        {
            const double quiet = PeerWorldStateAck.TimeoutSeconds;
            var gate = new PeerWorldStateAck(100);
            Check.True(gate.Require(7, 101));
            Check.True(gate.Require(7, 100 + quiet - 1));
            Check.False(gate.Expire(100 + quiet - 0.1));
            Check.True(gate.Expire(100 + quiet));
            Check.True(gate.TimedOut);
            Check.False(gate.Confirmed);
            Check.False(gate.Confirm(7));
            Check.False(gate.Require(8, 126));
            Check.False(gate.Expire(100 + quiet + 5));
        }
        public static void ProgressKeepsAJoinPastTheQuietLimitButNotPastTheCap()
        {
            const double quiet = PeerWorldStateAck.TimeoutSeconds, cap = PeerWorldStateAck.JoinCapSeconds;
            var slow = new PeerWorldStateAck(200);
            Check.True(slow.Require(7, 200));
            Check.False(slow.Progress(6, 210));
            Check.True(slow.Progress(7, 220));
            Check.False(slow.Expire(225));
            Check.False(slow.Expire(220 + quiet - 0.1));
            Check.True(slow.Expire(220 + quiet));
            var steady = new PeerWorldStateAck(300);
            Check.True(steady.Require(7, 300));
            for (double t = 310; t < 300 + cap; t += 10) { Check.True(steady.Progress(7, t)); Check.False(steady.Expire(t)); }
            Check.True(steady.Expire(300 + cap));
            // A client whose main thread stood for 30 s after the snapshot arrived, as on a large mod list, is kept.
            var busy = new PeerWorldStateAck(600);
            Check.True(busy.Require(7, 600));
            Check.False(busy.Expire(632));
            Check.True(busy.Confirm(7));
            // The debug quiet limit of `mxjoin quiet` replaces the release value.
            var tight = new PeerWorldStateAck(700);
            Check.True(tight.Require(7, 700));
            Check.True(tight.Expire(725, 25));
            var done = new PeerWorldStateAck(500);
            Check.True(done.Require(7, 500));
            Check.True(done.Confirm(7));
            Check.False(done.Progress(7, 501));
        }
    }
}
