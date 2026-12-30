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
