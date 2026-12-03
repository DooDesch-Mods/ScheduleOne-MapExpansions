using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MapExpansions.World
{
    internal static class LodGroups
    {
        /// <summary>
        /// Sets a group's levels and keeps its size and reference point. SetLODs recomputes both from the renderers it is
        /// given; a group whose levels were swapped to an extracted copy of the same mesh came out at 0.2 m instead of the
        /// author's 0.5 m and dropped to its lowest level at 2.5 times shorter range than the original beside it.
        /// </summary>
        internal static void Set(LODGroup group, Il2CppReferenceArray<LOD> levels)
        {
            var size = group.size;
            var reference = group.localReferencePoint;
            group.SetLODs(levels);
            group.size = size;
            group.localReferencePoint = reference;
        }
    }
}
