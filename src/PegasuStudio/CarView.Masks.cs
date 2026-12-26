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
        ApplyMask(new[] { new Segment(stamp.Center, stamp) });
        return true;
    }

    private void ApplyMask(IReadOnlyList<Segment> segments)
    {
        if (_maskBefore == null) return;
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

    private void EndMaskStroke()
    {
        var before = _maskBefore!;
        _maskBefore = null;
        _strokeMasks.Clear();
        if (!_maskChanged) return;
        _session.CommitObjects(before, ToolName(_tool));
        _changedSinceAutosave = true;
    }
}
