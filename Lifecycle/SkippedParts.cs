namespace MapExpansions
{
    /// <summary>
    /// A part of a property extension that could not be built while the rest of the extension stands, for example a
    /// loading dock whose permanent slot another mod already uses. The part stays out until the extension is built again.
    /// </summary>
    public sealed class SkippedPart
    {
        public SkippedPart(string expansionId, string extensionId, string kind, string partId, string propertyCode, string reason, string holder)
        {
            ExpansionId = expansionId ?? "";
            ExtensionId = extensionId ?? "";
            Kind = kind ?? "";
            PartId = partId ?? "";
            PropertyCode = propertyCode ?? "";
            Reason = reason ?? "";
            Holder = holder ?? "";
        }

        /// <summary>Expansion whose world state built the extension.</summary>
        public string ExpansionId { get; }

        /// <summary>Property extension the part belongs to.</summary>
        public string ExtensionId { get; }

        /// <summary>What kind of part it is: "dock" for a loading dock.</summary>
        public string Kind { get; }

        /// <summary>Id of the part inside its extension.</summary>
        public string PartId { get; }

        /// <summary>Property the extension adds to.</summary>
        public string PropertyCode { get; }

        /// <summary>Why the part was left out, in English, for the log.</summary>
        public string Reason { get; }

        /// <summary>Name of the loaded mod that holds what the part needed, or empty when no loaded mod matches.</summary>
        public string Holder { get; }
    }
}

namespace MapExpansions.Lifecycle
{
    /// <summary>The parts each standing extension had to leave out. An entry ends when its extension is taken down.</summary>
    internal static class SkippedParts
    {
        private static readonly List<SkippedPart> Parts = new();
        private static readonly object Gate = new();

        internal static void Record(SkippedPart part)
        {
            if (part == null) throw new ArgumentNullException(nameof(part));
            lock (Gate)
            {
                Parts.RemoveAll(p => Same(p, part.ExpansionId, part.ExtensionId) && p.Kind == part.Kind && p.PartId == part.PartId);
                Parts.Add(part);
            }
        }

        /// <summary>Forgets the parts one extension left out; returns how many there were.</summary>
        internal static int Clear(string expansionId, string extensionId)
        {
            lock (Gate) return Parts.RemoveAll(p => Same(p, expansionId, extensionId));
        }

        internal static IReadOnlyList<SkippedPart> Of(string expansionId)
        {
            lock (Gate) return Parts.Where(p => string.Equals(p.ExpansionId, expansionId, StringComparison.Ordinal)).ToArray();
        }

        internal static int Count
        {
            get { lock (Gate) return Parts.Count; }
        }

        internal static void Reset()
        {
            lock (Gate) Parts.Clear();
        }

        private static bool Same(SkippedPart part, string expansionId, string extensionId) =>
            string.Equals(part.ExpansionId, expansionId, StringComparison.Ordinal) &&
            string.Equals(part.ExtensionId, extensionId, StringComparison.Ordinal);
    }
}
