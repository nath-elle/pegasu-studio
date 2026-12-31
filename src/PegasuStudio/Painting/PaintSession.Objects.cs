using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public sealed partial class PaintSession
{
    // ---------- objects ----------

    /// <summary>Finds the textures and parts an object covers.</summary>
    public Func<Decal, IEnumerable<DecalTarget>>? Resolve;

    /// <summary>Object being cut: what is not kept yet shows faintly.</summary>
    public (Layer Layer, int Index)? Ghost;

    // While a mask is being painted, the objects are not computed again for every step.
    // Drawn objects are kept: changing one does not draw all the others again. Limited, oldest first out.
    private const long CacheBudget = 128L << 20;
    private readonly record struct Drawn(Decal Key, List<(PaintDocument, Dictionary<int, RasterTile>)> Tiles, long Bytes);
    private readonly Dictionary<Decal, LinkedListNode<Drawn>> _cache = new();
    private readonly LinkedList<Drawn> _recentlyDrawn = new();
    private long _cachedBytes;

    private void ForgetDrawn()
    {
        _cache.Clear();
        _recentlyDrawn.Clear();
        _cachedBytes = 0;
    }

    private void Keep(Decal key, List<(PaintDocument, Dictionary<int, RasterTile>)> tiles)
    {
        const int perTile = PaintDocument.Tile * PaintDocument.Tile * 8; // pixels and where they come from
        var bytes = tiles.Sum(t => (long)t.Item2.Count * perTile);
        if (bytes == 0 || bytes > CacheBudget) return;
        _cache[key] = _recentlyDrawn.AddLast(new Drawn(key, tiles, bytes));
        _cachedBytes += bytes;
        while (_cachedBytes > CacheBudget && _recentlyDrawn.First is { } oldest)
        {
            _recentlyDrawn.RemoveFirst();
            _cache.Remove(oldest.Value.Key);
            _cachedBytes -= oldest.Value.Bytes;
        }
    }

    private List<(PaintDocument, Dictionary<int, RasterTile>)> TilesOf(Decal decal)
    {
        var key = decal with { Mask = null };
        if (_cache.TryGetValue(key, out var known))
        {
            _recentlyDrawn.Remove(known);
            _recentlyDrawn.AddLast(known);
            return known.Value.Tiles;
        }
        var result = Prepare(decal)();
        Keep(key, result);
        return result;
    }

    // What needs the editor (parts, textures, shield) is gathered here; the returned work only computes pixels.
    private Func<List<(PaintDocument, Dictionary<int, RasterTile>)>> Prepare(Decal decal)
    {
        Shield? shield = null;
        if (decal.Front && Occluders != null)
        {
            var s = decal.ToStamp();
            shield = Shield.Build(Occluders(), s.Center, s.Normal, s.Right, s.Up, s.Reach, s.Depth);
        }
        var targets = Resolve?.Invoke(decal).ToList() ?? new List<DecalTarget>();
        return () => targets.Select(t => (t.Document, Tiles: Rasterize(decal, t, shield)))
            .Where(t => t.Tiles.Count > 0).Select(t => (t.Document, t.Tiles)).ToList();
    }

    // Draws the next objects that are missing at the same time, one per processor core.
    private void DrawAhead(Layer layer, int from, Func<int, bool> shown,
        Dictionary<Decal, List<(PaintDocument, Dictionary<int, RasterTile>)>> ready)
    {
        var keys = new List<Decal>();
        var work = new List<Func<List<(PaintDocument, Dictionary<int, RasterTile>)>>>();
        for (var i = from; i < layer.Objects.Count && keys.Count < Environment.ProcessorCount; i++)
        {
            var key = layer.Objects[i] with { Mask = null };
            if (!shown(i) || ready.ContainsKey(key) || _cache.ContainsKey(key) || keys.Contains(key)) continue;
            keys.Add(key);
            work.Add(Prepare(layer.Objects[i]));
        }
        var results = new List<(PaintDocument, Dictionary<int, RasterTile>)>[work.Count];
        Parallel.For(0, work.Count, i => results[i] = work[i]());
        for (var i = 0; i < work.Count; i++)
        {
            ready[keys[i]] = results[i];
            Keep(keys[i], results[i]);
        }
    }

    /// <summary>Whether a new object would land on brush paint that sits above the other objects.</summary>
    public bool CoversTopPaint(Layer layer, Decal decal)
    {
        if (layer.Top.Count == 0) return false;
        foreach (var (doc, tiles) in TilesOf(decal))
        {
            if (!layer.Top.TryGetValue(doc.TextureName, out var map)) continue;
            foreach (var (index, tile) in tiles)
            {
                if (map[index] is not { } top) continue;
                for (var i = 3; i < top.Length; i += 4)
                    if (tile.Pixels[i] > 0 && top[i] > 0) return true;
            }
        }
        return false;
    }

    /// <summary>Object being moved: the screen shows it on top, so it is left out of the textures.</summary>
    public (Layer Layer, int Index)? Lifted;

    /// <summary>One history step for object changes that are already in place.</summary>
    public void CommitObjects(Dictionary<Layer, List<Decal>> before, string label) =>
        Add(new ObjectsStep(label, before.Select(p => new ObjectChange(p.Key, p.Value, p.Key.Objects.ToList())).ToList()));

    /// <summary>Draws the objects of a layer again.</summary>
    public void Refresh(Layer layer)
    {
        var dirty = new Dictionary<PaintDocument, HashSet<int>>();
        HashSet<int> Dirty(PaintDocument doc) => dirty.TryGetValue(doc, out var set) ? set : dirty[doc] = new HashSet<int>();

        foreach (var (name, raster) in layer.Raster)
        {
            if (!Documents.TryGetValue(name, out var doc)) continue;
            foreach (var tile in raster.Present) Dirty(doc).Add(tile);
            raster.Clear();
        }

        bool Shown(int i) => layer.Objects[i].Visible && !(Lifted is { } up && up.Layer == layer && up.Index == i);
        var ready = new Dictionary<Decal, List<(PaintDocument, Dictionary<int, RasterTile>)>>();
        for (var i = 0; i < layer.Objects.Count; i++)
        {
            var decal = layer.Objects[i];
            if (!Shown(i)) continue;
            var ghost = Ghost is { } g && g.Layer == layer && g.Index == i ? 0.3f : 0;
            var key = decal with { Mask = null };
            if (!ready.ContainsKey(key) && !_cache.ContainsKey(key)) DrawAhead(layer, i, Shown, ready);
            foreach (var (doc, tiles) in ready.TryGetValue(key, out var drawn) ? drawn : TilesOf(decal))
            {
                var raster = DataOf(layer.Raster, doc);
                foreach (var (index, tile) in tiles)
                {
                    Composite(raster.Ensure(index), doc, index, tile, decal.Mask, ghost);
                    Dirty(doc).Add(index);
                }
            }
        }

        foreach (var name in layer.Raster.Where(p => !p.Value.Present.Any()).Select(p => p.Key).ToList())
            layer.Raster.Remove(name);
        foreach (var (doc, tiles) in dirty)
        {
            doc.Changed = true;
            doc.Compose(tiles, Layers);
        }
    }

    // The object alone, in tiles of straight-alpha BGRA. Where UV seams overlap, the strongest value wins.
    private static Dictionary<int, RasterTile> Rasterize(Decal decal, DecalTarget target, Shield? shield)
    {
        const int tile = PaintDocument.Tile, block = 16;
        var doc = target.Document;
        var picture = target.Picture;
        var s = decal.ToStamp();
        var fx = decal.Fx is { Any: true } wanted ? wanted : null;
        var field = fx != null && picture != null ? DistanceField.For(picture, decal.Width, decal.Height, fx.Margin) : null;
        var reach = s.Bound + (fx?.Margin ?? 0);
        var low = s.Center - new Vector3(reach);
        var high = s.Center + new Vector3(reach);
        var result = new Dictionary<int, RasterTile>();
        int width = doc.Width, height = doc.Height;
        var colour = new Vector3(decal.Color & 255, (decal.Color >> 8) & 255, (decal.Color >> 16) & 255); // B, G, R
        RasterTile store = null!;
        var current = -1;

        static bool Apart(Vector3 aLow, Vector3 aHigh, Vector3 bLow, Vector3 bHigh) =>
            aHigh.X < bLow.X || aLow.X > bHigh.X || aHigh.Y < bLow.Y || aLow.Y > bHigh.Y || aHigh.Z < bLow.Z || aLow.Z > bHigh.Z;

        foreach (var gpu in target.Meshes)
        {
            if (Apart(gpu.Min, gpu.Max, low, high)) continue;
            var mesh = gpu.Mesh;
            foreach (var chunk in gpu.Chunks)
            {
                if (Apart(chunk.Min, chunk.Max, low, high)) continue;
                for (var i = chunk.Start; i < chunk.End; i += 3)
                {
                    int ia = mesh.Indices[i], ib = mesh.Indices[i + 1], ic = mesh.Indices[i + 2];
                    Vector3 pa = mesh.Positions[ia], pb = mesh.Positions[ib], pc = mesh.Positions[ic];
                    if (Apart(Vector3.Min(pa, Vector3.Min(pb, pc)), Vector3.Max(pa, Vector3.Max(pb, pc)), low, high)) continue;
                    if (Vector3.Dot(Vector3.Normalize(mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic]), s.Normal) < 0.15f) continue;

                    var size = new Vector2(width, height);
                    Vector2 a = mesh.Uvs[ia] * size, b = mesh.Uvs[ib] * size, c = mesh.Uvs[ic] * size;
                    var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                    if (MathF.Abs(area) < 1e-6f) continue;
                    var texel = MathF.Max(MathF.Sqrt(Vector3.Cross(pb - pa, pc - pa).Length() / MathF.Abs(area)), 1e-6f);
                    var perU = ((pb - pa) * (c.Y - a.Y) - (pc - pa) * (b.Y - a.Y)) / area;
                    var perV = ((pc - pa) * (b.X - a.X) - (pb - pa) * (c.X - a.X)) / area;
                    var stretch = MathF.Sqrt(perU.LengthSquared() + perV.LengthSquared());
                    // Size of one texel measured on the picture.
                    float du = texel / MathF.Max(1e-6f, decal.Width), dv = texel / MathF.Max(1e-6f, decal.Height);

                    int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1;
                    int right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1;
                    int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1;
                    int bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1;
                    if (right - left > width * 2 || bottom - top > height * 2) continue;

                    var ea = -Vector2.Distance(b, c) / MathF.Abs(area);
                    var eb = -Vector2.Distance(c, a) / MathF.Abs(area);
                    var ec = -Vector2.Distance(a, b) / MathF.Abs(area);

                    for (var by = top; by <= bottom; by += block)
                    for (var bx = left; bx <= right; bx += block)
                    {
                        var centre = pa + perU * (bx + block / 2f - a.X) + perV * (by + block / 2f - a.Y);
                        if (Vector3.Distance(centre, s.Center) > reach + stretch * block * 0.75f) continue;

                        for (var y = by; y < by + block && y <= bottom; y++)
                        for (var x = bx; x < bx + block && x <= right; x++)
                        {
                            float px = x + 0.5f, py = y + 0.5f;
                            var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                            var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                            var wc = 1 - wa - wb;
                            if (wa < ea || wb < eb || wc < ec) continue;
                            var d = pa * wa + pb * wb + pc * wc - s.Center;
                            if (MathF.Abs(Vector3.Dot(d, s.Normal)) > s.Depth) continue;
                            float lx = Vector3.Dot(d, s.Right), ly = Vector3.Dot(d, s.Up);
                            var cover = MathF.Min(0.5f - s.Distance(lx, ly) / texel, 1);
                            if ((cover <= 0 && fx == null) || shield?.Hidden(s.Center + d) == true) continue;
                            cover = MathF.Max(cover, 0);

                            var alpha = cover * decal.Opacity;
                            var paint = colour;
                            if (picture != null && cover > 0)
                            {
                                var u = lx / (2 * s.HalfWidth) + 0.5f;
                                picture.Sample(decal.Flip ? 1 - u : u, 0.5f - ly / (2 * s.HalfHeight), du, dv,
                                    out var sb, out var sg, out var sr, out var sa);
                                paint = decal.Tint == 2 ? colour : new Vector3(sb, sg, sr);
                                if (decal.Tint == 1) paint *= colour / 255f;
                                alpha *= sa / 255f;
                            }
                            if (fx != null) fx.Surround(s, field, decal.Flip, decal.Opacity, lx, ly, texel, ref paint, ref alpha);
                            var value = (byte)(alpha * 255 + 0.5f);
                            if (value == 0) continue;

                            int tx = PaintDocument.Wrap(x, width), ty = PaintDocument.Wrap(y, height);
                            var index = ty / tile * doc.Columns + tx / tile;
                            if (index != current)
                            {
                                if (!result.TryGetValue(index, out var found)) result[index] = found = new RasterTile();
                                store = found;
                                current = index;
                            }
                            var at = (ty % tile * tile + tx % tile) * 4;
                            var pixels = store.Pixels;
                            if (value <= pixels[at + 3]) continue;
                            pixels[at] = (byte)(paint.X + 0.5f);
                            pixels[at + 1] = (byte)(paint.Y + 0.5f);
                            pixels[at + 2] = (byte)(paint.Z + 0.5f);
                            pixels[at + 3] = value;
                            store.Uv[at / 2] = (ushort)(Math.Clamp(lx / (2 * s.HalfWidth) + 0.5f, 0, 1) * 65535);
                            store.Uv[at / 2 + 1] = (ushort)(Math.Clamp(ly / (2 * s.HalfHeight) + 0.5f, 0, 1) * 65535);
                        }
                    }
                }
            }
        }
        return result;
    }

    private static void Composite(byte[] raster, PaintDocument doc, int index, RasterTile tile, ObjectMask? mask, float ghost)
    {
        var r = doc.TileRect(index);
        var pixels = tile.Pixels;
        for (var y = 0; y < r.Height; y++)
        for (var x = 0; x < r.Width; x++)
        {
            var from = (y * PaintDocument.Tile + x) * 4;
            if (pixels[from + 3] == 0) continue;
            var show = mask == null ? (ghost > 0 ? 0 : 1)
                : mask.Sample(tile.Uv[from / 2] / 65535f, tile.Uv[from / 2 + 1] / 65535f);
            var top = pixels[from + 3] / 255f * MathF.Max(show, ghost);
            if (top <= 0) continue;
            var to = from;
            var under = raster[to + 3] / 255f * (1 - top);
            var result = top + under;
            for (var k = 0; k < 3; k++) raster[to + k] = (byte)((pixels[from + k] * top + raster[to + k] * under) / result + 0.5f);
            raster[to + 3] = (byte)(result * 255 + 0.5f);
        }
    }
}
