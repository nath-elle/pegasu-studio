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
    private bool IsTarget(GpuMesh m) => _isolate ? _chosen.Contains(m) : Paintable(m);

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

    private void Apply(IReadOnlyList<Segment> segments)
    {
        if (segments.Count == 0) return;
        if (IsMaskTool(_tool)) { ApplyMask(segments); return; }
        if ((_tool == Tool.Brush && _editableStroke) || _tool == Tool.Line) _strokePath.AddRange(segments);
        if (_mirror) segments = segments.Concat(segments.Select(s => Across(s))).ToList();
        _session.FrontOnly = Settings.Current.FrontOnly;
        var layer = _session.ActiveLayer;
        var erase = _tool == Tool.Eraser;
        // In a layer with objects the brush paints above them; the eraser takes paint from above and below.
        var above = layer.Objects.Count > 0 || layer.Top.Count > 0;
        foreach (var (doc, meshes) in Targets(segments).ToList())
        {
            if (above || erase)
                _session.Paint(doc, meshes, segments, _color, (float)_opacity, (float)_hardness, erase, true);
            if (!above || erase)
                _session.Paint(doc, meshes, segments, _color, (float)_opacity, (float)_hardness, erase);
        }
        _redraw = true;
    }

    private bool PaintDown(Point at)
    {
        if (_tool == Tool.Navigate || _renderer == null) return false;
        if (_tool == Tool.Line) return LineDown(at);
        if (_tool == Tool.Guide) return GuideDown(at);
        if (_tool == Tool.Transform) return Grab(at);
        if (IsMaskTool(_tool)) return MaskDown(at);
        if (_tool == Tool.Bucket) return BucketDown(at);
        if (_tool == Tool.Picker)
        {
            if (Raycast(at, m => m.Diffuse != null) is { } picked && DocumentFor(picked.Mesh.Diffuse!) is { } source)
                SetColor(source.Sample(picked.Uv), true);
            return true;
        }
        // Painting chosen parts with none chosen yet: the first click chooses one.
        if (_isolate && _chosen.Count == 0)
        {
            if (Raycast(at, m => m.Diffuse != null) is { } part) TogglePart(part.Mesh);
            return true;
        }
        if (Raycast(at, IsTarget) is not { } hit) return false;
        if (!_session.ActiveLayer.Visible) return true;

        if (_tool is Tool.Brush or Tool.Eraser)
        {
            var stamp = StampAt(hit);
            _strokePath.Clear();
            _session.Begin();
            _painting = true;
            _lastPoint = stamp.Center;
            _lastPaint = _before = at;
            _trail.Clear();
            _preview.Active = false; // the outline would hide the edge of the stroke
            Apply(new[] { new Segment(stamp.Center, stamp) });
        }
        else if (_tool != Tool.Image || _picture != null) Place(hit);
        return true;
    }

    // Mouse positions are only collected here; they are painted once per frame.
    private void PaintMove(Point at)
    {
        _trail.Add(at);
    }

    private void FlushStroke()
    {
        if (!_painting || _trail.Count == 0) return;
        var segments = new List<Segment>();
        var pixelsPerMetre = Stage.ActualWidth / 2 / Math.Tan(_fov * Math.PI / 360) / Math.Max(0.2, _distance);
        var spacing = Math.Max(3, _size / 2 * pixelsPerMetre * 0.5);
        foreach (var next in _trail)
        {
            var from = _lastPaint;
            var steps = Math.Clamp((int)Math.Ceiling((next - from).Length / spacing), 1, 400);
            // A curve through the mouse positions, so fast strokes stay round.
            var a = new Vector2((float)_before.X, (float)_before.Y);
            var b = new Vector2((float)from.X, (float)from.Y);
            var c = new Vector2((float)next.X, (float)next.Y);
            var d = c + (c - b);
            for (var i = 1; i <= steps; i++)
            {
                var t = (float)i / steps;
                var p = 0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * (t * t) + (3 * b - a - 3 * c + d) * (t * t * t));
                if (Raycast(new Point(p.X, p.Y), IsTarget) is not { } hit) { _lastPoint = null; continue; }
                var stamp = StampAt(hit);
                var start = _lastPoint is { } last && Vector3.Distance(last, stamp.Center) < 0.5f ? last : stamp.Center;
                segments.Add(new Segment(start, stamp));
                _lastPoint = stamp.Center;
            }
            _before = from;
            _lastPaint = next;
        }
        _trail.Clear();
        Apply(segments);
    }

    private void PaintUp()
    {
        if (_lineDrag >= 0) { LineRelease(); return; }
        if (_guideDrag != 0) { _guideDrag = 0; return; }
        var wasDragging = _dragging;
        var letGo = _reclick && !_moved && _handle == Handle.None;
        _reclick = false;
        _dragging = false;
        _handle = Handle.None;
        _handleFrom = null;
        if (wasDragging) _redraw = true; // the guides go away
        CommitDraft();
        if (letGo && wasDragging) Deselect();
        if (!_painting) return;
        FlushStroke();
        _painting = false;
        _lastPoint = null;
        if (_maskBefore != null) EndMaskStroke();
        else
        {
            var last = _session.History.Count > 0 ? _session.History[_session.Position - 1 < 0 ? 0 : _session.Position - 1] : null;
            _session.End(ToolName(_tool));
            var added = _session.Position > 0 && _session.History[_session.Position - 1] != last;
            if (_tool == Tool.Brush && _editableStroke && added) StrokeToObject();
        }
        _changedSinceAutosave = true;
        FillLayers();
    }

    // Shows where the brush or shape will land.
    private void Hover(Point at)
    {
        if (_tool is Tool.Transform or Tool.Guide) return;
        if (_tool == Tool.Line && _lineDraft) { _preview.Active = false; return; }
        var show = _tool is not (Tool.Navigate or Tool.Picker or Tool.Bucket) && (_tool != Tool.Image || _picture != null)
            && (!_isolate || _chosen.Count > 0);
        if (_tool == Tool.Cut && _cutBox) show = false; // the rectangle shows itself
        if (show && Raycast(at, IsTarget) is { } hit)
        {
            ShowDensity(hit);
            _preview = new BrushPreview
            {
                Active = true,
                Stamp = StampAt(hit),
                Color = _tool == Tool.Eraser || IsMaskTool(_tool) ? Vector3.One : new Vector3(_color.R, _color.G, _color.B) / 255,
                Picture = _tool == Tool.Image ? _picture : null,
                Opacity = (float)_opacity,
                Flip = _flip,
                Tint = _tint,
                NoEdge = _fromCamera && IsStamp(_tool)
            };
        }
        else if (!_preview.Active) return;
        else _preview.Active = false;
        _redraw = true;
    }

    private void StageLeft(object sender, MouseEventArgs e)
    {
        _preview.Active = false;
        _redraw = true;
    }

    // Left button paints or chooses; right and middle buttons move the camera.
    private void DragStart(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Stage);
        Stage.Focus();
        if (_painting || _dragging || _lineDrag >= 0 || _guideDrag != 0) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            if (PaintDown(at))
            {
                if (_painting || _dragging || _lineDrag >= 0 || _guideDrag != 0) Stage.CaptureMouse();
            }
            else if (e.ClickCount == 2 && Raycast(at, _ => true) == null) Recentre();
            else if (_tool == Tool.Navigate && Raycast(at, m => m.Diffuse != null) is { } part)
            {
                if (!_isolate) SetIsolate(true);
                TogglePart(part.Mesh);
            }
            return;
        }
        _last = at;
        Stage.CaptureMouse();
    }

    private void DragEnd(object sender, MouseButtonEventArgs e)
    {
        if ((_painting || _dragging || _lineDrag >= 0 || _guideDrag != 0) && e.ChangedButton != MouseButton.Left) return;
        PaintUp();
        Stage.ReleaseMouseCapture();
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Stage);
        if (_painting) { if (_boxFrom != null) BoxTo(p); else PaintMove(p); return; }
        if (_dragging) { DragObject(p); return; }
        if (_lineDrag >= 0) { LineDrag(p); return; }
        if (_guideDrag != 0) { GuideDrag(p); return; }
        if (!Stage.IsMouseCaptured) { Hover(p); return; }
        var delta = p - _last;
        _last = p;
        _preview.Active = false;
        if (e.MiddleButton == MouseButtonState.Pressed)
        {
            var right = new Vector3(MathF.Cos(_yaw), 0, -MathF.Sin(_yaw));
            var up = Vector3.Normalize(Vector3.Cross(right, -Offset()));
            _target += (up * (float)delta.Y - right * (float)delta.X) * (_distance * 0.0012f);
            _free = true;
        }
        else if (e.RightButton == MouseButtonState.Pressed)
        {
            var position = Eye;
            var look = _free && _firstPerson;
            var speed = look ? 0.5f : 1;
            _yaw -= (float)delta.X * 0.008f * speed;
            _pitch = Math.Clamp(_pitch + (float)delta.Y * 0.006f * speed, -1.4f, 1.4f);
            if (look) _target = position - Offset(); // first person: look around from where the camera is
        }
        _redraw = true;
    }

    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        var up = e.Delta > 0;
        var painting = _tool is not (Tool.Navigate or Tool.Picker or Tool.Transform or Tool.Bucket or Tool.Guide);
        if (Adjusting && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) != 0)
        {
            var factor = up ? 1.01f : 1 / 1.01f;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Edit(d => d with { Width = d.Width * factor, Height = d.Height * factor }, false);
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Edit(d => d with { Width = d.Width * factor }, false);
            else Edit(d => d with { Angle = d.Angle + (up ? 0.01745f : -0.01745f) }, false);
            e.Handled = true;
            return;
        }
        if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetSize(_size * (up ? 1.03 : 1 / 1.03));
        else if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _aspect = Math.Clamp(_aspect * (up ? 1.02f : 1 / 1.02f), 0.05f, 20);
        else if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) _angle += up ? 0.01745f : -0.01745f;
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _fov = Math.Clamp(_fov - (up ? 3 : -3), 3, 100);
        else if (_free && _firstPerson) _target += -Offset() / _distance * (up ? 0.35f : -0.35f);
        else _distance = Math.Clamp(_distance * (up ? 0.88f : 1.14f), 0.1f, 60);
        Hover(e.GetPosition(Stage));
        FillAdjust();
        _redraw = true;
        e.Handled = true;
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || _painting || _dragging) return;
        if (_lineDraft && (e.Key == Key.Escape || e.Key == Key.Enter || (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)))
        {
            if (e.Key == Key.Enter) ApplyLine();
            else CancelLine();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Adjusting || _paintLayer != null) Deselect();
            else if (IsStamp(_tool)) Disarm();
            e.Handled = true;
            return;
        }
        if (Adjusting)
        {
            var fast = Keyboard.Modifiers == ModifierKeys.Shift;
            var handled = true;
            if (e.Key == Key.Left) Nudge(-1, 0, fast);
            else if (e.Key == Key.Right) Nudge(1, 0, fast);
            else if (e.Key == Key.Up) Nudge(0, 1, fast);
            else if (e.Key == Key.Down) Nudge(0, -1, fast);
            else if (e.Key == Key.Delete) DeleteSelected();
            else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) DuplicateSelected();
            else handled = false;
            if (handled) { e.Handled = true; return; }
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.Z) Undo();
            else if (e.Key == Key.Y) Redo();
            else if (e.Key == Key.S) SaveSkin();
            else return;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (e.Key == Key.V) ToggleCamera();
            else if (e.Key == Key.B) SetTool(Tool.Brush);
            else if (e.Key == Key.X) SetTool(Tool.Eraser);
            else if (e.Key == Key.I) SetTool(Tool.Picker);
            else if (e.Key == Key.P) SetTool(Tool.Navigate);
            else if (e.Key == Key.T) SetTool(Tool.Transform);
            else if (e.Key == Key.O) SetTool(Tool.ObjectEraser);
            else if (e.Key == Key.C) SetTool(Tool.Cut);
            else if (e.Key == Key.G) SetTool(Tool.Bucket);
            else if (e.Key == Key.L) SetTool(Tool.Line);
            else if (e.Key == Key.H) SetTool(Tool.Guide);
            else if (e.Key == Key.Enter && _tool == Tool.Cut) FinishCut();
            else if (e.Key == Key.OemOpenBrackets) SetSize(_size * 0.87);
            else if (e.Key == Key.Oem6) SetSize(_size * 1.15);
            else return;
        }
        else return;
        e.Handled = true;
    }
}
