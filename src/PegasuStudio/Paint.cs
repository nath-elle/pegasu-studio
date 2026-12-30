using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public enum Tool { Navigate, Brush, Eraser, Picker, Rectangle, Square, Triangle, Circle, Image, Transform, ObjectEraser, Cut, Bucket, Line, Guide }

/// <summary>A brush mark or shape placed on the car surface.</summary>
public readonly record struct Stamp(Vector3 Center, Vector3 Normal, Vector3 Right, Vector3 Up,
    Tool Shape, float HalfWidth, float HalfHeight)
{
    /// <summary>Projected along the line of sight: it has to reach surfaces that run away from the viewer.</summary>
    public bool Deep { get; init; }

    /// <summary>Above zero, only an outline this wide (metres) along the edge of the shape.</summary>
    public float Line { get; init; }

    public float Depth => Deep ? Reach * 2 + 0.1f : MathF.Max(HalfWidth, HalfHeight) * 0.6f + 0.02f;

    /// <summary>Radius around the centre that holds everything the stamp can touch.</summary>
    public float Bound => Deep ? MathF.Sqrt(Reach * Reach + Depth * Depth) : Reach;

    public float Reach => MathF.Sqrt(HalfWidth * HalfWidth + HalfHeight * HalfHeight);

    public float Distance(float x, float y)
    {
        var d = Solid(x, y);
        return Line > 0 ? MathF.Max(d, -(d + Line)) : d;
    }

    private float Solid(float x, float y)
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
    public int Tint { get; init; }               // image colours: 0 own, 1 multiplied by Color, 2 Color only
    public IReadOnlyList<int>? Parts { get; init; } // only these parts of the car
    public bool Front { get; init; }             // skips what is covered by other surfaces
    public ObjectMask? Mask { get; init; }       // which parts of the object show
    public float Bend { get; init; }             // degrees the picture is curved into an arc
    public string? Text { get; init; }           // how a written text was made, to change it later
    public bool Camera { get; init; }            // projected the way the camera saw it
    public string? Pair { get; init; }           // shared by an object and its copy on the other side
    public bool Loose { get; init; }             // the pair exists but each half moves alone
    public bool Reversed { get; init; }          // the pair is a true mirror image
    public bool Follow { get; init; }            // the tilt is mirrored too, following the car
    public float Bright { get; init; }           // picture adjustments, -1..1
    public float Contrast { get; init; }
    public float Saturation { get; init; }
    public float Sharp { get; init; }            // 0..1
    public float Line { get; init; }             // shapes drawn as an outline: width as a share of the smaller side

    public Effects? Fx { get; init; }             // outline and shadow around the object
    public float[]? Curve { get; init; }          // points of a line, on the object, to bend it again

    public Look Look => new(Bend, Bright, Contrast, Saturation, Sharp);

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
        return new Stamp(Center, Normal, right, up, Shape, Width / 2, Height / 2) { Deep = Camera, Line = Line * MathF.Min(Width, Height) };
    }
}

/// <summary>Which parts of an object show, kept in the object's own space: it moves and grows with it.</summary>
public sealed class ObjectMask
{
    public readonly int Width, Height;
    public readonly byte[] Data; // 0 hidden .. 255 visible; row 0 is the bottom of the object

    public ObjectMask(int width, int height, byte[] data) => (Width, Height, Data) = (width, height, data);

    public static ObjectMask For(Decal decal, byte fill)
    {
        var long_ = MathF.Max(decal.Width, decal.Height);
        int w = Math.Max(16, (int)(1024 * decal.Width / long_)), h = Math.Max(16, (int)(1024 * decal.Height / long_));
        var data = new byte[w * h];
        Array.Fill(data, fill);
        return new ObjectMask(w, h, data);
    }

    public ObjectMask Clone() => new(Width, Height, (byte[])Data.Clone());

    public float Sample(float u, float v)
    {
        var x = Math.Clamp(u * Width - 0.5f, 0, Width - 1);
        var y = Math.Clamp(v * Height - 0.5f, 0, Height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        float tx = x - x0, ty = y - y0;
        var bottom = Data[y0 * Width + x0] * (1 - tx) + Data[y0 * Width + x1] * tx;
        var top = Data[y1 * Width + x0] * (1 - tx) + Data[y1 * Width + x1] * tx;
        return (bottom * (1 - ty) + top * ty) / 255f;
    }

    /// <summary>Whether a brush step comes near the object, on the same side of the car.</summary>
    public static bool Reaches(Decal decal, in Segment segment)
    {
        var s = decal.ToStamp();
        var radius = segment.Stamp.HalfWidth;
        return segment.DistanceTo(s.Center, out var offset) <= s.Bound + radius
            && MathF.Abs(Vector3.Dot(offset, s.Normal)) <= s.Depth + radius
            && Vector3.Dot(segment.Stamp.Normal, s.Normal) > 0;
    }

    /// <summary>Shows or hides what a brush step passes over. True when something changed.</summary>
    public bool Brush(Decal decal, in Segment segment, float hardness, float opacity, bool hide)
    {
        var s = decal.ToStamp();
        var center = s.Center;
        Vector2 Local(Vector3 p) => new(Vector3.Dot(p - center, s.Right), Vector3.Dot(p - center, s.Up));
        Vector2 a = Local(segment.From), b = Local(segment.Stamp.Center);
        var radius = segment.Stamp.HalfWidth;
        float cellX = decal.Width / Width, cellY = decal.Height / Height;
        var soft = MathF.Max((1 - hardness) * radius, MathF.Max(cellX, cellY));
        int left = Math.Max(0, (int)((MathF.Min(a.X, b.X) - radius) / cellX + Width / 2f) - 1);
        int right = Math.Min(Width - 1, (int)((MathF.Max(a.X, b.X) + radius) / cellX + Width / 2f) + 1);
        int low = Math.Max(0, (int)((MathF.Min(a.Y, b.Y) - radius) / cellY + Height / 2f) - 1);
        int high = Math.Min(Height - 1, (int)((MathF.Max(a.Y, b.Y) + radius) / cellY + Height / 2f) + 1);
        var sweep = b - a;
        var length = sweep.LengthSquared();
        var changed = false;
        for (var y = low; y <= high; y++)
        for (var x = left; x <= right; x++)
        {
            var p = new Vector2((x + 0.5f - Width / 2f) * cellX, (y + 0.5f - Height / 2f) * cellY);
            var along = length > 0 ? Math.Clamp(Vector2.Dot(p - a, sweep) / length, 0, 1) : 1;
            var cover = Math.Clamp((radius - Vector2.Distance(p, a + sweep * along)) / soft, 0, 1) * opacity;
            if (cover <= 0) continue;
            var at = y * Width + x;
            var value = (byte)((hide ? 1 - cover : cover) * 255 + 0.5f);
            if (hide ? value >= Data[at] : value <= Data[at]) continue;
            Data[at] = value;
            changed = true;
        }
        return changed;
    }
}

// The pixels of one object in one tile, and where in the object each of them comes from.
internal sealed class RasterTile
{
    public readonly byte[] Pixels = new byte[PaintDocument.Tile * PaintDocument.Tile * 4];
    public readonly ushort[] Uv = new ushort[PaintDocument.Tile * PaintDocument.Tile * 2];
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

    // Brush paint added after the objects: it stays above them, in the same layer.
    public readonly Dictionary<string, byte[]> Top = new(StringComparer.OrdinalIgnoreCase);

    public bool Has(string texture) => Data.ContainsKey(texture) || Raster.ContainsKey(texture) || Top.ContainsKey(texture);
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

    private readonly float _light = 255; // base brightness where the paint is fully lit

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
        if (Tinted)
        {
            var histogram = new int[256];
            var count = 0;
            for (var i = 0; i < image.Data.Length; i += 4)
                if (image.Data[i + 3] < 128)
                {
                    histogram[(29 * image.Data[i] + 150 * image.Data[i + 1] + 77 * image.Data[i + 2]) >> 8]++;
                    count++;
                }
            var level = 255;
            for (var above = 0; level > 128 && (above += histogram[level]) <= count / 10; level--) { }
            _light = level;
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
        var done = new List<int>();
        for (var y = area.Y / Tile; y <= (area.Y + area.Height - 1) / Tile; y++)
        for (var x = area.X / Tile; x <= (area.X + area.Width - 1) / Tile; x++)
            done.Add(y * Columns + x);
        _pending.UnionWith(done);
        Pad(done, active);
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
        Pad(tiles, active);
    }

    // True when the whole texture has to change between the tinted and the fixed-colour form.
    private bool Rebake(Stack[] active)
    {
        var baked = Tinted && active.Length > 0;
        if (baked == _baked) return false;
        _baked = baked;
        return true;
    }

    // What one layer holds for this texture, from bottom to top.
    private readonly record struct Stack(byte[]? Paint, byte[]? Objects, byte[]? Top, float Opacity);

    private Stack[] Visible(IReadOnlyList<Layer> layers)
    {
        var result = new List<Stack>();
        foreach (var layer in layers)
        {
            if (!layer.Visible || layer.Opacity <= 0 || !layer.Has(TextureName)) continue;
            result.Add(new Stack(layer.Data.GetValueOrDefault(TextureName), layer.Raster.GetValueOrDefault(TextureName),
                layer.Top.GetValueOrDefault(TextureName), (float)layer.Opacity));
        }
        return result.ToArray();
    }

    private static void Add(byte[]? source, int at, ref float b, ref float g, ref float r, ref float a)
    {
        if (source == null || source[at + 3] == 0) return;
        var top = source[at + 3] / 255f;
        var under = a * (1 - top);
        var sum = top + under;
        b = (source[at] * top + b * under) / sum;
        g = (source[at + 1] * top + g * under) / sum;
        r = (source[at + 2] * top + r * under) / sum;
        a = sum;
    }

    // Texels no surface uses, next to the used ones. Seen from far away the card blends them in, so
    // they take the paint of their neighbour: otherwise small painted parts fade back to the old colour.
    // Only one bit per texel is kept: the nearest used texel is found again for the few tiles that change.
    private const int Gutter = 32;
    private ulong[]? _used;
    private bool[] _free = Array.Empty<bool>(), _nearUsed = Array.Empty<bool>(), _padded = Array.Empty<bool>();

    private bool IsUsed(int at) => (_used![at >> 6] & (1UL << (at & 63))) != 0;

    public void SetCoverage(IEnumerable<(Vector2 A, Vector2 B, Vector2 C)> triangles)
    {
        int width = Width, height = Height;
        var used = new ulong[(width * height + 63) / 64];
        foreach (var (uva, uvb, uvc) in triangles)
        {
            var size = new Vector2(width, height);
            Vector2 a = uva * size, b = uvb * size, c = uvc * size;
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
                var at = Wrap(y, height) * width + Wrap(x, width);
                used[at >> 6] |= 1UL << (at & 63);
            }
        }
        _used = used;
        int tiles = Columns * Rows;
        var any = new bool[tiles];
        _free = new bool[tiles];
        _nearUsed = new bool[tiles];
        _padded = new bool[tiles];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var tile = y / Tile * Columns + x / Tile;
            if (IsUsed(y * width + x)) any[tile] = true;
            else _free[tile] = true;
        }
        for (var tile = 0; tile < tiles; tile++)
            foreach (var other in Around(tile))
                if (any[other]) _nearUsed[tile] = true;
    }

    private IEnumerable<int> Around(int tile)
    {
        int cx = tile % Columns, cy = tile / Columns;
        for (var y = Math.Max(0, cy - 1); y <= Math.Min(Rows - 1, cy + 1); y++)
        for (var x = Math.Max(0, cx - 1); x <= Math.Min(Columns - 1, cx + 1); x++)
            yield return y * Columns + x;
    }

    private void Pad(IEnumerable<int> tiles, Stack[] layers)
    {
        if (_used == null) return;
        var wanted = new HashSet<int>();
        foreach (var tile in tiles)
            foreach (var other in Around(tile))
                if (_free[other] && _nearUsed[other]) wanted.Add(other);
        if (wanted.Count == 0) return;
        var list = wanted.ToArray();
        var changed = new bool[list.Length];
        Parallel.For(0, list.Length, i => changed[i] = PadTile(list[i], layers));
        for (var i = 0; i < list.Length; i++)
            if (changed[i]) _pending.Add(list[i]);
    }

    private bool PadTile(int tile, Stack[] layers)
    {
        var rect = TileRect(tile);
        int left = Math.Max(0, rect.X - Gutter), top = Math.Max(0, rect.Y - Gutter);
        int w = Math.Min(Width, rect.X + rect.Width + Gutter) - left, h = Math.Min(Height, rect.Y + rect.Height + Gutter) - top;
        bool Painted(int at)
        {
            var k = at * 4 + 3;
            foreach (var l in layers)
                if ((l.Paint != null && l.Paint[k] > 0) || (l.Objects != null && l.Objects[k] > 0) || (l.Top != null && l.Top[k] > 0))
                    return true;
            return false;
        }

        var pool = System.Buffers.ArrayPool<int>.Shared;
        int[] from = pool.Rent(w * h), queue = pool.Rent(w * h);
        try
        {
            var count = 0;
            var paint = false;
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var at = (top + y) * Width + left + x;
                var local = y * w + x;
                if (!IsUsed(at)) { from[local] = -1; continue; }
                from[local] = at;
                queue[count++] = local;
                if (!paint && Painted(at)) paint = true;
            }
            if (!paint && !_padded[tile]) return false;

            var start = 0;
            for (var ring = 0; ring < Gutter && start < count; ring++)
                for (var end = count; start < end; start++)
                {
                    int local = queue[start], x = local % w, y = local / w;
                    void Grow(int to)
                    {
                        if (from[to] >= 0) return;
                        from[to] = from[local];
                        queue[count++] = to;
                    }
                    if (x > 0) Grow(local - 1);
                    if (x < w - 1) Grow(local + 1);
                    if (y > 0) Grow(local - w);
                    if (y < h - 1) Grow(local + w);
                }

            var padded = false;
            for (var y = rect.Y; y < rect.Y + rect.Height; y++)
            for (var x = rect.X; x < rect.X + rect.Width; x++)
            {
                var at = y * Width + x;
                if (IsUsed(at)) continue;
                var source = from[(y - top) * w + x - left];
                if (source < 0) continue;
                if (Painted(source)) { Buffer.BlockCopy(Composed, source * 4, Composed, at * 4, 4); padded = true; }
                else Row(y, new Int32Rect(x, y, 1, 1), layers);
            }
            var changed = padded || _padded[tile];
            _padded[tile] = padded;
            return changed;
        }
        finally
        {
            pool.Return(from);
            pool.Return(queue);
        }
    }

    /// <summary>A colour multiplied by what the texture shows at a texel, so shading and seams stay.</summary>
    internal Color Tinting(int at, Color color, float white = 255)
    {
        var k = at * 4;
        float b = Base.Data[k], g = Base.Data[k + 1], r = Base.Data[k + 2];
        if (Tinted && Base.Data[k + 3] < 128)
        {
            // The game shades this texel itself.
            (b, g, r) = (_tintB * 255, _tintG * 255, _tintR * 255);
            if (white != 255) (b, g, r) = (255, 255, 255);
        }
        else if (white != 255) b = g = r = MathF.Min(255, (0.114f * b + 0.587f * g + 0.299f * r) * 255 / white);
        return System.Windows.Media.Color.FromRgb((byte)(color.R * r / 255), (byte)(color.G * g / 255), (byte)(color.B * b / 255));
    }

    /// <summary>The brightness of the light areas of the texture, taken as its white.</summary>
    internal float White()
    {
        var histogram = new int[256];
        for (var i = 0; i < Base.Data.Length; i += 4)
            histogram[(29 * Base.Data[i] + 150 * Base.Data[i + 1] + 77 * Base.Data[i + 2]) >> 8]++;
        var level = 255;
        for (var above = 0; level > 32 && (above += histogram[level]) <= Width * Height / 10; level--) { }
        return Math.Min(254, level);
    }

    private void Row(int y, Int32Rect area, Stack[] layers)
    {
        for (var x = area.X; x < area.X + area.Width; x++)
        {
            var at = (y * Width + x) * 4;
            float b = Base.Data[at], g = Base.Data[at + 1], r = Base.Data[at + 2], a = Base.Data[at + 3];
            // Where the game tints the texture with the paint colour, the base only holds shading.
            var shade = Tinted && a < 128 ? MathF.Min(1, (0.114f * b + 0.587f * g + 0.299f * r) / _light) : 1f;
            // How much each channel is darkened by the tint at this texel: lerp(detail, 1, alpha).
            float tb = 1, tg = 1, tr = 1;
            if (Tinted)
            {
                var keep = a / 255f;
                tb = _tintB + (1 - _tintB) * keep;
                tg = _tintG + (1 - _tintG) * keep;
                tr = _tintR + (1 - _tintR) * keep;
            }
            foreach (var layer in layers)
            {
                float pb = 0, pg = 0, pr = 0, pa = 0;
                Add(layer.Paint, at, ref pb, ref pg, ref pr, ref pa);
                Add(layer.Objects, at, ref pb, ref pg, ref pr, ref pa);
                Add(layer.Top, at, ref pb, ref pg, ref pr, ref pa);
                var cover = pa * layer.Opacity;
                if (cover <= 0) continue;
                // Blends what is seen on the car, so soft edges never turn pale.
                b = Mix(b, pb * shade, ref tb, cover);
                g = Mix(g, pg * shade, ref tg, cover);
                r = Mix(r, pr * shade, ref tr, cover);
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
        public required byte[] Buffer;
        public readonly Dictionary<int, (byte[] Before, byte[] Mask)> Tiles = new();
    }

    public readonly Dictionary<string, PaintDocument> Documents = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<Layer> Layers = new();
    public int Active;
    public bool Unsaved;
    private readonly List<Step> _history = new();
    public int Position { get; private set; }
    public IReadOnlyList<Step> History => _history;
    public IEnumerable<string> HistoryLabels => _history.Select(h => h.Label);

    /// <summary>Puts back a history that was saved with the project.</summary>
    public void Restore(IEnumerable<Step> steps, int position)
    {
        _history.Clear();
        _history.AddRange(steps);
        Position = Math.Clamp(position, 0, _history.Count);
    }

    private readonly Dictionary<(PaintDocument, bool), Touched> _stroke = new();
    private Layer? _newLayer;

    public PaintSession() => Layers.Add(new Layer { Name = L.T("Camada 1", "Layer 1") });

    public Layer ActiveLayer => Layers[Active];
    public bool Painting { get; private set; }

    /// <summary>Every surface of the car, to know what is covered.</summary>
    public Func<IReadOnlyList<GpuMesh>>? Occluders;

    /// <summary>The brush leaves covered surfaces alone.</summary>
    public bool FrontOnly;

    // Building one is costly, so a shield covers a generous area and serves the steps that follow.
    private readonly List<(Shield Shield, Vector3 Center, Vector3 Normal, float Half, float Depth)> _shields = new();

    internal Shield ShieldOf(in Segment segment)
    {
        var s = segment.Stamp;
        var middle = (segment.From + s.Center) / 2;
        var half = MathF.Max(s.HalfWidth, s.HalfHeight) + Vector3.Distance(segment.From, s.Center) / 2;
        for (var i = _shields.Count - 1; i >= 0; i--)
        {
            var k = _shields[i];
            if (Vector3.Dot(k.Normal, s.Normal) < 0.98f) continue;
            var away = middle - k.Center;
            var off = Vector3.Dot(away, k.Normal);
            if ((away - k.Normal * off).Length() + half <= k.Half && MathF.Abs(off) + s.Depth <= k.Depth) return k.Shield;
        }
        float wide = MathF.Max(half * 2, 0.3f), deep = s.Depth + 0.15f;
        var shield = Shield.Build(Occluders?.Invoke() ?? Array.Empty<GpuMesh>(), middle, s.Normal, s.Right, s.Up, wide, deep);
        if (_shields.Count >= 24) _shields.RemoveAt(0);
        _shields.Add((shield, middle, s.Normal, wide, deep));
        return shield;
    }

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

    // ---------- resolution ----------

    /// <summary>
    /// Prepares the painted textures again at another size. Images and shapes are drawn again from the
    /// originals, so they gain all the new detail. Brush paint is resized. The undo history starts over.
    /// </summary>
    public void Resize(Func<PaintDocument, PaintDocument?> make)
    {
        foreach (var name in Documents.Keys.ToList())
        {
            var old = Documents[name];
            var doc = make(old);
            if (doc == null || (doc.Width == old.Width && doc.Height == old.Height)) continue;
            doc.Changed = old.Changed;
            Documents[name] = doc;
            foreach (var layer in Layers)
            foreach (var buffers in new[] { layer.Data, layer.Top })
                if (buffers.TryGetValue(name, out var data))
                    buffers[name] = new Pixels(old.Width, old.Height, data).ResizePaint(doc.Width, doc.Height).Data;
        }
        foreach (var layer in Layers) { layer.Raster.Clear(); layer.RasterTiles.Clear(); }
        _cache?.Clear();
        _history.Clear();
        Position = 0;
        foreach (var layer in Layers) Refresh(layer);
        Recompose();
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
        var step = new InsertStep(label, layer, Active + 1);
        step.Redo(this);
        Add(step);
    }

    public void RemoveActive(string label)
    {
        if (Layers.Count < 2) return;
        var step = new RemoveStep(label, ActiveLayer, Active);
        step.Redo(this);
        Add(step);
    }

    public void MoveActive(int by, string label)
    {
        int from = Active, to = from + by;
        if (to < 0 || to >= Layers.Count) return;
        var step = new MoveStep(label, from, to);
        step.Redo(this);
        Add(step);
    }

    internal void Insert(Layer layer, int at)
    {
        Layers.Insert(Math.Min(at, Layers.Count), layer);
        Active = Math.Min(at, Layers.Count - 1);
        Refresh(layer); // after opening a project its objects are not drawn yet
        Recompose(layer);
    }

    internal void Take(Layer layer, int active)
    {
        Layers.Remove(layer);
        Active = Math.Clamp(active, 0, Layers.Count - 1);
        Recompose(layer);
    }

    internal void Swap(int from, int to)
    {
        (Layers[from], Layers[to]) = (Layers[to], Layers[from]);
        Active = to;
        Recompose(Layers[to]);
    }

    internal void SetList(Layer layer, List<Decal> list)
    {
        layer.Objects.Clear();
        layer.Objects.AddRange(list);
        Refresh(layer);
    }

    // ---------- objects ----------

    /// <summary>Finds the textures and parts an object covers.</summary>
    public Func<Decal, IEnumerable<DecalTarget>>? Resolve;

    /// <summary>Object being cut: what is not kept yet shows faintly.</summary>
    public (Layer Layer, int Index)? Ghost;

    // While a mask is being painted, the objects are not computed again for every step.
    private Dictionary<Decal, List<(PaintDocument, Dictionary<int, RasterTile>)>>? _cache;
    public bool Caching { set => _cache = value ? _cache ?? new() : null; }

    private List<(PaintDocument, Dictionary<int, RasterTile>)> TilesOf(Decal decal)
    {
        var key = decal with { Mask = null };
        if (_cache != null && _cache.TryGetValue(key, out var known)) return known;
        var result = new List<(PaintDocument, Dictionary<int, RasterTile>)>();
        Shield? shield = null;
        if (decal.Front && Occluders != null)
        {
            var s = decal.ToStamp();
            shield = Shield.Build(Occluders(), s.Center, s.Normal, s.Right, s.Up, s.Reach, s.Depth);
        }
        if (Resolve != null)
            foreach (var target in Resolve(decal))
            {
                var tiles = Rasterize(decal, target, shield);
                if (tiles.Count > 0) result.Add((target.Document, tiles));
            }
        if (_cache != null) _cache[key] = result;
        return result;
    }

    /// <summary>Whether a new object would land on brush paint that sits above the other objects.</summary>
    public bool CoversTopPaint(Layer layer, Decal decal)
    {
        if (layer.Top.Count == 0) return false;
        foreach (var (doc, tiles) in TilesOf(decal))
        {
            if (!layer.Top.TryGetValue(doc.TextureName, out var top)) continue;
            foreach (var (index, tile) in tiles)
            {
                var r = doc.TileRect(index);
                for (var y = 0; y < r.Height; y++)
                for (var x = 0; x < r.Width; x++)
                    if (tile.Pixels[(y * PaintDocument.Tile + x) * 4 + 3] > 0 && top[((r.Y + y) * doc.Width + r.X + x) * 4 + 3] > 0)
                        return true;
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

        for (var i = 0; i < layer.Objects.Count; i++)
        {
            var decal = layer.Objects[i];
            if (!decal.Visible || (Lifted is { } up && up.Layer == layer && up.Index == i)) continue;
            var ghost = Ghost is { } g && g.Layer == layer && g.Index == i ? 0.3f : 0;
            foreach (var (doc, tiles) in TilesOf(decal))
            {
                if (!layer.Raster.TryGetValue(doc.TextureName, out var raster))
                    layer.Raster[doc.TextureName] = raster = new byte[doc.Width * doc.Height * 4];
                if (!layer.RasterTiles.TryGetValue(doc.TextureName, out var used))
                    layer.RasterTiles[doc.TextureName] = used = new HashSet<int>();
                foreach (var (index, tile) in tiles)
                {
                    Composite(raster, doc, index, tile, decal.Mask, ghost);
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
            var to = ((r.Y + y) * doc.Width + r.X + x) * 4;
            var under = raster[to + 3] / 255f * (1 - top);
            var result = top + under;
            for (var k = 0; k < 3; k++) raster[to + k] = (byte)((pixels[from + k] * top + raster[to + k] * under) / result + 0.5f);
            raster[to + 3] = (byte)(result * 255 + 0.5f);
        }
    }

    /// <summary>Replaces the objects of a layer, as one history step.</summary>
    public void SetObjects(Layer layer, IEnumerable<Decal> next, string label)
    {
        var change = new ObjectChange(layer, layer.Objects.ToList(), next.ToList());
        SetList(layer, change.After);
        Add(new ObjectsStep(label, new List<ObjectChange> { change }));
    }

    /// <summary>A new layer that arrives with objects in it.</summary>
    public void AddObjectLayer(Layer layer, string label) => AddLayer(layer, label);

    private static long Weight(Step step) => step is PaintStep paint ? paint.Pieces.Sum(p => p.Bytes) : 0;

    private void Add(Step step)
    {
        _history.RemoveRange(Position, _history.Count - Position);
        _history.Add(step);
        // Undo must not eat the memory: many steps, or fewer when they are huge.
        while (_history.Count > 1 && (_history.Count > 60 || _history.Sum(Weight) > 256L << 20)) _history.RemoveAt(0);
        Position = _history.Count;
        Unsaved = true;
    }

    public void GoTo(int position)
    {
        position = Math.Clamp(position, 0, _history.Count);
        while (Position > position) { _history[--Position].Undo(this); Unsaved = true; }
        while (Position < position) { _history[Position++].Redo(this); Unsaved = true; }
        Active = Math.Clamp(Active, 0, Layers.Count - 1);
    }
}
