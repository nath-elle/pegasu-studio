using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>Mouse, keyboard, picking and painting on the car.</summary>
public partial class CarView
{
    private Tool _tool = Tool.Brush;
    private bool _isolate, _painting, _shapeLayer;
    private readonly HashSet<GpuMesh> _chosen = new();
    private readonly List<Point> _trail = new();
    private Point _before;
    private BrushPreview _preview;
    private Vector3? _lastPoint;
    private Point _lastPaint;
    private float _aspect = 1, _angle;
    private double _size = 0.12, _hardness = 1, _opacity = 1;
    private readonly HashSet<string> _unsupported = new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct Hit(GpuMesh Mesh, Vector3 Point, Vector3 Normal, Vector2 Uv, float MetresPerUv);

    private bool Paintable(GpuMesh m) => m.Diffuse != null && m.Kind != 2 && !m.Tiled;
    private bool IsTarget(GpuMesh m) => _isolate && !IsMaskTool(_tool) ? _chosen.Contains(m) : Paintable(m);

    // Nearest triangle under the mouse.
    private Hit? Raycast(Point at, Func<GpuMesh, bool> filter)
    {
        if (_renderer == null || !Matrix4x4.Invert(ViewProjection(), out var inverse)) return null;
        var x = (float)(2 * at.X / Stage.ActualWidth - 1);
        var y = (float)(1 - 2 * at.Y / Stage.ActualHeight);
        Vector3 Unproject(float z)
        {
            var v = Vector4.Transform(new Vector4(x, y, z, 1), inverse);
            return new Vector3(v.X, v.Y, v.Z) / v.W;
        }
        var origin = Unproject(0);
        return Cast(origin, Vector3.Normalize(Unproject(1) - origin), filter);
    }

    // First surface met going from a point in a direction.
    private Hit? Cast(Vector3 origin, Vector3 direction, Func<GpuMesh, bool> filter)
    {
        if (_renderer == null) return null;
        var reciprocal = Vector3.One / direction;

        var best = float.MaxValue;
        Hit? hit = null;
        foreach (var gpu in _renderer.Meshes)
        {
            if (!filter(gpu)) continue;
            var t1 = (gpu.Min - origin) * reciprocal;
            var t2 = (gpu.Max - origin) * reciprocal;
            var near = Vector3.Min(t1, t2);
            var far = Vector3.Max(t1, t2);
            var enter = MathF.Max(near.X, MathF.Max(near.Y, near.Z));
            var exit = MathF.Min(far.X, MathF.Min(far.Y, far.Z));
            if (exit < MathF.Max(enter, 0) || enter > best) continue;

            var mesh = gpu.Mesh;
            foreach (var chunk in gpu.Chunks)
            {
            var c1 = (chunk.Min - origin) * reciprocal;
            var c2 = (chunk.Max - origin) * reciprocal;
            var cn = Vector3.Min(c1, c2);
            var cf = Vector3.Max(c1, c2);
            var from = MathF.Max(cn.X, MathF.Max(cn.Y, cn.Z));
            var to = MathF.Min(cf.X, MathF.Min(cf.Y, cf.Z));
            if (to < MathF.Max(from, 0) || from > best) continue;
            for (var i = chunk.Start; i < chunk.End; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var e1 = mesh.Positions[b] - mesh.Positions[a];
                var e2 = mesh.Positions[c] - mesh.Positions[a];
                var p = Vector3.Cross(direction, e2);
                var det = Vector3.Dot(e1, p);
                if (MathF.Abs(det) < 1e-12f) continue;
                var s = origin - mesh.Positions[a];
                var u = Vector3.Dot(s, p) / det;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(s, e1);
                var v = Vector3.Dot(direction, q) / det;
                if (v < 0 || u + v > 1) continue;
                var t = Vector3.Dot(e2, q) / det;
                if (t <= 0 || t >= best) continue;
                best = t;
                var w = 1 - u - v;
                hit = new Hit(gpu, origin + direction * t,
                    Vector3.Normalize(mesh.Normals[a] * w + mesh.Normals[b] * u + mesh.Normals[c] * v),
                    mesh.Uvs[a] * w + mesh.Uvs[b] * u + mesh.Uvs[c] * v,
                    MetresPerUv(e1, e2, mesh.Uvs[b] - mesh.Uvs[a], mesh.Uvs[c] - mesh.Uvs[a]));
            }
            }
        }
        return hit;
    }

    private static float MetresPerUv(Vector3 e1, Vector3 e2, Vector2 t1, Vector2 t2)
    {
        var area = MathF.Abs(t1.X * t2.Y - t2.X * t1.Y);
        return area > 1e-12f ? MathF.Sqrt(Vector3.Cross(e1, e2).Length() / area) : 0;
    }

    // Upright as seen from the camera, flat against the surface.
    private (Vector3 Normal, Vector3 Up) SurfaceFrame(in Hit hit)
    {
        var forward = Vector3.Normalize(-Offset());
        var normal = Vector3.Dot(hit.Normal, forward) > 0 ? -hit.Normal : hit.Normal;
        var side = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var cameraUp = Vector3.Cross(side, forward);
        var reference = cameraUp;
        if (_fromCamera && IsStamp(_tool))
        {
            normal = -forward; // projected along the line of sight, flat as it looks on screen
            if (_straight) reference = Vector3.UnitY;
        }
        else if (_straight && IsStamp(_tool))
        {
            // On the sides, upright means towards the sky. On roof and hood, along the car or across it,
            // whichever is closest to the way the viewer looks.
            if (MathF.Abs(normal.Y) < 0.8f) reference = Vector3.UnitY;
            else
            {
                var flat = MathF.Abs(cameraUp.X) + MathF.Abs(cameraUp.Z) > 0.05f ? cameraUp : forward;
                reference = MathF.Abs(flat.X) > MathF.Abs(flat.Z) ? new Vector3(MathF.Sign(flat.X), 0, 0) : new Vector3(0, 0, MathF.Sign(flat.Z));
            }
        }
        var up = reference - normal * Vector3.Dot(reference, normal);
        up = up.LengthSquared() < 1e-4f ? Vector3.Normalize(Vector3.Cross(normal, side)) : Vector3.Normalize(up);
        return (normal, up);
    }

    private Stamp StampAt(in Hit hit)
    {
        var (normal, up) = SurfaceFrame(hit);
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        var shape = IsStamp(_tool) ? _tool : Tool.Circle;
        var half = (float)_size / 2;
        if (!IsStamp(_tool)) return new Stamp(hit.Point, normal, right, up, shape, half, half);
        if (_angle != 0)
        {
            var turn = System.Numerics.Quaternion.CreateFromAxisAngle(normal, _angle);
            up = Vector3.Transform(up, turn);
            right = Vector3.Transform(right, turn);
        }
        var width = (float)PendingWidth / 2;
        return new Stamp(hit.Point, normal, right, up, shape, width, half)
        {
            Deep = _fromCamera,
            Line = _outline && _tool != Tool.Image ? _outlineWidth * 2 * MathF.Min(width, half) : 0
        };
    }

    // The textures a run of segments would reach, with the parts that use each one.
    private IEnumerable<(PaintDocument, List<GpuMesh>)> Targets(IReadOnlyList<Segment> segments)
    {
        if (_renderer == null) yield break;
        var low = segments.Aggregate(new Vector3(float.MaxValue), (v, s) => Vector3.Min(v, s.Low));
        var high = segments.Aggregate(new Vector3(float.MinValue), (v, s) => Vector3.Max(v, s.High));
        var groups = _renderer.Meshes.Where(m => IsTarget(m) && m.Diffuse != null
                && m.Max.X >= low.X && m.Min.X <= high.X && m.Max.Y >= low.Y && m.Min.Y <= high.Y
                && m.Max.Z >= low.Z && m.Min.Z <= high.Z)
            .GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var meshes = group.ToList();
            if (!_session.Documents.ContainsKey(group.Key)
                && !meshes.Any(m => segments.Any(s => Near(m, s.Low, s.High, s.Stamp,
                    _session.FrontOnly ? _session.ShieldOf(s) : null)))) continue;
            if (DocumentFor(group.Key) is { } doc) yield return (doc, meshes);
        }
    }

    // Avoids preparing textures of parts that only have a bounding box in range, or are covered.
    private static bool Near(GpuMesh gpu, Vector3 low, Vector3 high, in Stamp stamp, Shield? shield)
    {
        static bool Apart(Vector3 aLow, Vector3 aHigh, Vector3 bLow, Vector3 bHigh) =>
            aHigh.X < bLow.X || aLow.X > bHigh.X || aHigh.Y < bLow.Y || aLow.Y > bHigh.Y || aHigh.Z < bLow.Z || aLow.Z > bHigh.Z;
        var mesh = gpu.Mesh;
        foreach (var chunk in gpu.Chunks)
        {
            if (Apart(chunk.Min, chunk.Max, low, high)) continue;
            for (var i = chunk.Start; i < chunk.End; i += 3)
            {
                int ia = mesh.Indices[i], ib = mesh.Indices[i + 1], ic = mesh.Indices[i + 2];
                Vector3 a = mesh.Positions[ia], b = mesh.Positions[ib], c = mesh.Positions[ic];
                var min = Vector3.Min(a, Vector3.Min(b, c));
                var max = Vector3.Max(a, Vector3.Max(b, c));
                if (Apart(min, max, low, high)) continue;
                if (Vector3.Dot(Vector3.Normalize(mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic]), stamp.Normal) < 0.15f) continue;
                var middle = (a + b + c) / 3;
                if (MathF.Abs(Vector3.Dot(middle - stamp.Center, stamp.Normal)) > stamp.Depth + (max - min).Length()) continue;
                if (shield != null && shield.Hidden(a) && shield.Hidden(b) && shield.Hidden(c) && shield.Hidden(middle)) continue;
                return true;
            }
        }
        return false;
    }
}
