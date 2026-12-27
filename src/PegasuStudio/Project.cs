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

/// <summary>.pegasu file: a zip with the layers and the pixels they hold for each texture.</summary>
public sealed class ProjectFile
{
    public sealed record LayerInfo(string Name, bool Visible, double Opacity, Tool Icon, uint Color, List<string> Textures,
        List<DecalInfo>? Objects = null, List<string>? Top = null);
    public sealed record DecalInfo(string Name, bool Visible, float Opacity, Tool Shape, string? Asset, uint Color,
        float[] Center, float[] Normal, float[] Up, float Angle, float Width, float Height, bool Flip, List<int>? Parts, int MaskWidth = 0, int MaskHeight = 0, int Tint = 0);

    private static float[] Numbers(Vector3 v) => new[] { v.X, v.Y, v.Z };
    private static Vector3 Vector(float[] v) => new(v[0], v[1], v[2]);
    public sealed record TextureInfo(string Name, int Width, int Height, bool Changed);
    public sealed record Meta(int Version, string Car, string? Skin, string Folder, Dictionary<string, string> Ui,
        List<TextureInfo> Textures, List<LayerInfo> Layers);

    public static void Save(string path, string car, string? skin, string folder, Dictionary<string, string> ui, PaintSession session)
    {
        var meta = new Meta(4, car, skin, folder, ui,
            session.Documents.Values.Select(d => new TextureInfo(d.TextureName, d.Width, d.Height, d.Changed)).ToList(),
            session.Layers.Select(l => new LayerInfo(l.Name, l.Visible, l.Opacity, l.Icon, l.Color, l.Data.Keys.ToList(),
                l.Objects.Select(o => new DecalInfo(o.Name, o.Visible, o.Opacity, o.Shape, o.Asset, o.Color, Numbers(o.Center),
                    Numbers(o.Normal), Numbers(o.Up), o.Angle, o.Width, o.Height, o.Flip, o.Parts?.ToList(),
                    o.Mask?.Width ?? 0, o.Mask?.Height ?? 0, o.Tint)).ToList(), l.Top.Keys.ToList())).ToList());
        var temporary = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(temporary), ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("project.json").Open()) JsonSerializer.Serialize(s, meta);
            // The images travel inside the project, so it opens on another computer.
            foreach (var id in session.Layers.SelectMany(l => l.Objects).Select(o => o.Asset).OfType<string>().Distinct())
            {
                if (AssetLibrary.Get(id) is not { } picture) continue;
                using var s = zip.CreateEntry("assets/" + id, CompressionLevel.Fastest).Open();
                s.Write(picture.File);
            }
            for (var l = 0; l < session.Layers.Count; l++)
            {
                var top = meta.Layers[l].Top!;
                for (var t = 0; t < top.Count; t++)
                {
                    using var s = zip.CreateEntry($"{l}/top{t}.bgra", CompressionLevel.Fastest).Open();
                    s.Write(session.Layers[l].Top[top[t]]);
                }
                for (var o = 0; o < session.Layers[l].Objects.Count; o++)
                {
                    if (session.Layers[l].Objects[o].Mask is not { } mask) continue;
                    using var s = zip.CreateEntry($"masks/{l}-{o}", CompressionLevel.Fastest).Open();
                    s.Write(mask.Data);
                }
                var names = meta.Layers[l].Textures;
                for (var t = 0; t < names.Count; t++)
                {
                    using var s = zip.CreateEntry($"{l}/{t}.bgra", CompressionLevel.Fastest).Open();
                    s.Write(session.Layers[l].Data[names[t]]);
                }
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
        if (meta.Version is not (2 or 3 or 4))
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
        session.Layers.Clear();
        for (var l = 0; l < meta.Layers.Count; l++)
        {
            var info = meta.Layers[l];
            var layer = new Layer { Name = info.Name, Visible = info.Visible, Opacity = info.Opacity, Icon = info.Icon, Color = info.Color };
            for (var t = 0; t < info.Textures.Count; t++)
            {
                if (!session.Documents.TryGetValue(info.Textures[t], out var doc)) continue;
                var data = new byte[doc.Width * doc.Height * 4];
                using var s = zip.GetEntry($"{l}/{t}.bgra")!.Open();
                s.ReadExactly(data);
                layer.Data[doc.TextureName] = data;
            }
            var top = info.Top ?? new List<string>();
            for (var t = 0; t < top.Count; t++)
            {
                if (!session.Documents.TryGetValue(top[t], out var doc)) continue;
                var data = new byte[doc.Width * doc.Height * 4];
                using var s = zip.GetEntry($"{l}/top{t}.bgra")!.Open();
                s.ReadExactly(data);
                layer.Top[doc.TextureName] = data;
            }
            var objects = info.Objects ?? new List<DecalInfo>();
            for (var i = 0; i < objects.Count; i++)
            {
                var o = objects[i];
                ObjectMask? mask = null;
                if (o.MaskWidth is > 0 and <= 4096 && o.MaskHeight is > 0 and <= 4096 && zip.GetEntry($"masks/{l}-{i}") is { } stored)
                {
                    var data = new byte[o.MaskWidth * o.MaskHeight];
                    using var s = stored.Open();
                    s.ReadExactly(data);
                    mask = new ObjectMask(o.MaskWidth, o.MaskHeight, data);
                }
                layer.Objects.Add(new Decal
                {
                    Mask = mask,
                    Name = o.Name, Visible = o.Visible, Opacity = o.Opacity, Shape = o.Shape, Color = o.Color,
                    // Never an arbitrary path: only what was unpacked above or is already in the inventory.
                    Asset = o.Asset == null ? null : names.GetValueOrDefault(o.Asset),
                    Center = Vector(o.Center), Normal = Vector(o.Normal), Up = Vector(o.Up), Angle = o.Angle,
                    Width = o.Width, Height = o.Height, Flip = o.Flip, Tint = o.Tint, Parts = o.Parts
                });
            }
            session.Layers.Add(layer);
        }
        if (session.Layers.Count == 0) session.Layers.Add(new Layer { Name = "1" });
        session.Active = session.Layers.Count - 1;
        session.Recompose();
        return (meta, session);
    }
}
