using MapExpansions.Lifecycle;

namespace MapExpansions.Tests
{
    public static class SkippedPartsTests
    {
        private static SkippedPart Dock(string expansion, string extension, string id, string reason = "slot taken") =>
            new(expansion, extension, "dock", id, "sweatshop", reason, "");

        public static void ARecordStaysUntilItsExtensionIsTakenDown()
        {
            SkippedParts.Reset();
            SkippedParts.Record(Dock("based_ming_dock", "ming-loading-dock", "street-dock"));
            SkippedParts.Record(Dock("other", "other-ext", "d"));
            Check.Eq(1, SkippedParts.Of("based_ming_dock").Count);
            Check.Eq("street-dock", SkippedParts.Of("based_ming_dock")[0].PartId);
            Check.Eq(1, SkippedParts.Clear("based_ming_dock", "ming-loading-dock"));
            Check.Eq(0, SkippedParts.Of("based_ming_dock").Count);
            Check.Eq(1, SkippedParts.Of("other").Count, "another expansion's record stays");
            SkippedParts.Reset();
            Check.Eq(0, SkippedParts.Count);
        }

        public static void ASecondBuildReplacesTheRecordOfTheSamePart()
        {
            SkippedParts.Reset();
            SkippedParts.Record(Dock("e", "x", "d", "first"));
            SkippedParts.Record(Dock("e", "x", "d", "second"));
            Check.Eq(1, SkippedParts.Of("e").Count);
            Check.Eq("second", SkippedParts.Of("e")[0].Reason);
            SkippedParts.Reset();
        }

        public static void NullFieldsBecomeEmptyText()
        {
            var part = new SkippedPart(null, null, null, null, null, null, null);
            Check.Eq("", part.Holder);
            Check.Eq("", part.Reason);
        }
    }
}
