using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>.pegasu file: a zip with the layers, the pixels they hold for each texture and the undo history.</summary>
public sealed class ProjectFile
{
    public sealed record LayerInfo(string Name, bool Visible, double Opacity, Tool Icon, uint Color, List<string> Textures,
        List<DecalInfo>? Objects = null, List<string>? Top = null);
    public sealed record DecalInfo(string Name, bool Visible, float Opacity, Tool Shape, string? Asset, uint Color,
        float[] Center, float[] Normal, float[] Up, float Angle, float Width, float Height, bool Flip, List<int>? Parts,
        int MaskWidth = 0, int MaskHeight = 0, int Tint = 0, string? MaskEntry = null, bool Front = false,
        float Bend = 0, string? Text = null, bool Camera = false, string? Pair = null, bool Loose = false,
        bool Reversed = false, bool Follow = false, float Bright = 0, float Contrast = 0, float Saturation = 0, float Sharp = 0, float Line = 0,
        Effects? Fx = null, float[]? Curve = null);
    public sealed record PieceInfo(string Texture, bool Top, int X, int Y, int Width, int Height);
    public sealed record ChangeInfo(int Layer, List<DecalInfo> Before, List<DecalInfo> After);
    public sealed record StepInfo(string Kind, string Label, int Layer = 0, int At = 0, int To = 0, bool Added = false,
        List<PieceInfo>? Pieces = null, List<ChangeInfo>? Changes = null);

    private static float[] Numbers(Vector3 v) => new[] { v.X, v.Y, v.Z };
    private static Vector3 Vector(float[] v) => new(v[0], v[1], v[2]);
    public sealed record TextureInfo(string Name, int Width, int Height, bool Changed);
    /// <param name="Layers">The first Live ones are on the car; the rest are only remembered by the history.</param>
    public sealed record Meta(int Version, string Car, string? Skin, string Folder, Dictionary<string, string> Ui,
        List<TextureInfo> Textures, List<LayerInfo> Layers, int Live = 0, int Active = 0, List<StepInfo>? History = null, int Position = 0);

    public static void Save(string path, string car, string? skin, string folder, Dictionary<string, string> ui, PaintSession session)
    {
        var all = session.Layers.ToList();
        void Remember(Layer layer) { if (!all.Contains(layer)) all.Add(layer); }
        foreach (var step in session.History)
            switch (step)
            {
                case PaintStep p: Remember(p.Layer); break;
                case InsertStep i: Remember(i.Layer); break;
                case RemoveStep r: Remember(r.Layer); break;
                case ObjectsStep o: foreach (var c in o.Changes) Remember(c.Layer); break;
            }

        var masks = new Dictionary<ObjectMask, string>();
        var assets = new HashSet<string>();
        DecalInfo Describe(Decal o)
        {
            if (o.Asset != null) assets.Add(o.Asset);
            string? entry = null;
            if (o.Mask != null && !masks.TryGetValue(o.Mask, out entry)) masks[o.Mask] = entry = $"masks/{masks.Count}";
            return new DecalInfo(o.Name, o.Visible, o.Opacity, o.Shape, o.Asset, o.Color, Numbers(o.Center), Numbers(o.Normal),
                Numbers(o.Up), o.Angle, o.Width, o.Height, o.Flip, o.Parts?.ToList(), o.Mask?.Width ?? 0, o.Mask?.Height ?? 0, o.Tint, entry, o.Front,
                o.Bend, o.Text, o.Camera, o.Pair, o.Loose, o.Reversed, o.Follow, o.Bright, o.Contrast, o.Saturation, o.Sharp, o.Line, o.Fx, o.Curve);
        }

        var layers = all.Select(l => new LayerInfo(l.Name, l.Visible, l.Opacity, l.Icon, l.Color, l.Data.Keys.ToList(),
            l.Objects.Select(Describe).ToList(), l.Top.Keys.ToList())).ToList();
        var steps = session.History.Select(step => step switch
        {
            PaintStep p => new StepInfo("paint", p.Label, all.IndexOf(p.Layer), p.At, Added: p.Added,
                Pieces: p.Pieces.Select(x => new PieceInfo(x.Texture, x.Top, x.Area.X, x.Area.Y, x.Area.Width, x.Area.Height)).ToList()),
            InsertStep i => new StepInfo("insert", i.Label, all.IndexOf(i.Layer), i.At),
            RemoveStep r => new StepInfo("remove", r.Label, all.IndexOf(r.Layer), r.At),
            MoveStep m => new StepInfo("move", m.Label, At: m.From, To: m.To),
            ObjectsStep o => new StepInfo("objects", o.Label, Changes: o.Changes.Select(c =>
                new ChangeInfo(all.IndexOf(c.Layer), c.Before.Select(Describe).ToList(), c.After.Select(Describe).ToList())).ToList()),
            _ => throw new InvalidOperationException(step.Label)
        }).ToList();
        var meta = new Meta(5, car, skin, folder, ui,
            session.Documents.Values.Select(d => new TextureInfo(d.TextureName, d.Width, d.Height, d.Changed)).ToList(),
            layers, session.Layers.Count, session.Active, steps, session.Position);

        var temporary = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(temporary), ZipArchiveMode.Create))
        {
            void Write(string name, ReadOnlySpan<byte> data)
            {
                using var s = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                s.Write(data);
            }
            void WriteTiles(string name, TileMap map)
            {
                using var s = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                var row = new byte[map.Width * 4];
                for (var y = 0; y < map.Height; y++) { map.ReadRow(y, row); s.Write(row); }
            }
            using (var s = zip.CreateEntry("project.json").Open()) JsonSerializer.Serialize(s, meta);
            // The images travel inside the project, so it opens on another computer.
            foreach (var id in assets)
                if (AssetLibrary.Get(id) is { } picture) Write("assets/" + id, picture.File);
            foreach (var (mask, name) in masks) Write(name, mask.Data);
            for (var l = 0; l < all.Count; l++)
            {
                var top = meta.Layers[l].Top!;
                for (var t = 0; t < top.Count; t++) WriteTiles($"{l}/top{t}.bgra", all[l].Top[top[t]]);
                var names = meta.Layers[l].Textures;
                for (var t = 0; t < names.Count; t++) WriteTiles($"{l}/{t}.bgra", all[l].Data[names[t]]);
            }
            for (var i = 0; i < session.History.Count; i++)
                if (session.History[i] is PaintStep paint)
                    for (var k = 0; k < paint.Pieces.Count; k++)
                    {
                        Write($"history/{i}-{k}.old", paint.Pieces[k].Old);
                        Write($"history/{i}-{k}.new", paint.Pieces[k].New);
                    }
        }
        File.Move(temporary, path, true); // a crash never leaves a half-written project
    }

    public static Meta Peek(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var s = zip.GetEntry("project.json")!.Open();
        return JsonSerializer.Deserialize<Meta>(s)!;
    }

    public static (Meta, PaintSession) Load(string path, Func<string, int, int, PaintDocument?> create)
    {
        using var zip = ZipFile.OpenRead(path);
        Meta meta;
        using (var s = zip.GetEntry("project.json")!.Open()) meta = JsonSerializer.Deserialize<Meta>(s)!;
        if (meta.Version is not (2 or 3 or 4 or 5))
            throw new InvalidDataException(L.T("Este projeto é de uma versão antiga e não abre nesta.",
                "This project is from an older version and cannot be opened by this one."));

        // Images that came with the project go into the inventory; a taken name gets a number.
        var names = new Dictionary<string, string>();
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("assets/", StringComparison.Ordinal)))
        {
            using var source = entry.Open();
            using var copy = new MemoryStream();
            source.CopyTo(copy);
            var id = entry.FullName["assets/".Length..];
            names[id] = AssetLibrary.Adopt(id, copy.ToArray());
        }

        var session = new PaintSession();
        foreach (var t in meta.Textures)
            if (create(t.Name, t.Width, t.Height) is { } doc)
            {
                doc.Changed = t.Changed;
                session.Documents[t.Name] = doc;
            }
        byte[] Read(string name, int length)
        {
            var data = new byte[length];
            using var s = (zip.GetEntry(name) ?? throw new InvalidDataException(name)).Open();
            s.ReadExactly(data);
            return data;
        }

        TileMap ReadTiles(string name, PaintDocument doc)
        {
            var map = new TileMap(doc.Width, doc.Height);
            var row = new byte[doc.Width * 4];
            using var s = (zip.GetEntry(name) ?? throw new InvalidDataException(name)).Open();
            for (var y = 0; y < doc.Height; y++)
            {
                s.ReadExactly(row);
                map.Paste(new System.Windows.Int32Rect(0, y, doc.Width, 1), row);
            }
            return map;
        }

        var loaded = new Dictionary<string, ObjectMask>();
        Decal Rebuild(DecalInfo o, string oldEntry)
        {
            ObjectMask? mask = null;
            var entry = o.MaskEntry ?? oldEntry;
            if (o.MaskWidth is > 0 and <= 4096 && o.MaskHeight is > 0 and <= 4096 && !loaded.TryGetValue(entry, out mask)
                && zip.GetEntry(entry) != null)
                loaded[entry] = mask = new ObjectMask(o.MaskWidth, o.MaskHeight, Read(entry, o.MaskWidth * o.MaskHeight));
            return new Decal
            {
                Mask = mask,
                Name = o.Name, Visible = o.Visible, Opacity = o.Opacity, Shape = o.Shape, Color = o.Color,
                // Never an arbitrary path: only what was unpacked above or is already in the inventory.
                Asset = o.Asset == null ? null : names.GetValueOrDefault(o.Asset),
                Center = Vector(o.Center), Normal = Vector(o.Normal), Up = Vector(o.Up), Angle = o.Angle,
                Width = o.Width, Height = o.Height, Flip = o.Flip, Tint = o.Tint, Parts = o.Parts, Front = o.Front, Bend = o.Bend, Text = o.Text, Camera = o.Camera,
                Pair = o.Pair, Loose = o.Loose, Reversed = o.Reversed, Follow = o.Follow,
                Bright = o.Bright, Contrast = o.Contrast, Saturation = o.Saturation, Sharp = o.Sharp, Line = o.Line, Fx = o.Fx, Curve = o.Curve is { Length: 7 } ? o.Curve : null
            };
        }

        var all = new List<Layer>();
        for (var l = 0; l < meta.Layers.Count; l++)
        {
            var info = meta.Layers[l];
            var layer = new Layer { Name = info.Name, Visible = info.Visible, Opacity = info.Opacity, Icon = info.Icon, Color = info.Color };
            for (var t = 0; t < info.Textures.Count; t++)
                if (session.Documents.TryGetValue(info.Textures[t], out var doc))
                    layer.Data[doc.TextureName] = ReadTiles($"{l}/{t}.bgra", doc);
            var top = info.Top ?? new List<string>();
            for (var t = 0; t < top.Count; t++)
                if (session.Documents.TryGetValue(top[t], out var doc))
                    layer.Top[doc.TextureName] = ReadTiles($"{l}/top{t}.bgra", doc);
            var objects = info.Objects ?? new List<DecalInfo>();
            for (var i = 0; i < objects.Count; i++) layer.Objects.Add(Rebuild(objects[i], $"masks/{l}-{i}"));
            all.Add(layer);
        }

        session.Layers.Clear();
        var live = meta.Version >= 5 ? Math.Clamp(meta.Live, 0, all.Count) : all.Count;
        session.Layers.AddRange(all.Take(live));
        if (session.Layers.Count == 0) session.Layers.Add(new Layer { Name = "1" });
        session.Active = meta.Version >= 5 ? Math.Clamp(meta.Active, 0, session.Layers.Count - 1) : session.Layers.Count - 1;

        var steps = new List<Step>();
        var history = meta.History ?? new List<StepInfo>();
        Layer At(int index) => index >= 0 && index < all.Count ? all[index] : throw new InvalidDataException("history");
        for (var i = 0; i < history.Count; i++)
        {
            var h = history[i];
            steps.Add(h.Kind switch
            {
                "paint" => new PaintStep(h.Label, At(h.Layer), h.Added, h.At, (h.Pieces ?? new()).Select((p, k) =>
                {
                    if (p.Width is <= 0 or > PaintDocument.Tile || p.Height is <= 0 or > PaintDocument.Tile || p.X < 0 || p.Y < 0
                        || !session.Documents.TryGetValue(p.Texture, out var doc) || p.X + p.Width > doc.Width || p.Y + p.Height > doc.Height)
                        throw new InvalidDataException("history");
                    var length = p.Width * p.Height * 4;
                    return new Piece(p.Texture, p.Top, new System.Windows.Int32Rect(p.X, p.Y, p.Width, p.Height),
                        Read($"history/{i}-{k}.old", length), Read($"history/{i}-{k}.new", length));
                }).ToList()),
                "insert" => new InsertStep(h.Label, At(h.Layer), h.At),
                "remove" => new RemoveStep(h.Label, At(h.Layer), h.At),
                "move" => new MoveStep(h.Label, h.At, h.To),
                "objects" => new ObjectsStep(h.Label, (h.Changes ?? new()).Select((c, k) => new ObjectChange(At(c.Layer),
                    c.Before.Select(o => Rebuild(o, "")).ToList(), c.After.Select(o => Rebuild(o, "")).ToList())).ToList()),
                _ => throw new InvalidDataException("history")
            });
        }
        session.Restore(steps, meta.Position);
        session.Recompose();
        return (meta, session);
    }
}
