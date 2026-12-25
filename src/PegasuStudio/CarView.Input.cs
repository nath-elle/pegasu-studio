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
    private bool _isolate, _painting, _shapeLayer = true;
    private GpuMesh? _selected;
    private BrushPreview _preview;
    private Vector3? _lastPoint;
    private Point _lastPaint;
    private float _aspect = 1, _angle;
    private double _size = 0.12, _hardness = 0.85, _opacity = 1;
    private readonly HashSet<string> _unsupported = new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct Hit(GpuMesh Mesh, Vector3 Point, Vector3 Normal, Vector2 Uv);

    private bool Paintable(GpuMesh m) => m.Diffuse != null && m.Kind != 2 && !m.Tiled;
    private bool IsTarget(GpuMesh m) => _isolate ? m == _selected : Paintable(m);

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
        var direction = Vector3.Normalize(Unproject(1) - origin);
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
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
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
                    mesh.Uvs[a] * w + mesh.Uvs[b] * u + mesh.Uvs[c] * v);
            }
        }
        return hit;
    }

    // Upright as seen from the camera, flat against the surface.
    private Stamp StampAt(in Hit hit)
    {
        var forward = Vector3.Normalize(-Offset());
        var normal = Vector3.Dot(hit.Normal, forward) > 0 ? -hit.Normal : hit.Normal;
        var side = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var cameraUp = Vector3.Cross(side, forward);
        var up = cameraUp - normal * Vector3.Dot(cameraUp, normal);
        up = up.LengthSquared() < 1e-4f ? Vector3.Normalize(Vector3.Cross(normal, side)) : Vector3.Normalize(up);
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        var shape = _tool is Tool.Brush or Tool.Eraser ? Tool.Circle : _tool;
        var half = (float)_size / 2;
        var width = half;
        if (shape != _tool) return new Stamp(hit.Point, normal, right, up, shape, half, half);
        if (_angle != 0)
        {
            var turn = System.Numerics.Quaternion.CreateFromAxisAngle(normal, _angle);
            up = Vector3.Transform(up, turn);
            right = Vector3.Transform(right, turn);
        }
        if (shape != Tool.Square) width = half * _aspect * (shape == Tool.Rectangle ? 1.6f : 1);
        return new Stamp(hit.Point, normal, right, up, shape, width, half);
    }

    // The textures a stamp would reach, with the parts that use each one.
    private IEnumerable<(PaintDocument, List<GpuMesh>)> Targets(Stamp stamp, Vector3 from)
    {
        if (_renderer == null) yield break;
        var reach = new Vector3(MathF.Sqrt(stamp.HalfWidth * stamp.HalfWidth + stamp.HalfHeight * stamp.HalfHeight));
        var low = Vector3.Min(from, stamp.Center) - reach;
        var high = Vector3.Max(from, stamp.Center) + reach;
        var groups = _renderer.Meshes.Where(m => IsTarget(m) && m.Diffuse != null
                && m.Max.X >= low.X && m.Min.X <= high.X && m.Max.Y >= low.Y && m.Min.Y <= high.Y
                && m.Max.Z >= low.Z && m.Min.Z <= high.Z)
            .GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var meshes = group.ToList();
            if (!_session.Documents.ContainsKey(group.Key) && !meshes.Any(m => Near(m.Mesh, low, high, stamp))) continue;
            if (DocumentFor(group.Key) is { } doc) yield return (doc, meshes);
        }
    }

    // Avoids preparing textures of parts that only have a bounding box in range.
    private static bool Near(Kn5Mesh mesh, Vector3 low, Vector3 high, in Stamp stamp)
    {
        for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
        {
            Vector3 a = mesh.Positions[mesh.Indices[i]], b = mesh.Positions[mesh.Indices[i + 1]], c = mesh.Positions[mesh.Indices[i + 2]];
            var min = Vector3.Min(a, Vector3.Min(b, c));
            var max = Vector3.Max(a, Vector3.Max(b, c));
            if (max.X < low.X || min.X > high.X || max.Y < low.Y || min.Y > high.Y || max.Z < low.Z || min.Z > high.Z) continue;
            var radius = (max - min).Length();
            if (MathF.Abs(Vector3.Dot((a + b + c) / 3 - stamp.Center, stamp.Normal)) <= stamp.Depth + radius) return true;
        }
        return false;
    }

    private void Apply(in Stamp stamp, Vector3 from)
    {
        foreach (var (doc, meshes) in Targets(stamp, from).ToList())
            _session.Paint(doc, meshes, stamp, from, _color, (float)_opacity,
                _tool is Tool.Brush or Tool.Eraser ? (float)_hardness : 1, _tool == Tool.Eraser);
        _redraw = true;
    }

    private bool PaintDown(Point at)
    {
        if (_tool == Tool.Navigate || _renderer == null) return false;
        if (_tool == Tool.Picker)
        {
            if (Raycast(at, m => m.Diffuse != null) is { } picked && DocumentFor(picked.Mesh.Diffuse!) is { } source)
                SetColor(source.Sample(picked.Uv), true);
            return true;
        }
        // Isolating with nothing chosen: the first click chooses the part.
        if (_isolate && _selected == null)
        {
            if (Raycast(at, m => m.Diffuse != null) is { } part) SelectPart(part.Mesh);
            return true;
        }
        if (Raycast(at, IsTarget) is not { } hit) return false;
        if (!_session.ActiveLayer.Visible) return true;

        var stamp = StampAt(hit);
        if (_tool is Tool.Brush or Tool.Eraser)
        {
            _session.Begin();
            _painting = true;
            _lastPoint = stamp.Center;
            _lastPaint = at;
            Apply(stamp, stamp.Center);
        }
        else
        {
            var layer = _shapeLayer
                ? new Layer { Name = $"{ToolName(_tool)} {_session.Layers.Count}", Icon = _tool, Color = Argb(_color) }
                : null;
            _session.Begin(layer);
            Apply(stamp, stamp.Center);
            _session.End(ToolName(_tool));
            _changedSinceAutosave = true;
            _preview.Active = false;
            FillLayers();
        }
        return true;
    }

    private void PaintMove(Point at)
    {
        // Follows the surface between two mouse positions.
        var steps = Math.Clamp((int)((at - _lastPaint).Length / 10), 1, 24);
        for (var i = 1; i <= steps; i++)
        {
            var point = _lastPaint + (at - _lastPaint) * i / steps;
            if (Raycast(point, IsTarget) is not { } hit) { _lastPoint = null; continue; }
            var stamp = StampAt(hit);
            var from = _lastPoint is { } last && Vector3.Distance(last, stamp.Center) < 0.5f ? last : stamp.Center;
            Apply(stamp, from);
            _lastPoint = stamp.Center;
        }
        _lastPaint = at;
        Hover(at);
    }

    private void PaintUp()
    {
        if (!_painting) return;
        _painting = false;
        _lastPoint = null;
        _session.End(ToolName(_tool));
        _changedSinceAutosave = true;
        FillLayers();
    }

    // Shows where the brush or shape will land.
    private void Hover(Point at)
    {
        var show = _tool is not (Tool.Navigate or Tool.Picker) && (!_isolate || _selected != null);
        if (show && Raycast(at, IsTarget) is { } hit)
            _preview = new BrushPreview
            {
                Active = true,
                Stamp = StampAt(hit),
                Color = _tool == Tool.Eraser ? Vector3.One : new Vector3(_color.R, _color.G, _color.B) / 255
            };
        else if (!_preview.Active) return;
        else _preview.Active = false;
        _redraw = true;
    }

    private void StageLeft(object sender, MouseEventArgs e)
    {
        _preview.Active = false;
        _redraw = true;
    }

    private void DragStart(object sender, MouseButtonEventArgs e)
    {
        _last = _down = e.GetPosition(Stage);
        Stage.Focus();
        if (e.ChangedButton == MouseButton.Left && PaintDown(_last))
        {
            if (_painting) Stage.CaptureMouse();
            return;
        }
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && Raycast(_last, _ => true) == null)
        {
            Recentre();
            return;
        }
        Stage.CaptureMouse();
    }

    private void DragEnd(object sender, MouseButtonEventArgs e)
    {
        if (_painting)
        {
            PaintUp();
            Stage.ReleaseMouseCapture();
            return;
        }
        var click = _tool == Tool.Navigate && Stage.IsMouseCaptured && e.ChangedButton == MouseButton.Left
            && (e.GetPosition(Stage) - _down).Length < 4;
        Stage.ReleaseMouseCapture();
        if (click) SelectPart(Raycast(e.GetPosition(Stage), _ => true)?.Mesh);
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Stage);
        if (_painting) { PaintMove(p); return; }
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
        else if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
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
        var painting = _tool is not (Tool.Navigate or Tool.Picker);
        if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetSize(_size * (up ? 1.15 : 0.87));
        else if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _aspect = Math.Clamp(_aspect * (up ? 1.12f : 0.89f), 0.05f, 20);
        else if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) _angle += up ? 0.1309f : -0.1309f;
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _fov = Math.Clamp(_fov - (up ? 3 : -3), 3, 100);
        else if (_free && _firstPerson) _target += -Offset() / _distance * (up ? 0.35f : -0.35f);
        else _distance = Math.Clamp(_distance * (up ? 0.88f : 1.14f), 0.1f, 60);
        Hover(e.GetPosition(Stage));
        _redraw = true;
        e.Handled = true;
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || _painting) return;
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
            else if (e.Key == Key.M) SetTool(Tool.Navigate);
            else if (e.Key == Key.OemOpenBrackets) SetSize(_size * 0.87);
            else if (e.Key == Key.Oem6) SetSize(_size * 1.15);
            else return;
        }
        else return;
        e.Handled = true;
    }
}
