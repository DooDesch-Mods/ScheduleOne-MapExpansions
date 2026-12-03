using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MapExpansions.Lifecycle;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MapExpansions.World
{
    /// <summary>
    /// Terrain layers a world state paints onto the main terrain, such as a trodden path or a gravel patch. The splat
    /// map is changed in place and uploaded with all its mips, and the painted texels are kept, so the state's removal
    /// and the world's unload put the original weights back.
    /// </summary>
    internal static class StatePaint
    {
        private static readonly List<Lease> Active = new();
        // Every paint that is on a terrain now, oldest first, so a later upload can build their lower mips again and a
        // removal can tell which paints went on after it.
        private static readonly List<Painted> Live = new();
        // Texture mipmap limit the kept mips were last built for; -1 before the first upload.
        private static int KeptFor = -1;

        internal sealed class Painted
        {
            // The terrain data, not the Terrain: the scene's objects are gone when the world unloads, the data is not.
            internal TerrainData Data;
            internal string TerrainName;
            internal int Texture;
            internal int Channel;
            internal RectInt Region;
            internal Color32[] Original;
            internal bool[] Changed;
            internal int Texels;
        }

        internal sealed class Lease : IDisposable
        {
            internal string Owner;
            internal readonly List<Painted> Painted = new();

            /// <summary>
            /// Writes the kept texels back, last painted first. Only the texels this paint changed go back: the rest of
            /// the region may carry another state's paint since, which stays. Where a paint that went on later also
            /// changed a texel, that paint keeps it, and its own kept original becomes this paint's original, so either
            /// order of removal ends on the weights from before both. A paint that fails to go back stays recorded, so a
            /// later removal or the unload tries again.
            /// </summary>
            public void Dispose()
            {
                var errors = new List<string>();
                for (int i = Painted.Count - 1; i >= 0; i--)
                {
                    var p = Painted[i];
                    int at = Live.IndexOf(p);
                    if (at >= 0) Live.RemoveAt(at);
                    try
                    {
                        if (p.Data == null)
                            Core.Log.Warning($"terrain paint: {Owner}: the terrain data of '{p.TerrainName}' is unloaded; a reload reads it unpainted");
                        else
                        {
                            var now = Read(p.Data, p.Texture, p.Region);
                            var handed = HandOver(p, at);
                            var keep = new bool[now.Length];
                            foreach (var h in handed) keep[h.From] = true;
                            for (int k = 0; k < now.Length && k < p.Changed.Length; k++)
                                if (p.Changed[k] && !keep[k]) now[k] = p.Original[k];
                            Write(p.Data, p.Texture, p.Region, now);
                            foreach (var h in handed) h.To.Original[h.Into] = p.Original[h.From];
                            Core.Log.Msg($"terrain paint: {Owner}: {p.Texels - handed.Count} texels back on '{p.TerrainName}'" +
                                         (handed.Count > 0 ? $", {handed.Count} stay under a later paint" : ""));
                        }
                        Painted.RemoveAt(i);
                    }
                    catch (Exception e)
                    {
                        if (at >= 0) Live.Insert(Mathf.Min(at, Live.Count), p);
                        errors.Add($"'{p.TerrainName}': {e.Message}");
                    }
                }
                if (Painted.Count == 0) Active.Remove(this);
                if (errors.Count > 0) throw new InvalidOperationException($"terrain paint: {Owner}: not all texels came back ({string.Join("; ", errors)})");
            }
        }

        private readonly struct Handed
        {
            internal readonly Painted To;
            internal readonly int From, Into;
            internal Handed(Painted to, int from, int into) { To = to; From = from; Into = into; }
        }

        /// <summary>
        /// The texels of <paramref name="p"/> that a paint which went on after it also changed: index in p's region,
        /// that paint, and the index in its region. <paramref name="from"/> is where p stood in <see cref="Live"/>, so
        /// every live paint from there on is a later one.
        /// </summary>
        private static List<Handed> HandOver(Painted p, int from)
        {
            var result = new List<Handed>();
            if (from < 0) return result;
            for (int j = from; j < Live.Count; j++)
            {
                var q = Live[j];
                if (q.Texture != p.Texture || q.Data != p.Data) continue;
                int ax0 = Mathf.Max(p.Region.x, q.Region.x), ax1 = Mathf.Min(p.Region.xMax, q.Region.xMax);
                int ay0 = Mathf.Max(p.Region.y, q.Region.y), ay1 = Mathf.Min(p.Region.yMax, q.Region.yMax);
                for (int ay = ay0; ay < ay1; ay++)
                for (int ax = ax0; ax < ax1; ax++)
                {
                    int kp = (ay - p.Region.y) * p.Region.width + (ax - p.Region.x);
                    int kq = (ay - q.Region.y) * q.Region.width + (ax - q.Region.x);
                    if (p.Changed[kp] && q.Changed[kq]) result.Add(new Handed(q, kp, kq));
                }
            }
            return result;
        }

        /// <summary>
        /// Paints the rule's <see cref="ObjectRule.PaintLayer"/> on every main terrain the rule's name selects: along
        /// <see cref="ObjectRule.PaintPath"/> when it has points, otherwise over the ellipse that fills the area.
        /// </summary>
        internal static Lease Apply(BuiltExpansion b, SceneIndex index, ObjectRule rule, string owner)
        {
            if (index == null) throw new InvalidOperationException($"{owner}: painting needs a scene index");
            if (string.IsNullOrEmpty(rule.PaintLayer)) throw new InvalidOperationException($"{owner}: painting needs a terrain layer name");
            var part = index.Of(WorldSide.Main, b) ?? throw new InvalidOperationException($"{owner}: painting has no main-world index");
            Rect rect = PaintRect(rule);
            if (rect.width <= 0f || rect.height <= 0f) throw new InvalidOperationException($"{owner}: painting needs an area or a path");
            var lease = new Lease { Owner = owner };
            var skipped = new List<string>();
            int matched = 0;
            try
            {
                foreach (var t in part.Terrains)
                {
                    if (t == null) { skipped.Add("a destroyed terrain"); continue; }
                    if (t.terrainData == null) { skipped.Add($"'{t.name}' has no terrain data"); continue; }
                    if (!SceneIndex.Matches(t.transform, rule.Name ?? "", rule.Parent)) { skipped.Add($"'{t.name}' does not match the name"); continue; }
                    var tp = t.transform.position;
                    var ts = t.terrainData.size;
                    if (!rect.Overlaps(Rect.MinMaxRect(tp.x, tp.z, tp.x + ts.x, tp.z + ts.z))) { skipped.Add($"'{t.name}' lies outside the paint"); continue; }
                    matched++;
                    var painted = Paint(t, rule, rect, owner);
                    lease.Painted.Add(painted);
                    Core.Log.Msg($"terrain paint: {owner}: {painted.Texels} texels of '{rule.PaintLayer}' on '{t.name}' " +
                                 $"(x {rect.xMin:0.0}..{rect.xMax:0.0}, z {rect.yMin:0.0}..{rect.yMax:0.0})");
                }
            }
            catch
            {
                lease.Dispose();
                throw;
            }
            if (matched == 0)
                throw new InvalidOperationException($"{owner}: no main terrain named '{rule.Name}' lies under the paint " +
                                                    $"({(skipped.Count > 0 ? string.Join("; ", skipped) : "the main world has no terrain")})");
            Active.Add(lease);
            return lease;
        }

        /// <summary>Before the world goes: the terrain data outlives the scene in memory, so the weights go back.</summary>
        internal static void Reset()
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var lease = Active[i];
                try { lease.Dispose(); }
                catch (Exception e) { Core.Log.Error(e.Message); }
            }
            Active.Clear();
            if (Live.Count > 0)
                Core.Log.Error($"terrain paint: {Live.Count} paints did not come back before the world unloaded; they are dropped");
            Live.Clear();
            KeptFor = -1;
        }

        /// <summary>
        /// Builds the kept mips again when the quality level's texture mipmap limit changed since the last upload, so a
        /// switch in the settings shows the paint at the new level without a reload.
        /// </summary>
        internal static void Tick()
        {
            if (Live.Count == 0) return;
            int limit = QualitySettings.globalTextureMipmapLimit;
            if (limit == KeptFor) return;
            KeptFor = limit;
            var done = new List<Painted>();
            foreach (var p in Live)
            {
                bool seen = false;
                foreach (var d in done) if (d.Texture == p.Texture && d.Data == p.Data) { seen = true; break; }
                if (seen) continue;
                done.Add(p);
                try
                {
                    if (p.Data == null) { Core.Log.Warning($"terrain paint: the terrain data of '{p.TerrainName}' is unloaded; no mips to build"); continue; }
                    Upload(p.Data, p.Texture);
                    Core.Log.Msg($"terrain paint: kept mips built again on '{p.TerrainName}' for texture mipmap limit {limit}");
                }
                catch (Exception e)
                {
                    Core.Log.Error($"terrain paint: kept mips on '{p.TerrainName}' for texture mipmap limit {limit} failed: {e.Message}");
                }
            }
        }

        /// <summary>
        /// The path's points joined by a Catmull-Rom curve through each of them, eight steps per leg, so a path bends
        /// round its points instead of turning at them.
        /// </summary>
        private static List<Vector2> Smooth(List<Vector2> points)
        {
            if (points.Count < 3) return new List<Vector2>(points);
            var curve = new List<Vector2>();
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 p0 = points[Mathf.Max(i - 1, 0)], p1 = points[i], p2 = points[i + 1], p3 = points[Mathf.Min(i + 2, points.Count - 1)];
                for (int s = 0; s < 8; s++)
                {
                    float t = s / 8f, t2 = t * t, t3 = t2 * t;
                    curve.Add(0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3));
                }
            }
            curve.Add(points[points.Count - 1]);
            return curve;
        }

        private static Rect PaintRect(ObjectRule rule)
        {
            if (rule.PaintPath.Count == 0)
                return Rect.MinMaxRect(rule.Area.min.x, rule.Area.min.z, rule.Area.max.x, rule.Area.max.z);
            float r = rule.PaintWidth * 0.5f + 0.5f;
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            foreach (var p in rule.PaintPath)
            {
                x0 = Mathf.Min(x0, p.x - r); x1 = Mathf.Max(x1, p.x + r);
                z0 = Mathf.Min(z0, p.y - r); z1 = Mathf.Max(z1, p.y + r);
            }
            return Rect.MinMaxRect(x0, z0, x1, z1);
        }

        /// <summary>
        /// Cover of the paint at a world point, 0 to 1: full inside, falling off over the outer quarter of the half
        /// width, with Perlin noise on the edge so it does not read as a stamped shape.
        /// </summary>
        private static float Cover(ObjectRule rule, List<Vector2> path, float x, float z)
        {
            float edge;
            if (rule.PaintPath.Count == 0)
            {
                var c = rule.Area.center;
                var e = rule.Area.extents;
                float dx = (x - c.x) / Mathf.Max(e.x, 0.01f), dz = (z - c.z) / Mathf.Max(e.z, 0.01f);
                edge = 1f - Mathf.Sqrt(dx * dx + dz * dz);
                edge *= Mathf.Min(e.x, e.z);
            }
            else
            {
                float best = float.MaxValue;
                var q = new Vector2(x, z);
                if (path.Count == 1) best = Vector2.Distance(q, path[0]);
                for (int i = 0; i + 1 < path.Count; i++)
                {
                    Vector2 a = path[i], d = path[i + 1] - a;
                    float t = d.sqrMagnitude < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(q - a, d) / d.sqrMagnitude);
                    best = Mathf.Min(best, Vector2.Distance(q, a + d * t));
                }
                // A trodden path is not one width along its length: it swells and narrows by a fifth over a few metres,
                // and its edge frays in two scales of noise, over a wider soft band than an area gets.
                float swell = 0.8f + 0.4f * Mathf.PerlinNoise(x * 0.45f + 71.3f, z * 0.45f + 3.9f);
                edge = rule.PaintWidth * 0.5f * swell - best;
                float fray = (Mathf.PerlinNoise(x * 1.7f + 31.3f, z * 1.7f + 17.9f) - 0.5f) * 0.8f
                    + (Mathf.PerlinNoise(x * 4.3f + 11.7f, z * 4.3f + 41.1f) - 0.5f) * 0.4f;
                float band = Mathf.Max(rule.PaintWidth * 0.4f, 0.25f);
                float trodden = Mathf.Clamp01((edge + fray * band) / band);
                return trodden * trodden * (0.8f + 0.2f * Mathf.PerlinNoise(x * 3.1f + 5.1f, z * 3.1f + 9.7f)) * Mathf.Clamp01(rule.PaintStrength);
            }
            float noise = (Mathf.PerlinNoise(x * 1.7f + 31.3f, z * 1.7f + 17.9f) - 0.5f) * 0.5f;
            float soft = Mathf.Max(rule.PaintWidth > 0f ? rule.PaintWidth * 0.25f : 0.4f, 0.2f);
            float cover = Mathf.Clamp01((edge + noise * soft) / soft);
            float patches = 0.8f + 0.2f * Mathf.PerlinNoise(x * 3.1f + 5.1f, z * 3.1f + 9.7f);
            return cover * patches * Mathf.Clamp01(rule.PaintStrength);
        }

        private static Painted Paint(Terrain t, ObjectRule rule, Rect rect, string owner)
        {
            var td = t.terrainData;
            int layer = LayerIndex(td, rule.PaintLayer, out string names);
            if (layer < 0) throw new InvalidOperationException($"{owner}: terrain '{t.name}' has no layer '{rule.PaintLayer}' (layers: {names})");
            int res = td.alphamapResolution;
            var tp = t.transform.position;
            var ts = td.size;
            int x0 = Mathf.Clamp(Mathf.FloorToInt((rect.xMin - tp.x) / ts.x * res), 0, res - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((rect.xMax - tp.x) / ts.x * res), 0, res - 1);
            int z0 = Mathf.Clamp(Mathf.FloorToInt((rect.yMin - tp.z) / ts.z * res), 0, res - 1);
            int z1 = Mathf.Clamp(Mathf.CeilToInt((rect.yMax - tp.z) / ts.z * res), 0, res - 1);
            var region = new RectInt(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
            int texture = layer / 4, channel = layer % 4;
            if (td.alphamapTextureCount > 1)
                throw new InvalidOperationException($"{owner}: terrain '{t.name}' has {td.alphamapTextureCount} splat textures; painting handles one");

            var path = Smooth(rule.PaintPath);
            var original = Read(td, texture, region);
            var pixels = new Color32[original.Length];
            var changed = new bool[original.Length];
            var w = new float[4];
            var bytes = new byte[4];
            int texels = 0;
            for (int y = 0; y < region.height; y++)
            {
                float wz = tp.z + (region.y + y + 0.5f) / res * ts.z;
                for (int x = 0; x < region.width; x++)
                {
                    float wx = tp.x + (region.x + x + 0.5f) / res * ts.x;
                    int i = y * region.width + x;
                    var src = original[i];
                    float a = Cover(rule, path, wx, wz);
                    if (a <= 0.004f) { pixels[i] = src; continue; }
                    texels++;
                    changed[i] = true;
                    w[0] = src.r / 255f; w[1] = src.g / 255f; w[2] = src.b / 255f; w[3] = src.a / 255f;
                    for (int k = 0; k < 4; k++) w[k] = Mathf.Lerp(w[k], k == channel ? 1f : 0f, a);
                    int sum = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        if (k == channel) continue;
                        bytes[k] = (byte)Mathf.RoundToInt(w[k] * 255f);
                        sum += bytes[k];
                    }
                    bytes[channel] = (byte)Mathf.Clamp(255 - sum, 0, 255);
                    pixels[i] = new Color32(bytes[0], bytes[1], bytes[2], bytes[3]);
                }
            }
            var painted = new Painted { Data = td, TerrainName = t.name, Texture = texture, Channel = channel, Region = region, Original = original, Changed = changed, Texels = texels };
            Live.Add(painted);
            try { Write(td, texture, region, pixels); }
            catch
            {
                Live.Remove(painted);
                throw;
            }
            return painted;
        }

        private static int LayerIndex(TerrainData td, string wanted, out string names)
        {
            var layers = td.terrainLayers;
            var list = new List<string>();
            int found = -1;
            for (int i = 0; layers != null && i < layers.Length; i++)
            {
                string n = layers[i] != null ? layers[i].name : "";
                list.Add(n);
                if (found < 0 && n.Equals(wanted, StringComparison.OrdinalIgnoreCase)) found = i;
            }
            names = string.Join(", ", list);
            return found;
        }

        /// <summary>Reads a region of one splat texture from its CPU copy, which is mip 0 at full resolution.</summary>
        private static Color32[] Read(TerrainData td, int texture, RectInt region)
        {
            var src = td.GetAlphamapTexture(texture);
            var px = src.GetPixels(region.x, region.y, region.width, region.height);
            var result = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                var c = px[i];
                result[i] = new Color32((byte)Mathf.RoundToInt(c.r * 255f), (byte)Mathf.RoundToInt(c.g * 255f),
                    (byte)Mathf.RoundToInt(c.b * 255f), (byte)Mathf.RoundToInt(c.a * 255f));
            }
            return result;
        }

        /// <summary>Writes a region into the splat texture's CPU copy, then uploads it (see <see cref="Upload"/>).</summary>
        private static void Write(TerrainData td, int texture, RectInt region, Color32[] pixels)
        {
            var dst = td.GetAlphamapTexture(texture);
            var arr = new Il2CppStructArray<Color>(pixels.Length);
            for (int i = 0; i < pixels.Length; i++) arr[i] = pixels[i];
            dst.SetPixels(region.x, region.y, region.width, region.height, arr);
            Upload(td, texture);
        }

        /// <summary>
        /// Uploads the splat texture with freshly built mips. The terrain shader samples a lower mip whenever the quality
        /// level sets a texture mipmap limit (Low: 2, a quarter of the resolution), and a GPU copy into mip 0 alone never
        /// reaches that mip, so the paint stayed invisible there. Rebuilt mips average a stroke into the ground beside
        /// it, so every live paint on this texture gets its core back in the mips that limit draws before the second
        /// upload. The base map, which draws the terrain past the basemap distance, is rebuilt from the new weights.
        /// </summary>
        private static void Upload(TerrainData td, int texture)
        {
            var dst = td.GetAlphamapTexture(texture);
            dst.Apply(true, false);
            int limit = QualitySettings.globalTextureMipmapLimit;
            bool kept = false;
            foreach (var p in Live)
            {
                if (p.Texture != texture || p.Data != td) continue;
                kept |= KeepCore(dst, p, limit);
            }
            if (kept) dst.Apply(false, false);
            td.SetBaseMapDirty();
            KeptFor = limit;
        }

        /// <summary>
        /// In the mip the quality level draws up close (its texture mipmap limit) and the one after it, a texel whose
        /// block in mip 0 is at least a quarter strongly painted by this paint (its layer at half weight or more on a
        /// texel it changed) takes the mean of those texels instead of the mean of the whole block. The stroke then
        /// stays a stroke where a box filter would thin it into the grass. Without a limit the mips stay box-filtered,
        /// since full resolution draws the stroke up close and a widened core would only show at mid distance.
        /// </summary>
        private static bool KeepCore(Texture2D tex, Painted p, int limit)
        {
            if (limit <= 0) return false;
            int first = limit, last = Mathf.Min(limit + 1, tex.mipmapCount - 1);
            bool wrote = false;
            for (int m = first; m <= last; m++)
            {
                int s = 1 << m;
                int mx0 = p.Region.x >> m, my0 = p.Region.y >> m;
                int mx1 = Mathf.Min((p.Region.xMax - 1) >> m, (tex.width >> m) - 1), my1 = Mathf.Min((p.Region.yMax - 1) >> m, (tex.height >> m) - 1);
                int mw = mx1 - mx0 + 1, mh = my1 - my0 + 1;
                if (mw <= 0 || mh <= 0) continue;
                var src = tex.GetPixels(mx0 * s, my0 * s, mw * s, mh * s, 0);
                var dst = tex.GetPixels(mx0, my0, mw, mh, m);
                int sw = mw * s, need = Mathf.Max(1, s * s / 4);
                for (int y = 0; y < mh; y++)
                for (int x = 0; x < mw; x++)
                {
                    int strong = 0;
                    var sum = new Vector4();
                    for (int by = 0; by < s; by++)
                    {
                        int ry = (my0 + y) * s + by - p.Region.y;
                        if (ry < 0 || ry >= p.Region.height) continue;
                        for (int bx = 0; bx < s; bx++)
                        {
                            int rx = (mx0 + x) * s + bx - p.Region.x;
                            if (rx < 0 || rx >= p.Region.width || !p.Changed[ry * p.Region.width + rx]) continue;
                            var c = src[(y * s + by) * sw + x * s + bx];
                            if (Weight(c, p.Channel) < 0.5f) continue;
                            strong++;
                            sum += new Vector4(c.r, c.g, c.b, c.a);
                        }
                    }
                    if (strong < need) continue;
                    sum /= strong;
                    dst[y * mw + x] = new Color(sum.x, sum.y, sum.z, sum.w);
                }
                tex.SetPixels(mx0, my0, mw, mh, dst, m);
                wrote = true;
            }
            return wrote;
        }

        private static float Weight(Color c, int channel) => channel switch { 0 => c.r, 1 => c.g, 2 => c.b, _ => c.a };
    }
}
