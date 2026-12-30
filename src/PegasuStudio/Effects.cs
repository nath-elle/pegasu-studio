using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace PegasuStudio;

/// <summary>Outline and shadow drawn around any object. Sizes are metres on the car, so they can be read in centimetres.</summary>
public sealed record Effects
{
    public float Edge { get; init; }                    // outline width, 0 = none
    public uint EdgeColor { get; init; } = 0xFF000000;
    public float Shadow { get; init; }                  // shadow opacity, 0 = none
    public uint ShadowColor { get; init; } = 0xFF000000;
    public float Distance { get; init; } = 0.02f;
    public float Angle { get; init; } = -45;            // degrees, 0 to the right, -90 down
    public float Blur { get; init; } = 0.005f;

    public bool Any => Edge > 0 || Shadow > 0;

    /// <summary>How far past the object something may be drawn.</summary>
    public float Margin => Math.Max(0, Edge) + (Shadow > 0 ? Math.Abs(Distance) + Math.Abs(Blur) : 0);

    public Effects Mirrored() => this with { Angle = MathF.IEEERemainder(180 - Angle, 360) };

    /// <summary>Puts the outline and the shadow under the object's own colour at one point.</summary>
    internal void Surround(in Stamp stamp, DistanceField? field, bool flip, float opacity, float x, float y, float texel,
        ref Vector3 paint, ref float alpha)
    {
        static Vector3 Bgr(uint c) => new(c & 255, (c >> 8) & 255, (c >> 16) & 255);
        var shape = stamp;
        float Away(float px, float py) => field?.At(flip ? -px : px, py) ?? shape.Distance(px, py);

        var color = paint;
        var total = alpha;
        void Under(Vector3 other, float a)
        {
            if (a <= 0) return;
            var seen = a * (1 - total);
            var sum = total + seen;
            color = (color * total + other * seen) / sum;
            total = sum;
        }
        if (Edge > 0) Under(Bgr(EdgeColor), Math.Clamp(0.5f - (Away(x, y) - Edge) / texel, 0, 1) * opacity);
        if (Shadow > 0)
        {
            var turn = Angle * MathF.PI / 180;
            var away = Away(x - MathF.Cos(turn) * Distance, y - MathF.Sin(turn) * Distance) - Math.Max(0, Edge);
            Under(Bgr(ShadowColor), Math.Clamp(0.5f - away / Math.Max(texel, Blur * 2), 0, 1) * Shadow * opacity);
        }
        paint = color;
        alpha = total;
    }
}

/// <summary>Signed distance in metres to the visible part of a picture, sampled on a grid around it.</summary>
internal sealed class DistanceField
{
    private const int Longest = 640;
    private static readonly ConditionalWeakTable<Picture, DistanceField> Known = new();

    private float _width, _height, _margin, _stepX, _stepY;
    private int _columns, _rows;
    private float[] _distance = Array.Empty<float>(); // row 0 is the bottom

    public static DistanceField For(Picture picture, float width, float height, float margin)
    {
        if (Known.TryGetValue(picture, out var made) && made._width == width && made._height == height && made._margin >= margin)
            return made;
        made = Build(picture, width, height, margin);
        Known.AddOrUpdate(picture, made);
        return made;
    }

    private static DistanceField Build(Picture picture, float width, float height, float margin)
    {
        float across = width + 2 * margin, down = height + 2 * margin;
        var scale = Longest / MathF.Max(across, down);
        int columns = Math.Max(2, (int)MathF.Ceiling(across * scale)), rows = Math.Max(2, (int)MathF.Ceiling(down * scale));
        var field = new DistanceField
        {
            _width = width, _height = height, _margin = margin, _columns = columns, _rows = rows,
            _stepX = across / columns, _stepY = down / rows
        };
        var level = picture.Levels[0];
        foreach (var smaller in picture.Levels)
            if (Math.Max(smaller.Width, smaller.Height) >= Longest) level = smaller;
        var inside = new bool[columns * rows];
        for (var j = 0; j < rows; j++)
        for (var i = 0; i < columns; i++)
        {
            var u = ((i + 0.5f) * field._stepX - margin) / width;
            var v = ((j + 0.5f) * field._stepY - margin) / height;
            if (u < 0 || u >= 1 || v < 0 || v >= 1) continue;
            var x = Math.Min(level.Width - 1, (int)(u * level.Width));
            var y = Math.Min(level.Height - 1, (int)((1 - v) * level.Height));
            inside[j * columns + i] = level.Data[(y * level.Width + x) * 4 + 3] > 127;
        }
        var outer = Transform(inside, true, columns, rows, field._stepX, field._stepY);
        var inner = Transform(inside, false, columns, rows, field._stepX, field._stepY);
        var half = MathF.Min(field._stepX, field._stepY) / 2;
        field._distance = new float[columns * rows];
        for (var i = 0; i < inside.Length; i++)
            field._distance[i] = inside[i] ? half - MathF.Sqrt(inner[i]) : MathF.Sqrt(outer[i]) - half;
        return field;
    }

    // Squared distance from every cell to the nearest cell equal to "target" (Felzenszwalb).
    private static float[] Transform(bool[] inside, bool target, int columns, int rows, float stepX, float stepY)
    {
        const float far = 1e8f;
        var result = new float[columns * rows];
        var longest = Math.Max(columns, rows);
        var f = new float[longest];
        var d = new float[longest];
        var v = new int[longest];
        var z = new float[longest + 1];
        void Line(int count, float step)
        {
            var k = 0;
            v[0] = 0;
            z[0] = float.NegativeInfinity;
            z[1] = float.PositiveInfinity;
            var s2 = step * step;
            for (var q = 1; q < count; q++)
            {
                float s;
                while (true)
                {
                    var p = v[k];
                    s = (f[q] + q * q * s2 - (f[p] + p * p * s2)) / (2 * s2 * (q - p));
                    if (s > z[k]) break;
                    k--;
                }
                v[++k] = q;
                z[k] = s;
                z[k + 1] = float.PositiveInfinity;
            }
            k = 0;
            for (var q = 0; q < count; q++)
            {
                while (z[k + 1] < q) k++;
                var away = (q - v[k]) * step;
                d[q] = away * away + f[v[k]];
            }
        }
        for (var x = 0; x < columns; x++)
        {
            for (var y = 0; y < rows; y++) f[y] = inside[y * columns + x] == target ? 0 : far;
            Line(rows, stepY);
            for (var y = 0; y < rows; y++) result[y * columns + x] = d[y];
        }
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++) f[x] = result[y * columns + x];
            Line(columns, stepX);
            for (var x = 0; x < columns; x++) result[y * columns + x] = d[x];
        }
        return result;
    }

    /// <summary>Distance at a point measured from the centre of the object, to the right and up.</summary>
    public float At(float x, float y)
    {
        var i = (x + _width / 2 + _margin) / _stepX - 0.5f;
        var j = (y + _height / 2 + _margin) / _stepY - 0.5f;
        var ci = Math.Clamp(i, 0, _columns - 1);
        var cj = Math.Clamp(j, 0, _rows - 1);
        int x0 = (int)ci, y0 = (int)cj, x1 = Math.Min(x0 + 1, _columns - 1), y1 = Math.Min(y0 + 1, _rows - 1);
        float tx = ci - x0, ty = cj - y0;
        var low = _distance[y0 * _columns + x0] * (1 - tx) + _distance[y0 * _columns + x1] * tx;
        var high = _distance[y1 * _columns + x0] * (1 - tx) + _distance[y1 * _columns + x1] * tx;
        float outX = (i - ci) * _stepX, outY = (j - cj) * _stepY;
        return low * (1 - ty) + high * ty + MathF.Sqrt(outX * outX + outY * outY);
    }
}
