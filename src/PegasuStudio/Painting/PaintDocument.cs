using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>One texture of the car being painted.</summary>
public sealed partial class PaintDocument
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
    private readonly record struct Stack(TileMap? Paint, TileMap? Objects, TileMap? Top, float Opacity);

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
}
