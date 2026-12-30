using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public sealed partial class PaintSession
{
    /// <summary>Replaces the objects of a layer, as one history step.</summary>
    public void SetObjects(Layer layer, IEnumerable<Decal> next, string label)
    {
        var change = new ObjectChange(layer, layer.Objects.ToList(), next.ToList());
        SetList(layer, change.After);
        Add(new ObjectsStep(label, new List<ObjectChange> { change }));
    }

    /// <summary>A new layer that arrives with objects in it.</summary>
    public void AddObjectLayer(Layer layer, string label) => AddLayer(layer, label);

    private static long Weight(Step step) => step is PaintStep paint ? paint.Pieces.Sum(p => p.Bytes) : 0;

    private void Add(Step step)
    {
        _history.RemoveRange(Position, _history.Count - Position);
        _history.Add(step);
        // Undo must not eat the memory: many steps, or fewer when they are huge.
        while (_history.Count > 1 && (_history.Count > 60 || _history.Sum(Weight) > 256L << 20)) _history.RemoveAt(0);
        Position = _history.Count;
        Unsaved = true;
    }

    public void GoTo(int position)
    {
        position = Math.Clamp(position, 0, _history.Count);
        while (Position > position) { _history[--Position].Undo(this); Unsaved = true; }
        while (Position < position) { _history[Position++].Redo(this); Unsaved = true; }
        Active = Math.Clamp(Active, 0, Layers.Count - 1);
    }
}
