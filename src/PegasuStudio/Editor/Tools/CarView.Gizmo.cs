using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PegasuStudio;

/// <summary>Handles around the selected object (resize, stretch, turn, mirror) and alignment guides.</summary>
public partial class CarView
{
    private enum Handle { None, Corner, Side, Top, Turn, Mirror }

    private Handle _handle;
    private int _handleX, _handleY;          // which corner or side
    private Decal? _handleFrom;              // the object when the handle was taken
    private Vector2 _handleStart;            // where, on the object's own plane
    private bool _snappedX, _snappedY;
    private readonly List<(Point At, Handle Kind, int X, int Y)> _handles = new();
    private Picture? _liveSource, _livePicture;
    private ObjectMask? _liveMask;
    private bool _liveFlip;

    private Point? ToScreen(Vector3 point)
    {
        var v = Vector4.Transform(new Vector4(point, 1), ViewProjection());
        if (v.W <= 0.01f) return null;
        return new Point((v.X / v.W + 1) / 2 * Stage.ActualWidth, (1 - v.Y / v.W) / 2 * Stage.ActualHeight);
    }

    // Where the mouse ray meets the plane of the object.
    private Vector3? OnPlane(Point at, Vector3 center, Vector3 normal)
    {
        if (!Matrix4x4.Invert(ViewProjection(), out var inverse)) return null;
        var x = (float)(2 * at.X / Stage.ActualWidth - 1);
        var y = (float)(1 - 2 * at.Y / Stage.ActualHeight);
        Vector3 Unproject(float z)
        {
            var v = Vector4.Transform(new Vector4(x, y, z, 1), inverse);
            return new Vector3(v.X, v.Y, v.Z) / v.W;
        }
        var origin = Unproject(0);
        var direction = Vector3.Normalize(Unproject(1) - origin);
        var facing = Vector3.Dot(direction, normal);
        if (MathF.Abs(facing) < 0.05f) return null;
        var t = Vector3.Dot(center - origin, normal) / facing;
        return t > 0 ? origin + direction * t : null;
    }

    private Vector2? Local(Point at, Decal decal)
    {
        if (OnPlane(at, decal.Center, decal.Normal) is not { } point) return null;
        return OnObject(decal, point);
    }

    private void DrawGizmo()
    {
        Gizmo.Children.Clear();
        _handles.Clear();
        DrawBeyond();
        DrawCut();
        DrawGuides();
        DrawLineDraft();
        // Projected from the camera: a flat frame, exactly as it looks on screen.
        if (IsStamp(_tool) && _preview.Active && _preview.Stamp.Deep) Frame2D(_preview.Stamp);
        if (_tool != Tool.Transform || SelectedDecal is not { } decal || Vector3.Dot(decal.Normal, Eye - decal.Center) <= 0) return;
        var s = decal.ToStamp();
        Func<GpuMesh, bool> onto = m => decal.Parts == null ? Paintable(m) : decal.Parts.Contains(_renderer!.Meshes.IndexOf(m));
        Point? Corner(float x, float y) => ToScreen(OnPaint(s, x, y, onto));
        if (ToScreen(s.Center) is not { } middle) return;

        if (_dragging && _handle is Handle.None)
        {
            // Level lines through the object: green across, purple upright.
            var right = Vector3.Normalize(Vector3.Cross(decal.Up, decal.Normal));
            void Guide(Vector3 along, string colour, bool snapped)
            {
                if (ToScreen(decal.Center + along * 0.2f) is not { } other) return;
                var d = other - middle;
                if (d.Length < 1) return;
                d.Normalize();
                Line(middle - d * 3000, middle + d * 3000, colour, snapped ? 2.5 : 1);
            }
            Guide(right, "#39E05A", _snappedY);
            Guide(decal.Up, "#B050E0", _snappedX);
        }

        if (Corner(-1, -1) is not { } bl || Corner(1, -1) is not { } br || Corner(1, 1) is not { } tr || Corner(-1, 1) is not { } tl) return;
        Frame2D(s, onto);

        void Dot(Point at, Handle kind, int x, int y, bool round)
        {
            var size = kind == Handle.Corner ? 11.0 : 9.0;
            Shape shape = round ? new Ellipse() : new Rectangle { RadiusX = 2, RadiusY = 2 };
            shape.Width = shape.Height = size;
            shape.Fill = Brushes.White;
            shape.Stroke = Ui.Brush(Ui.Accent);
            shape.StrokeThickness = 2;
            Canvas.SetLeft(shape, at.X - size / 2);
            Canvas.SetTop(shape, at.Y - size / 2);
            Gizmo.Children.Add(shape);
            _handles.Add((at, kind, x, y));
        }
        Point Between(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        var top = Between(tl, tr);
        var out_ = top - middle;
        if (out_.Length < 1) out_ = new System.Windows.Vector(0, -1);
        out_.Normalize();
        var turn = top + out_ * 30;
        Line(top, turn, "#FFFFFF", 1);

        foreach (var (at, x, y) in new[] { (bl, -1, -1), (br, 1, -1), (tr, 1, 1), (tl, -1, 1) }) Dot(at, Handle.Corner, x, y, false);
        foreach (var (at, x, y) in new[] { (Between(bl, br), 0, -1), (Between(br, tr), 1, 0), (top, 0, 1), (Between(bl, tl), -1, 0) })
            Dot(at, Handle.Side, x, y, false);

        void Round(Point at, Handle kind, string icon, string tip)
        {
            var border = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Ui.Brush("#F0182030"),
                BorderBrush = Brushes.White, BorderThickness = new Thickness(1),
                Child = Ui.Shape(icon, Brushes.White, 13)
            };
            Canvas.SetLeft(border, at.X - 12);
            Canvas.SetTop(border, at.Y - 12);
            Gizmo.Children.Add(border);
            _handles.Add((at, kind, 0, 0));
        }
        Round(turn, Handle.Turn, "M19,8 A8,8 0 1 0 20,13 M20,3 L20,9 L14,9", "");
        Round(turn + new System.Windows.Vector(32, 0), Handle.Mirror, "M12,3 L12,21 M9,7 L3,12 L9,17 Z M15,7 L21,12 L15,17 Z", "");
    }

    // Straight edges over a dark shadow, so they read on any paint.
    private void Frame2D(Stamp s, Func<GpuMesh, bool>? onto = null)
    {
        onto ??= Paintable;
        var outline = new PointCollection();
        var corners = new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) };
        // A projected object is followed along the bodywork; a flat one only needs its corners.
        var steps = !s.Deep ? 1 : _dragging ? 2 : 8;
        for (var side = 0; side < 4; side++)
        for (var i = 0; i < steps; i++)
        {
            var (ax, ay) = corners[side];
            var (bx, by) = corners[(side + 1) % 4];
            var t = (float)i / steps;
            if (ToScreen(OnPaint(s, ax + (bx - ax) * t, ay + (by - ay) * t, onto)) is not { } point) return;
            outline.Add(point);
        }
        foreach (var (colour, thickness) in new[] { ("#80000000", 3.0), ("#FFFFFF", 1.0) })
            Gizmo.Children.Add(new Polygon { Points = outline, Stroke = Ui.Brush(colour), StrokeThickness = thickness });
    }

    // Where a point of a projected object (-1..1 across and up) really lands on the car.
    private Vector3 OnPaint(in Stamp s, float x, float y, Func<GpuMesh, bool> onto)
    {
        var flat = s.Center + s.Right * (s.HalfWidth * x) + s.Up * (s.HalfHeight * y);
        if (!s.Deep) return flat;
        var from = flat + s.Normal * (s.Depth + 0.01f);
        return Cast(from, -s.Normal, onto) is { } hit && MathF.Abs(Vector3.Dot(hit.Point - s.Center, s.Normal)) <= s.Depth
            ? hit.Point : flat;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Picture, BitmapSource> _onScreen = new();

    // The whole picture drawn flat over the view, so what passes the bodywork can be seen too.
    private void Overlay(Stamp s, Picture picture, bool flip, double opacity)
    {
        Point? Corner(float x, float y) => ToScreen(s.Center + s.Right * (s.HalfWidth * x) + s.Up * (s.HalfHeight * y));
        var side = flip ? -1f : 1f;
        if (Corner(-side, 1) is not { } topLeft || Corner(side, 1) is not { } topRight || Corner(-side, -1) is not { } bottomLeft) return;
        if (!_onScreen.TryGetValue(picture, out var bitmap))
        {
            var level = picture.Levels.First(l => Math.Max(l.Width, l.Height) <= 1024);
            bitmap = BitmapSource.Create(level.Width, level.Height, 96, 96, PixelFormats.Bgra32, null, level.Data, level.Width * 4);
            _onScreen.Add(picture, bitmap);
        }
        double w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        Gizmo.Children.Add(new Image
        {
            Source = bitmap, Width = w, Height = h, Stretch = Stretch.Fill, Opacity = opacity,
            RenderTransform = new MatrixTransform((topRight.X - topLeft.X) / w, (topRight.Y - topLeft.Y) / w,
                (bottomLeft.X - topLeft.X) / h, (bottomLeft.Y - topLeft.Y) / h, topLeft.X, topLeft.Y)
        });
    }

    private void DrawBeyond()
    {
        if (!Settings.Current.ShowBeyond) return;
        if (_tool == Tool.Transform && SelectedDecal is { Shape: Tool.Image, Visible: true } d
            && Vector3.Dot(d.Normal, Vector3.Normalize(Eye - d.Center)) > (d.Camera ? 0.97f : 0) && PictureOf(d.Asset, d.Look, 1024) is { } selected)
            Overlay(d.ToStamp(), selected, d.Flip, 0.35);
        else if (_tool == Tool.Image && _preview.Active && _picture != null)
            Overlay(_preview.Stamp, _picture, _preview.Flip, 0.35);
    }

    // While cutting: the whole object faintly, its border, and the rectangle being dragged.
    private void DrawCut()
    {
        if (_tool != Tool.Cut || _session.Ghost is not { } g || !_session.Layers.Contains(g.Layer) || g.Index >= g.Layer.Objects.Count) return;
        var decal = g.Layer.Objects[g.Index];
        if (Vector3.Dot(decal.Normal, Eye - decal.Center) <= 0) return;
        var s = decal.ToStamp();
        if (decal.Shape == Tool.Image && PictureOf(decal.Asset, decal.Look, 1024) is { } picture) Overlay(s, picture, decal.Flip, 0.25);
        Point? At(float x, float y) => ToScreen(s.Center + s.Right * x + s.Up * y);
        void Box(System.Numerics.Vector2 a, System.Numerics.Vector2 b, string colour, string? fill)
        {
            if (At(a.X, a.Y) is not { } p || At(b.X, a.Y) is not { } q || At(b.X, b.Y) is not { } r || At(a.X, b.Y) is not { } t) return;
            var shape = new Polygon { Points = new PointCollection { p, q, r, t }, Stroke = Ui.Brush(colour), StrokeThickness = 1.5 };
            if (fill != null) shape.Fill = Ui.Brush(fill);
            else shape.StrokeDashArray = new DoubleCollection { 4, 3 };
            Gizmo.Children.Add(shape);
        }
        var half = new System.Numerics.Vector2(s.HalfWidth, s.HalfHeight);
        Box(-half, half, "#FFFFFF", null);
        if (_boxFrom != null) Box(_boxStart, _boxEnd, _cutRemoves ? "#FF5A5A" : "#39E05A", _cutRemoves ? "#40FF5A5A" : "#4039E05A");
    }

    private void Line(Point a, Point b, string colour, double thickness) =>
        Gizmo.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = Ui.Brush(colour), StrokeThickness = thickness });

    // Press on a handle of the selected object.
    private bool GrabHandle(Point at)
    {
        CommitDraft();
        if (SelectedDecal is not { } decal) return false;
        DrawGizmo();
        var found = _handles.Where(h => (h.At - at).Length <= (h.Kind is Handle.Turn or Handle.Mirror ? 14 : 9))
            .OrderBy(h => (h.At - at).Length).ToList();
        if (found.Count == 0) return false;
        var (_, kind, x, y) = found[0];
        if (kind == Handle.Mirror)
        {
            Edit(d => d with { Flip = !d.Flip }, true);
            return true;
        }
        if (Local(at, decal) is not { } start) return true;
        (_handle, _handleX, _handleY, _handleFrom, _handleStart) = (kind, x, y, decal, start);
        _dragFrom = at;
        _dragging = true;
        _moved = false;
        return true;
    }

    private void DragHandle(Point at)
    {
        if (_handleFrom is not { } source || Local(at, source) is not { } now) return;
        Decal next;
        if (_handle == Handle.Turn)
        {
            var angle = source.Angle + MathF.Atan2(now.Y, now.X) - MathF.Atan2(_handleStart.Y, _handleStart.X);
            if (Settings.Current.Snap)
            {
                var step = MathF.PI / 4;
                var nearest = MathF.Round(angle / step) * step;
                if (MathF.Abs(angle - nearest) < 4 * MathF.PI / 180) angle = nearest;
            }
            next = source with { Angle = MathF.IEEERemainder(angle, MathF.Tau) };
        }
        else if (_handle == Handle.Corner)
        {
            var factor = now.Length() / MathF.Max(0.001f, _handleStart.Length());
            factor = Math.Clamp(factor, 0.01f / MathF.Max(source.Width, source.Height), 20 / MathF.Max(source.Width, source.Height));
            next = source with { Width = source.Width * factor, Height = source.Height * factor };
        }
        else
        {
            next = _handleX != 0
                ? source with { Width = Math.Clamp(source.Width + 2 * _handleX * (now.X - _handleStart.X), 0.005f, 20) }
                : source with { Height = Math.Clamp(source.Height + 2 * _handleY * (now.Y - _handleStart.Y), 0.005f, 20) };
        }
        _draft = next;
        Lift();
        _redraw = true; // the adjust window is refreshed when the handle is let go
    }

    // Lines an object being moved up with the others and with the middle of the car.
    private Vector3 Snapped(Vector3 center, Vector3 normal, Vector3 up)
    {
        _snappedX = _snappedY = false;
        if (!Settings.Current.Snap) return center;
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        var metresPerPixel = Vector3.Distance(Eye, center) * 2 * MathF.Tan(_fov * MathF.PI / 360) / (float)Math.Max(1, Stage.ActualWidth);
        var near = metresPerPixel * 8;
        float bestX = near, bestY = near, shiftX = 0, shiftY = 0;
        for (var l = 0; l < _session.Layers.Count; l++)
        for (var i = 0; i < _session.Layers[l].Objects.Count; i++)
        {
            var other = _session.Layers[l].Objects[i];
            if (!_session.Layers[l].Visible || !other.Visible || (_session.Layers[l] == _selectedLayer && i == _selectedIndex)
                || Vector3.Dot(other.Normal, normal) < 0.9f) continue;
            float x = Vector3.Dot(other.Center - center, right), y = Vector3.Dot(other.Center - center, up);
            if (MathF.Abs(x) < bestX) (bestX, shiftX, _snappedX) = (MathF.Abs(x), x, true);
            if (MathF.Abs(y) < bestY) (bestY, shiftY, _snappedY) = (MathF.Abs(y), y, true);
        }
        center += right * shiftX + up * shiftY;
        // Middle of hood, roof and bumpers.
        if (!_snappedX && MathF.Abs(normal.X) < 0.5f && MathF.Abs(right.X) > 0.7f && MathF.Abs(center.X) < near)
        {
            center.X = 0;
            _snappedX = true;
        }
        return center;
    }

    // While an object changes, its old pixels leave the textures and only the live copy shows.
    private void Lift()
    {
        if (_session.Lifted != null || !Selected) return;
        _session.Lifted = (_selectedLayer!, _selectedIndex);
        _session.Refresh(_selectedLayer!);
    }

    // The picture of the live copy, with its erased and cut parts applied.
    private Picture? LivePicture(Decal decal)
    {
        if (decal.Shape != Tool.Image || PictureOf(decal.Asset, decal.Look, _draft == null ? 4096 : 1024) is not { } picture) return null;
        if (_draft == null || decal.Mask is not { } mask) return picture;
        if (_liveSource == picture && _liveMask == mask && _liveFlip == decal.Flip) return _livePicture;
        var level = picture.Levels[0];
        while (Math.Max(level.Width, level.Height) > 2048) level = ImageFiles.Half(level);
        var data = (byte[])level.Data.Clone();
        for (var y = 0; y < level.Height; y++)
        for (var x = 0; x < level.Width; x++)
        {
            var u = (x + 0.5f) / level.Width;
            var at = (y * level.Width + x) * 4 + 3;
            data[at] = (byte)(data[at] * mask.Sample(decal.Flip ? 1 - u : u, 1 - (y + 0.5f) / level.Height) + 0.5f);
        }
        if (_livePicture != null) _renderer?.Forget(_livePicture);
        (_liveSource, _liveMask, _liveFlip) = (picture, mask, decal.Flip);
        return _livePicture = new Picture(picture.Id, picture.File, new Pixels(level.Width, level.Height, data));
    }
}
