namespace MapExpansions.Lifecycle
{
    internal static class DockIndexPolicy
    {
        internal static void RequireAppend(int existingCount, int permanentIndex)
        {
            if (existingCount < 0 || permanentIndex != existingCount)
                throw new InvalidOperationException($"dock index {permanentIndex} must append at {existingCount}; existing delivery indices cannot move");
        }

        /// <summary>True when another dock already holds the permanent slot. A gap below the slot is not a conflict.</summary>
        internal static bool SlotTaken(int existingCount, int permanentIndex) =>
            permanentIndex >= 0 && permanentIndex < existingCount;

        /// <summary>
        /// Builds a dock unless its slot is taken. A taken slot runs <paramref name="skip"/> and builds nothing; every
        /// other case runs <paramref name="build"/> and lets its exceptions through, so a broken template or a missing
        /// earlier dock still fails the world state.
        /// </summary>
        internal static bool BuildUnlessTaken(int existingCount, int permanentIndex, Action build, Action skip)
        {
            if (SlotTaken(existingCount, permanentIndex))
            {
                skip();
                return false;
            }
            build();
            return true;
        }

        internal static void RequireTailRemoval(int existingCount, IEnumerable<int> removing)
        {
            var indices = removing.OrderBy(x => x).ToArray();
            if (indices.Length == 0) return;
            if (existingCount < indices.Length || indices.Distinct().Count() != indices.Length ||
                !indices.SequenceEqual(Enumerable.Range(existingCount - indices.Length, indices.Length)))
                throw new InvalidOperationException("loading docks can only be removed as a trailing group; retained delivery indices cannot move");
        }
    }
}
