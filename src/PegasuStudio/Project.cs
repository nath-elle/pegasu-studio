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

public static class SkinFiles
{
    private const string Marker = "pegasu.skin";
    public static readonly string[] UiFields = { "skinname", "drivername", "country", "team", "number", "priority" };

    /// <summary>Writes a new skin folder. Skins not made by PEGASU are never overwritten.</summary>
    public static (List<string> Textures, long Bytes) Save(string carFolder, string? baseSkin, string newSkin,
        IEnumerable<PaintDocument> documents, IReadOnlyList<Layer> layers, IReadOnlyDictionary<string, string> ui, bool lossless)
    {
        if (newSkin.Length == 0 || newSkin.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newSkin.Trim('.', ' ') != newSkin)
            throw new InvalidOperationException(L.T("Nome de pasta inválido.", "Invalid folder name."));
        var skins = Path.Combine(carFolder, "skins");
        var target = Path.Combine(skins, newSkin);
        if (Directory.Exists(target) && !File.Exists(Path.Combine(target, Marker)))
            throw new InvalidOperationException(L.T("Já existe uma skin com esse nome. Escolha outro, para não sobrescrever.",
                "A skin with that name already exists. Pick another one so nothing gets overwritten."));

        var isNew = !Directory.Exists(target);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, Marker), "PEGASU Studio");
        if (isNew && baseSkin != null)
            foreach (var file in Directory.GetFiles(Path.Combine(skins, baseSkin)))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);

        var written = new List<string>();
        long bytes = 0;
        foreach (var doc in documents.Where(d => d.Changed))
        {
            var file = Path.Combine(target, Path.GetFileName(doc.TextureName));
            // A texture an object only passed over while being moved has nothing on it: not saved.
            if (!Painted(doc.TextureName, layers))
            {
                if (baseSkin != null && !baseSkin.Equals(newSkin, StringComparison.OrdinalIgnoreCase))
                {
                    var original = Path.Combine(skins, baseSkin, Path.GetFileName(doc.TextureName));
                    if (File.Exists(original)) File.Copy(original, file, true);
                    else File.Delete(file);
                }
                continue;
            }
            var image = new Pixels(doc.Width, doc.Height, doc.Composed);
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is ".png" or ".jpg" or ".jpeg")
            {
                BitmapEncoder encoder = extension == ".png" ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 100 };
                encoder.Frames.Add(BitmapFrame.Create(image.ToBitmap(extension == ".png")));
                using var stream = File.Create(file);
                encoder.Save(stream);
            }
            else if (!lossless && image.Width % 4 == 0 && image.Height % 4 == 0) WriteBc7(file, image);
            else WriteDds(file, image);
            written.Add(Path.GetFileName(file));
            bytes += new FileInfo(file).Length;
        }

        var path = Path.Combine(target, "ui_skin.json");
        var json = new JsonObject();
        foreach (var key in UiFields)
        {
            var value = ui.GetValueOrDefault(key, "");
            json[key] = key == "priority" && int.TryParse(value, out var n) ? JsonValue.Create(n) : JsonValue.Create(value);
        }
        File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        return (written, bytes);
    }

    /// <summary>A new skin folder with the given textures plain white, or empty for see-through sheets.</summary>
    public static void Blank(string carFolder, string name, IEnumerable<(string Texture, int Width, int Height, bool[]? Islands)> textures)
    {
        var target = Path.Combine(carFolder, "skins", name);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, Marker), "PEGASU Studio");
        foreach (var (texture, width, height, islands) in textures)
        {
            var data = new byte[width * height * 4];
            // White where the car uses the texture, soft grey around it; see-through sheets stay empty.
            if (islands != null)
                for (var i = 0; i < width * height; i++)
                {
                    data[i * 4] = data[i * 4 + 1] = data[i * 4 + 2] = (byte)(islands[i] ? 255 : 188);
                    data[i * 4 + 3] = 255;
                }
            var image = new Pixels(width, height, data);
            var file = Path.Combine(target, Path.GetFileName(texture));
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is ".png" or ".jpg" or ".jpeg")
            {
                BitmapEncoder encoder = extension == ".png" ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 100 };
                encoder.Frames.Add(BitmapFrame.Create(image.ToBitmap(extension == ".png")));
                using var stream = File.Create(file);
                encoder.Save(stream);
            }
            else WriteDds(file, image);
        }
        var icon = new byte[64 * 64 * 4];
        Array.Fill(icon, (byte)255);
        var livery = new PngBitmapEncoder();
        livery.Frames.Add(BitmapFrame.Create(new Pixels(64, 64, icon).ToBitmap(true)));
        using (var stream = File.Create(Path.Combine(target, "livery.png"))) livery.Save(stream);
        File.WriteAllText(Path.Combine(target, "ui_skin.json"),
            new JsonObject { ["skinname"] = name, ["drivername"] = "", ["country"] = "", ["team"] = "", ["number"] = "0", ["priority"] = 1 }.ToJsonString());
    }

    private static bool Painted(string texture, IReadOnlyList<Layer> layers)
    {
        foreach (var layer in layers)
        {
            if (!layer.Visible || layer.Opacity <= 0) continue;
            foreach (var buffers in new[] { layer.Data, layer.Raster, layer.Top })
                if (buffers.TryGetValue(texture, out var data))
                    for (var i = 3; i < data.Length; i += 4)
                        if (data[i] != 0) return true;
        }
        return false;
    }

    /// <summary>Compressed BC7 DDS with mipmaps.</summary>
    private static void WriteBc7(string path, Pixels image)
    {
        int w = image.Width, h = image.Height, levels = 1;
        for (var s = Math.Max(w, h); s > 1; s /= 2) levels++;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0x20534444);
        foreach (var v in new[] { 124, 0xA1007, h, w, Bc7.Size(w, h), 0, levels }) writer.Write(v);
        for (var i = 0; i < 11; i++) writer.Write(0);
        foreach (var v in new uint[] { 32, 4, 0x30315844, 0, 0, 0, 0, 0, 0x401008, 0, 0, 0, 0 }) writer.Write(v);
        foreach (var v in new[] { 98, 3, 0, 1, 0 }) writer.Write(v); // BC7_UNORM, 2D, one image
        var level = image;
        while (true)
        {
            writer.Write(Bc7.Encode(level));
            if (level.Width == 1 && level.Height == 1) break;
            level = Smaller(level);
        }
    }

    private static Pixels Smaller(Pixels image)
    {
        int w = image.Width, h = image.Height, nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
        var data = image.Data;
        var next = new byte[nw * nh * 4];
        for (var y = 0; y < nh; y++)
        for (var x = 0; x < nw; x++)
        for (var k = 0; k < 4; k++)
        {
            int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1);
            int y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
            next[(y * nw + x) * 4 + k] = (byte)((data[(y0 * w + x0) * 4 + k] + data[(y0 * w + x1) * 4 + k]
                + data[(y1 * w + x0) * 4 + k] + data[(y1 * w + x1) * 4 + k] + 2) / 4);
        }
        return new Pixels(nw, nh, next);
    }

    /// <summary>Uncompressed BGRA DDS with mipmaps: no quality is lost.</summary>
    private static void WriteDds(string path, Pixels image)
    {
        int w = image.Width, h = image.Height, levels = 1;
        for (var s = Math.Max(w, h); s > 1; s /= 2) levels++;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0x20534444);
        foreach (var v in new[] { 124, 0x2100F, h, w, w * 4, 0, levels }) writer.Write(v);
        for (var i = 0; i < 11; i++) writer.Write(0);
        foreach (var v in new uint[] { 32, 0x41, 0, 32, 0x00ff0000, 0x0000ff00, 0x000000ff, 0xff000000, 0x401008, 0, 0, 0, 0 })
            writer.Write(v);

        var data = image.Data;
        while (true)
        {
            writer.Write(data);
            if (w == 1 && h == 1) break;
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var next = new byte[nw * nh * 4];
            for (var y = 0; y < nh; y++)
            for (var x = 0; x < nw; x++)
            for (var k = 0; k < 4; k++)
            {
                int x2 = Math.Min(x * 2 + 1, w - 1), y2 = Math.Min(y * 2 + 1, h - 1);
                next[(y * nw + x) * 4 + k] = (byte)((data[(y * 2 * w + x * 2) * 4 + k] + data[(y * 2 * w + x2) * 4 + k]
                    + data[(y2 * w + x * 2) * 4 + k] + data[(y2 * w + x2) * 4 + k] + 2) / 4);
            }
            (data, w, h) = (next, nw, nh);
        }
    }
}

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
            using (var s = zip.CreateEntry("project.json").Open()) JsonSerializer.Serialize(s, meta);
            // The images travel inside the project, so it opens on another computer.
            foreach (var id in assets)
                if (AssetLibrary.Get(id) is { } picture) Write("assets/" + id, picture.File);
            foreach (var (mask, name) in masks) Write(name, mask.Data);
            for (var l = 0; l < all.Count; l++)
            {
                var top = meta.Layers[l].Top!;
                for (var t = 0; t < top.Count; t++) Write($"{l}/top{t}.bgra", all[l].Top[top[t]]);
                var names = meta.Layers[l].Textures;
                for (var t = 0; t < names.Count; t++) Write($"{l}/{t}.bgra", all[l].Data[names[t]]);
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
                    layer.Data[doc.TextureName] = Read($"{l}/{t}.bgra", doc.Width * doc.Height * 4);
            var top = info.Top ?? new List<string>();
            for (var t = 0; t < top.Count; t++)
                if (session.Documents.TryGetValue(top[t], out var doc))
                    layer.Top[doc.TextureName] = Read($"{l}/top{t}.bgra", doc.Width * doc.Height * 4);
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
