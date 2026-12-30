using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PegasuStudio;

/// <summary>A brush stroke drawn flat, as a picture that can be handled like a stamp.</summary>
public static class StrokePicture
{
    /// <summary>
    /// Segments are given in metres on a plane. Returns white BGRA pixels whose alpha is the stroke,
    /// the area in metres they cover and the pixels per metre.
    /// </summary>
    public static (int Width, int Height, byte[] Data, Vector2 Low, Vector2 High, float Scale) Draw(
        IReadOnlyList<(Vector2 A, Vector2 B, float Radius)> lines, float hardness)
    {
        var low = lines.Aggregate(new Vector2(float.MaxValue), (v, l) => Vector2.Min(v, Vector2.Min(l.A, l.B) - new Vector2(l.Radius)));
        var high = lines.Aggregate(new Vector2(float.MinValue), (v, l) => Vector2.Max(v, Vector2.Max(l.A, l.B) + new Vector2(l.Radius)));
        var size = high - low;
        var scale = MathF.Min(2000, 2048 / MathF.Max(size.X, size.Y)); // picture pixels per metre
        int width = Math.Max(1, (int)(size.X * scale)), height = Math.Max(1, (int)(size.Y * scale));
        var data = new byte[width * height * 4];
        Array.Fill(data, (byte)255);
        for (var i = 3; i < data.Length; i += 4) data[i] = 0;
        foreach (var (a, b, radius) in lines)
        {
            Vector2 p0 = (a - low) * scale, p1 = (b - low) * scale;
            var r = radius * scale;
            var soft = MathF.Max((1 - hardness) * r, 1);
            var sweep = p1 - p0;
            var length = sweep.LengthSquared();
            int left = Math.Max(0, (int)(MathF.Min(p0.X, p1.X) - r)), last = Math.Min(width - 1, (int)(MathF.Max(p0.X, p1.X) + r) + 1);
            int bottom = Math.Max(0, (int)(MathF.Min(p0.Y, p1.Y) - r)), top = Math.Min(height - 1, (int)(MathF.Max(p0.Y, p1.Y) + r) + 1);
            for (var y = bottom; y <= top; y++)
            for (var x = left; x <= last; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var along = length > 0 ? Math.Clamp(Vector2.Dot(p - p0, sweep) / length, 0, 1) : 1;
                var cover = Math.Clamp((r - Vector2.Distance(p, p0 + sweep * along)) / soft, 0, 1);
                var at = ((height - 1 - y) * width + x) * 4 + 3;
                data[at] = Math.Max(data[at], (byte)(cover * 255 + 0.5f));
            }
        }
        return (width, height, data, low, high, scale);
    }
}
