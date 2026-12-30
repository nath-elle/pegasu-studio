using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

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
