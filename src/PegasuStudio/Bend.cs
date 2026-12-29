using System;
using System.Threading.Tasks;

namespace PegasuStudio;

/// <summary>Everything that changes the pixels of a stamp's picture before it goes on the car.</summary>
public readonly record struct Look(float Bend = 0, float Bright = 0, float Contrast = 0, float Saturation = 0, float Sharp = 0)
{
    public bool Colours => Bright != 0 || Contrast != 0 || Saturation != 0 || Sharp != 0;
}

/// <summary>Brightness, contrast, saturation and sharpness of a picture.</summary>
public static class Adjuster
{
    public static Picture Make(Picture source, Look look, int largest)
    {
        var level = source.Levels.Find(l => Math.Max(l.Width, l.Height) <= largest)!;
        int w = level.Width, h = level.Height;
        var from = level.Data;
        var data = (byte[])from.Clone();
        var contrast = look.Contrast >= 0 ? 1 + look.Contrast * 2 : 1 + look.Contrast;
        Parallel.For(0, h, y =>
        {
            Span<float> c = stackalloc float[3];
            for (var x = 0; x < w; x++)
            {
                var at = (y * w + x) * 4;
                if (from[at + 3] == 0) continue;
                for (var k = 0; k < 3; k++) c[k] = from[at + k];
                if (look.Sharp > 0)
                    for (var k = 0; k < 3; k++)
                    {
                        float sum = 0, weight = 0;
                        for (var j = Math.Max(0, y - 1); j <= Math.Min(h - 1, y + 1); j++)
                        for (var i = Math.Max(0, x - 1); i <= Math.Min(w - 1, x + 1); i++)
                        {
                            var n = (j * w + i) * 4;
                            sum += from[n + k] * from[n + 3];
                            weight += from[n + 3];
                        }
                        c[k] += (c[k] - sum / weight) * look.Sharp * 2;
                    }
                for (var k = 0; k < 3; k++) c[k] = (c[k] - 128) * contrast + 128 + look.Bright * 255;
                var grey = 0.114f * c[0] + 0.587f * c[1] + 0.299f * c[2];
                for (var k = 0; k < 3; k++) data[at + k] = (byte)Math.Clamp(grey + (c[k] - grey) * (1 + look.Saturation) + 0.5f, 0, 255);
            }
        });
        return new Picture($"{source.Id}@colours", source.File, new Pixels(w, h, data));
    }
}

/// <summary>Curves a picture into an arc: its middle line keeps its length and turns by the given angle.</summary>
public static class Bender
{
    // Radius of the middle line in picture pixels. Never so tight that the inner edge folds over itself.
    private static double Radius(double width, double height, double degrees)
    {
        var turn = Math.Min(Math.Abs(degrees) * Math.PI / 180, Math.Min(Math.PI * 2, width / (0.6 * height)));
        return Math.Sign(degrees) * width / turn;
    }

    private static (double Left, double Bottom, double Right, double Top) Bounds(double width, double height, double degrees)
    {
        if (Math.Abs(degrees) < 1) return (-width / 2, -height / 2, width / 2, height / 2);
        var radius = Radius(width, height, degrees);
        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        for (var i = 0; i <= 128; i++)
        foreach (var y in new[] { -height / 2, height / 2 })
        {
            var angle = (i / 128.0 - 0.5) * width / radius;
            double px = (radius + y) * Math.Sin(angle), py = (radius + y) * Math.Cos(angle) - radius;
            (left, right) = (Math.Min(left, px), Math.Max(right, px));
            (bottom, top) = (Math.Min(bottom, py), Math.Max(top, py));
        }
        return (left, bottom, right, top);
    }

    /// <summary>Size of the curved picture, in the pixels of the flat one.</summary>
    public static (double Width, double Height) Size(double width, double height, double degrees)
    {
        var b = Bounds(width, height, degrees);
        return (b.Right - b.Left, b.Top - b.Bottom);
    }

    public static Picture Make(Picture source, float degrees, int largest)
    {
        double w = source.Width, h = source.Height;
        var (left, bottom, right, top) = Bounds(w, h, degrees);
        var radius = Radius(w, h, degrees);
        var scale = Math.Min(1, largest / Math.Max(right - left, top - bottom));
        int width = Math.Max(1, (int)Math.Ceiling((right - left) * scale)), height = Math.Max(1, (int)Math.Ceiling((top - bottom) * scale));
        double stepX = (right - left) / width, stepY = (top - bottom) / height;
        float du = (float)(stepX / w), dv = (float)(stepY / h);
        var data = new byte[width * height * 4];
        var sign = Math.Sign(radius);
        Parallel.For(0, height, row =>
        {
            var py = top - (row + 0.5) * stepY + radius;
            for (var column = 0; column < width; column++)
            {
                var px = left + (column + 0.5) * stepX;
                var from = sign * Math.Sqrt(px * px + py * py);
                var x = Math.Atan2(px * sign, py * sign) * radius;
                var y = from - radius;
                // Smooth edge: how much of this pixel is inside the flat picture.
                var cover = Math.Clamp(Math.Min(w / 2 - Math.Abs(x), h / 2 - Math.Abs(y)) / stepX + 0.5, 0, 1);
                if (cover <= 0) continue;
                source.Sample((float)(x / w + 0.5), (float)(0.5 - y / h), du, dv, out var b, out var g, out var r, out var a);
                var at = (row * width + column) * 4;
                data[at] = (byte)(b + 0.5f);
                data[at + 1] = (byte)(g + 0.5f);
                data[at + 2] = (byte)(r + 0.5f);
                data[at + 3] = (byte)(a * cover + 0.5);
            }
        });
        return new Picture($"{source.Id}@{degrees}@{largest}", source.File, new Pixels(width, height, data));
    }
}
