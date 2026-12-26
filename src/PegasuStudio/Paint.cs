using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public enum Tool { Navigate, Brush, Eraser, Picker, Rectangle, Square, Triangle, Circle, Image, Transform }

/// <summary>A brush mark or shape placed on the car surface.</summary>
public readonly record struct Stamp(Vector3 Center, Vector3 Normal, Vector3 Right, Vector3 Up,
    Tool Shape, float HalfWidth, float HalfHeight)
{
    public float Depth => MathF.Max(HalfWidth, HalfHeight) * 0.6f + 0.02f;

    public float Reach => MathF.Sqrt(HalfWidth * HalfWidth + HalfHeight * HalfHeight);

    public float Distance(float x, float y)
    {
        float hw = HalfWidth, hh = HalfHeight;
        switch (Shape)
        {
            case Tool.Rectangle:
            case Tool.Square:
            case Tool.Image:
                return MathF.Max(MathF.Abs(x) - hw, MathF.Abs(y) - hh);
            case Tool.Triangle:
                var length = MathF.Sqrt(4 * hh * hh + hw * hw);
                return MathF.Max((2 * hh * MathF.Abs(x) + hw * y - hw * hh) / length, -y - hh);
            default:
                return (MathF.Sqrt(x * x / (hw * hw) + y * y / (hh * hh)) - 1) * MathF.Min(hw, hh);
        }
    }
}

/// <summary>A shape or image placed on the car that can still be moved, resized and turned.</summary>
public sealed record Decal
{
    public string Name { get; init; } = "";
    public bool Visible { get; init; } = true;
    public float Opacity { get; init; } = 1;
    public Tool Shape { get; init; }
    public string? Asset { get; init; }          // library image, for Tool.Image
    public uint Color { get; init; }             // for shapes
    public Vector3 Center { get; init; }
    public Vector3 Normal { get; init; }
    public Vector3 Up { get; init; }             // before turning
    public float Angle { get; init; }            // radians
    public float Width { get; init; }            // metres
    public float Height { get; init; }
    public bool Flip { get; init; }
    public IReadOnlyList<int>? Parts { get; init; } // only these parts of the car

    public Stamp ToStamp()
    {
        var up = Up;
        var right = Vector3.Normalize(Vector3.Cross(up, Normal));
        if (Angle != 0)
        {
            var turn = Quaternion.CreateFromAxisAngle(Normal, Angle);
            up = Vector3.Transform(up, turn);
            right = Vector3.Transform(right, turn);
        }
        return new Stamp(Center, Normal, right, up, Shape, Width / 2, Height / 2);
    }
}

/// <summary>Where a decal lands: one texture, the parts that use it and the picture, if any.</summary>
public readonly record struct DecalTarget(PaintDocument Document, IReadOnlyList<GpuMesh> Meshes, Picture? Picture);

/// <summary>One layer covers the whole car: it holds pixels for each texture it touched.</summary>
public sealed class Layer
{
    public string Name = "";
    public bool Visible = true;
    public double Opacity = 1;
    public Tool Icon = Tool.Brush;
    public uint Color = 0xFF808080;
    public readonly Dictionary<string, byte[]> Data = new(StringComparer.OrdinalIgnoreCase); // straight-alpha BGRA

    // Objects are kept as they are; their pixels are drawn again whenever one changes.
    public readonly List<Decal> Objects = new();
    public readonly Dictionary<string, byte[]> Raster = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, HashSet<int>> RasterTiles = new(StringComparer.OrdinalIgnoreCase);

    public bool Has(string texture) => Data.ContainsKey(texture) || Raster.ContainsKey(texture);
}

/// <summary>One texture of the car being painted.</summary>
public sealed class PaintDocument
{
    public const int Tile = 128;
    public readonly string TextureName;
    public readonly Pixels Base;
    public readonly byte[] Composed;
    public readonly bool Tinted;
    public readonly Pixels? Detail;
    public readonly float Tiling;
    public bool Changed;
    public int Version; // counts changes, for the 2D view
    private readonly HashSet<int> _pending = new();
    // A painted tinted texture is saved with its colour fixed in: see Row.
    private bool _baked;
    private readonly bool _keepPattern;
    private readonly float _tintB = 1, _tintG = 1, _tintR = 1; // average paint colour of the detail texture

    public int Width => Base.Width;
    public int Height => Base.Height;
    public int Columns => (Width + Tile - 1) / Tile;
    public int Rows => (Height + Tile - 1) / Tile;

    public PaintDocument(string name, Pixels image, Pixels? detail, float tiling)
    {
        TextureName = name;
        Base = image;
        Detail = detail;
        Tinted = detail != null;
        Tiling = tiling;
        // A pattern repeated more finely than the texture can hold becomes its average colour.
        _keepPattern = detail != null && tiling * detail.Width <= image.Width * 2;
        Composed = (byte[])image.Data.Clone();
        if (detail != null)
        {
            long b = 0, g = 0, r = 0, n = detail.Width * detail.Height;
            for (var i = 0; i < n; i++) { b += detail.Data[i * 4]; g += detail.Data[i * 4 + 1]; r += detail.Data[i * 4 + 2]; }
            (_tintB, _tintG, _tintR) = (b / 255f / n, g / 255f / n, r / 255f / n);
        }
        Invalidate();
    }

    public Int32Rect TileRect(int tile)
    {
        int x = tile % Columns * Tile, y = tile / Columns * Tile;
        return new Int32Rect(x, y, Math.Min(Tile, Width - x), Math.Min(Tile, Height - y));
    }

    public void Invalidate()
    {
        for (var i = 0; i < Columns * Rows; i++) _pending.Add(i);
    }

    /// <summary>Areas the video card does not have yet.</summary>
    public List<Int32Rect> TakePending()
    {
        var areas = _pending.Count == Columns * Rows
            ? new List<Int32Rect> { new(0, 0, Width, Height) }
            : _pending.Select(TileRect).ToList();
        _pending.Clear();
        return areas;
    }

    public void Compose(Int32Rect area, IReadOnlyList<Layer> layers)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        var active = Visible(layers);
        Version++;
        if (Rebake(active)) area = new Int32Rect(0, 0, Width, Height);
        if (area.Width * area.Height > 20000) Parallel.For(area.Y, area.Y + area.Height, y => Row(y, area, active));
        else for (var y = area.Y; y < area.Y + area.Height; y++) Row(y, area, active);
        for (var y = area.Y / Tile; y <= (area.Y + area.Height - 1) / Tile; y++)
        for (var x = area.X / Tile; x <= (area.X + area.Width - 1) / Tile; x++)
            _pending.Add(y * Columns + x);
    }

    public void Compose(IReadOnlyCollection<int> tiles, IReadOnlyList<Layer> layers)
    {
        var active = Visible(layers);
        Version++;
        if (Rebake(active)) tiles = Enumerable.Range(0, Columns * Rows).ToArray();
        Parallel.ForEach(tiles, tile =>
        {
            var area = TileRect(tile);
            for (var y = area.Y; y < area.Y + area.Height; y++) Row(y, area, active);
        });
        _pending.UnionWith(tiles);
    }

    // True when the whole texture has to change between the tinted and the fixed-colour form.
    private bool Rebake((byte[] Data, float Opacity)[] active)
    {
        var baked = Tinted && active.Length > 0;
        if (baked == _baked) return false;
        _baked = baked;
        return true;
    }

    // The brush pixels of each layer, with its objects on top.
    private (byte[] Data, float Opacity)[] Visible(IReadOnlyList<Layer> layers)
    {
        var result = new List<(byte[], float)>();
        foreach (var layer in layers)
        {
            if (!layer.Visible || layer.Opacity <= 0) continue;
            if (layer.Data.TryGetValue(TextureName, out var brush)) result.Add((brush, (float)layer.Opacity));
            if (layer.Raster.TryGetValue(TextureName, out var objects)) result.Add((objects, (float)layer.Opacity));
        }
        return result.ToArray();
    }

    private void Row(int y, Int32Rect area, (byte[] Data, float Opacity)[] layers)
    {
        for (var x = area.X; x < area.X + area.Width; x++)
        {
            var at = (y * Width + x) * 4;
            float b = Base.Data[at], g = Base.Data[at + 1], r = Base.Data[at + 2], a = Base.Data[at + 3];
            // Where the game tints the texture with the paint colour, the base only holds shading.
            var shade = Tinted && a < 128 ? (0.114f * b + 0.587f * g + 0.299f * r) / 255f : 1f;
            // How much each channel is darkened by the tint at this texel: lerp(detail, 1, alpha).
            float tb = 1, tg = 1, tr = 1;
            if (Tinted)
            {
                var keep = a / 255f;
                tb = _tintB + (1 - _tintB) * keep;
                tg = _tintG + (1 - _tintG) * keep;
                tr = _tintR + (1 - _tintR) * keep;
            }
            foreach (var (data, opacity) in layers)
            {
                var cover = data[at + 3] / 255f * opacity;
                if (cover <= 0) continue;
                // Blends what is seen on the car, so soft edges never turn pale.
                b = Mix(b, data[at] * shade, ref tb, cover);
                g = Mix(g, data[at + 1] * shade, ref tg, cover);
                r = Mix(r, data[at + 2] * shade, ref tr, cover);
                a += (255 - a) * cover;
            }
            if (_baked)
            {
                // Video cards smooth colour and alpha separately. If painted and unpainted texels kept
                // different alphas, every edge would get a pale outline, here and in the game.
                // So the whole texture stores the colour as seen, fully opaque.
                // Untouched texels keep the real detail pattern when the texture is large enough to hold it.
                if (_keepPattern && a == Base.Data[at + 3])
                {
                    var d = (Wrap((int)((float)y / Height * Tiling * Detail!.Height), Detail.Height) * Detail.Width
                        + Wrap((int)((float)x / Width * Tiling * Detail.Width), Detail.Width)) * 4;
                    var keep = a / 255f;
                    tb = Detail.Data[d] / 255f * (1 - keep) + keep;
                    tg = Detail.Data[d + 1] / 255f * (1 - keep) + keep;
                    tr = Detail.Data[d + 2] / 255f * (1 - keep) + keep;
                }
                b *= tb;
                g *= tg;
                r *= tr;
                a = 255;
            }
            Composed[at] = (byte)(Math.Min(255, b) + 0.5f);
            Composed[at + 1] = (byte)(Math.Min(255, g) + 0.5f);
            Composed[at + 2] = (byte)(Math.Min(255, r) + 0.5f);
            Composed[at + 3] = (byte)(a + 0.5f);
        }
    }

    private static float Mix(float under, float paint, ref float tint, float cover)
    {
        var weight = tint * (1 - cover);
        tint = weight + cover;
        return Math.Min(255, (under * weight + paint * cover) / tint);
    }

    /// <summary>Colour as seen on the car at a texture coordinate.</summary>
    public Color Sample(Vector2 uv)
    {
        var x = Wrap((int)MathF.Floor(uv.X * Width), Width);
        var y = Wrap((int)MathF.Floor(uv.Y * Height), Height);
        var at = (y * Width + x) * 4;
        int b = Composed[at], g = Composed[at + 1], r = Composed[at + 2], a = Composed[at + 3];
        if (Detail != null)
        {
            var dx = Wrap((int)(uv.X * Tiling * Detail.Width), Detail.Width);
            var dy = Wrap((int)(uv.Y * Tiling * Detail.Height), Detail.Height);
            var d = (dy * Detail.Width + dx) * 4;
            b = b * (Detail.Data[d] * (255 - a) + 255 * a) / 65025;
            g = g * (Detail.Data[d + 1] * (255 - a) + 255 * a) / 65025;
            r = r * (Detail.Data[d + 2] * (255 - a) + 255 * a) / 65025;
        }
        return System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b);
    }

    public static int Wrap(int value, int size) => (value % size + size) % size;

    public static Int32Rect Union(Int32Rect a, Int32Rect b)
    {
        if (a.Width <= 0 || a.Height <= 0) return b;
        if (b.Width <= 0 || b.Height <= 0) return a;
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Int32Rect(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
    }
}

/// <summary>One step of a stroke: the brush swept from one point to the next.</summary>
public readonly record struct Segment(Vector3 From, Stamp Stamp)
{
    public float Reach => MathF.Sqrt(Stamp.HalfWidth * Stamp.HalfWidth + Stamp.HalfHeight * Stamp.HalfHeight);
    public Vector3 Low => Vector3.Min(From, Stamp.Center) - new Vector3(Reach);
    public Vector3 High => Vector3.Max(From, Stamp.Center) + new Vector3(Reach);

    public float DistanceTo(Vector3 point, out Vector3 offset)
    {
        var sweep = Stamp.Center - From;
        var length = sweep.LengthSquared();
        var along = length > 0 ? Math.Clamp(Vector3.Dot(point - From, sweep) / length, 0, 1) : 1;
        offset = point - (From + sweep * along);
        return offset.Length();
    }
}

/// <summary>Layers, history and painted textures of one car and skin.</summary>
public sealed class PaintSession
{
    // Only the tiles a stroke reaches are copied, so starting one is instant.
    private sealed class Touched
    {
        public required PaintDocument Document;
        public readonly Dictionary<int, (byte[] Before, byte[] Mask)> Tiles = new();
    }

    public readonly Dictionary<string, PaintDocument> Documents = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<Layer> Layers = new();
    public int Active;
    public bool Unsaved;
    private readonly List<(string Label, Action Undo, Action Redo)> _history = new();
    public int Position { get; private set; }
    public IEnumerable<string> HistoryLabels => _history.Select(h => h.Label);

    private readonly Dictionary<PaintDocument, Touched> _stroke = new();
    private Layer? _newLayer;

    public PaintSession() => Layers.Add(new Layer { Name = L.T("Camada 1", "Layer 1") });

    public Layer ActiveLayer => Layers[Active];
    public bool Painting { get; private set; }

    // ---------- painting ----------

    /// <summary>Starts a stroke. A new layer, when given, is part of the same history step.</summary>
    public void Begin(Layer? newLayer = null)
    {
        _stroke.Clear();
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
        float opacity, float hardness, bool erase)
    {
        if (!Painting || segments.Count == 0) return;
        const int tile = PaintDocument.Tile, block = 16;
        var layer = ActiveLayer;
        if (erase && !layer.Data.ContainsKey(doc.TextureName)) return;
        byte[]? target = null;
        int width = doc.Width, height = doc.Height, columns = doc.Columns;
        var bounds = segments.Select(s => (Segment: s, s.Low, s.High, s.Reach)).ToArray();
        var low = bounds.Aggregate(new Vector3(float.MaxValue), (v, s) => Vector3.Min(v, s.Low));
        var high = bounds.Aggregate(new Vector3(float.MinValue), (v, s) => Vector3.Max(v, s.High));
        var touching = new List<int>();
        var near = new List<int>();
        var dirty = new HashSet<int>();
        _stroke.TryGetValue(doc, out var touched);
        var current = -1;
        (byte[] Before, byte[] Mask) store = default;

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
                            var point = pa * wa + pb * wb + pc * wc;
                            var cover = 0f;
                            foreach (var k in near)
                            {
                                var segment = bounds[k].Segment;
                                var s = segment.Stamp;
                                segment.DistanceTo(point, out var d);
                                if (MathF.Abs(Vector3.Dot(d, s.Normal)) > s.Depth) continue;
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

                            int tx = PaintDocument.Wrap(x, width), ty = PaintDocument.Wrap(y, height);
                            var index = ty / tile * columns + tx / tile;
                            if (index != current)
                            {
                                if (touched == null) _stroke[doc] = touched = new Touched { Document = doc };
                                target ??= DataOf(layer, doc);
                                if (!touched.Tiles.TryGetValue(index, out store))
                                    touched.Tiles[index] = store = (Snapshot(target, doc, index), new byte[tile * tile]);
                                current = index;
                            }
                            var local = ty % tile * tile + tx % tile;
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

    private static byte[] DataOf(Layer layer, PaintDocument doc)
    {
        if (!layer.Data.TryGetValue(doc.TextureName, out var data))
            layer.Data[doc.TextureName] = data = new byte[doc.Width * doc.Height * 4];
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
        var added = _newLayer;
        var at = Active;
        var pieces = _stroke.Values.SelectMany(t => t.Tiles.Select(pair =>
        {
            var area = t.Document.TileRect(pair.Key);
            var now = Snapshot(layer.Data[t.Document.TextureName], t.Document, pair.Key);
            return (t.Document, Area: area, Old: Shrink(pair.Value.Before, area), New: Shrink(now, area));
        })).ToList();
        _stroke.Clear();

        if (pieces.Count == 0)
        {
            if (added != null) { Layers.Remove(added); Active = at - 1; }
            return;
        }
        foreach (var piece in pieces) piece.Document.Changed = true;

        void Apply(bool redo)
        {
            if (added != null && redo) { Layers.Insert(Math.Min(at, Layers.Count), added); Active = at; }
            foreach (var p in pieces)
            {
                Paste(layer.Data[p.Document.TextureName], p.Document.Width, p.Area, redo ? p.New : p.Old);
                p.Document.Compose(p.Area, Layers);
            }
            if (added != null && !redo)
            {
                Layers.Remove(added);
                Active = Math.Max(0, at - 1);
                foreach (var p in pieces) p.Document.Compose(p.Area, Layers);
            }
        }
        Add(label, () => Apply(false), () => Apply(true));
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

    // ---------- layers and history ----------

    public void Recompose(Layer? only = null)
    {
        foreach (var doc in Documents.Values)
            if (only == null || only.Has(doc.TextureName))
                doc.Compose(new Int32Rect(0, 0, doc.Width, doc.Height), Layers);
    }

    public void AddLayer(Layer layer, string label)
    {
        var at = Active + 1;
        void Do() { Layers.Insert(at, layer); Active = at; Recompose(layer); }
        Do();
        Add(label, () => { Layers.Remove(layer); Active = Math.Max(0, at - 1); Recompose(layer); }, Do);
    }

    public void RemoveActive(string label)
    {
        if (Layers.Count < 2) return;
        var at = Active;
        var layer = ActiveLayer;
        void Do() { Layers.Remove(layer); Active = Math.Min(at, Layers.Count - 1); Recompose(layer); }
        Do();
        Add(label, () => { Layers.Insert(at, layer); Active = at; Recompose(layer); }, Do);
    }

    public void MoveActive(int step, string label)
    {
        int from = Active, to = from + step;
        if (to < 0 || to >= Layers.Count) return;
        void Swap(int a, int b) { (Layers[a], Layers[b]) = (Layers[b], Layers[a]); Active = b; Recompose(Layers[b]); }
        Swap(from, to);
        Add(label, () => Swap(to, from), () => Swap(from, to));
    }

    // ---------- objects ----------

    /// <summary>Finds the textures and parts an object covers.</summary>
    public Func<Decal, IEnumerable<DecalTarget>>? Resolve;

    /// <summary>Draws the objects of a layer again.</summary>
    public void Refresh(Layer layer)
    {
        var dirty = new Dictionary<PaintDocument, HashSet<int>>();
        HashSet<int> Dirty(PaintDocument doc) => dirty.TryGetValue(doc, out var set) ? set : dirty[doc] = new HashSet<int>();

        foreach (var (name, tiles) in layer.RasterTiles)
        {
            if (!Documents.TryGetValue(name, out var doc) || !layer.Raster.TryGetValue(name, out var raster)) continue;
            foreach (var tile in tiles)
            {
                var r = doc.TileRect(tile);
                for (var y = r.Y; y < r.Y + r.Height; y++) Array.Clear(raster, (y * doc.Width + r.X) * 4, r.Width * 4);
                Dirty(doc).Add(tile);
            }
            tiles.Clear();
        }

        foreach (var decal in layer.Objects)
        {
            if (!decal.Visible || Resolve == null) continue;
            foreach (var target in Resolve(decal))
            {
                var doc = target.Document;
                var pixels = Rasterize(decal, target);
                if (pixels.Count == 0) continue;
                if (!layer.Raster.TryGetValue(doc.TextureName, out var raster))
                    layer.Raster[doc.TextureName] = raster = new byte[doc.Width * doc.Height * 4];
                if (!layer.RasterTiles.TryGetValue(doc.TextureName, out var used))
                    layer.RasterTiles[doc.TextureName] = used = new HashSet<int>();
                foreach (var (index, tile) in pixels)
                {
                    Composite(raster, doc, index, tile);
                    used.Add(index);
                    Dirty(doc).Add(index);
                }
            }
        }

        foreach (var name in layer.RasterTiles.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList())
        {
            layer.RasterTiles.Remove(name);
            layer.Raster.Remove(name);
        }
        foreach (var (doc, tiles) in dirty)
        {
            doc.Changed = true;
            doc.Compose(tiles, Layers);
        }
    }

    // The object alone, in tiles of straight-alpha BGRA. Where UV seams overlap, the strongest value wins.
    private static Dictionary<int, byte[]> Rasterize(Decal decal, DecalTarget target)
    {
        const int tile = PaintDocument.Tile, block = 16;
        var doc = target.Document;
        var picture = target.Picture;
        var s = decal.ToStamp();
        var reach = s.Reach;
        var low = s.Center - new Vector3(reach);
        var high = s.Center + new Vector3(reach);
        var result = new Dictionary<int, byte[]>();
        int width = doc.Width, height = doc.Height;
        var colour = new Vector3(decal.Color & 255, (decal.Color >> 8) & 255, (decal.Color >> 16) & 255); // B, G, R
        byte[] store = Array.Empty<byte>();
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
                    // Which smaller copy of the picture matches the size of one texel.
                    var lod = picture == null ? 0 : MathF.Log2(MathF.Max(1, texel / MathF.Max(1e-6f, decal.Height / picture.Height)));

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
                            if (cover <= 0) continue;

                            var alpha = cover * decal.Opacity;
                            var paint = colour;
                            if (picture != null)
                            {
                                var u = lx / (2 * s.HalfWidth) + 0.5f;
                                picture.Sample(decal.Flip ? 1 - u : u, 0.5f - ly / (2 * s.HalfHeight), lod,
                                    out var sb, out var sg, out var sr, out var sa);
                                paint = new Vector3(sb, sg, sr);
                                alpha *= sa / 255f;
                            }
                            var value = (byte)(alpha * 255 + 0.5f);
                            if (value == 0) continue;

                            int tx = PaintDocument.Wrap(x, width), ty = PaintDocument.Wrap(y, height);
                            var index = ty / tile * doc.Columns + tx / tile;
                            if (index != current)
                            {
                                if (!result.TryGetValue(index, out var found)) result[index] = found = new byte[tile * tile * 4];
                                store = found;
                                current = index;
                            }
                            var at = (ty % tile * tile + tx % tile) * 4;
                            if (value <= store[at + 3]) continue;
                            store[at] = (byte)(paint.X + 0.5f);
                            store[at + 1] = (byte)(paint.Y + 0.5f);
                            store[at + 2] = (byte)(paint.Z + 0.5f);
                            store[at + 3] = value;
                        }
                    }
                }
            }
        }
        return result;
    }

    private static void Composite(byte[] raster, PaintDocument doc, int index, byte[] tile)
    {
        var r = doc.TileRect(index);
        for (var y = 0; y < r.Height; y++)
        for (var x = 0; x < r.Width; x++)
        {
            var from = (y * PaintDocument.Tile + x) * 4;
            if (tile[from + 3] == 0) continue;
            var to = ((r.Y + y) * doc.Width + r.X + x) * 4;
            var top = tile[from + 3] / 255f;
            var under = raster[to + 3] / 255f * (1 - top);
            var result = top + under;
            for (var k = 0; k < 3; k++) raster[to + k] = (byte)((tile[from + k] * top + raster[to + k] * under) / result + 0.5f);
            raster[to + 3] = (byte)(result * 255 + 0.5f);
        }
    }

    /// <summary>Replaces the objects of a layer, as one history step.</summary>
    public void SetObjects(Layer layer, IEnumerable<Decal> next, string label)
    {
        var after = next.ToList();
        var before = layer.Objects.ToList();
        void Set(List<Decal> list)
        {
            layer.Objects.Clear();
            layer.Objects.AddRange(list);
            Refresh(layer);
        }
        Set(after);
        Add(label, () => Set(before), () => Set(after));
    }

    /// <summary>A new layer that arrives with objects in it.</summary>
    public void AddObjectLayer(Layer layer, string label)
    {
        var at = Active + 1;
        void Do() { Layers.Insert(at, layer); Active = at; Refresh(layer); }
        Do();
        Add(label, () => { Layers.Remove(layer); Active = Math.Max(0, at - 1); Recompose(layer); }, Do);
    }

    private void Add(string label, Action undo, Action redo)
    {
        _history.RemoveRange(Position, _history.Count - Position);
        _history.Add((label, undo, redo));
        if (_history.Count > 60) _history.RemoveAt(0);
        Position = _history.Count;
        Unsaved = true;
    }

    public void GoTo(int position)
    {
        position = Math.Clamp(position, 0, _history.Count);
        while (Position > position) { _history[--Position].Undo(); Unsaved = true; }
        while (Position < position) { _history[Position++].Redo(); Unsaved = true; }
        Active = Math.Clamp(Active, 0, Layers.Count - 1);
    }
}
