using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

public enum Tool { Navigate, Brush, Rectangle, Square, Triangle, Circle, Picker }

public sealed class Layer
{
    public string Name = "";
    public bool Visible = true;
    public double Opacity = 1;
    public byte[] Data = Array.Empty<byte>(); // straight-alpha BGRA
}

/// <summary>A shape placed on the car surface.</summary>
public readonly record struct Stamp(Vector3 Center, Vector3 Normal, Vector3 Right, Vector3 Up,
    Tool Shape, float HalfWidth, float HalfHeight)
{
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
                var side = (2 * hh * MathF.Abs(x) + hw * y - hw * hh) / length;
                return MathF.Max(side, -y - hh);
            default:
                return (MathF.Sqrt(x * x / (hw * hw) + y * y / (hh * hh)) - 1) * MathF.Min(hw, hh);
        }
    }
}

/// <summary>Layers painted over one texture of the car.</summary>
public sealed class PaintDocument
{
    public readonly string TextureName;
    public readonly Pixels Base;
    public readonly List<Layer> Layers = new();
    public readonly WriteableBitmap Display;
    public int Active;
    public bool Dirty, Unsaved;

    private readonly Pixels? _detail;
    private readonly float _tiling;
    private readonly List<(string Label, Action Undo, Action Redo)> _history = new();
    public int Position { get; private set; }
    public IEnumerable<string> HistoryLabels { get { foreach (var h in _history) yield return h.Label; } }

    // Reused between strokes: the shape preview starts one on every mouse move.
    private byte[] _before = Array.Empty<byte>(), _mask = Array.Empty<byte>();
    private bool _inStroke;
    private Int32Rect _stroke;

    public int Width => Base.Width;
    public int Height => Base.Height;

    public PaintDocument(string name, Pixels image, Pixels? detail, float tiling)
    {
        TextureName = name;
        Base = image;
        _detail = detail;
        _tiling = tiling;
        Display = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgr32, null);
        Layers.Add(NewLayer(L.T("Camada 1", "Layer 1")));
        Refresh();
    }

    public Layer NewLayer(string name) => new() { Name = name, Data = new byte[Width * Height * 4] };

    // ---------- composing ----------

    /// <summary>One texel of the final texture, as it will be saved.</summary>
    private void Compose(int i, byte[] output)
    {
        var at = i * 4;
        float b = Base.Data[at], g = Base.Data[at + 1], r = Base.Data[at + 2], a = Base.Data[at + 3];
        // Where the game tints the texture with the paint colour, the base only holds shading.
        var shade = _detail != null && a < 128 ? (0.114f * b + 0.587f * g + 0.299f * r) / 255f : 1f;
        foreach (var layer in Layers)
        {
            if (!layer.Visible) continue;
            var cover = layer.Data[at + 3] / 255f * (float)layer.Opacity;
            if (cover <= 0) continue;
            b += (layer.Data[at] * shade - b) * cover;
            g += (layer.Data[at + 1] * shade - g) * cover;
            r += (layer.Data[at + 2] * shade - r) * cover;
            a += (255 - a) * cover;
        }
        output[0] = (byte)(b + 0.5f);
        output[1] = (byte)(g + 0.5f);
        output[2] = (byte)(r + 0.5f);
        output[3] = (byte)(a + 0.5f);
    }

    public Pixels Flatten()
    {
        var data = new byte[Width * Height * 4];
        var texel = new byte[4];
        for (var i = 0; i < Width * Height; i++)
        {
            Compose(i, texel);
            Buffer.BlockCopy(texel, 0, data, i * 4, 4);
        }
        return new Pixels(Width, Height, data);
    }

    public Color Sample(Vector2 uv)
    {
        var x = Wrap((int)MathF.Floor(uv.X * Width), Width);
        var y = Wrap((int)MathF.Floor(uv.Y * Height), Height);
        var t = new byte[4];
        Compose(y * Width + x, t);
        Tint(x, y, t);
        return Color.FromRgb(t[2], t[1], t[0]);
    }

    private void Tint(int x, int y, byte[] t)
    {
        if (_detail == null) return;
        var dx = (int)((double)x / Width * _tiling * _detail.Width) % _detail.Width;
        var dy = (int)((double)y / Height * _tiling * _detail.Height) % _detail.Height;
        var at = (dy * _detail.Width + dx) * 4;
        for (var k = 0; k < 3; k++)
            t[k] = (byte)(t[k] * (_detail.Data[at + k] * (255 - t[3]) + 255 * t[3]) / 65025);
    }

    public void Refresh() => Refresh(new Int32Rect(0, 0, Width, Height));

    public void Refresh(Int32Rect area)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        var data = new byte[area.Width * area.Height * 4];
        var t = new byte[4];
        for (var y = 0; y < area.Height; y++)
        for (var x = 0; x < area.Width; x++)
        {
            int tx = area.X + x, ty = area.Y + y;
            Compose(ty * Width + tx, t);
            Tint(tx, ty, t);
            Buffer.BlockCopy(t, 0, data, (y * area.Width + x) * 4, 4);
        }
        Display.WritePixels(area, data, area.Width * 4, 0);
    }

    // ---------- painting ----------

    public void BeginStroke()
    {
        if (_before.Length == 0) (_before, _mask) = (new byte[Width * Height * 4], new byte[Width * Height]);
        Buffer.BlockCopy(Layers[Active].Data, 0, _before, 0, _before.Length);
        Array.Clear(_mask);
        _inStroke = true;
        _stroke = default;
    }

    /// <summary>Projects the stamp onto every triangle that uses this texture.</summary>
    public void Paint(IEnumerable<Kn5Mesh> meshes, in Stamp s, Color color)
    {
        if (!_inStroke) return;
        var reach = MathF.Sqrt(s.HalfWidth * s.HalfWidth + s.HalfHeight * s.HalfHeight);
        var depth = MathF.Max(s.HalfWidth, s.HalfHeight) * 0.6f + 0.02f;
        int x0 = Width, y0 = Height, x1 = -1, y1 = -1;

        foreach (var mesh in meshes)
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                int ia = mesh.Indices[i], ib = mesh.Indices[i + 1], ic = mesh.Indices[i + 2];
                Vector3 pa = mesh.Positions[ia], pb = mesh.Positions[ib], pc = mesh.Positions[ic];
                var middle = (pa + pb + pc) / 3;
                var radius = MathF.Sqrt(MathF.Max(Vector3.DistanceSquared(middle, pa),
                    MathF.Max(Vector3.DistanceSquared(middle, pb), Vector3.DistanceSquared(middle, pc))));
                if (Vector3.Distance(middle, s.Center) > reach + radius) continue;
                var normal = mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic];
                if (Vector3.Dot(Vector3.Normalize(normal), s.Normal) < 0.15f) continue;

                var size = new Vector2(Width, Height);
                Vector2 a = mesh.Uvs[ia] * size, b = mesh.Uvs[ib] * size, c = mesh.Uvs[ic] * size;
                var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (MathF.Abs(area) < 1e-6f) continue;
                var texel = MathF.Sqrt(Vector3.Cross(pb - pa, pc - pa).Length() / MathF.Abs(area));

                int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1;
                int right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1;
                int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1;
                int bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1;
                if (right - left > Width * 2 || bottom - top > Height * 2) continue;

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
                    var d = pa * wa + pb * wb + pc * wc - s.Center;
                    if (MathF.Abs(Vector3.Dot(d, s.Normal)) > depth) continue;
                    var cover = 0.5f - s.Distance(Vector3.Dot(d, s.Right), Vector3.Dot(d, s.Up)) / MathF.Max(texel, 1e-6f);
                    if (cover <= 0) continue;
                    var value = (byte)(MathF.Min(cover, 1) * 255);

                    int tx = Wrap(x, Width), ty = Wrap(y, Height), n = ty * Width + tx;
                    if (value <= _mask[n]) continue;
                    _mask[n] = value;
                    Over(Layers[Active].Data, _before, n * 4, color, value / 255f);
                    if (tx < x0) x0 = tx;
                    if (tx > x1) x1 = tx;
                    if (ty < y0) y0 = ty;
                    if (ty > y1) y1 = ty;
                }
            }

        if (x1 < x0) return;
        var dirty = new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        _stroke = Union(_stroke, dirty);
        Refresh(dirty);
    }

    private static void Over(byte[] target, byte[] under, int at, Color color, float alpha)
    {
        var a = under[at + 3] / 255f;
        var result = alpha + a * (1 - alpha);
        float Mix(byte top, byte bottom) => (top * alpha + bottom * a * (1 - alpha)) / result;
        target[at] = (byte)Mix(color.B, under[at]);
        target[at + 1] = (byte)Mix(color.G, under[at + 1]);
        target[at + 2] = (byte)Mix(color.R, under[at + 2]);
        target[at + 3] = (byte)(result * 255 + 0.5f);
    }

    /// <summary>Removes the current stroke (used by the shape preview).</summary>
    public void CancelStroke()
    {
        if (!_inStroke) return;
        _inStroke = false;
        if (_stroke.Width <= 0) return;
        Paste(Layers[Active].Data, _stroke, Copy(_before, _stroke));
        Refresh(_stroke);
    }

    public void EndStroke(string label)
    {
        if (!_inStroke) return;
        _inStroke = false;
        var area = _stroke;
        var layer = Layers[Active];
        if (area.Width > 0)
        {
            var old = Copy(_before, area);
            var now = Copy(layer.Data, area);
            Add(label, () => { Paste(layer.Data, area, old); Refresh(area); },
                () => { Paste(layer.Data, area, now); Refresh(area); });
        }
    }

    private byte[] Copy(byte[] source, Int32Rect r)
    {
        var result = new byte[r.Width * r.Height * 4];
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(source, ((r.Y + y) * Width + r.X) * 4, result, y * r.Width * 4, r.Width * 4);
        return result;
    }

    private void Paste(byte[] target, Int32Rect r, byte[] piece)
    {
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(piece, y * r.Width * 4, target, ((r.Y + y) * Width + r.X) * 4, r.Width * 4);
    }

    // ---------- layers and history ----------

    public void AddLayer(Layer layer, string label)
    {
        var at = Layers.Count == 0 ? 0 : Active + 1;
        void Do() { Layers.Insert(at, layer); Active = at; Refresh(); }
        Do();
        Add(label, () => { Layers.Remove(layer); Active = Math.Clamp(at - 1, 0, Layers.Count - 1); Refresh(); }, Do);
    }

    public void RemoveActive(string label)
    {
        if (Layers.Count < 2) return;
        var at = Active;
        var layer = Layers[at];
        void Do() { Layers.Remove(layer); Active = Math.Min(at, Layers.Count - 1); Refresh(); }
        Do();
        Add(label, () => { Layers.Insert(at, layer); Active = at; Refresh(); }, Do);
    }

    public void MoveActive(int step, string label)
    {
        int from = Active, to = from + step;
        if (to < 0 || to >= Layers.Count) return;
        void Swap(int a, int b) { (Layers[a], Layers[b]) = (Layers[b], Layers[a]); Active = b; Refresh(); }
        Swap(from, to);
        Add(label, () => Swap(to, from), () => Swap(from, to));
    }

    private void Add(string label, Action undo, Action redo)
    {
        _history.RemoveRange(Position, _history.Count - Position);
        _history.Add((label, undo, redo));
        if (_history.Count > 80) _history.RemoveAt(0);
        Position = _history.Count;
        Dirty = Unsaved = true;
    }

    public void Undo() => GoTo(Position - 1);
    public void Redo() => GoTo(Position + 1);

    public void GoTo(int position)
    {
        position = Math.Clamp(position, 0, _history.Count);
        while (Position > position) { _history[--Position].Undo(); Dirty = Unsaved = true; }
        while (Position < position) { _history[Position++].Redo(); Dirty = Unsaved = true; }
        Active = Math.Clamp(Active, 0, Layers.Count - 1);
    }

    private static int Wrap(int value, int size) => (value % size + size) % size;

    private static Int32Rect Union(Int32Rect a, Int32Rect b)
    {
        if (a.Width <= 0 || a.Height <= 0) return b;
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Int32Rect(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x,
            Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
    }
}
