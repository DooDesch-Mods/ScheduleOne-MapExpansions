using System;
using System.Collections.Generic;
using UnityEngine;

namespace MapExpansions.World
{
    /// <summary>
    /// Draws the terrains of an expansion with <see cref="Api.ExpansionDefinition.TerrainPixelError"/> at that pixel
    /// error. Every quality level of the game overrides the pixel error of all terrains (65 on Ultra, 150 on Low), so
    /// far patches are drawn with very few triangles. Where a terrain's sand reaches over a road mesh, those coarse
    /// triangles bury the road and change shape while the camera moves. The quality override of the pixel error is
    /// switched off while such a terrain exists; every other terrain then gets the quality level's own value, so the
    /// main world is drawn as before. A quality change brings the override back; the next tick takes it off again.
    /// </summary>
    internal static class TerrainPixelError
    {
        private static readonly Dictionary<int, (Terrain Terrain, float Error)> Wanted = new();
        private static float _quality = -1f;
        private static bool _overrideOff;
        private static float _nextCheck;

        public static void Request(Terrain t, float pixelError, string owner)
        {
            if (t == null || pixelError <= 0f) return;
            Wanted[t.GetInstanceID()] = (t, pixelError);
            Core.Log.Msg($"terrain: '{t.name}' of '{owner}' is drawn at pixel error {pixelError:0.##}, not the quality level's");
            _nextCheck = 0f;
        }

        public static void Tick()
        {
            if (Wanted.Count == 0 || Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 1f;
            try
            {
                if ((QualitySettings.terrainQualityOverrides & TerrainQualityOverrides.PixelError) != 0)
                {
                    _quality = QualitySettings.terrainPixelError;
                    QualitySettings.terrainQualityOverrides &= ~TerrainQualityOverrides.PixelError;
                    _overrideOff = true;
                    Core.Log.Msg($"terrain: quality '{QualitySettings.names[QualitySettings.GetQualityLevel()]}' pixel error {_quality:0.##} " +
                                 $"now set per terrain; {Wanted.Count} expansion terrain(s) keep their own");
                }
                if (!_overrideOff) return;
                foreach (var t in Terrain.activeTerrains)
                {
                    if (t == null) continue;
                    float want = Wanted.TryGetValue(t.GetInstanceID(), out var w) ? Mathf.Min(w.Error, _quality) : _quality;
                    if (!Mathf.Approximately(t.heightmapPixelError, want)) t.heightmapPixelError = want;
                }
            }
            catch (Exception e)
            {
                Core.Log.Error($"terrain: pixel error tick failed: {e.GetType().Name}: {e.Message}");
                _nextCheck = Time.unscaledTime + 30f;
            }
        }

        /// <summary>Hands the pixel error back to the quality level.</summary>
        public static void Clear()
        {
            Wanted.Clear();
            if (!_overrideOff) return;
            _overrideOff = false;
            try
            {
                QualitySettings.terrainQualityOverrides |= TerrainQualityOverrides.PixelError;
                if (_quality > 0f) QualitySettings.terrainPixelError = _quality;
                Core.Log.Msg($"terrain: pixel error back to the quality level ({_quality:0.##})");
            }
            catch (Exception e)
            {
                Core.Log.Error($"terrain: handing the pixel error back to the quality level failed: {e.GetType().Name}: {e.Message}");
            }
        }
    }
}
