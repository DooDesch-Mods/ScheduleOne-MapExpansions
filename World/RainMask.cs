using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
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
    /// height and into the new rooms. Until a state's roofs are in the mask, <see cref="WeatherCover"/> switches the
    /// rain off while the camera stands under cover in its area.
    /// <para>
    /// Per state, a ray from above per mask texel over the state's cover rectangle finds the highest roof; the mask
    /// keeps its own value where it is higher or where no ray hits, and keeps its second channel. The rays of one state
    /// are spread over frames. The game re-copies the baked map whenever a camp modification toggles
    /// (<c>UpdateMaskMap</c>) and once at load, so every live write is applied again after each copy. Under IL2CPP
    /// native callers can bypass a Harmony hook, so a written texel is also read back a few times after each write and
    /// the writes are applied again when it lost its value. A texel that keeps losing it has another writer: after
    /// <see cref="MaxRewrites"/> the state is left alone and its rain is hidden around the camera instead.
    /// </para>
    /// </summary>
    internal static class RainMask
    {
        /// <summary>Above the highest roof the mask can hold (its top is 80 m).</summary>
        private const float RayTop = 100f;

        /// <summary>A state larger than this many texels (128 m square) is left to the camera-hide.</summary>
        private const int MaxTexels = 512 * 512;

        /// <summary>Rays cast per frame while a state is measured; whole rows, at least one.</summary>
        private const int RaysPerFrame = 4096;

        /// <summary>Seconds after a write at which one written texel is read back to catch a copy no hook saw.</summary>
        private static readonly float[] VerifyDelays = { 2f, 10f, 30f };

        /// <summary>Rewrites of one state after a failed read-back, before the check gives up on it.</summary>
        private const int MaxRewrites = 2;

        /// <summary>Seconds a CPU copy refresh waits for a running conversion before it starts anyway.</summary>
        private const float ConversionWaitLimit = 10f;

        private static readonly int RoofMask = LayerMask.GetMask("Default", "Terrain");

        private sealed class StatePatch
        {
            internal string Owner;
            internal Rect Area;
            internal RectInt Texels;
            internal int AddedFrame;

            /// <summary>Normalised roof height per texel, row by row from the rectangle's lower left; NaN where no ray hit.</summary>
            internal float[] Heights;
            /// <summary>Rows of <see cref="Heights"/> cast so far.</summary>
            internal int MeasuredRows;
            internal int Hits;
            internal int MeasureFrames;

            /// <summary>A texel this patch raised and the value it wrote there; x is -1 when it raised none.</summary>
            internal Vector2Int Probe = new(-1, -1);
            internal float ProbeValue;

            /// <summary>Rewrites after a failed read-back since the last write with a known cause.</summary>
            internal int Rewrites;
            /// <summary>Something no hook sees keeps overwriting the roofs; the state counts as not held.</summary>
            internal bool Contested;

            internal bool Written;
            internal bool Failed;
            internal bool Skipped;

            internal bool Measured => Heights != null && MeasuredRows >= Texels.height;
        }

        private static readonly List<StatePatch> Patches = new();
        private static readonly List<float> VerifyTimes = new();
        private static bool _noDeviceReported;
        private static int _hookFrame = -1;
        private static int _hookCalls;
        private static int _reapplies;
        private static string _waitReported;

        /// <summary>Why the game's CPU copy of the mask is due for a refresh; empty while none is due.</summary>
        private static readonly List<string> CpuRefreshReasons = new();
        private static float _cpuWaitSince = -1f;
        private static string _cpuWaitReported;
        private static int _cpuRefreshes;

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
        /// remaining states are written again, so the removed roofs leave the mask. Remaining states whose rectangle
        /// overlaps the removed one measured its roofs too; they measure again once its geometry is gone.
        /// </summary>
        internal static void Remove(string owner, bool restore)
        {
            int index = Patches.FindIndex(p => p.Owner == owner);
            if (index < 0)
            {
                // Add clears the owner's old write first; only a real removal is worth a line.
                if (restore) Core.Log.Msg($"rain mask: {owner} removed; it had no write in the mask");
                return;
            }
            var gone = Patches[index];
            bool written = gone.Written;
            Patches.RemoveAt(index);
            int stale = restore ? MeasureAgainAfter(gone) : 0;
            if (!written && stale == 0)
            {
                Core.Log.Msg($"rain mask: {owner} removed before its roofs were written{(gone.Skipped ? " (it lies outside the mask or is too large)" : "")}; the mask stays as it is");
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
                Core.Log.Msg($"rain mask: {owner} removed; baked mask copied back, {Patches.Count(p => p.Written)} remaining states written again, {stale} measured again");
                RequestCpuRefresh($"{owner} removed");
            }
            catch (Exception e)
            {
                Core.Log.Error($"rain mask: restoring the mask after removing {owner} failed; its roofs may stay in the rain mask until the next load: {e}");
            }
        }

        /// <summary>
        /// Marks every patch whose rectangle overlaps <paramref name="gone"/> to be measured again. Its heights were cast
        /// while the removed state stood, so they hold that state's roofs where the rectangles overlap. The new rays wait
        /// two frames, until the removed state's objects are destroyed.
        /// </summary>
        private static int MeasureAgainAfter(StatePatch gone)
        {
            int marked = 0;
            foreach (var p in Patches)
            {
                if (p.Heights == null || !p.Area.Overlaps(gone.Area)) continue;
                p.Heights = null;
                p.MeasuredRows = 0;
                p.Probe = new Vector2Int(-1, -1);
                p.Written = false;
                p.Rewrites = 0;
                p.Contested = false;
                p.AddedFrame = Time.frameCount;
                marked++;
                Core.Log.Msg($"rain mask: {p.Owner} overlaps {gone.Owner}; measured again once that state's geometry is gone");
            }
            return marked;
        }

        internal static void Clear()
        {
            if (Patches.Count > 0) Core.Log.Msg($"rain mask: teardown, {Patches.Count} state writes dropped; the game copies its baked mask on the next load");
            if (CpuRefreshReasons.Count > 0) Core.Log.Msg($"rain mask: teardown, the CPU copy refresh for {string.Join(", ", CpuRefreshReasons)} is dropped");
            Patches.Clear();
            VerifyTimes.Clear();
            CpuRefreshReasons.Clear();
            _cpuWaitSince = -1f;
            _cpuWaitReported = null;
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
            RequestCpuRefresh(on ? "dev on" : "dev off");
            Core.Log.Msg($"[dev] mxcover mask: state roofs in the rain mask {(on ? "on" : "off, the game's baked mask only")}");
        }

        /// <summary>Whether every state over <paramref name="p"/> has its roofs in the mask now; false where none lies.</summary>
        internal static bool Holds(Vector3 p)
        {
            if (!_enabled) return false;
            var xz = new Vector2(p.x, p.z);
            bool any = false;
            foreach (var patch in Patches)
            {
                if (!patch.Area.Contains(xz)) continue;
                if (!patch.Written || patch.Contested) return false;
                any = true;
            }
            return any;
        }

        internal static void Tick()
        {
            RefreshCpuCopyWhenFree();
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

        /// <summary>
        /// Writes every live state that is not written yet. A state still to be measured casts one frame's share of its
        /// rays; only one state measures per frame.
        /// </summary>
        private static void WriteAll(MaskController mc, string reason)
        {
            int written = 0;
            bool measuring = false;
            foreach (var p in Patches)
            {
                if (p.Written || p.Failed || p.Skipped) continue;
                if (!p.Measured)
                {
                    if (Time.frameCount <= p.AddedFrame + 1 || measuring) continue;
                    measuring = true;
                    if (!Measure(mc, p)) continue;
                }
                if (Write(mc, p, reason)) written++;
            }
            if (written == 0) return;
            Core.Log.Msg($"rain mask: {written} states written ({reason})");
            RequestCpuRefresh(reason);
            float now = Time.unscaledTime;
            VerifyTimes.Clear();
            foreach (var d in VerifyDelays) VerifyTimes.Add(now + d);
        }

        private static bool Write(MaskController mc, StatePatch p, string reason)
        {
            var mask = mc._maskRenderTexture;
            try
            {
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
                Detail($"rain mask: {p.Owner} written ({reason}): texels x {t.x}..{t.xMax - 1}, y {t.y}..{t.yMax - 1} ({t.width}x{t.height}), " +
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

        /// <summary>
        /// Casts the next rows of rays over the state's rectangle, one per texel, and keeps the normalised roof heights.
        /// True once every row is cast; false while rows are left, and when the state is skipped or failed.
        /// </summary>
        private static bool Measure(MaskController mc, StatePatch p)
        {
            var mask = mc._maskRenderTexture;
            float world = mc.WorldSize;
            int resX = mask.width, resY = mask.height;
            try
            {
                if (p.Heights == null)
                {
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
                    int w0 = x1 - x0 + 1, h0 = y1 - y0 + 1;
                    if (w0 * h0 > MaxTexels)
                    {
                        p.Skipped = true;
                        Core.Log.Warning($"rain mask: {p.Owner} spans {w0}x{h0} texels, more than {MaxTexels}; it is not written and its rain is hidden only around the camera");
                        return false;
                    }
                    p.Texels = new RectInt(x0, y0, w0, h0);
                    p.Heights = new float[w0 * h0];
                    p.MeasuredRows = 0;
                    p.Hits = 0;
                    p.MeasureFrames = 0;
                }
                var t = p.Texels;
                int w = t.width;
                int end = Mathf.Min(t.height, p.MeasuredRows + Mathf.Max(1, RaysPerFrame / w));
                var range = mc.MinMaxHeight;
                for (int j = p.MeasuredRows; j < end; j++)
                for (int i = 0; i < w; i++)
                {
                    float x = (t.x + i + 0.5f) / resX * world - world / 2f;
                    float z = (t.y + j + 0.5f) / resY * world - world / 2f;
                    float value = float.NaN;
                    if (Physics.Raycast(new Vector3(x, RayTop, z), Vector3.down, out var hit, RayTop - range.x, RoofMask, QueryTriggerInteraction.Ignore))
                    {
                        value = Mathf.InverseLerp(range.x, range.y, hit.point.y);
                        p.Hits++;
                    }
                    p.Heights[j * w + i] = value;
                }
                p.MeasuredRows = end;
                p.MeasureFrames++;
                if (end < t.height) return false;
                Detail($"rain mask: {p.Owner} measured {w}x{t.height} texels over x {p.Area.xMin:0.0}..{p.Area.xMax:0.0}, z {p.Area.yMin:0.0}..{p.Area.yMax:0.0} " +
                             $"in {p.MeasureFrames} frames; {p.Hits} rays hit");
                return true;
            }
            catch (Exception e)
            {
                p.Failed = true;
                Core.Log.Error($"rain mask: measuring {p.Owner} failed; the rain inside its roofs stays hidden only while the camera stands in the state's area: {e}");
                return false;
            }
        }

        /// <summary>The mask's texels in <paramref name="t"/>, row by row from the lower left.</summary>
        private static Il2CppStructArray<Color> ReadRegion(RenderTexture mask, RectInt t)
        {
            var read = new Texture2D(t.width, t.height, TextureFormat.RGBAFloat, false, true);
            var active = RenderTexture.active;
            try
            {
                RenderTexture.active = mask;
                read.ReadPixels(new Rect(t.x, t.y, t.width, t.height), 0, 0, false);
                return read.GetPixels();
            }
            finally
            {
                RenderTexture.active = active;
                UnityEngine.Object.Destroy(read);
            }
        }

        private static float Height(Vector2 range, float t) => Mathf.Lerp(range.x, range.y, t);

        /// <summary>
        /// Reads back one texel this patch raised and logs it next to the value it wrote. A higher value counts as kept:
        /// a later state's roof or a camp modification can raise the texel further, and a copy of the baked map always
        /// brings it below the written value.
        /// </summary>
        private static bool LogProbe(MaskController mc, StatePatch p, string when)
        {
            var range = mc.MinMaxHeight;
            float r = ReadRegion(mc._maskRenderTexture, new RectInt(p.Probe.x, p.Probe.y, 1, 1))[0].r;
            bool ok = r >= p.ProbeValue - 1e-4f;
            string verdict = !ok ? "lost" : r > p.ProbeValue + 1e-4f ? "match (raised higher by another write)" : "match";
            var world = TexelCentre(mc, p.Probe);
            Detail($"rain mask: {p.Owner} read back {when}: texel ({p.Probe.x}, {p.Probe.y}) at x {world.x:0.00}, z {world.y:0.00} holds R {r:0.0000} ({Height(range, r):0.00} m), " +
                         $"written {p.ProbeValue:0.0000} ({Height(range, p.ProbeValue):0.00} m): {verdict}");
            return ok;
        }

        private static Vector2 TexelCentre(MaskController mc, Vector2Int texel)
        {
            float world = mc.WorldSize;
            var mask = mc._maskRenderTexture;
            return new Vector2((texel.x + 0.5f) / mask.width * world - world / 2f, (texel.y + 0.5f) / mask.height * world - world / 2f);
        }

        /// <summary>
        /// Reads back each written state's probe texel and writes the states again that lost it. A copy of the baked map
        /// loses all of them; writes only raise, so the states that kept theirs stay as they are.
        /// </summary>
        private static void Verify(MaskController mc, string why)
        {
            var rewrite = new List<string>();
            bool lost = false;
            foreach (var p in Patches)
            {
                if (!p.Written || p.Probe.x < 0 || p.Contested) continue;
                try
                {
                    SpoilProbe(mc, p);
                    if (LogProbe(mc, p, why)) continue;
                    lost = true;
                    var at = TexelCentre(mc, p.Probe);
                    if (p.Rewrites >= MaxRewrites)
                    {
                        p.Contested = true;
                        Core.Log.Warning($"rain mask: {p.Owner} lost its roofs at x {at.x:0.00}, z {at.y:0.00} again after {MaxRewrites} rewrites; " +
                                         "something else writes the rain mask. It is left as it is, and the rain in that state is hidden only around the camera");
                        continue;
                    }
                    p.Rewrites++;
                    p.Written = false;
                    rewrite.Add($"{p.Owner} at x {at.x:0.00}, z {at.y:0.00} ({p.Rewrites} of {MaxRewrites})");
                }
                catch (Exception e)
                {
                    Core.Log.Error($"rain mask: reading back {p.Owner} failed ({why}); the mask is not checked: {e}");
                }
            }
            // Every scheduled check passed: the next loss counts from zero again.
            if (!lost && VerifyTimes.Count == 0) ResetRewrites();
            if (rewrite.Count == 0) return;
            Core.Log.Msg($"rain mask: roofs lost without a hook firing ({why}), writing again: {string.Join("; ", rewrite)}");
            WriteAll(mc, "copy without hook");
        }

        /// <summary>A write with a known cause, or a passed check, starts the count of rewrites again.</summary>
        private static void ResetRewrites()
        {
            foreach (var p in Patches)
            {
                p.Rewrites = 0;
                p.Contested = false;
            }
        }

        [System.Diagnostics.Conditional("DEBUG")]
        private static void Detail(string message) => Core.Log.Msg(message);

#if DEBUG
        private static string _spoil;

        /// <summary>
        /// Dev console: stands in for a writer no hook sees. While set, the probe texel of every state whose owner holds
        /// <paramref name="owner"/> is lowered before each read-back; "off" ends it.
        /// </summary>
        internal static void Spoil(string owner)
        {
            _spoil = owner == "off" ? null : owner;
            if (_spoil != null)
            {
                VerifyTimes.Clear();
                VerifyTimes.Add(Time.unscaledTime + 1f);
            }
            Core.Log.Msg($"[dev] mxcover mask spoil: {(_spoil ?? "off")}");
        }
#endif

        [System.Diagnostics.Conditional("DEBUG")]
        private static void SpoilProbe(MaskController mc, StatePatch p)
        {
#if DEBUG
            if (_spoil == null || !p.Owner.Contains(_spoil)) return;
            var low = new Texture2D(1, 1, TextureFormat.RGFloat, false, true);
            try
            {
                low.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
                low.Apply(false, false);
                Graphics.CopyTexture(low, 0, 0, 0, 0, 1, 1, mc._maskRenderTexture, 0, 0, p.Probe.x, p.Probe.y);
            }
            finally { UnityEngine.Object.Destroy(low); }
#endif
        }

        /// <summary>
        /// Queues a refresh of the game's CPU copy of the mask, read by its height and cover queries. The game's
        /// conversion stops a running one, whose 16 MB compute buffer is then never released, so the refresh starts from
        /// <see cref="Tick"/> once no conversion runs, at most one per frame.
        /// </summary>
        private static void RequestCpuRefresh(string reason)
        {
            if (!CpuRefreshReasons.Contains(reason)) CpuRefreshReasons.Add(reason);
        }

        private static void RefreshCpuCopyWhenFree()
        {
            if (CpuRefreshReasons.Count == 0) return;
            var mc = Controller(out string why);
            if (mc == null)
            {
                if (_cpuWaitReported != why) Core.Log.Msg($"rain mask: the CPU copy refresh waits, {why}");
                _cpuWaitReported = why;
                return;
            }
            if (mc._heightConversionCo != null)
            {
                if (_cpuWaitSince < 0f)
                {
                    _cpuWaitSince = Time.unscaledTime;
                    Core.Log.Msg($"rain mask: the CPU copy refresh ({string.Join(", ", CpuRefreshReasons)}) waits for the conversion that runs");
                    return;
                }
                if (Time.unscaledTime - _cpuWaitSince < ConversionWaitLimit) return;
                Core.Log.Warning($"rain mask: the game's conversion of the mask runs for more than {ConversionWaitLimit:0} s; the CPU copy refresh starts anyway and stops it");
            }
            string reasons = string.Join(", ", CpuRefreshReasons);
            CpuRefreshReasons.Clear();
            _cpuWaitSince = -1f;
            _cpuWaitReported = null;
            try
            {
                mc.ConvertHeightToArray();
                _cpuRefreshes++;
                Detail($"rain mask: game CPU copy of the mask refreshed in frame {Time.frameCount} ({reasons})");
            }
            catch (Exception e)
            {
                Core.Log.Error($"rain mask: refreshing the game's CPU copy of the mask failed ({reasons}); its height queries keep the old roofs: {e}");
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
            ResetRewrites();
            foreach (var p in Patches) p.Written = false;
            WriteAll(mc, by);
        }

        /// <summary>Dev console: the mask, the game's CPU copy and the roof a ray finds now at a point, and the written states.</summary>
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
            var centre = TexelCentre(mc, texel);
            string live = Physics.Raycast(new Vector3(centre.x, RayTop, centre.y), Vector3.down, out var hit, RayTop - range.x, RoofMask, QueryTriggerInteraction.Ignore)
                ? $"{Height(range, Mathf.InverseLerp(range.x, range.y, hit.point.y)):0.00} m" : "none";
            var states = string.Join(", ", Patches.Select(p => $"{p.Owner} {(p.Failed ? "failed" : p.Skipped ? "skipped" : p.Contested ? "contested" : p.Written ? "written" : p.Heights != null ? "measuring" : "pending")}"));
            return $"rain mask: x {x:0.00}, z {z:0.00} = texel ({texel.x}, {texel.y}) of {mask.width}x{mask.height} {mask.graphicsFormat}: R {c.r:0.0000} ({Height(range, c.r):0.00} m), G {c.g:0.0000}; " +
                   $"game CPU copy {cpu:0.00} m; live roof {live}; {Patches.Count} states [{states}], {_reapplies} writes, {_cpuRefreshes} CPU copy refreshes";
        }

        /// <summary>
        /// Dev console: per written state, the texels where the mask holds a cached roof that a ray no longer finds
        /// (stale) and the texels where a ray finds a roof above the mask (missing).
        /// </summary>
        internal static void Audit()
        {
            var mc = Controller(out string why);
            if (mc == null)
            {
                Core.Log.Warning($"[dev] mxcover mask audit: {why}");
                return;
            }
            var mask = mc._maskRenderTexture;
            var range = mc.MinMaxHeight;
            float world = mc.WorldSize;
            // 5 cm in the mask's normalised units.
            float tol = 0.05f / Mathf.Max(0.01f, range.y - range.x);
            foreach (var p in Patches)
            {
                if (!p.Written || !p.Measured)
                {
                    Core.Log.Msg($"[dev] mxcover mask audit: {p.Owner} not checked, it is {(p.Failed ? "failed" : p.Skipped ? "skipped" : "not written yet")}");
                    continue;
                }
                var t = p.Texels;
                var read = ReadRegion(mask, t);
                int stale = 0, missing = 0, hits = 0;
                string firstStale = null, firstMissing = null;
                for (int j = 0; j < t.height; j++)
                for (int i = 0; i < t.width; i++)
                {
                    int k = j * t.width + i;
                    float x = (t.x + i + 0.5f) / mask.width * world - world / 2f;
                    float z = (t.y + j + 0.5f) / mask.height * world - world / 2f;
                    float now = float.NaN;
                    if (Physics.Raycast(new Vector3(x, RayTop, z), Vector3.down, out var hit, RayTop - range.x, RoofMask, QueryTriggerInteraction.Ignore))
                    {
                        now = Mathf.InverseLerp(range.x, range.y, hit.point.y);
                        hits++;
                    }
                    float cached = p.Heights[k], r = read[k].r;
                    bool roofGone = !float.IsNaN(cached) && (float.IsNaN(now) || cached > now + tol);
                    if (roofGone && r >= cached - 1e-4f)
                    {
                        stale++;
                        firstStale ??= $"x {x:0.00} z {z:0.00} mask {Height(range, r):0.00} m, ray {(float.IsNaN(now) ? "none" : Height(range, now).ToString("0.00") + " m")}";
                    }
                    if (!float.IsNaN(now) && now > r + tol)
                    {
                        missing++;
                        firstMissing ??= $"x {x:0.00} z {z:0.00} mask {Height(range, r):0.00} m, ray {Height(range, now):0.00} m";
                    }
                }
                Core.Log.Msg($"[dev] mxcover mask audit: {p.Owner}: {t.width}x{t.height} texels, {hits} rays hit; {stale} stale" +
                             (firstStale != null ? $" (first {firstStale})" : "") + $", {missing} missing" + (firstMissing != null ? $" (first {firstMissing})" : ""));
            }
            Core.Log.Msg($"[dev] mxcover mask audit: {Patches.Count} states, {_reapplies} writes, {_cpuRefreshes} CPU copy refreshes");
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
                    // A camp toggle is a known writer, so a state given up on before is written and checked again.
                    foreach (var p in Patches)
                        if (p.Contested) p.Written = false;
                    ResetRewrites();
                    Verify(mc, "after SetModificationState");
                }
                catch (Exception e) { Core.Log.Error($"rain mask: checking the mask after SetModificationState failed: {e}"); }
            }
        }
    }
}
