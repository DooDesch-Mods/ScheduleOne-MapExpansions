using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace MapExpansions.World
{
    /// <summary>
    /// The game's ShadowCasterCuller (0.4.9) switches static renderers of the main world that the camera cannot see to
    /// ShadowsOnly and back. It only knows the originals, so a copy made while its original is switched over would keep
    /// that mode for good: its shadow falls, but it is never drawn. Copies take the mode the original was made with.
    /// A renderer the culler does not know keeps its mode, so one that is a shadow caster on purpose stays one.
    /// </summary>
    internal static class CulledShadows
    {
        private static int _culler;
        private static bool _failed;
        private static readonly Dictionary<int, ShadowCastingMode> _made = new();

        /// <summary>The shadow mode of <paramref name="source"/> without the culler's switch.</summary>
        internal static ShadowCastingMode ModeOf(Renderer source)
        {
            var now = source.shadowCastingMode;
            if (now != ShadowCastingMode.ShadowsOnly || _failed) return now;
            try { return Lookup(source, out var made) ? made : now; }
            catch (Exception e)
            {
                _failed = true;
                Core.Log.Warning($"shadows: the game's shadow culler cannot be read, copies keep the current shadow mode: {e.Message}");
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
            mode = default;
            var culler = Il2CppScheduleOne.Lighting.ShadowCasterCuller.Instance;
            if (culler == null) return false;
            if (culler.GetInstanceID() != _culler)
            {
                _made.Clear();
                var renderers = culler._bakedRenderers;
                var modes = culler._bakedShadowModes;
                if (renderers == null || modes == null) return false;
                for (int i = 0; i < renderers.Length && i < modes.Length; i++)
                    if (renderers[i] != null) _made[renderers[i].GetInstanceID()] = modes[i];
                _culler = culler.GetInstanceID();
            }
            return _made.TryGetValue(source.GetInstanceID(), out mode);
        }
    }
}
