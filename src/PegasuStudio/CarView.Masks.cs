using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace PegasuStudio;

/// <summary>Painting on objects themselves: the object eraser and cutting out with the brush.</summary>
public partial class CarView
{
    private bool _cutOnPlace, _cutRemoves;
    private Tool _cutFrom = Tool.Transform;                 // where to go back to
    private Dictionary<Layer, List<Decal>>? _maskBefore;    // objects as they were when the stroke began
    private readonly HashSet<ObjectMask> _strokeMasks = new(); // copies this stroke may write on
    private bool _maskChanged;
    private bool _cutBox;                                   // cut by dragging a rectangle
    private System.Numerics.Vector2 _boxStart;              // first corner, in the object's own space
    private Decal? _boxFrom;                                // the object before the drag

    private static bool IsMaskTool(Tool tool) => tool is Tool.ObjectEraser or Tool.Cut;

    private void MaskToolChanged(Tool previous)
    {
        if (_tool == Tool.Cut && previous != Tool.Cut)
        {
            _cutFrom = previous == Tool.ObjectEraser ? Tool.Transform : previous;
            // The object last placed or selected, or the top one of the current layer.
            if (!Selected && _session.ActiveLayer.Objects.Count > 0)
                (_selectedLayer, _selectedIndex) = (_session.ActiveLayer, _session.ActiveLayer.Objects.Count - 1);
            _session.Caching = true;
            if (Selected) SetGhost((_selectedLayer!, _selectedIndex));
        }
        else if (previous == Tool.Cut && _tool != Tool.Cut) SetGhost(null);
        _session.Caching = IsMaskTool(_tool);
    }

    private void SetGhost((Layer Layer, int Index)? target)
    {
        var old = _session.Ghost;
        _session.Ghost = target;
        if (old is { } o && _session.Layers.Contains(o.Layer)) _session.Refresh(o.Layer);
        if (target is { } t) _session.Refresh(t.Layer);
        _redraw = true;
    }

    private void FinishCut()
    {
        if (_tool == Tool.Cut) SetTool(_cutFrom);
    }

    private void ClearMask()
    {
        PaintUp();
        if (_session.Ghost is not { } g || g.Index >= g.Layer.Objects.Count || g.Layer.Objects[g.Index].Mask == null) return;
        var list = g.Layer.Objects.ToList();
        list[g.Index] = list[g.Index] with { Mask = null };
        _session.SetObjects(g.Layer, list, L.T("Mostrar objeto inteiro", "Show the whole object"));
        _changedSinceAutosave = _redraw = true;
        FillLayers();
    }

    private bool MaskDown(Point at)
    {
        if (Raycast(at, IsTarget) is not { } hit) return false;
        if (_tool == Tool.Cut && (_session.Ghost is not { } g || !_session.Layers.Contains(g.Layer) || g.Index >= g.Layer.Objects.Count))
        {
            // Nothing chosen yet: the first click picks the object.
            if (Find(hit) is not { } found) return true;
            (_selectedLayer, _selectedIndex) = found;
            SetGhost(found);
            return true;
        }
        _maskBefore = new Dictionary<Layer, List<Decal>>();
        _strokeMasks.Clear();
        _maskChanged = false;
        _painting = true;
        var stamp = StampAt(hit);
        _lastPoint = stamp.Center;
        _lastPaint = _before = at;
        _trail.Clear();
        _preview.Active = false;
        _boxFrom = null;
        if (_tool == Tool.Cut && _cutBox && _session.Ghost is { } target)
        {
            _boxFrom = target.Layer.Objects[target.Index];
            _boxStart = OnObject(_boxFrom, stamp.Center);
            _maskBefore[target.Layer] = target.Layer.Objects.ToList();
            return true;
        }
        ApplyMask(new[] { new Segment(stamp.Center, stamp) });
        return true;
    }

    private void ApplyMask(IReadOnlyList<Segment> segments)
    {
        if (_maskBefore == null) return;
        if (_boxFrom != null)
        {
            if (segments.Count > 0) ApplyBox(segments[^1].Stamp.Center);
            return;
        }
        var cutting = _tool == Tool.Cut;
        var changed = new HashSet<Layer>();
        foreach (var layer in _session.Layers)
        {
            if (!layer.Visible) continue;
            for (var i = 0; i < layer.Objects.Count; i++)
            {
                if (cutting && !(_session.Ghost is { } g && g.Layer == layer && g.Index == i)) continue;
                var decal = layer.Objects[i];
                if (!decal.Visible) continue;
                foreach (var segment in segments)
                {
                    if (!ObjectMask.Reaches(decal, segment)) continue;
                    var mask = decal.Mask;
                    if (mask == null || !_strokeMasks.Contains(mask))
                    {
                        // A cut starts from nothing kept; erasing starts from everything showing.
                        mask = mask?.Clone() ?? ObjectMask.For(decal, cutting && !_cutRemoves ? (byte)0 : (byte)255);
                    }
                    if (!mask.Brush(decal, segment, (float)_hardness, (float)_opacity, !cutting || _cutRemoves)) continue;
                    if (!_maskBefore.ContainsKey(layer)) _maskBefore[layer] = layer.Objects.ToList();
                    if (_strokeMasks.Add(mask)) layer.Objects[i] = decal = decal with { Mask = mask };
                    changed.Add(layer);
                }
            }
        }
        foreach (var layer in changed) _session.Refresh(layer);
        if (changed.Count > 0) _maskChanged = _redraw = true;
    }

    private static System.Numerics.Vector2 OnObject(Decal decal, System.Numerics.Vector3 point)
    {
        var s = decal.ToStamp();
        var d = point - s.Center;
        return new(System.Numerics.Vector3.Dot(d, s.Right), System.Numerics.Vector3.Dot(d, s.Up));
    }

    // Keeps (or takes away) the rectangle between the first corner and this point.
    private void ApplyBox(System.Numerics.Vector3 point)
    {
        if (_session.Ghost is not { } g || _boxFrom is not { } source) return;
        var end = OnObject(source, point);
        var low = System.Numerics.Vector2.Min(_boxStart, end);
        var high = System.Numerics.Vector2.Max(_boxStart, end);
        var next = source;
        if (high.X - low.X > 0.004f && high.Y - low.Y > 0.004f) // a plain click changes nothing
        {
            var mask = source.Mask?.Clone() ?? ObjectMask.For(source, 255);
            float cellX = source.Width / mask.Width, cellY = source.Height / mask.Height;
            for (var y = 0; y < mask.Height; y++)
            {
                var bottom = y * cellY - source.Height / 2;
                var inY = Math.Clamp((MathF.Min(bottom + cellY, high.Y) - MathF.Max(bottom, low.Y)) / cellY, 0, 1);
                for (var x = 0; x < mask.Width; x++)
                {
                    var left = x * cellX - source.Width / 2;
                    var inside = inY * Math.Clamp((MathF.Min(left + cellX, high.X) - MathF.Max(left, low.X)) / cellX, 0, 1);
                    mask.Data[y * mask.Width + x] = (byte)(mask.Data[y * mask.Width + x] * (_cutRemoves ? 1 - inside : inside) + 0.5f);
                }
            }
            next = source with { Mask = mask };
            _maskChanged = true;
        }
        g.Layer.Objects[g.Index] = next;
        _session.Refresh(g.Layer);
        _redraw = true;
    }

    private void EndMaskStroke()
    {
        var before = _maskBefore!;
        _maskBefore = null;
        _boxFrom = null;
        _strokeMasks.Clear();
        if (!_maskChanged) return;
        _session.CommitObjects(before, ToolName(_tool));
        _changedSinceAutosave = true;
    }
}
