using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>A brush mark or shape placed on the car surface.</summary>
public readonly record struct Stamp(Vector3 Center, Vector3 Normal, Vector3 Right, Vector3 Up,
    Tool Shape, float HalfWidth, float HalfHeight)
{
    /// <summary>Projected along the line of sight: it has to reach surfaces that run away from the viewer.</summary>
    public bool Deep { get; init; }

    /// <summary>Above zero, only an outline this wide (metres) along the edge of the shape.</summary>
    public float Line { get; init; }

    public float Depth => Deep ? Reach * 2 + 0.1f : MathF.Max(HalfWidth, HalfHeight) * 0.6f + 0.02f;

    /// <summary>Radius around the centre that holds everything the stamp can touch.</summary>
    public float Bound => Deep ? MathF.Sqrt(Reach * Reach + Depth * Depth) : Reach;

    public float Reach => MathF.Sqrt(HalfWidth * HalfWidth + HalfHeight * HalfHeight);

    public float Distance(float x, float y)
    {
        var d = Solid(x, y);
        return Line > 0 ? MathF.Max(d, -(d + Line)) : d;
    }

    private float Solid(float x, float y)
    {
        float hw = HalfWidth, hh = HalfHeight;
        switch (Shape)
        {
            case Tool.Rectangle:
            case Tool.Square:
            case Tool.Image:
                return MathF.Max(MathF.Abs(x) - hw, MathF.Abs(y) - hh);
            case Tool.Triangle:
                var length = MathF.Sqrt(4 * hh * hh + hw * hw);
                return MathF.Max((2 * hh * MathF.Abs(x) + hw * y - hw * hh) / length, -y - hh);
            default:
                return (MathF.Sqrt(x * x / (hw * hw) + y * y / (hh * hh)) - 1) * MathF.Min(hw, hh);
        }
    }
}

/// <summary>One step of a stroke: the brush swept from one point to the next.</summary>
public readonly record struct Segment(Vector3 From, Stamp Stamp)
{
    public float Reach => MathF.Sqrt(Stamp.HalfWidth * Stamp.HalfWidth + Stamp.HalfHeight * Stamp.HalfHeight);
    public Vector3 Low => Vector3.Min(From, Stamp.Center) - new Vector3(Reach);
    public Vector3 High => Vector3.Max(From, Stamp.Center) + new Vector3(Reach);

    public float DistanceTo(Vector3 point, out Vector3 offset)
    {
        var sweep = Stamp.Center - From;
        var length = sweep.LengthSquared();
        var along = length > 0 ? Math.Clamp(Vector3.Dot(point - From, sweep) / length, 0, 1) : 1;
        offset = point - (From + sweep * along);
        return offset.Length();
    }
}
