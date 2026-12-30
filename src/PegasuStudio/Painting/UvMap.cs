using System;
using System.Collections.Generic;
using System.Numerics;

namespace PegasuStudio;

/// <summary>Where the parts of the car sit on a texture.</summary>
public static class UvMap
{
    /// <summary>The texels some part shows, grown a little so edges stay filled from far away.</summary>
    public static bool[] Islands(IEnumerable<Kn5Mesh> meshes, int width, int height)
    {
        var used = new bool[width * height];
        var grow = Math.Max(2f, Math.Max(width, height) / 512f);
        var size = new Vector2(width, height);
        foreach (var mesh in meshes)
        {
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                Vector2 a = mesh.Uvs[mesh.Indices[i]] * size, b = mesh.Uvs[mesh.Indices[i + 1]] * size, c = mesh.Uvs[mesh.Indices[i + 2]] * size;
                var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (!(MathF.Abs(area) > 1e-6f)) continue;
                int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - grow), right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) + grow);
                int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - grow), bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + grow);
                if (right - left > width * 2 || bottom - top > height * 2) continue;
                var ea = -grow * Vector2.Distance(b, c) / MathF.Abs(area);
                var eb = -grow * Vector2.Distance(c, a) / MathF.Abs(area);
                var ec = -grow * Vector2.Distance(a, b) / MathF.Abs(area);
                for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                    var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                    if (wa < ea || wb < eb || 1 - wa - wb < ec) continue;
                    used[PaintDocument.Wrap(y, height) * width + PaintDocument.Wrap(x, width)] = true;
                }
            }
        }
        return used;
    }
}
