using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Windows;

namespace PegasuStudio;

// One step of undo and redo, kept as plain data so that it is saved inside projects.
public abstract record Step(string Label)
{
    public abstract void Undo(PaintSession session);
    public abstract void Redo(PaintSession session);
}

/// <summary>Pixels of one tile before and after a brush stroke, kept compressed: paint packs very well.</summary>
public sealed class Piece
{
    public readonly string Texture;
    public readonly bool Top;
    public readonly Int32Rect Area;
    private readonly byte[] _old, _new;

    public Piece(string texture, bool top, Int32Rect area, byte[] old, byte[] @new) =>
        (Texture, Top, Area, _old, _new) = (texture, top, area, Pack(old), Pack(@new));

    public byte[] Old => Unpack(_old);
    public byte[] New => Unpack(_new);
    public long Bytes => _old.Length + _new.Length;

    private static byte[] Pack(byte[] data)
    {
        var target = new MemoryStream();
        using (var zip = new DeflateStream(target, CompressionLevel.Fastest, true)) zip.Write(data);
        return target.ToArray();
    }

    private byte[] Unpack(byte[] packed)
    {
        var data = new byte[Area.Width * Area.Height * 4];
        using var zip = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
        zip.ReadExactly(data);
        return data;
    }
}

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
