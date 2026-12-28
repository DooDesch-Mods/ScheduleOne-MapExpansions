#if DEBUG
using MapExpansions.Lifecycle;
using MapExpansions.World;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace MapExpansions.Debug
{
    /// <summary>Exercises the real renderer replacement paths with synthetic objects; no save or existing geometry is edited.</summary>
    internal static class LightingLayerTest
    {
        internal static void Run()
        {
            var def = new ExpansionDefinition { Id = "debug-layer-check" };
            // Deliberately non-default, with multiple bits, and unrelated to the GameObject layer.
            const uint mask = 1u | (1u << 3);
            var b = new BuiltExpansion(def, null) { Root = new GameObject("MapExpansions.DebugLayerCheck") };
            b.Root.SetActive(false);
            try
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "DebugLayerSource";
                cube.transform.SetParent(b.Root.transform, false);
                var source = cube.GetComponent<MeshRenderer>();
                source.renderingLayerMask = mask;
                var back = ObjectRules.AddBack(b, source);
                if (back == null || back.renderingLayerMask != mask)
                    throw new InvalidOperationException("reversed back lost its source rendering layer mask");

                def.GroundPlates.Add(new GroundPlate { Name = cube.name, LocalArea = new Rect(-.5f, -.5f, 1, 1) });
                var index = SceneIndex.Build(SceneManager.GetActiveScene(), new[] { b });
                ObjectRules.GroundPlates(b, index, new HashSet<IntPtr>());
                var plate = b.Root.transform.Find("MapExpansions.Ground." + cube.name)?.GetComponent<MeshRenderer>();
                if (plate == null || plate.renderingLayerMask != mask || source.enabled)
                    throw new InvalidOperationException("ground replacement lost its source rendering layer mask or left the old plate enabled");

                // A disabled selected renderer remains a no-op failure, with the caller's original world untouched.
                var cutIndex = new SceneIndex();
                cutIndex.Main.Renderers.Add(source);
                var rule = new ObjectRule
                {
                    Id = "debug-noop", Name = cube.name, Side = WorldSide.Main,
                    Effect = ObjectEffect.Cut, Area = new Bounds(Vector3.zero, Vector3.one)
                };
                try
                {
                    using var unexpected = StateCuts.Apply(b, cutIndex, rule, new HashSet<IntPtr>());
                    throw new InvalidOperationException("a no-op state cut was accepted");
                }
                catch (InvalidOperationException e) when (e.Message.Contains("changed no geometry") &&
                    e.Message.Contains("renderers matched 1, disabled 1") && e.Message.Contains("DebugLayerSource")) { }
                if (source.enabled || StateCuts.HoldsRendererOff(source.Pointer))
                    throw new InvalidOperationException("a rejected cut changed its source state");
                Core.Log.Msg("[dev] mxlayercheck: PASS: reversed back, ground plate, no-op cut rollback and diagnostics");
            }
            finally { b.Teardown(); }
        }
    }
}
#endif
