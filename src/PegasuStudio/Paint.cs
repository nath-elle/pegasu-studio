using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public enum Tool { Navigate, Brush, Eraser, Picker, Rectangle, Square, Triangle, Circle }

/// <summary>A brush mark or shape placed on the car surface.</summary>
public readonly record struct Stamp(Vector3 Center, Vector3 Normal, Vector3 Right, Vector3 Up,
    Tool Shape, float HalfWidth, float HalfHeight)
{
    public float Depth => MathF.Max(HalfWidth, HalfHeight) * 0.6f + 0.02f;

    public float Distance(float x, float y)
    {
        float hw = HalfWidth, hh = HalfHeight;
        switch (Shape)
        {
            case Tool.Rectangle:
            case Tool.Square:
                return MathF.Max(MathF.Abs(x) - hw, MathF.Abs(y) - hh);
            case Tool.Triangle:
                var length = MathF.Sqrt(4 * hh * hh + hw * hw);
                return MathF.Max((2 * hh * MathF.Abs(x) + hw * y - hw * hh) / length, -y - hh);
            default:
                return (MathF.Sqrt(x * x / (hw * hw) + y * y / (hh * hh)) - 1) * MathF.Min(hw, hh);
        }
    }
}

/// <summary>One layer covers the whole car: it holds pixels for each texture it touched.</summary>
public sealed class Layer
{
    public string Name = "";
    public bool Visible = true;
    public double Opacity = 1;
    public Tool Icon = Tool.Brush;
    public uint Color = 0xFF808080;
    public readonly Dictionary<string, byte[]> Data = new(StringComparer.OrdinalIgnoreCase); // straight-alpha BGRA
}

/// <summary>One texture of the car being painted.</summary>
public sealed class PaintDocument
{
    public readonly string TextureName;
    public readonly Pixels Base;
    public readonly byte[] Composed;
    public readonly bool Tinted;
    public readonly Pixels? Detail;
    public readonly float Tiling;
    public bool Changed;
    private Int32Rect _pending;

    public int Width => Base.Width;
    public int Height => Base.Height;

    public PaintDocument(string name, Pixels image, Pixels? detail, float tiling)
    {
        TextureName = name;
        Base = image;
        Detail = detail;
        Tinted = detail != null;
        Tiling = tiling;
        Composed = (byte[])image.Data.Clone();
        Invalidate();
    }

    public void Invalidate() => _pending = new Int32Rect(0, 0, Width, Height);

    public Int32Rect TakePending()
    {
        var area = _pending;
        _pending = default;
        return area;
    }

    public void Compose(Int32Rect area, IReadOnlyList<Layer> layers)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        var active = layers.Where(l => l.Visible && l.Opacity > 0 && l.Data.ContainsKey(TextureName))
            .Select(l => (Data: l.Data[TextureName], Opacity: (float)l.Opacity)).ToArray();

        void Row(int y)
        {
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var at = (y * Width + x) * 4;
                float b = Base.Data[at], g = Base.Data[at + 1], r = Base.Data[at + 2], a = Base.Data[at + 3];
                // Where the game tints the texture with the paint colour, the base only holds shading.
                var shade = Tinted && a < 128 ? (0.114f * b + 0.587f * g + 0.299f * r) / 255f : 1f;
                foreach (var (data, opacity) in active)
                {
                    var cover = data[at + 3] / 255f * opacity;
                    if (cover <= 0) continue;
                    b += (data[at] * shade - b) * cover;
                    g += (data[at + 1] * shade - g) * cover;
                    r += (data[at + 2] * shade - r) * cover;
                    a += (255 - a) * cover;
                }
                Composed[at] = (byte)(b + 0.5f);
                Composed[at + 1] = (byte)(g + 0.5f);
                Composed[at + 2] = (byte)(r + 0.5f);
                Composed[at + 3] = (byte)(a + 0.5f);
            }
        }

        if (area.Width * area.Height > 20000) Parallel.For(area.Y, area.Y + area.Height, Row);
        else for (var y = area.Y; y < area.Y + area.Height; y++) Row(y);
        _pending = Union(_pending, area);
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

/// <summary>Layers, history and painted textures of one car and skin.</summary>
public sealed class PaintSession
{
    private sealed class Touched
    {
        public required PaintDocument Document;
        public required byte[] Before, Mask;
        public Int32Rect Area;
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

    /// <summary>Sweeps the stamp from one place to the next over the triangles of one texture.</summary>
    public void Paint(PaintDocument doc, IEnumerable<GpuMesh> meshes, in Stamp s, Vector3 from, Color color,
        float opacity, float hardness, bool erase)
    {
        if (!Painting) return;
        var to = s.Center;
        var sweep = to - from;
        var lengthSquared = sweep.LengthSquared();
        var reach = MathF.Sqrt(s.HalfWidth * s.HalfWidth + s.HalfHeight * s.HalfHeight);
        var depth = s.Depth;
        var soft = (1 - hardness) * MathF.Min(s.HalfWidth, s.HalfHeight);
        var low = Vector3.Min(from, to) - new Vector3(reach);
        var high = Vector3.Max(from, to) + new Vector3(reach);
        Touched? touched = _stroke.GetValueOrDefault(doc);
        int width = doc.Width, height = doc.Height;
        int x0 = width, y0 = height, x1 = -1, y1 = -1;
        var layer = ActiveLayer;
        if (erase && !layer.Data.ContainsKey(doc.TextureName)) return;
        byte[]? target = null;

        foreach (var gpu in meshes)
        {
            if (gpu.Max.X < low.X || gpu.Min.X > high.X || gpu.Max.Y < low.Y || gpu.Min.Y > high.Y
                || gpu.Max.Z < low.Z || gpu.Min.Z > high.Z) continue;
            var mesh = gpu.Mesh;
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                int ia = mesh.Indices[i], ib = mesh.Indices[i + 1], ic = mesh.Indices[i + 2];
                Vector3 pa = mesh.Positions[ia], pb = mesh.Positions[ib], pc = mesh.Positions[ic];
                if (MathF.Max(pa.X, MathF.Max(pb.X, pc.X)) < low.X || MathF.Min(pa.X, MathF.Min(pb.X, pc.X)) > high.X ||
                    MathF.Max(pa.Y, MathF.Max(pb.Y, pc.Y)) < low.Y || MathF.Min(pa.Y, MathF.Min(pb.Y, pc.Y)) > high.Y ||
                    MathF.Max(pa.Z, MathF.Max(pb.Z, pc.Z)) < low.Z || MathF.Min(pa.Z, MathF.Min(pb.Z, pc.Z)) > high.Z) continue;
                var normal = mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic];
                if (Vector3.Dot(Vector3.Normalize(normal), s.Normal) < 0.15f) continue;

                var size = new Vector2(width, height);
                Vector2 a = mesh.Uvs[ia] * size, b = mesh.Uvs[ib] * size, c = mesh.Uvs[ic] * size;
                var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (MathF.Abs(area) < 1e-6f) continue;
                var texel = MathF.Max(MathF.Sqrt(Vector3.Cross(pb - pa, pc - pa).Length() / MathF.Abs(area)), 1e-6f);

                int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1;
                int right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1;
                int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1;
                int bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1;
                if (right - left > width * 2 || bottom - top > height * 2) continue;

                // One texel of tolerance so that no gaps appear along UV seams.
                var ea = -Vector2.Distance(b, c) / MathF.Abs(area);
                var eb = -Vector2.Distance(c, a) / MathF.Abs(area);
                var ec = -Vector2.Distance(a, b) / MathF.Abs(area);

                for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                    var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                    var wc = 1 - wa - wb;
                    if (wa < ea || wb < eb || wc < ec) continue;
                    var point = pa * wa + pb * wb + pc * wc;
                    var along = lengthSquared > 0 ? Math.Clamp(Vector3.Dot(point - from, sweep) / lengthSquared, 0, 1) : 1;
                    var d = point - (from + sweep * along);
                    if (MathF.Abs(Vector3.Dot(d, s.Normal)) > depth) continue;
                    var distance = s.Distance(Vector3.Dot(d, s.Right), Vector3.Dot(d, s.Up));
                    var cover = MathF.Min(0.5f - distance / texel, 1);
                    if (soft > 0) cover = MathF.Min(cover, -distance / soft);
                    if (cover <= 0) continue;
                    var value = (byte)(cover * opacity * 255 + 0.5f);
                    if (value == 0) continue;

                    int tx = PaintDocument.Wrap(x, width), ty = PaintDocument.Wrap(y, height), n = ty * width + tx;
                    if (touched == null) touched = Touch(doc, layer);
                    if (value <= touched.Mask[n]) continue;
                    target ??= layer.Data[doc.TextureName];
                    touched.Mask[n] = value;
                    Over(target, touched.Before, n * 4, color, value / 255f, erase);
                    if (tx < x0) x0 = tx;
                    if (tx > x1) x1 = tx;
                    if (ty < y0) y0 = ty;
                    if (ty > y1) y1 = ty;
                }
            }
        }

        if (x1 < x0 || touched == null) return;
        var dirty = new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        touched.Area = PaintDocument.Union(touched.Area, dirty);
        doc.Compose(dirty, Layers);
    }

    private Touched Touch(PaintDocument doc, Layer layer)
    {
        if (!layer.Data.TryGetValue(doc.TextureName, out var data))
            layer.Data[doc.TextureName] = data = new byte[doc.Width * doc.Height * 4];
        return _stroke[doc] = new Touched { Document = doc, Before = (byte[])data.Clone(), Mask = new byte[doc.Width * doc.Height] };
    }

    private static void Over(byte[] target, byte[] under, int at, Color color, float alpha, bool erase)
    {
        var a = under[at + 3] / 255f;
        if (erase)
        {
            target[at + 3] = (byte)(a * (1 - alpha) * 255 + 0.5f);
            return;
        }
        var result = alpha + a * (1 - alpha);
        float Mix(byte top, byte bottom) => (top * alpha + bottom * a * (1 - alpha)) / result;
        target[at] = (byte)Mix(color.B, under[at]);
        target[at + 1] = (byte)Mix(color.G, under[at + 1]);
        target[at + 2] = (byte)Mix(color.R, under[at + 2]);
        target[at + 3] = (byte)(result * 255 + 0.5f);
    }

    public void End(string label)
    {
        if (!Painting) return;
        Painting = false;
        var layer = ActiveLayer;
        var added = _newLayer;
        var at = Active;
        var pieces = _stroke.Values.Where(t => t.Area.Width > 0).Select(t =>
        {
            var data = layer.Data[t.Document.TextureName];
            return (t.Document, t.Area, Old: Copy(t.Before, t.Document.Width, t.Area), New: Copy(data, t.Document.Width, t.Area));
        }).ToList();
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

    private static byte[] Copy(byte[] source, int width, Int32Rect r)
    {
        var result = new byte[r.Width * r.Height * 4];
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(source, ((r.Y + y) * width + r.X) * 4, result, y * r.Width * 4, r.Width * 4);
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
            if (only == null || only.Data.ContainsKey(doc.TextureName))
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
