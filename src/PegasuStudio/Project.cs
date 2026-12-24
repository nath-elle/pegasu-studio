using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
    public static void Save(string carFolder, string? baseSkin, string newSkin,
        IEnumerable<PaintDocument> documents, IReadOnlyDictionary<string, string> ui)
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

        foreach (var doc in documents.Where(d => d.Dirty))
        {
            var file = Path.Combine(target, Path.GetFileName(doc.TextureName));
            var image = doc.Flatten();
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

/// <summary>.pegasu file: a zip with the layers of every edited texture.</summary>
public sealed class ProjectFile
{
    public sealed record LayerInfo(string Name, bool Visible, double Opacity);
    public sealed record TextureInfo(string Name, int Width, int Height, List<LayerInfo> Layers);
    public sealed record Meta(string Car, string? Skin, string Folder, Dictionary<string, string> Ui, List<TextureInfo> Textures);

    public static void Save(string path, Meta meta, IReadOnlyList<PaintDocument> documents)
    {
        var temporary = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(temporary), ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("project.json").Open()) JsonSerializer.Serialize(s, meta);
            for (var t = 0; t < documents.Count; t++)
            for (var l = 0; l < documents[t].Layers.Count; l++)
            {
                using var s = zip.CreateEntry($"{t}/{l}.bgra", CompressionLevel.Fastest).Open();
                s.Write(documents[t].Layers[l].Data);
            }
        }
        File.Move(temporary, path, true); // a crash never leaves a half-written project
    }

    public static Meta Load(string path, Func<string, PaintDocument?> documentFor)
    {
        using var zip = ZipFile.OpenRead(path);
        Meta meta;
        using (var s = zip.GetEntry("project.json")!.Open()) meta = JsonSerializer.Deserialize<Meta>(s)!;
        for (var t = 0; t < meta.Textures.Count; t++)
        {
            var info = meta.Textures[t];
            var doc = documentFor(info.Name);
            if (doc == null || doc.Width != info.Width || doc.Height != info.Height) continue;
            var layers = new List<Layer>();
            for (var l = 0; l < info.Layers.Count; l++)
            {
                var layer = doc.NewLayer(info.Layers[l].Name);
                layer.Visible = info.Layers[l].Visible;
                layer.Opacity = info.Layers[l].Opacity;
                using var s = zip.GetEntry($"{t}/{l}.bgra")!.Open();
                s.ReadExactly(layer.Data);
                layers.Add(layer);
            }
            if (layers.Count == 0) continue;
            doc.Layers.Clear();
            doc.Layers.AddRange(layers);
            doc.Active = layers.Count - 1;
            doc.Dirty = true;
            doc.Refresh();
        }
        return meta;
    }
}
