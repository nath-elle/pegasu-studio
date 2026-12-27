using System.Collections.Generic;
using System.Windows;

namespace PegasuStudio;

// One step of undo and redo, kept as plain data so that it is saved inside projects.
public abstract record Step(string Label)
{
    public abstract void Undo(PaintSession session);
    public abstract void Redo(PaintSession session);
}

/// <summary>Pixels of one tile before and after a brush stroke.</summary>
public sealed record Piece(string Texture, bool Top, Int32Rect Area, byte[] Old, byte[] New);

public sealed record PaintStep(string Label, Layer Layer, bool Added, int At, List<Piece> Pieces) : Step(Label)
{
    public override void Undo(PaintSession session) => session.Apply(this, false);
    public override void Redo(PaintSession session) => session.Apply(this, true);
}

public sealed record InsertStep(string Label, Layer Layer, int At) : Step(Label)
{
    public override void Undo(PaintSession session) => session.Take(Layer, At - 1);
    public override void Redo(PaintSession session) => session.Insert(Layer, At);
}

public sealed record RemoveStep(string Label, Layer Layer, int At) : Step(Label)
{
    public override void Undo(PaintSession session) => session.Insert(Layer, At);
    public override void Redo(PaintSession session) => session.Take(Layer, At);
}

public sealed record MoveStep(string Label, int From, int To) : Step(Label)
{
    public override void Undo(PaintSession session) => session.Swap(To, From);
    public override void Redo(PaintSession session) => session.Swap(From, To);
}

public sealed record ObjectChange(Layer Layer, List<Decal> Before, List<Decal> After);

public sealed record ObjectsStep(string Label, List<ObjectChange> Changes) : Step(Label)
{
    public override void Undo(PaintSession session)
    {
        foreach (var c in Changes) session.SetList(c.Layer, c.Before);
    }

    public override void Redo(PaintSession session)
    {
        foreach (var c in Changes) session.SetList(c.Layer, c.After);
    }
}
