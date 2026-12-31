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
    // ---------- resolution ----------

    /// <summary>
    /// Prepares the painted textures again at another size. Images and shapes are drawn again from the
    /// originals, so they gain all the new detail. Brush paint is resized. The undo history starts over.
    /// </summary>
    public void Resize(Func<PaintDocument, PaintDocument?> make)
    {
        foreach (var name in Documents.Keys.ToList())
        {
            var old = Documents[name];
            var doc = make(old);
            if (doc == null || (doc.Width == old.Width && doc.Height == old.Height)) continue;
            doc.Changed = old.Changed;
            Documents[name] = doc;
            foreach (var layer in Layers)
            foreach (var buffers in new[] { layer.Data, layer.Top })
                if (buffers.TryGetValue(name, out var data))
                    buffers[name] = TileMap.From(doc.Width, doc.Height,
                        new Pixels(old.Width, old.Height, data.ToArray()).ResizePaint(doc.Width, doc.Height).Data);
        }
        foreach (var layer in Layers) { layer.Raster.Clear(); }
        ForgetDrawn();
        _history.Clear();
        Position = 0;
        foreach (var layer in Layers) Refresh(layer);
        Recompose();
    }

    // ---------- layers and history ----------

    public void Recompose(Layer? only = null)
    {
        foreach (var doc in Documents.Values)
            if (only == null || only.Has(doc.TextureName))
                doc.Compose(new Int32Rect(0, 0, doc.Width, doc.Height), Layers);
    }

    public void AddLayer(Layer layer, string label)
    {
        var step = new InsertStep(label, layer, Active + 1);
        step.Redo(this);
        Add(step);
    }

    public void RemoveActive(string label)
    {
        if (Layers.Count < 2) return;
        var step = new RemoveStep(label, ActiveLayer, Active);
        step.Redo(this);
        Add(step);
    }

    public void MoveActive(int by, string label)
    {
        int from = Active, to = from + by;
        if (to < 0 || to >= Layers.Count) return;
        var step = new MoveStep(label, from, to);
        step.Redo(this);
        Add(step);
    }

    internal void Insert(Layer layer, int at)
    {
        Layers.Insert(Math.Min(at, Layers.Count), layer);
        Active = Math.Min(at, Layers.Count - 1);
        Refresh(layer); // after opening a project its objects are not drawn yet
        Recompose(layer);
    }

    internal void Take(Layer layer, int active)
    {
        Layers.Remove(layer);
        Active = Math.Clamp(active, 0, Layers.Count - 1);
        Recompose(layer);
    }

    internal void Swap(int from, int to)
    {
        (Layers[from], Layers[to]) = (Layers[to], Layers[from]);
        Active = to;
        Recompose(Layers[to]);
    }

    internal void SetList(Layer layer, List<Decal> list)
    {
        layer.Objects.Clear();
        layer.Objects.AddRange(list);
        Refresh(layer);
    }
}
