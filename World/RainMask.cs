using HarmonyLib;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Weather;
using UnityEngine;
using UnityEngine.Rendering;

namespace MapExpansions.World
{
    /// <summary>
    /// Writes the roofs of applied world states into the game's rain mask. The rain effect kills its particles below a
    /// height map (<c>MaskController._maskRenderTexture</c>, 2048 texels over 512 m) that the game copies from a map baked
    /// in the editor, so a roof a state adds over formerly open ground lets the rain fall through it down to the old
    /// height. Seen from inside the state's area the camera-hide in <see cref="WeatherCover"/> hides that, but from a
    /// vanilla room next to it or from the street the rain falls inside the new rooms.
    /// <para>
    /// Per state, a ray from above per mask texel over the state's cover rectangle finds the highest roof; the mask
    /// keeps its own value where it is higher or where no ray hits, and keeps its second channel. The game re-copies the
    /// baked map whenever a camp modification toggles (<c>UpdateMaskMap</c>) and once at load, so every live write is
    /// applied again after each copy. Under IL2CPP native callers can bypass a Harmony hook, so a written texel is also
    /// read back a few times after each write and the writes are applied again when it lost its value.
    /// </para>
    /// </summary>
    internal static class RainMask
    {
        /// <summary>Above the highest roof the mask can hold (its top is 80 m).</summary>
        private const float RayTop = 100f;

        /// <summary>A state larger than this many texels (128 m square) is left to the camera-hide.</summary>
        private const int MaxTexels = 512 * 512;

        /// <summary>Seconds after a write at which one written texel is read back to catch a copy no hook saw.</summary>
        private static readonly float[] VerifyDelays = { 2f, 10f, 30f };

        private static readonly int RoofMask = LayerMask.GetMask("Default", "Terrain");

        private sealed class StatePatch
        {
            internal string Owner;
            internal Rect Area;
            internal RectInt Texels;
            internal int AddedFrame;

            /// <summary>Normalised roof height per texel, row by row from the rectangle's lower left; NaN where no ray hit.</summary>
            internal float[] Heights;

            /// <summary>A texel this patch raised and the value it wrote there; x is -1 when it raised none.</summary>
            internal Vector2Int Probe = new(-1, -1);
            internal float ProbeValue;

            internal bool Written;
            internal bool Failed;
            internal bool Skipped;
        }

        private static readonly List<StatePatch> Patches = new();
        private static readonly List<float> VerifyTimes = new();
        private static bool _noDeviceReported;
        private static int _hookFrame = -1;
        private static int _hookCalls;
        private static int _reapplies;
        private static string _waitReported;

        /// <summary>Starts writing the roofs over <paramref name="area"/> from the next frames on, once the state's colliders are live.</summary>
        internal static void Add(string owner, Rect area)
        {
            Remove(owner, restore: false);
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                if (!_noDeviceReported) Core.Log.Msg($"rain mask: no graphics device (dedicated server or headless); {owner} and later states are not written into the rain mask");
                _noDeviceReported = true;
                return;
            }
            Patches.Add(new StatePatch { Owner = owner, Area = area, AddedFrame = Time.frameCount });
        }

        /// <summary>
        /// Drops a state's write. With <paramref name="restore"/>, the game copies its baked map back over the mask and the
        /// remaining states are written again, so the removed roofs leave the mask.
        /// </summary>
        internal static void Remove(string owner, bool restore)
        {
            int index = Patches.FindIndex(p => p.Owner == owner);
            if (index < 0) return;
            bool written = Patches[index].Written;
            Patches.RemoveAt(index);
            if (!written)
            {
                Core.Log.Msg($"rain mask: {owner} removed before its roofs were written; the mask stays as it is");
                return;
            }
            if (!restore)
            {
                Core.Log.Msg($"rain mask: {owner} dropped without a restore; it is written again right away");
                return;
            }
            var mc = Controller(out string why);
            if (mc == null)
            {
                Core.Log.Msg($"rain mask: {owner} removed; no restore, {why}");
                return;
            }
            try
            {
                int before = _hookCalls;
                mc.UpdateMaskMap();
                if (_hookCalls == before)
                {
                    foreach (var p in Patches) p.Written = false;
                    Core.Log.Warning($"rain mask: the UpdateMaskMap hook did not fire on the restore for {owner}; writing the remaining {Patches.Count} states directly");
                    WriteAll(mc, "restore without hook");
                }
                Core.Log.Msg($"rain mask: {owner} removed; baked mask copied back, {Patches.Count(p => p.Written)} remaining states written again");
                RefreshCpuCopy(mc);
            }
            catch (Exception e)
            {
                Core.Log.Error($"rain mask: restoring the mask after removing {owner} failed; its roofs may stay in the rain mask until the next load: {e}");
            }
        }

        internal static void Clear()
        {
            if (Patches.Count > 0) Core.Log.Msg($"rain mask: teardown, {Patches.Count} state writes dropped; the game copies its baked mask on the next load");
            Patches.Clear();
            VerifyTimes.Clear();
        }

        /// <summary>Off only for a dev comparison against the game's baked mask; toggled with <c>mxcover mask off|on</c>, which logs it.</summary>
        private static bool _enabled = true;

        internal static void SetEnabled(bool on)
        {
            var mc = Controller(out string why);
            if (mc == null)
            {
                Core.Log.Warning($"[dev] mxcover mask {(on ? "on" : "off")}: {why}");
                return;
            }
            _enabled = on;
            if (on)
            {
                foreach (var p in Patches) p.Written = false;
                WriteAll(mc, "dev on");
            }
            else mc.UpdateMaskMap();
            RefreshCpuCopy(mc);
            Core.Log.Msg($"[dev] mxcover mask: state roofs in the rain mask {(on ? "on" : "off, the game's baked mask only")}");
        }

        internal static void Tick()
        {
            if (Patches.Count == 0 || !_enabled) return;
            bool due = false;
            foreach (var p in Patches)
                if (!p.Written && !p.Failed && !p.Skipped && Time.frameCount > p.AddedFrame + 1) due = true;
            bool verify = VerifyTimes.Count > 0 && Time.unscaledTime >= VerifyTimes[0];
            if (!due && !verify) return;

            var mc = Controller(out string why);
            if (mc == null)
            {
                // The controller comes with the scene; a state applied before it waits for it.
                if (_waitReported != why) Core.Log.Msg($"rain mask: {Patches.Count} states wait for the mask, {why}");
                _waitReported = why;
                return;
            }
            _waitReported = null;
            if (due) WriteAll(mc, "state applied");
            if (verify)
            {
                VerifyTimes.RemoveAll(t => t <= Time.unscaledTime);
                Verify(mc, "scheduled check");
            }
        }

        /// <summary>The game's mask controller, or null with the reason.</summary>
        private static MaskController Controller(out string why)
        {
            why = "";
            var env = NetworkSingleton<EnvironmentManager>.Instance;
            if (env == null) { why = "no EnvironmentManager"; return null; }
            var mc = env._maskController;
            if (mc == null) { why = "the EnvironmentManager has no MaskController"; return null; }
            if (mc._maskRenderTexture == null) { why = "the MaskController has no mask texture"; return null; }
            return mc;
        }

        /// <summary>Writes every live state that is not written yet.</summary>
        private static void WriteAll(MaskController mc, string reason)
        {
            int written = 0;
            foreach (var p in Patches)
            {
                if (p.Written || p.Failed || p.Skipped) continue;
                if (p.Heights == null && Time.frameCount <= p.AddedFrame + 1) continue;
                if (Write(mc, p, reason)) written++;
            }
            if (written == 0) return;
            RefreshCpuCopy(mc);
            float now = Time.unscaledTime;
            VerifyTimes.Clear();
            foreach (var d in VerifyDelays) VerifyTimes.Add(now + d);
        }

        private static bool Write(MaskController mc, StatePatch p, string reason)
        {
            var mask = mc._maskRenderTexture;
            try
            {
                if (p.Heights == null && !Measure(mc, mask, p)) return false;
                var t = p.Texels;
                var read = ReadRegion(mask, t);
                int raised = 0;
                float bakedMin = float.MaxValue, bakedMax = float.MinValue, bestRaise = p.Probe.x < 0 ? 0f : float.MaxValue;
                for (int i = 0; i < read.Length; i++)
                {
                    var c = read[i];
                    bakedMin = Mathf.Min(bakedMin, c.r);
                    bakedMax = Mathf.Max(bakedMax, c.r);
                    float h = p.Heights[i];
                    if (float.IsNaN(h) || h <= c.r) continue;
                    if (h - c.r > bestRaise)
                    {
                        bestRaise = h - c.r;
                        p.Probe = new Vector2Int(t.x + i % t.width, t.y + i / t.width);
                        p.ProbeValue = h;
                    }
                    c.r = h;
                    read[i] = c;
                    raised++;
                }
                if (raised > 0)
                {
                    var upload = new Texture2D(t.width, t.height, TextureFormat.RGFloat, false, true);
                    try
                    {
                        upload.SetPixels(read);
                        upload.Apply(false, false);
                        Graphics.CopyTexture(upload, 0, 0, 0, 0, t.width, t.height, mask, 0, 0, t.x, t.y);
                    }
                    finally { UnityEngine.Object.Destroy(upload); }
                }
                p.Written = true;
                _reapplies++;
                var min = mc.MinMaxHeight;
                Core.Log.Msg($"rain mask: {p.Owner} written ({reason}): texels x {t.x}..{t.xMax - 1}, y {t.y}..{t.yMax - 1} ({t.width}x{t.height}), " +
                             $"{raised} raised to the roofs, mask before {Height(min, bakedMin):0.00}..{Height(min, bakedMax):0.00} m");
                if (raised > 0) LogProbe(mc, p, "after the write");
                return true;
            }
            catch (Exception e)
            {
                p.Failed = true;
                Core.Log.Error($"rain mask: writing {p.Owner} into the rain mask failed ({reason}); the rain inside its roofs stays hidden only while the camera stands in the state's area: {e}");
                return false;
            }
        }

        /// <summary>Casts one ray per texel of the state's rectangle and keeps the normalised roof heights.</summary>
        private static bool Measure(MaskController mc, RenderTexture mask, StatePatch p)
        {
            float world = mc.WorldSize;
            int resX = mask.width, resY = mask.height;
            int x0 = Mathf.FloorToInt((p.Area.xMin + world / 2f) / world * resX);
            int x1 = Mathf.FloorToInt((p.Area.xMax + world / 2f) / world * resX);
            int y0 = Mathf.FloorToInt((p.Area.yMin + world / 2f) / world * resY);
            int y1 = Mathf.FloorToInt((p.Area.yMax + world / 2f) / world * resY);
            if (x1 < 0 || y1 < 0 || x0 >= resX || y0 >= resY)
            {
                p.Skipped = true;
                Core.Log.Msg($"rain mask: {p.Owner} lies outside the game's {world:0} m rain mask; its rain is hidden only around the camera");
                return false;
            }
            x0 = Mathf.Clamp(x0, 0, resX - 1); x1 = Mathf.Clamp(x1, 0, resX - 1);
            y0 = Mathf.Clamp(y0, 0, resY - 1); y1 = Mathf.Clamp(y1, 0, resY - 1);
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            if (w * h > MaxTexels)
            {
                p.Skipped = true;
                Core.Log.Warning($"rain mask: {p.Owner} spans {w}x{h} texels, more than {MaxTexels}; it is not written and its rain is hidden only around the camera");
                return false;
            }
            p.Texels = new RectInt(x0, y0, w, h);
            p.Heights = new float[w * h];
            var range = mc.MinMaxHeight;
            int hits = 0;
            for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float x = (x0 + i + 0.5f) / resX * world - world / 2f;
                float z = (y0 + j + 0.5f) / resY * world - world / 2f;
                float value = float.NaN;
                if (Physics.Raycast(new Vector3(x, RayTop, z), Vector3.down, out var hit, RayTop - range.x, RoofMask, QueryTriggerInteraction.Ignore))
                {
                    value = Mathf.InverseLerp(range.x, range.y, hit.point.y);
                    hits++;
                }
                p.Heights[j * w + i] = value;
            }
            Core.Log.Msg($"rain mask: {p.Owner} measured {w}x{h} texels over x {p.Area.xMin:0.0}..{p.Area.xMax:0.0}, z {p.Area.yMin:0.0}..{p.Area.yMax:0.0}; {hits} rays hit");
            return true;
        }

        /// <summary>The mask's texels in <paramref name="t"/>, row by row from the lower left.</summary>
        private static Color[] ReadRegion(RenderTexture mask, RectInt t)
        {
            var read = new Texture2D(t.width, t.height, TextureFormat.RGBAFloat, false, true);
            var active = RenderTexture.active;
            try
            {
                RenderTexture.active = mask;
                read.ReadPixels(new Rect(t.x, t.y, t.width, t.height), 0, 0, false);
                return read.GetPixels().ToArray();
            }
            finally
            {
                RenderTexture.active = active;
                UnityEngine.Object.Destroy(read);
            }
        }

        private static float Height(Vector2 range, float t) => Mathf.Lerp(range.x, range.y, t);

        /// <summary>Reads back one texel this patch raised and logs it next to the value it wrote.</summary>
        private static bool LogProbe(MaskController mc, StatePatch p, string when)
        {
            var range = mc.MinMaxHeight;
            float r = ReadRegion(mc._maskRenderTexture, new RectInt(p.Probe.x, p.Probe.y, 1, 1))[0].r;
            bool ok = Mathf.Abs(r - p.ProbeValue) < 1e-4f;
            var world = TexelCentre(mc, p.Probe);
            Core.Log.Msg($"rain mask: {p.Owner} read back {when}: texel ({p.Probe.x}, {p.Probe.y}) at x {world.x:0.00}, z {world.y:0.00} holds R {r:0.0000} ({Height(range, r):0.00} m), " +
                         $"written {p.ProbeValue:0.0000} ({Height(range, p.ProbeValue):0.00} m): {(ok ? "match" : "lost")}");
            return ok;
        }

        private static Vector2 TexelCentre(MaskController mc, Vector2Int texel)
        {
            float world = mc.WorldSize;
            var mask = mc._maskRenderTexture;
            return new Vector2((texel.x + 0.5f) / mask.width * world - world / 2f, (texel.y + 0.5f) / mask.height * world - world / 2f);
        }

        /// <summary>Reads back each written state's probe texel and writes them all again when one lost its value.</summary>
        private static void Verify(MaskController mc, string why)
        {
            bool lost = false;
            foreach (var p in Patches)
            {
                if (!p.Written || p.Probe.x < 0) continue;
                try
                {
                    if (!LogProbe(mc, p, why)) lost = true;
                }
                catch (Exception e)
                {
                    Core.Log.Error($"rain mask: reading back {p.Owner} failed ({why}); the mask is not checked: {e}");
                }
            }
            if (!lost) return;
            Core.Log.Msg($"rain mask: the game copied its baked mask without a hook firing ({why}); writing {Patches.Count} states again");
            foreach (var p in Patches) p.Written = false;
            WriteAll(mc, "copy without hook");
        }

        /// <summary>Lets the game's CPU copy of the mask, read by its height and cover queries, see the written roofs.</summary>
        private static void RefreshCpuCopy(MaskController mc)
        {
            try
            {
                mc.ConvertHeightToArray();
            }
            catch (Exception e)
            {
                Core.Log.Warning($"rain mask: refreshing the game's CPU copy of the mask failed; its height queries keep the old roofs: {e.Message}");
            }
        }

        /// <summary>The game copied its baked map over the mask; every written state goes in again.</summary>
        private static void Recopied(string by)
        {
            _hookFrame = Time.frameCount;
            _hookCalls++;
            if (!_enabled)
            {
                foreach (var p in Patches) p.Written = false;
                Core.Log.Msg($"rain mask: the game copied its baked mask ({by}); state writes are off (dev)");
                return;
            }
            int live = Patches.Count(p => p.Written);
            if (live == 0)
            {
                Core.Log.Msg($"rain mask: the game copied its baked mask ({by}); {(Patches.Count > 0 ? "no state written yet" : "no world state to write")}");
                return;
            }
            var mc = Controller(out string why);
            if (mc == null)
            {
                Core.Log.Warning($"rain mask: the game copied its baked mask ({by}) but {why}; {live} states are not written again");
                return;
            }
            Core.Log.Msg($"rain mask: the game copied its baked mask ({by}); writing {live} states again");
            foreach (var p in Patches) p.Written = false;
            WriteAll(mc, by);
        }

        /// <summary>Dev console: the mask and the game's CPU copy at a point, and the written states.</summary>
        internal static string Describe(float x, float z)
        {
            var mc = Controller(out string why);
            if (mc == null) return $"rain mask: {why}";
            var mask = mc._maskRenderTexture;
            float world = mc.WorldSize;
            var texel = new Vector2Int(Mathf.FloorToInt((x + world / 2f) / world * mask.width), Mathf.FloorToInt((z + world / 2f) / world * mask.height));
            if (texel.x < 0 || texel.y < 0 || texel.x >= mask.width || texel.y >= mask.height)
                return $"rain mask: x {x:0.00}, z {z:0.00} lies outside the {world:0} m mask";
            var c = ReadRegion(mask, new RectInt(texel.x, texel.y, 1, 1))[0];
            var range = mc.MinMaxHeight;
            float cpu = NetworkSingleton<EnvironmentManager>.Instance.GetHeightFromPosition(new Vector3(x, 0f, z));
            var states = string.Join(", ", Patches.Select(p => $"{p.Owner} {(p.Failed ? "failed" : p.Skipped ? "skipped" : p.Written ? "written" : "pending")}"));
            return $"rain mask: x {x:0.00}, z {z:0.00} = texel ({texel.x}, {texel.y}) of {mask.width}x{mask.height} {mask.graphicsFormat}: R {c.r:0.0000} ({Height(range, c.r):0.00} m), G {c.g:0.0000}; " +
                   $"game CPU copy {cpu:0.00} m; {Patches.Count} states [{states}], {_reapplies} writes";
        }

        [HarmonyPatch(typeof(MaskController), nameof(MaskController.UpdateMaskMap))]
        private static class UpdateMaskMapPatch
        {
            private static void Postfix()
            {
                try { Recopied("UpdateMaskMap"); }
                catch (Exception e) { Core.Log.Error($"rain mask: writing the states again after UpdateMaskMap failed; their rain falls inside until the next write: {e}"); }
            }
        }

        /// <summary>A camp toggle calls UpdateMaskMap from native code, which can bypass the hook above.</summary>
        [HarmonyPatch(typeof(MaskController), nameof(MaskController.SetModificationState))]
        private static class SetModificationStatePatch
        {
            private static void Postfix()
            {
                try
                {
                    if (_hookFrame == Time.frameCount)
                    {
                        Core.Log.Msg("rain mask: SetModificationState ran; the UpdateMaskMap hook already ran this frame");
                        return;
                    }
                    var mc = Controller(out string why);
                    if (mc == null)
                    {
                        Core.Log.Msg($"rain mask: SetModificationState ran; nothing to check, {why}");
                        return;
                    }
                    Verify(mc, "after SetModificationState");
                }
                catch (Exception e) { Core.Log.Error($"rain mask: checking the mask after SetModificationState failed: {e}"); }
            }
        }
    }
}
