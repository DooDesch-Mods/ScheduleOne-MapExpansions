using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Il2CppInterop.Runtime;
using Il2CppScheduleOne.OcclusionCulling;
using UnityEngine;
using UnityEngine.Rendering;

namespace MapExpansions.World
{
    /// <summary>
    /// The game's occlusion culling (0.4.9) hides static renderers of the main world that the camera cannot see by
    /// switching them to ShadowsOnly, and switches them back. It only knows the originals, so a copy made while its
    /// original is switched over would keep that mode for good: its shadow falls, but it is never drawn. Copies take
    /// the mode the original was made with. A renderer the culling does not know keeps its mode, so one that is a shadow
    /// caster on purpose stays one.
    /// </summary>
    internal static class CulledShadows
    {
        private static int _frame = -1;
        private static string _known = "";
        private static bool _failed;
        private static readonly Dictionary<int, ShadowCastingMode> _made = new();

        /// <summary>The shadow mode of <paramref name="source"/> without the culling's switch.</summary>
        internal static ShadowCastingMode ModeOf(Renderer source)
        {
            var now = source.shadowCastingMode;
            if (now != ShadowCastingMode.ShadowsOnly || _failed) return now;
            try { return Lookup(source, out var made) ? made : now; }
            catch (Exception e)
            {
                _failed = true;
                Core.Log.Warning($"shadows: the game's occlusion culling cannot be read, copies keep the current shadow mode: {e.Message}");
                return now;
            }
        }

        /// <summary>Corrects a fresh clone whose hierarchy still matches <paramref name="original"/>'s.</summary>
        internal static void Restore(Component original, GameObject clone, string what)
        {
            var from = original.GetComponentsInChildren<Renderer>(true);
            var to = clone.GetComponentsInChildren<Renderer>(true);
            if (from.Length != to.Length) return;
            int restored = 0;
            for (int i = 0; i < from.Length; i++)
            {
                if (to[i].shadowCastingMode != ShadowCastingMode.ShadowsOnly) continue;
                var mode = ModeOf(from[i]);
                if (mode == ShadowCastingMode.ShadowsOnly) continue;
                to[i].shadowCastingMode = mode;
                restored++;
            }
            if (restored > 0)
                Core.Log.Msg($"shadows: {what}: {restored} renderers were copied while their original cast only its shadow; they are drawn again");
        }

        // Its own method: a game without the class fails here, inside the caller's try.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Lookup(Renderer source, out ShadowCastingMode mode)
        {
            // A build asks for many renderers in one frame; the culling is looked for once in it.
            if (Time.frameCount != _frame)
            {
                Read();
                _frame = Time.frameCount;
            }
            return _made.TryGetValue(source.GetInstanceID(), out mode);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Read()
        {
            // The game has no static instance, and not every component of the class is in use.
            var cullers = Resources.FindObjectsOfTypeAll(Il2CppType.Of<OcclusionCullingRuntime>())
                .Select(o => o.TryCast<OcclusionCullingRuntime>())
                .Where(c => c != null && c.initialized && c.renderers != null && c.originalShadowModes != null)
                .ToList();
            var known = string.Join(",", cullers.Select(c => $"{c.GetInstanceID()}:{c.renderers.Length}"));
            if (known == _known) return;
            _made.Clear();
            foreach (var culler in cullers)
            {
                var renderers = culler.renderers;
                var modes = culler.originalShadowModes;
                for (int i = 0; i < renderers.Length && i < modes.Length; i++)
                    if (renderers[i] != null) _made[renderers[i].GetInstanceID()] = modes[i];
            }
            _known = known;
            Core.Log.Msg($"shadows: the game's occlusion culling knows {_made.Count} renderers");
        }
    }
}
