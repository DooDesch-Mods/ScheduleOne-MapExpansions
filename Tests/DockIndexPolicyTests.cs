using MapExpansions.Lifecycle;

namespace MapExpansions.Tests
{
    public static class DockIndexPolicyTests
    {
        private static void Refused(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            Check.Fail("expected a delivery-index safety refusal");
        }

        public static void CumulativeSlotsKeepOriginalAndEarlierUpgradeIndices()
        {
            DockIndexPolicy.RequireAppend(2, 2);
            DockIndexPolicy.RequireAppend(3, 3);
            DockIndexPolicy.RequireTailRemoval(4, new[] { 3 });
            DockIndexPolicy.RequireAppend(3, 3);
            Refused(() => DockIndexPolicy.RequireAppend(4, 2));
            Refused(() => DockIndexPolicy.RequireAppend(4, 5));
        }

        public static void ATakenSlotSkipsTheDockWithoutBuildingIt()
        {
            bool built = false, skipped = false;
            bool result = DockIndexPolicy.BuildUnlessTaken(1, 0, () => built = true, () => skipped = true);
            Check.False(result, "a taken slot reports no build");
            Check.True(skipped, "the skip runs");
            Check.False(built, "the build does not run");
        }

        public static void AFailingBuildOnAFreeSlotStillThrows()
        {
            bool skipped = false;
            try
            {
                DockIndexPolicy.BuildUnlessTaken(1, 1,
                    () => throw new InvalidOperationException("dock 'street-dock' template 'bungalow' has no dock 0"),
                    () => skipped = true);
                Check.Fail("a missing template dock must fail the state");
            }
            catch (InvalidOperationException e) { Check.Contains(e.Message, "has no dock 0"); }
            Check.False(skipped, "a template failure is not recorded as a skipped dock");
        }

        public static void AMissingEarlierDockIsNoConflict()
        {
            // Slot 1 with no dock in slot 0: the build runs and RequireAppend refuses it, nothing is skipped.
            bool skipped = false;
            Check.False(DockIndexPolicy.SlotTaken(0, 1));
            Refused(() => DockIndexPolicy.BuildUnlessTaken(0, 1, () => DockIndexPolicy.RequireAppend(0, 1), () => skipped = true));
            Check.False(skipped);
            Check.True(DockIndexPolicy.BuildUnlessTaken(1, 1, () => DockIndexPolicy.RequireAppend(1, 1), () => skipped = true));
            Check.False(skipped);
        }

        public static void RemovingAnEarlierEffectCannotShiftRetainedDeliveries()
        {
            Refused(() => DockIndexPolicy.RequireTailRemoval(4, new[] { 2 }));
            Refused(() => DockIndexPolicy.RequireTailRemoval(5, new[] { 2, 4 }));
            Refused(() => DockIndexPolicy.RequireTailRemoval(4, new[] { 3, 3 }));
            DockIndexPolicy.RequireTailRemoval(4, new[] { 3, 2 });
            DockIndexPolicy.RequireTailRemoval(4, Array.Empty<int>());
        }
    }
}
