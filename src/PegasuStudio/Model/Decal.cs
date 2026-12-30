using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>A shape or image placed on the car that can still be moved, resized and turned.</summary>
public sealed record Decal
{
    public string Name { get; init; } = "";
    public bool Visible { get; init; } = true;
    public float Opacity { get; init; } = 1;
    public Tool Shape { get; init; }
    public string? Asset { get; init; }          // library image, for Tool.Image
    public uint Color { get; init; }             // for shapes
    public Vector3 Center { get; init; }
    public Vector3 Normal { get; init; }
    public Vector3 Up { get; init; }             // before turning
    public float Angle { get; init; }            // radians
    public float Width { get; init; }            // metres
    public float Height { get; init; }
    public bool Flip { get; init; }
    public int Tint { get; init; }               // image colours: 0 own, 1 multiplied by Color, 2 Color only
    public IReadOnlyList<int>? Parts { get; init; } // only these parts of the car
    public bool Front { get; init; }             // skips what is covered by other surfaces
    public ObjectMask? Mask { get; init; }       // which parts of the object show
    public float Bend { get; init; }             // degrees the picture is curved into an arc
    public string? Text { get; init; }           // how a written text was made, to change it later
    public bool Camera { get; init; }            // projected the way the camera saw it
    public string? Pair { get; init; }           // shared by an object and its copy on the other side
    public bool Loose { get; init; }             // the pair exists but each half moves alone
    public bool Reversed { get; init; }          // the pair is a true mirror image
    public bool Follow { get; init; }            // the tilt is mirrored too, following the car
    public float Bright { get; init; }           // picture adjustments, -1..1
    public float Contrast { get; init; }
    public float Saturation { get; init; }
    public float Sharp { get; init; }            // 0..1
    public float Line { get; init; }             // shapes drawn as an outline: width as a share of the smaller side

    public Effects? Fx { get; init; }             // outline and shadow around the object
    public float[]? Curve { get; init; }          // points of a line, on the object, to bend it again

    public Look Look => new(Bend, Bright, Contrast, Saturation, Sharp);

    public Stamp ToStamp()
    {
        var up = Up;
        var right = Vector3.Normalize(Vector3.Cross(up, Normal));
        if (Angle != 0)
        {
            var turn = Quaternion.CreateFromAxisAngle(Normal, Angle);
            up = Vector3.Transform(up, turn);
            right = Vector3.Transform(right, turn);
        }
        return new Stamp(Center, Normal, right, up, Shape, Width / 2, Height / 2) { Deep = Camera, Line = Line * MathF.Min(Width, Height) };
    }
}
