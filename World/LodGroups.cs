using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MapExpansions.World
{
    internal static class LodGroups
    {
        /// <summary>
        /// The LOD group on the component's object or its nearest ancestor, active or not. On a joining client FishNet
        /// holds a networked property root inactive until its spawn arrives, and GetComponentInParent skips inactive
        /// objects, so a world state applied before the spawn would miss the root's group. The generic
        /// GetComponentInParent&lt;T&gt;(bool) overload throws a constraint violation under Il2CppInterop, so the parents are
        /// walked by hand.
        /// </summary>
        internal static LODGroup Of(Component c)
        {
            for (var t = c != null ? c.transform : null; t != null; t = t.parent)
            {
                var group = t.GetComponent<LODGroup>();
                if (group != null) return group;
            }
            return null;
        }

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
