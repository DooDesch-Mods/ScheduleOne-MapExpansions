using MapExpansions.Lifecycle;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MapExpansions.World
{
    internal static class IndependentCopies
    {
        internal static MeshRenderer Renderer(MeshRenderer source, Transform parent, Mesh mesh, string name)
        {
            var go = new GameObject(name) { layer = source.gameObject.layer };
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = source.sharedMaterials;
            mr.shadowCastingMode = CulledShadows.ModeOf(source);
            mr.receiveShadows = source.receiveShadows;
            mr.renderingLayerMask = source.renderingLayerMask;
            mr.lightProbeUsage = source.lightProbeUsage;
            mr.reflectionProbeUsage = source.reflectionProbeUsage;
            mr.enabled = source.enabled;
            return mr;
        }

        /// <param name="assets">Gets the extracted meshes, which belong to this copy alone and go with it.</param>
        internal static void Extract(BuiltExpansion b, Transform source, GameObject copy, bool ownMesh, List<Object> assets)
        {
            var original = source.GetComponentsInChildren<MeshRenderer>(true);
            var cloned = copy.GetComponentsInChildren<MeshRenderer>(true);
            if (original.Length != cloned.Length) throw new InvalidOperationException("independent copy renderer hierarchy does not match its source");
            for (int i = 0; i < original.Length; i++)
            {
                var src = original[i];
                var dst = cloned[i];
                if (!src.isPartOfStaticBatch || (!ownMesh && dst.transform == copy.transform)) continue;
                var mesh = MeshCarver.BuildForward(src, $"MapExpansions.{b.Id}.{src.name}.Independent");
                if (mesh == null) throw new InvalidOperationException($"renderer '{MeshCarver.Path(src.transform)}' has no extractable selected submeshes");
                assets.Add(b.Own(mesh));
                var replacement = Renderer(src, dst.transform, mesh, "MapExpansions independent visual");
                // The copy's renderer, not the original's, says whether it shows: a rule of another state can hold the
                // original off while the copy was switched on for its own place.
                replacement.enabled = dst.enabled;
                foreach (var group in copy.GetComponentsInChildren<LODGroup>(true))
                {
                    var levels = group.GetLODs();
                    for (int level = 0; level < levels.Length; level++)
                    {
                        var lod = levels[level];
                        var renderers = lod.renderers;
                        for (int j = 0; j < renderers.Length; j++)
                            if (renderers[j] != null && renderers[j].Pointer == dst.Pointer) renderers[j] = replacement;
                        lod.renderers = renderers;
                        levels[level] = lod;
                    }
                    LodGroups.Set(group, levels);
                }
                dst.enabled = false;
                Core.Log.Msg($"independent copy: '{src.name}' extracted {mesh.subMeshCount} selected submeshes, local bounds {mesh.bounds.size}");
            }
        }
    }
}
