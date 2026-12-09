namespace MapExpansions.Lifecycle
{
    /// <summary>
    /// What a transition between two world states keeps standing. An extension stays when the next state has it with
    /// the same id and the same definition, so its used tiles, surfaces and docks never have to be removed. A surface
    /// on a copy's block also needs that copy unchanged in the next state; the copy then stays with the extension.
    /// Every other copy the next state has with the same id and the same definition stays as well: cloning it again
    /// would build the same thing, and a build stage that carries forty copies over spent seconds on that each night.
    /// An extension that the next state changes only in its tiles and own surfaces (same frame: grid, bounds, docks,
    /// fixtures) stays too and is reshaped in place, so only the tiles and surfaces that leave have to be free (Based#181:
    /// a mat anywhere in the motel annex blocked the cellar, which only takes the annex's north row).
    /// </summary>
    internal static class WorldStatePlan
    {
        internal readonly struct Extension
        {
            public readonly string Id, Signature;
            /// <summary>The signature without tiles and surfaces (WorldStateSignatures.Frame); null never reshapes.</summary>
            public readonly string Frame;
            public readonly IReadOnlyCollection<string> CarrierCopies;
            public readonly bool Damaged;
            public Extension(string id, string signature, IReadOnlyCollection<string> carrierCopies, bool damaged = false, string frame = null)
            {
                Id = id;
                Signature = signature;
                CarrierCopies = carrierCopies;
                Damaged = damaged;
                Frame = frame;
            }
        }

        internal readonly struct Copy
        {
            public readonly string Id, Signature;
            public Copy(string id, string signature) { Id = id; Signature = signature; }
        }

        internal sealed class Result
        {
            public readonly HashSet<string> Extensions = new(StringComparer.Ordinal);
            /// <summary>Kept extensions (also in <see cref="Extensions"/>) whose tiles or own surfaces change in place.</summary>
            public readonly HashSet<string> Reshaped = new(StringComparer.Ordinal);
            public readonly HashSet<string> Copies = new(StringComparer.Ordinal);
        }

        internal static Result Plan(IEnumerable<Extension> previous, IEnumerable<Copy> previousCopies, IEnumerable<Extension> next, IEnumerable<Copy> nextCopies)
        {
            var result = new Result();
            var before = previousCopies.ToDictionary(c => c.Id, c => c.Signature, StringComparer.Ordinal);
            var after = nextCopies.ToDictionary(c => c.Id, c => c.Signature, StringComparer.Ordinal);
            var wanted = next.GroupBy(e => e.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var extension in previous)
            {
                if (extension.Damaged || !wanted.TryGetValue(extension.Id, out var target)) continue;
                if (target.Signature != extension.Signature)
                {
                    // Surfaces on a copy's block stay out of a reshape: their carrier would have to change with them.
                    if (extension.Frame == null || target.Frame != extension.Frame ||
                        extension.CarrierCopies.Count > 0 || target.CarrierCopies.Count > 0) continue;
                    result.Extensions.Add(extension.Id);
                    result.Reshaped.Add(extension.Id);
                    continue;
                }
                if (!extension.CarrierCopies.All(copy => CarrierStays(copy, before, after))) continue;
                result.Extensions.Add(extension.Id);
                foreach (var copy in extension.CarrierCopies)
                    if (before.ContainsKey(copy)) result.Copies.Add(copy);
            }
            foreach (var copy in before)
                if (after.TryGetValue(copy.Key, out var now) && now == copy.Value) result.Copies.Add(copy.Key);
            return result;
        }

        // A carrier in neither state is a copy of the expansion itself, which no transition touches.
        private static bool CarrierStays(string copy, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            bool had = before.TryGetValue(copy, out var old), has = after.TryGetValue(copy, out var now);
            return had == has && (!had || old == now);
        }

        /// <summary>Why a surface cannot stand on its copy's box, or null. Values of a copy's map: box id to "is a block".</summary>
        internal static string SurfaceBindingError(string surfaceId, string copyId, string boxId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>> copies)
        {
            if (string.IsNullOrEmpty(copyId)) return null;
            if (string.IsNullOrEmpty(boxId)) return $"surface '{surfaceId}' needs a box id";
            if (!copies.TryGetValue(copyId, out var boxes)) return $"surface '{surfaceId}' names copy '{copyId}', which the state and the expansion do not have";
            if (!boxes.TryGetValue(boxId, out var block)) return $"surface '{surfaceId}' names box '{boxId}', which copy '{copyId}' does not have";
            // Only a block has a collider; a surface needs one to mount on.
            return block ? null : $"surface '{surfaceId}' names panel '{copyId}/{boxId}'; a surface needs a block";
        }
    }
}
