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
    private Point _lineA, _lineM, _lineB; // ends and the point the curve passes through
    private int _lineDrag = -1;           // 0 start, 1 middle, 2 end, 3 drawing a new one
    private bool _lineBent;

    private static Point Middle(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private bool LineDown(Point at)
    {
        if (_lineDraft)
        {
            foreach (var (point, kind) in new[] { (_lineM, 1), (_lineA, 0), (_lineB, 2) })
                if ((at - point).Length <= 11)
                {
                    _lineDrag = kind;
                    return true;
                }
            ApplyLine();
        }
        _lineA = _lineM = _lineB = at;
        _lineBent = false;
        _lineDraft = true;
        _lineDrag = 3;
        _preview.Active = false;
        _redraw = true;
        return true;
    }

    private void LineDrag(Point at)
    {
        if (_lineDrag == 1) (_lineM, _lineBent) = (at, true);
        else
        {
            var fixedEnd = _lineDrag == 0 ? _lineB : _lineA;
            // Shift holds the line level, upright or at 45 degrees.
            if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
            {
                var d = at - fixedEnd;
                var angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
                at = fixedEnd + new System.Windows.Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
            }
            if (_lineDrag == 0) _lineA = at;
            else _lineB = at;
            if (!_lineBent) _lineM = Middle(_lineA, _lineB);
        }
        _redraw = true;
    }

    private void LineRelease()
    {
        if (_lineDrag == 3 && (_lineB - _lineA).Length < 4) _lineDraft = false; // a click, not a line
        _lineDrag = -1;
        _redraw = true;
        DrawOptions();
    }

    private void CancelLine()
    {
        _lineDraft = false;
        _lineDrag = -1;
        _redraw = true;
        DrawOptions();
    }

    private void StraightenLine()
    {
        _lineBent = false;
        _lineM = Middle(_lineA, _lineB);
        _redraw = true;
    }

    private Point LineControl() => new(2 * _lineM.X - (_lineA.X + _lineB.X) / 2, 2 * _lineM.Y - (_lineA.Y + _lineB.Y) / 2);

    private void ApplyLine()
    {
        if (!_lineDraft) return;
        _lineDraft = false;
        _lineDrag = -1;
        _redraw = true;
        if (_renderer == null || !_session.ActiveLayer.Visible) return;
        var control = LineControl();
        var length = (control - _lineA).Length + (_lineB - control).Length;
        var steps = Math.Clamp((int)(length / 3), 1, 800);
        var segments = new List<Segment>();
        Vector3? last = null;
        _session.Begin();
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            var u = 1 - t;
            var p = new Point(u * u * _lineA.X + 2 * u * t * control.X + t * t * _lineB.X,
                u * u * _lineA.Y + 2 * u * t * control.Y + t * t * _lineB.Y);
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
        _changedSinceAutosave = true;
        FillLayers();
        DrawOptions();
    }

    private void DrawLineDraft()
    {
        if (_tool != Tool.Line || !_lineDraft) return;
        var depth = Raycast(_lineM, IsTarget) is { } hit ? Vector3.Distance(Eye, hit.Point) : _distance;
        var pixels = Stage.ActualWidth / 2 / Math.Tan(_fov * Math.PI / 360) / Math.Max(0.05, depth);
        var figure = new PathFigure { StartPoint = _lineA };
        figure.Segments.Add(new QuadraticBezierSegment(LineControl(), _lineB, true));
        var geometry = new PathGeometry(new[] { figure });
        Gizmo.Children.Add(new Path
        {
            Data = geometry, Stroke = new SolidColorBrush(_color), Opacity = 0.65,
            StrokeThickness = Math.Max(1, _size * pixels), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        Gizmo.Children.Add(new Path { Data = geometry, Stroke = Brushes.White, StrokeThickness = 1 });
        foreach (var point in new[] { _lineA, _lineM, _lineB }) Knob(point);
    }

    private void Knob(Point at)
    {
        var dot = new Ellipse { Width = 11, Height = 11, Fill = Brushes.White, Stroke = Ui.Brush(Ui.Accent), StrokeThickness = 2 };
        Canvas.SetLeft(dot, at.X - 5.5);
        Canvas.SetTop(dot, at.Y - 5.5);
        Gizmo.Children.Add(dot);
    }
}
