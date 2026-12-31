using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public sealed partial class PaintDocument
{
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
        // The tiles of each layer under this stretch of the row.
        var here = new (byte[]? Paint, byte[]? Objects, byte[]? Top)[layers.Length];
        var current = -1;
        int first = y / Tile * Columns, line = y % Tile * Tile;
        for (var x = area.X; x < area.X + area.Width; x++)
        {
            var tile = first + x / Tile;
            if (tile != current)
            {
                current = tile;
                for (var l = 0; l < layers.Length; l++)
                    here[l] = (layers[l].Paint?[tile], layers[l].Objects?[tile], layers[l].Top?[tile]);
            }
            var local = (line + x % Tile) * 4;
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
            for (var l = 0; l < layers.Length; l++)
            {
                float pb = 0, pg = 0, pr = 0, pa = 0;
                Add(here[l].Paint, local, ref pb, ref pg, ref pr, ref pa);
                Add(here[l].Objects, local, ref pb, ref pg, ref pr, ref pa);
                Add(here[l].Top, local, ref pb, ref pg, ref pr, ref pa);
                var cover = pa * layers[l].Opacity;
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
