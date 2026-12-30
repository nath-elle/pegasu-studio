using System;
using System.Collections.Generic;
using System.Numerics;

namespace PegasuStudio;

/// <summary>
/// What a stamp sees of the car: for each small cell, how far out the outermost surface is. Anything
/// well behind it is covered (cabin, inner panels) and is left unpainted.
/// </summary>
public sealed class Shield
{
    private const float Margin = 0.03f; // metres a surface may sit behind another and still be painted
    private readonly Vector3 _center, _normal, _right, _up;
    private readonly float _half, _depth, _cell;
    private readonly int _n;
    private readonly float[] _top;

    public Shield(Vector3 center, Vector3 normal, Vector3 right, Vector3 up, float half, float depth)
    {
        (_center, _normal, _right, _up, _depth) = (center, normal, right, up, depth);
        _half = half + 0.02f;
        _n = Math.Clamp((int)(_half * 2 / 0.004f), 24, 384);
        _cell = _half * 2 / _n;
        _top = new float[_n * _n];
        Array.Fill(_top, float.MinValue);
    }

    public static Shield Build(IEnumerable<GpuMesh> meshes, Vector3 center, Vector3 normal, Vector3 right, Vector3 up, float half, float depth)
    {
        var shield = new Shield(center, normal, right, up, half, depth);
        var reach = new Vector3(half * 1.5f + depth + 0.4f);
        Vector3 low = center - reach, high = center + reach;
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
                    shield.Add(mesh.Positions[mesh.Indices[i]], mesh.Positions[mesh.Indices[i + 1]], mesh.Positions[mesh.Indices[i + 2]]);
            }
        }
        return shield;
    }

    private Vector3 Local(Vector3 p)
    {
        var d = p - _center;
        return new Vector3((Vector3.Dot(d, _right) + _half) / _cell, (Vector3.Dot(d, _up) + _half) / _cell, Vector3.Dot(d, _normal));
    }

    public void Add(Vector3 pa, Vector3 pb, Vector3 pc)
    {
        Vector3 a = Local(pa), b = Local(pb), c = Local(pc);
        if (MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) > _depth + 0.35f || MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) < -_depth) return;
        var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        if (MathF.Abs(area) < 1e-6f) return;
        int left = Math.Max(0, (int)MathF.Min(a.X, MathF.Min(b.X, c.X))), right = Math.Min(_n - 1, (int)MathF.Max(a.X, MathF.Max(b.X, c.X)));
        int low = Math.Max(0, (int)MathF.Min(a.Y, MathF.Min(b.Y, c.Y))), high = Math.Min(_n - 1, (int)MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
        for (var y = low; y <= high; y++)
        for (var x = left; x <= right; x++)
        {
            float px = x + 0.5f, py = y + 0.5f;
            var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
            var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
            var wc = 1 - wa - wb;
            if (wa < -0.001f || wb < -0.001f || wc < -0.001f) continue;
            var height = a.Z * wa + b.Z * wb + c.Z * wc;
            ref var top = ref _top[y * _n + x];
            if (height > top) top = height;
        }
    }

    /// <summary>Covered only when every cell around the point has something in front of it.</summary>
    public bool Hidden(Vector3 point)
    {
        var p = Local(point);
        int cx = (int)p.X, cy = (int)p.Y;
        if (cx < 0 || cy < 0 || cx >= _n || cy >= _n) return false;
        for (var y = Math.Max(0, cy - 1); y <= Math.Min(_n - 1, cy + 1); y++)
        for (var x = Math.Max(0, cx - 1); x <= Math.Min(_n - 1, cx + 1); x++)
            if (_top[y * _n + x] <= p.Z + Margin) return false;
        return true;
    }
}
