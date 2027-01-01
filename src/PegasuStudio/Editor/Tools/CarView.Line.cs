using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PegasuStudio;

/// <summary>Straight lines that can be bent before they are painted. Drawn on screen, then laid on the car.</summary>
public partial class CarView
{
    private bool _lineDraft;
    private Vector3 _anchorA, _anchorM, _anchorB; // ends and the point the curve passes through, on the car
    private int _lineDrag = -1;           // 0 start, 1 middle, 2 end, 3 drawing a new one
    private bool _lineBent;
    private bool _editingLine;            // the draft came from a line already on the car
    private readonly StackPanel _editCurve = new();

    private static Point Middle(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private Point LineA => ToScreen(_anchorA) ?? default;
    private Point LineM => ToScreen(_anchorM) ?? default;
    private Point LineB => ToScreen(_anchorB) ?? default;

    // The point of the car under the mouse; off the car, a point at the same depth as the reference.
    private Vector3 Anchor(Point at, Vector3 reference) =>
        Raycast(at, Paintable)?.Point ?? OnPlane(at, reference, Vector3.Normalize(-Offset())) ?? reference;

    private bool LineDown(Point at)
    {
        if (_lineDraft)
        {
            foreach (var (point, kind) in new[] { (LineM, 1), (LineA, 0), (LineB, 2) })
                if ((at - point).Length <= 11)
                {
                    _lineDrag = kind;
                    return true;
                }
            ApplyLine();
        }
        _anchorA = _anchorM = _anchorB = Anchor(at, Eye + Vector3.Normalize(-Offset()) * (float)_distance);
        _lineBent = false;
        _lineDraft = true;
        _lineDrag = 3;
        _preview.Active = false;
        _redraw = true;
        return true;
    }

    private void LineDrag(Point at)
    {
        if (_lineDrag == 1) (_anchorM, _lineBent) = (Anchor(at, _anchorM), true);
        else
        {
            var fixedEnd = _lineDrag == 0 ? LineB : LineA;
            // Shift holds the line level, upright or at 45 degrees.
            if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
            {
                var d = at - fixedEnd;
                var angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
                at = fixedEnd + new System.Windows.Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
            }
            if (_lineDrag == 0) _anchorA = Anchor(at, _anchorA);
            else _anchorB = Anchor(at, _anchorB);
            if (!_lineBent) _anchorM = Anchor(Middle(LineA, LineB), (_anchorA + _anchorB) / 2);
        }
        _redraw = true;
    }

    private void LineRelease()
    {
        if (_lineDrag == 3 && (LineB - LineA).Length < 4) _lineDraft = false; // a click, not a line
        _lineDrag = -1;
        _redraw = true;
        DrawOptions();
    }

    private void CancelLine()
    {
        _lineDraft = false;
        _lineDrag = -1;
        _redraw = true;
        // The line being bent again had been taken off the car: it goes back.
        if (_editingLine)
        {
            _editingLine = false;
            Undo();
        }
        DrawOptions();
    }

    private void StraightenLine()
    {
        _lineBent = false;
        _anchorM = Anchor(Middle(LineA, LineB), (_anchorA + _anchorB) / 2);
        _redraw = true;
    }

    private Point LineControl()
    {
        Point a = LineA, m = LineM, b = LineB;
        return new Point(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2);
    }

    // Takes a line off the car and shows its points again.
    private void EditCurve()
    {
        CommitDraft();
        if (SelectedDecal is not { Curve: { } c } d) return;
        var s = d.ToStamp();
        Vector3 On(int at) => s.Center + s.Right * (c[at] * d.Width * (d.Flip ? -1 : 1)) + s.Up * (c[at + 1] * d.Height);
        var (a, m, b) = (On(0), On(2), On(4));
        var paired = d.Pair != null && !d.Loose;
        var size = c[6] * d.Height;
        DeleteSelected();
        SetTool(Tool.Line);
        _mirror = paired;
        _size = Math.Clamp(size, 0.001, 20);
        _opacity = d.Opacity;
        _fx = d.Fx ?? new Effects();
        SetColor(System.Windows.Media.Color.FromRgb((byte)(d.Color >> 16), (byte)(d.Color >> 8), (byte)d.Color), false);
        (_anchorA, _anchorM, _anchorB) = (a, m, b);
        _lineDraft = _lineBent = _editingLine = true;
        _lineDrag = -1;
        _redraw = true;
        DrawOptions();
        FillAdjust();
    }

    private void ApplyLine()
    {
        if (!_lineDraft) return;
        _lineDraft = false;
        _editingLine = false;
        _lineDrag = -1;
        _redraw = true;
        if (_renderer == null || !_session.ActiveLayer.Visible) return;
        Point from_ = LineA, to = LineB;
        var control = LineControl();
        var length = (control - from_).Length + (to - control).Length;
        var steps = Math.Clamp((int)(length / 3), 1, 800);
        var segments = new List<Segment>();
        Vector3? last = null;
        _strokePath.Clear();
        var before = _session.Position > 0 ? _session.History[_session.Position - 1] : null;
        _session.Begin(PaintLayerFor());
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            var u = 1 - t;
            var p = new Point(u * u * from_.X + 2 * u * t * control.X + t * t * to.X,
                u * u * from_.Y + 2 * u * t * control.Y + t * t * to.Y);
            if (Raycast(p, IsTarget) is not { } hit) { last = null; continue; }
            var stamp = StampAt(hit);
            var from = last is { } point && Vector3.Distance(point, stamp.Center) < 0.3f ? point : stamp.Center;
            segments.Add(new Segment(from, stamp));
            last = stamp.Center;
            // Short runs keep the area searched for each one small.
            if (segments.Count >= 12) { Apply(segments.ToArray()); segments.Clear(); }
        }
        Apply(segments);
        _session.End(ToolName(Tool.Line));
        // The painted line becomes an object: it can be moved, mirrored, erased and bent again.
        if (_session.Position > 0 && _session.History[_session.Position - 1] != before)
            StrokeToObject(ToolName(Tool.Line), (_anchorA, _anchorM, _anchorB));
        _changedSinceAutosave = true;
        FillLayers();
        DrawOptions();
    }

    private void DrawLineDraft()
    {
        if (_tool != Tool.Line || !_lineDraft) return;
        var depth = Raycast(LineM, IsTarget) is { } hit ? Vector3.Distance(Eye, hit.Point) : _distance;
        var pixels = Stage.ActualWidth / 2 / Math.Tan(_fov * Math.PI / 360) / Math.Max(0.05, depth);
        var figure = new PathFigure { StartPoint = LineA };
        figure.Segments.Add(new QuadraticBezierSegment(LineControl(), LineB, true));
        var geometry = new PathGeometry(new[] { figure });
        Gizmo.Children.Add(new Path
        {
            Data = geometry, Stroke = new SolidColorBrush(_color), Opacity = 0.65,
            StrokeThickness = Math.Max(1, _size * pixels), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        Gizmo.Children.Add(new Path { Data = geometry, Stroke = Brushes.White, StrokeThickness = 1 });
        foreach (var point in new[] { LineA, LineM, LineB }) Knob(point);
    }

    private void Knob(Point at)
    {
        var dot = new Ellipse { Width = 11, Height = 11, Fill = Brushes.White, Stroke = Ui.Brush(Ui.Accent), StrokeThickness = 2 };
        Canvas.SetLeft(dot, at.X - 5.5);
        Canvas.SetTop(dot, at.Y - 5.5);
        Gizmo.Children.Add(dot);
    }
}
