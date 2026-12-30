using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PegasuStudio;

public partial class CarView
{
    // ---------- textures ----------

    private PaintDocument? DocumentFor(string name)
    {
        if (_session.Documents.TryGetValue(name, out var existing)) return existing;
        var doc = CreateDocument(name, 0, 0);
        if (doc != null) _session.Documents[name] = doc;
        else if (_unsupported.Add(name))
            MessageBox.Show(L.T($"A textura {name} está num formato que ainda não consigo pintar.",
                $"Texture {name} uses a format that cannot be painted yet."), "PEGASU Studio");
        return doc;
    }

    // Width 0 means: choose the painting resolution from the settings. Negative: keep the original size.
    private PaintDocument? CreateDocument(string name, int width, int height)
    {
        if (_model == null || _unsupported.Contains(name)) return null;
        var material = _model.Materials.FirstOrDefault(m => m.Textures.TryGetValue("txDiffuse", out var n)
            && n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (material == null) return null;

        Pixels? Read(string texture)
        {
            var file = SkinFolder == null ? null : Path.Combine(SkinFolder, Path.GetFileName(texture));
            if (file != null && File.Exists(file)) return Pixels.Decode(File.ReadAllBytes(file));
            return _model.Textures.TryGetValue(texture, out var data) ? Pixels.Decode(data) : null;
        }

        var image = Read(name);
        if (image == null) return null;
        if (width < 0) (width, height) = (image.Width, image.Height);
        else if (width == 0)
        {
            // Full resolution for the paint; small inner textures get less, or painting the whole car fills the memory.
            var longest = Math.Max(image.Width, image.Height);
            var chosen = Settings.Current.TextureSize;
            var target = _sharp.Count == 0 || _sharp.Contains(name) ? chosen : Math.Min(Math.Min(chosen, 2048), longest * 4);
            var scale = Math.Max(1.0, (double)target / longest);
            width = (int)(image.Width * scale);
            height = (int)(image.Height * scale);
        }
        var detail = material.Props.GetValueOrDefault("useDetail") > 0.5f && material.BlendMode != 1
            && material.Textures.TryGetValue("txDetail", out var d) ? Read(d) : null;
        var document = new PaintDocument(name, image.Resize(width, height), detail, material.Props.GetValueOrDefault("detailUVMultiplier", 1));
        document.SetCoverage(Triangles(name));
        return document;
    }
}
