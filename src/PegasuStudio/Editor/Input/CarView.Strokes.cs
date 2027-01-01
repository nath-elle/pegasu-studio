using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PegasuStudio;

public partial class CarView
{
    private void Apply(IReadOnlyList<Segment> segments)
    {
        if (segments.Count == 0) return;
        if (IsMaskTool(_tool)) { ApplyMask(segments); return; }
        if ((_tool == Tool.Brush && _editableStroke) || _tool == Tool.Line) _strokePath.AddRange(segments);
        if (_mirror) segments = segments.Concat(segments.Select(s => Symmetry.Across(s))).ToList();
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
        if (Chosen is { Visible: false }) return true;

        if (_tool is Tool.Brush or Tool.Eraser)
        {
            var stamp = StampAt(hit);
            _strokePath.Clear();
            if (_tool == Tool.Eraser) AimEraser(hit);
            _session.Begin(_tool == Tool.Eraser ? null : PaintLayerFor());
            if (!_session.ActiveLayer.Visible) { _session.End(ToolName(_tool)); return true; }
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
}
