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
    // ---------- painting ----------

    /// <summary>Starts a stroke. A new layer, when given, is part of the same history step.</summary>
    public void Begin(Layer? newLayer = null)
    {
        _stroke.Clear();
        _shields.Clear();
        _newLayer = newLayer;
        if (newLayer != null)
        {
            Layers.Insert(Active + 1, newLayer);
            Active++;
        }
        Painting = true;
    }

    /// <summary>Paints a run of stroke segments over the triangles of one texture.</summary>
    public void Paint(PaintDocument doc, IReadOnlyList<GpuMesh> meshes, IReadOnlyList<Segment> segments, Color color,
        float opacity, float hardness, bool erase, bool onTop = false)
    {
        if (!Painting || segments.Count == 0) return;
        const int tile = PaintDocument.Tile, block = 16;
        var layer = ActiveLayer;
        var buffers = onTop ? layer.Top : layer.Data;
        if (erase && !buffers.ContainsKey(doc.TextureName)) return;
        byte[]? target = null;
        int width = doc.Width, height = doc.Height, columns = doc.Columns;
        var bounds = segments.Select(s => (Segment: s, s.Low, s.High, s.Reach)).ToArray();
        var low = bounds.Aggregate(new Vector3(float.MaxValue), (v, s) => Vector3.Min(v, s.Low));
        var high = bounds.Aggregate(new Vector3(float.MinValue), (v, s) => Vector3.Max(v, s.High));
        var touching = new List<int>();
        var near = new List<int>();
        var dirty = new HashSet<int>();
        _stroke.TryGetValue((doc, onTop), out var touched);
        var current = -1;
        (byte[] Before, byte[] Mask) store = default;
        var shields = FrontOnly ? segments.Select(s => ShieldOf(s)).ToArray() : null;
        var most = (byte)(opacity * 255 + 0.5f);

        static bool Apart(Vector3 aLow, Vector3 aHigh, Vector3 bLow, Vector3 bHigh) =>
            aHigh.X < bLow.X || aLow.X > bHigh.X || aHigh.Y < bLow.Y || aLow.Y > bHigh.Y || aHigh.Z < bLow.Z || aLow.Z > bHigh.Z;

        foreach (var gpu in meshes)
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
                    var min = Vector3.Min(pa, Vector3.Min(pb, pc));
                    var max = Vector3.Max(pa, Vector3.Max(pb, pc));
                    if (Apart(min, max, low, high)) continue;
                    var normal = Vector3.Normalize(mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic]);
                    touching.Clear();
                    for (var k = 0; k < bounds.Length; k++)
                        if (!Apart(min, max, bounds[k].Low, bounds[k].High) && Vector3.Dot(normal, bounds[k].Segment.Stamp.Normal) >= 0.15f)
                            touching.Add(k);
                    if (touching.Count == 0) continue;

                    var size = new Vector2(width, height);
                    Vector2 a = mesh.Uvs[ia] * size, b = mesh.Uvs[ib] * size, c = mesh.Uvs[ic] * size;
                    var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                    if (MathF.Abs(area) < 1e-6f) continue;
                    var texel = MathF.Max(MathF.Sqrt(Vector3.Cross(pb - pa, pc - pa).Length() / MathF.Abs(area)), 1e-6f);
                    // Upper bound of the distance on the car covered by one texel.
                    var perU = ((pb - pa) * (c.Y - a.Y) - (pc - pa) * (b.Y - a.Y)) / area;
                    var perV = ((pc - pa) * (b.X - a.X) - (pb - pa) * (c.X - a.X)) / area;
                    var stretch = MathF.Sqrt(perU.LengthSquared() + perV.LengthSquared());

                    int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1;
                    int right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1;
                    int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1;
                    int bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1;
                    if (right - left > width * 2 || bottom - top > height * 2) continue;

                    // One texel of tolerance so that no gaps appear along UV seams.
                    var ea = -Vector2.Distance(b, c) / MathF.Abs(area);
                    var eb = -Vector2.Distance(c, a) / MathF.Abs(area);
                    var ec = -Vector2.Distance(a, b) / MathF.Abs(area);

                    for (var by = top; by <= bottom; by += block)
                    for (var bx = left; bx <= right; bx += block)
                    {
                        // Skips whole blocks of a large triangle that the stroke does not reach.
                        float mx = bx + block / 2f, my = by + block / 2f;
                        var centre = pa + perU * (mx - a.X) + perV * (my - a.Y);
                        var radius = stretch * block * 0.75f;
                        near.Clear();
                        foreach (var k in touching)
                            if (bounds[k].Segment.DistanceTo(centre, out _) <= bounds[k].Reach + radius) near.Add(k);
                        if (near.Count == 0) continue;

                        for (var y = by; y < by + block && y <= bottom; y++)
                        for (var x = bx; x < bx + block && x <= right; x++)
                        {
                            float px = x + 0.5f, py = y + 0.5f;
                            var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                            var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                            var wc = 1 - wa - wb;
                            if (wa < ea || wb < eb || wc < ec) continue;
                            int tx = PaintDocument.Wrap(x, width), ty = PaintDocument.Wrap(y, height);
                            var index = ty / tile * columns + tx / tile;
                            var local = ty % tile * tile + tx % tile;
                            // Steps overlap: a texel this stroke already covered fully needs no more work.
                            if (index == current && store.Mask[local] >= most) continue;
                            var point = pa * wa + pb * wb + pc * wc;
                            var cover = 0f;
                            foreach (var k in near)
                            {
                                var segment = bounds[k].Segment;
                                var s = segment.Stamp;
                                segment.DistanceTo(point, out var d);
                                if (MathF.Abs(Vector3.Dot(d, s.Normal)) > s.Depth) continue;
                                if (shields != null && shields[k].Hidden(point)) continue;
                                var distance = s.Distance(Vector3.Dot(d, s.Right), Vector3.Dot(d, s.Up));
                                var here = MathF.Min(0.5f - distance / texel, 1);
                                var soft = (1 - hardness) * MathF.Min(s.HalfWidth, s.HalfHeight);
                                if (soft > 0) here = MathF.Min(here, -distance / soft);
                                if (here > cover) cover = here;
                                if (cover >= 1) break;
                            }
                            if (cover <= 0) continue;
                            var value = (byte)(cover * opacity * 255 + 0.5f);
                            if (value == 0) continue;

                            if (index != current)
                            {
                                target ??= DataOf(buffers, doc);
                                if (touched == null) _stroke[(doc, onTop)] = touched = new Touched { Document = doc, Buffer = target };
                                if (!touched.Tiles.TryGetValue(index, out store))
                                    touched.Tiles[index] = store = (Snapshot(target, doc, index), new byte[tile * tile]);
                                current = index;
                            }
                            if (value <= store.Mask[local]) continue;
                            store.Mask[local] = value;
                            Over(target!, (ty * width + tx) * 4, store.Before, local * 4, color, value / 255f, erase);
                            dirty.Add(index);
                        }
                    }
                }
            }
        }
        if (dirty.Count > 0) doc.Compose(dirty, Layers);
    }

    /// <summary>
    /// Paints whole parts, like a paint bucket. Mode 0 replaces the colour, 1 tints keeping the shading,
    /// 2 turns the texture into a blank template.
    /// </summary>
    public void Fill(PaintDocument doc, IReadOnlyList<GpuMesh> meshes, Color color, float opacity, int mode)
    {
        if (!Painting) return;
        const int tile = PaintDocument.Tile;
        int width = doc.Width, height = doc.Height;
        var target = DataOf(ActiveLayer.Data, doc);
        if (!_stroke.TryGetValue((doc, false), out var touched))
            _stroke[(doc, false)] = touched = new Touched { Document = doc, Buffer = target };
        var value = (byte)(opacity * 255 + 0.5f);
        var white = mode == 2 ? doc.White() : 255;
        var dirty = new HashSet<int>();
        foreach (var gpu in meshes)
        {
            var mesh = gpu.Mesh;
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                var size = new Vector2(width, height);
                Vector2 a = mesh.Uvs[mesh.Indices[i]] * size, b = mesh.Uvs[mesh.Indices[i + 1]] * size, c = mesh.Uvs[mesh.Indices[i + 2]] * size;
                var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (!(MathF.Abs(area) > 1e-6f)) continue;
                int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1, right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1;
                int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1, bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1;
                if (right - left > width * 2 || bottom - top > height * 2) continue;
                var ea = -Vector2.Distance(b, c) / MathF.Abs(area);
                var eb = -Vector2.Distance(c, a) / MathF.Abs(area);
                var ec = -Vector2.Distance(a, b) / MathF.Abs(area);
                for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                    var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                    if (wa < ea || wb < eb || 1 - wa - wb < ec) continue;
                    int tx = PaintDocument.Wrap(x, width), ty = PaintDocument.Wrap(y, height);
                    var index = ty / tile * doc.Columns + tx / tile;
                    if (!touched.Tiles.TryGetValue(index, out var store))
                        touched.Tiles[index] = store = (Snapshot(target, doc, index), new byte[tile * tile]);
                    var local = ty % tile * tile + tx % tile;
                    if (value <= store.Mask[local]) continue;
                    store.Mask[local] = value;
                    var at = ty * width + tx;
                    Over(target, at * 4, store.Before, local * 4,
                        mode == 0 ? color : doc.Tinting(at, color, mode == 2 ? white : 255), value / 255f, false);
                    dirty.Add(index);
                }
            }
        }
        if (dirty.Count > 0) doc.Compose(dirty, Layers);
    }

    private static byte[] DataOf(Dictionary<string, byte[]> buffers, PaintDocument doc)
    {
        if (!buffers.TryGetValue(doc.TextureName, out var data))
            buffers[doc.TextureName] = data = new byte[doc.Width * doc.Height * 4];
        return data;
    }

    // Copy of one tile, with rows of a full tile width.
    private static byte[] Snapshot(byte[] data, PaintDocument doc, int tile)
    {
        var r = doc.TileRect(tile);
        var result = new byte[PaintDocument.Tile * PaintDocument.Tile * 4];
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(data, ((r.Y + y) * doc.Width + r.X) * 4, result, y * PaintDocument.Tile * 4, r.Width * 4);
        return result;
    }

    private static void Over(byte[] target, int to, byte[] under, int at, Color color, float alpha, bool erase)
    {
        var a = under[at + 3] / 255f;
        if (erase)
        {
            (target[to], target[to + 1], target[to + 2]) = (under[at], under[at + 1], under[at + 2]);
            target[to + 3] = (byte)(a * (1 - alpha) * 255 + 0.5f);
            return;
        }
        var result = alpha + a * (1 - alpha);
        float Mix(byte top, byte bottom) => (top * alpha + bottom * a * (1 - alpha)) / result;
        target[to] = (byte)Mix(color.B, under[at]);
        target[to + 1] = (byte)Mix(color.G, under[at + 1]);
        target[to + 2] = (byte)Mix(color.R, under[at + 2]);
        target[to + 3] = (byte)(result * 255 + 0.5f);
    }

    public void End(string label)
    {
        if (!Painting) return;
        Painting = false;
        var layer = ActiveLayer;
        var added = _newLayer != null;
        var at = Active;
        var pieces = _stroke.SelectMany(t => t.Value.Tiles.Select(pair => (t, pair))).AsParallel().AsOrdered().Select(item =>
        {
            var (t, pair) = item;
            var area = t.Value.Document.TileRect(pair.Key);
            var now = Snapshot(t.Value.Buffer, t.Value.Document, pair.Key);
            return new Piece(t.Value.Document.TextureName, t.Key.Item2, area, Shrink(pair.Value.Before, area), Shrink(now, area));
        }).ToList();
        _stroke.Clear();

        if (pieces.Count == 0)
        {
            if (added) { Layers.Remove(layer); Active = at - 1; }
            return;
        }
        foreach (var piece in pieces) Documents[piece.Texture].Changed = true;
        Add(new PaintStep(label, layer, added, at, pieces));
    }

    internal void Apply(PaintStep step, bool redo)
    {
        if (step.Added && redo) { Layers.Insert(Math.Min(step.At, Layers.Count), step.Layer); Active = step.At; }
        var touched = new List<(PaintDocument Document, Int32Rect Area)>();
        foreach (var p in step.Pieces)
        {
            if (!Documents.TryGetValue(p.Texture, out var doc)) continue;
            Paste(DataOf(p.Top ? step.Layer.Top : step.Layer.Data, doc), doc.Width, p.Area, redo ? p.New : p.Old);
            touched.Add((doc, p.Area));
        }
        if (step.Added && !redo)
        {
            Layers.Remove(step.Layer);
            Active = Math.Max(0, step.At - 1);
        }
        foreach (var (doc, area) in touched) doc.Compose(area, Layers);
    }

    private static byte[] Shrink(byte[] tile, Int32Rect r)
    {
        var result = new byte[r.Width * r.Height * 4];
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(tile, y * PaintDocument.Tile * 4, result, y * r.Width * 4, r.Width * 4);
        return result;
    }

    private static void Paste(byte[] target, int width, Int32Rect r, byte[] piece)
    {
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(piece, y * r.Width * 4, target, ((r.Y + y) * width + r.X) * 4, r.Width * 4);
    }
}
