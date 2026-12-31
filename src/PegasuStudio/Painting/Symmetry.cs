using System;
using System.Numerics;

namespace PegasuStudio;

/// <summary>The car is taken as symmetric around its middle (X = 0).</summary>
public static class Symmetry
{
    public static Vector3 Across(Vector3 v) => new(-v.X, v.Y, v.Z);

    private const float Touching = 0.006f, Search = 0.2f;

    /// <summary>
    /// Cars are not always symmetric. When the original rests on a surface but its mirrored spot does not,
    /// the copy goes onto the surface found there along the same direction, up to 20 cm away.
    /// </summary>
    public static Vector3 OntoSurface(Vector3 original, Vector3 normal, Func<Vector3, Vector3, Vector3?> cast)
    {
        normal = Vector3.Normalize(normal);
        var there = Across(original);
        var out_ = Across(normal);
        bool Rests(Vector3 point, Vector3 way) => cast(point + way * Touching, -way) is { } hit && Vector3.Distance(hit, point) <= 2 * Touching;
        if (!Rests(original, normal) || Rests(there, out_)) return there;
        return cast(there + out_ * Search, -out_) is { } found && Vector3.Distance(found, there) <= Search ? found : there;
    }

    public static Segment Across(in Segment segment)
    {
        var s = segment.Stamp;
        return new Segment(Across(segment.From), s with
        {
            Center = Across(s.Center), Normal = Across(s.Normal), Right = Across(s.Right), Up = Across(s.Up)
        });
    }

    /// <summary>The "up" of a copy on the other side that leans the same way when seen from its own side.</summary>
    public static Vector3 SameTilt(Vector3 up, Vector3 surface)
    {
        var normal = Vector3.Normalize(surface);
        var level = MathF.Abs(normal.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitZ;
        level = Vector3.Normalize(level - normal * Vector3.Dot(level, normal));
        var side = Vector3.Cross(level, normal);
        // Seen from the other side the sideways direction is reversed, so its part changes sign before mirroring.
        return Across(level * Vector3.Dot(up, level) - side * Vector3.Dot(up, side));
    }
}
