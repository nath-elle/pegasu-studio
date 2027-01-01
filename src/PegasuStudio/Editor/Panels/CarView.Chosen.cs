using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>
/// The layer chosen in the panel. While there is one, everything new goes into it. With none, each object
/// gets a layer of its own and brush strokes share the paint layer on top.
/// </summary>
public partial class CarView
{
    private Layer? _chosenLayer;
    private readonly List<UIElement> _needsLayer = new(); // controls that act on the chosen layer

    private Layer? Chosen => _chosenLayer != null && _session.Layers.Contains(_chosenLayer) ? _chosenLayer : null;

    private void ChooseLayer(Layer? layer)
    {
        _chosenLayer = layer;
        if (layer != null) _session.Active = _session.Layers.IndexOf(layer);
        FillLayers();
    }

    private static bool HasPaint(Layer layer) => layer.Data.Values.Any(m => m.Painted()) || layer.Top.Values.Any(m => m.Painted());

    private static bool Empty(Layer layer) => layer.Visible && layer.Objects.Count == 0 && !HasPaint(layer);

    // Makes the layer a stroke or fill goes to the active one; returns a new layer when one is needed.
    private Layer? PaintLayerFor()
    {
        if (Chosen is { } chosen)
        {
            _session.Active = _session.Layers.IndexOf(chosen);
            return null;
        }
        _session.Active = _session.Layers.Count - 1;
        var top = _session.ActiveLayer;
        if (top.Visible && top.Objects.Count == 0) return null;
        return new Layer { Name = L.T("Pintura ", "Paint ") + (_session.Layers.Count + 1), Icon = Tool.Brush, Color = Argb(_color) };
    }

    // With no layer chosen the eraser works on the paint under the mouse.
    private void AimEraser(in Hit hit)
    {
        var layer = Chosen ?? PaintAt(hit) ?? _session.Layers.LastOrDefault(l => l.Visible && HasPaint(l));
        if (layer != null) _session.Active = _session.Layers.IndexOf(layer);
    }
}
