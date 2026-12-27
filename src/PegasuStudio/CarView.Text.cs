using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>Text written with a Windows font, turned into a large picture and used as a stamp.</summary>
public partial class CarView
{
    private readonly StackPanel _textBody = new();
    private readonly TextBox _words = new() { Text = "PEGASU", AcceptsReturn = true, MaxLength = 200, Margin = new Thickness(0, 0, 0, 4) };
    private readonly Image _wordsPreview = new() { Height = 54, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 4) };
    private FontFamily _font = new("Arial");
    private string _fontName = "Arial";
    private bool _bold = true, _italic, _outline, _wordsWired;

    private static string FontsFolder => Path.Combine(AppContext.BaseDirectory, "fonts");

    // The fonts of Windows, and the files put in the fonts folder next to the program.
    private static List<(string Name, FontFamily Family)> FontList()
    {
        var all = Fonts.SystemFontFamilies.Select(f => (Name: f.Source, Family: f)).ToList();
        try
        {
            if (Directory.Exists(FontsFolder) && Directory.EnumerateFiles(FontsFolder).Any())
                all.AddRange(Fonts.GetFontFamilies(FontsFolder + Path.DirectorySeparatorChar)
                    .Select(f => (Name: f.Source[(f.Source.LastIndexOf('#') + 1)..], Family: f)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException) { App.Log(e); }
        return all.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private void DrawText()
    {
        if (!_wordsWired)
        {
            _wordsWired = true;
            _words.TextChanged += (_, _) => PreviewWords();
        }
        _textBody.Children.Clear();
        _textBody.Children.Add(Fresh(_words));
        var fonts = Ui.Menu(_fontName + "  ▾", () => FontList().Select(f => (f.Name, f.Name == _fontName, (Action)(() =>
        {
            (_fontName, _font) = f;
            DrawText();
        }))));
        fonts.Background = Ui.Brush(Ui.Idle);
        fonts.Padding = new Thickness(6, 3, 6, 3);
        _textBody.Children.Add(fonts);
        var styles = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        styles.Children.Add(Ui.Button(L.T("Negrito", "Bold"), () => { _bold = !_bold; DrawText(); }, _bold));
        styles.Children.Add(Ui.Button(L.T("Itálico", "Italic"), () => { _italic = !_italic; DrawText(); }, _italic));
        styles.Children.Add(Ui.Button(L.T("Contorno", "Outline"), () => { _outline = !_outline; DrawText(); }, _outline));
        _textBody.Children.Add(styles);
        _textBody.Children.Add(Fresh(_wordsPreview));
        _textBody.Children.Add(Ui.Button(L.T("Usar no carro", "Use on the car"), UseText, true,
            L.T("Na cor escolhida na roda de cores", "In the colour chosen on the colour wheel")));
        PreviewWords();
    }

    private void PreviewWords() => _wordsPreview.Source = RenderWords(_words.Text, 90);

    // Drawn at the given letter height in pixels; at most 8192 wide.
    private BitmapSource? RenderWords(string words, double size)
    {
        words = words.TrimEnd();
        if (words.Length == 0) return null;
        var face = new Typeface(_font, _italic ? FontStyles.Italic : FontStyles.Normal,
            _bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(words, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.Black, 1);
        var shape = text.BuildGeometry(new Point(0, 0));
        var bounds = shape.Bounds;
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return null;
        var edge = _outline ? size * 0.05 : 0;
        var pad = edge + 4;
        var scale = Math.Min(1, 8192 / Math.Max(bounds.Width + pad * 2, bounds.Height + pad * 2));
        var width = (int)Math.Ceiling((bounds.Width + pad * 2) * scale);
        var height = (int)Math.Ceiling((bounds.Height + pad * 2) * scale);

        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.PushTransform(new ScaleTransform(scale, scale));
            draw.PushTransform(new TranslateTransform(pad - bounds.X, pad - bounds.Y));
            var dark = _color.R * 0.3 + _color.G * 0.6 + _color.B * 0.1 < 128;
            if (_outline)
                draw.DrawGeometry(null, new Pen(dark ? Brushes.White : Brushes.Black, edge * 2) { LineJoin = PenLineJoin.Round }, shape);
            draw.DrawGeometry(new SolidColorBrush(_color), null, shape);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private void UseText()
    {
        if (RenderWords(_words.Text, 700) is not { } picture) return;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        var data = memory.ToArray();

        // Named after the words and the content, so each variation is its own file.
        var safe = new string(_words.Text.Trim().Where(c => char.IsLetterOrDigit(c) || c == ' ').Take(24).ToArray()).Trim();
        var name = (safe.Length == 0 ? "texto" : safe) + " " + Convert.ToHexString(SHA256.HashData(data), 0, 3) + ".png";
        try
        {
            var folder = Path.Combine(AssetLibrary.Temporary, "Textos");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name), data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(e.Message, "PEGASU Studio");
            return;
        }
        _asset = null; // using the same text again must not let go of it
        UseAsset("~/Textos/" + name);
    }
}
