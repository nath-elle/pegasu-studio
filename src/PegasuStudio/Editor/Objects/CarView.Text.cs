using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PegasuStudio;

/// <summary>How a written text is made. Sizes are fractions of the letter height.</summary>
public sealed record TextStyle(string Words = "PEGASU", string Font = "Arial", bool Bold = true, bool Italic = false,
    uint Color = 0xFFFFFFFF, double Outline = 0, uint OutlineColor = 0xFF000000, bool Shadow = false,
    double ShadowAngle = -45, double ShadowDistance = 0.08, double ShadowSpread = 0, double ShadowBlur = 0,
    double ShadowOpacity = 0.6, uint ShadowColor = 0xFF000000);

/// <summary>Text written with a Windows font, turned into a large picture and used as a stamp.</summary>
public partial class CarView
{
    private const double LetterSize = 480;   // letter height of the picture, in pixels
    private readonly StackPanel _textBody = new(), _editText = new();
    private readonly TextBox _words = new() { Text = "PEGASU", AcceptsReturn = true, MaxLength = 200, Margin = new Thickness(0, 0, 0, 4) };
    private readonly Image _wordsPreview = new() { Height = 60, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 4) };
    private readonly DispatcherTimer _wordsTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<string, string> _texts = new(); // written pictures of this run, and how each was made
    private TextStyle _style = new();
    private List<(string Name, FontFamily Family)>? _fonts;
    private bool _wordsWired, _loadingWords;
    private int _wordsRun;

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

    private FontFamily Font(string name)
    {
        _fonts ??= FontList();
        return _fonts.FirstOrDefault(f => f.Name == name).Family ?? new FontFamily("Arial");
    }

    private static TextStyle? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<TextStyle>(json); }
        catch (JsonException) { return null; }
    }

    private static string TextName(string json)
    {
        var words = (Parse(json)?.Words ?? "").Split('\n')[0].Trim();
        return words.Length == 0 ? L.T("Texto", "Text") : words;
    }

    private bool EditingWords => Adjusting && SelectedDecal?.Text != null;
    private bool HoldingWords => _tool == Tool.Image && _asset != null && _texts.ContainsKey(_asset);

    private bool _holdWanted;

    // Opening the text tool puts the text straight in hand, ready to be placed.
    private async Task HoldWords()
    {
        if (EditingWords) return;
        if (string.IsNullOrWhiteSpace(_words.Text))
        {
            _loadingWords = true;
            _words.Text = L.T("Texto", "Text");
            _loadingWords = false;
        }
        await UseText();
        _words.Focus();
        _words.SelectAll(); // typing replaces the sample
    }

    // ---------- the panel ----------

    private void DrawText()
    {
        if (!_wordsWired)
        {
            _wordsWired = true;
            _style = _style with { Color = Argb(_color) };
            _words.TextChanged += (_, _) =>
            {
                if (_loadingWords) return;
                Restyle(_style with { Words = _words.Text }, false);
                if (EditingWords || HoldingWords) return;
                // Typing with nothing in hand takes the text once the typing pauses.
                _holdWanted = true;
                _wordsTimer.Stop();
                _wordsTimer.Start();
            };
            _wordsTimer.Tick += async (_, _) => { _wordsTimer.Stop(); await ApplyWords(); };
        }
        _textBody.Children.Clear();
        _textBody.Children.Add(Fresh(_words));
        var fonts = Ui.Menu(_style.Font + "  ▾", () => (_fonts ??= FontList()).Select(f => (f.Name, f.Name == _style.Font,
            (Action)(() => Restyle(_style with { Font = f.Name })))));
        fonts.Background = Ui.Brush(Ui.Idle);
        fonts.Padding = new Thickness(6, 3, 6, 3);
        _textBody.Children.Add(fonts);

        var styles = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        styles.Children.Add(Ui.Button(L.T("Negrito", "Bold"), () => Restyle(_style with { Bold = !_style.Bold }), _style.Bold));
        styles.Children.Add(Ui.Button(L.T("Itálico", "Italic"), () => Restyle(_style with { Italic = !_style.Italic }), _style.Italic));
        styles.Children.Add(Ui.Button(L.T("Sombra", "Shadow"), () => Restyle(_style with { Shadow = !_style.Shadow }), _style.Shadow));
        _textBody.Children.Add(styles);
        _textBody.Children.Add(Fresh(_wordsPreview));

        Button Colour(string label, uint value, Func<uint, TextStyle> set) =>
            ColorPopup.Button(label, FromArgb(value), _recent, c => Restyle(set(Argb(c))));
        var colours = new WrapPanel();
        colours.Children.Add(Colour(L.T("Letras", "Letters"), _style.Color, c => _style with { Color = c }));
        colours.Children.Add(Colour(L.T("Contorno", "Outline"), _style.OutlineColor, c => _style with { OutlineColor = c }));
        if (_style.Shadow) colours.Children.Add(Colour(L.T("Sombra", "Shadow"), _style.ShadowColor, c => _style with { ShadowColor = c }));
        _textBody.Children.Add(colours);

        void Slide(string label, double min, double max, double value, Func<double, TextStyle> set, Func<double, string> show)
        {
            var text = Ui.Label(label + ": " + show(value));
            text.FontSize = 11;
            _textBody.Children.Add(text);
            _textBody.Children.Add(Ui.Slider(min, max, value, v =>
            {
                text.Text = label + ": " + show(v);
                Restyle(set(v), false);
            }));
        }
        static string Percent(double v) => $"{v * 100:0}%";
        Slide(L.T("Grossura do contorno", "Outline width"), 0, 0.2, _style.Outline, v => _style with { Outline = v }, Percent);
        if (_style.Shadow)
        {
            Slide(L.T("Ângulo da sombra", "Shadow angle"), -180, 180, _style.ShadowAngle, v => _style with { ShadowAngle = v }, v => $"{v:0}°");
            Slide(L.T("Distância", "Distance"), 0, 0.4, _style.ShadowDistance, v => _style with { ShadowDistance = v }, Percent);
            Slide(L.T("Grossura da sombra", "Shadow width"), 0, 0.2, _style.ShadowSpread, v => _style with { ShadowSpread = v }, Percent);
            Slide(L.T("Desfoque", "Blur"), 0, 0.2, _style.ShadowBlur, v => _style with { ShadowBlur = v }, Percent);
            Slide(L.T("Opacidade da sombra", "Shadow opacity"), 0.05, 1, _style.ShadowOpacity, v => _style with { ShadowOpacity = v }, Percent);
        }
        // A new text is already in hand; only one on the car needs a button to be used again.
        if (EditingWords)
        {
            var use = Ui.Button(L.T("Usar como estampa nova", "Use as a new stamp"), async () => await UseText());
            use.Margin = new Thickness(0, 6, 0, 0);
            _textBody.Children.Add(use);
        }
        PreviewWords();
    }

    private static Color FromArgb(uint v) => System.Windows.Media.Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    // A change in the panel shows at once: in the preview, and on the text that is held or selected.
    private void Restyle(TextStyle style, bool redraw = true)
    {
        _style = style;
        if (redraw) DrawText();
        else PreviewWords();
        if (!EditingWords && !HoldingWords) return;
        _wordsTimer.Stop();
        _wordsTimer.Start();
    }

    // The colour wheel paints the letters of the next text, or of the one being changed with this tab open.
    private void WordsColour(Color color)
    {
        if (_loadingWords || _style.Color == Argb(color)) return;
        if (!_textTab)
        {
            if (!EditingWords) _style = _style with { Color = Argb(color) };
            return;
        }
        _style = _style with { Color = Argb(color) };
        if (_wordsWired) Restyle(_style);
    }

    // Selecting a written text brings its settings back to the panel.
    private void LoadWords()
    {
        if (SelectedDecal?.Text is not { } json || Parse(json) is not { } style) return;
        _wordsTimer.Stop();
        _loadingWords = true;
        _style = style;
        _words.Text = style.Words;
        SetColor(FromArgb(style.Color), false);
        _loadingWords = false;
        _textTab = true;
        DrawAssetsPanel();
    }

    private void OpenWords()
    {
        _textTab = true;
        _panels["assets"].SetOpen(true);
        DrawAssetsPanel();
        LoadWords();
    }

    private void PreviewWords() => _wordsPreview.Source = RenderWords(_style, 90)?.Picture;

    // ---------- drawing ----------

    private sealed record Words(Geometry Shape, double Pad, double Width, double Height);

    private Words? Measure(TextStyle style, double size)
    {
        var words = style.Words.TrimEnd();
        if (words.Length == 0) return null;
        var face = new Typeface(Font(style.Font), style.Italic ? FontStyles.Italic : FontStyles.Normal,
            style.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(words, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.Black, 1);
        var shape = text.BuildGeometry(new Point(0, 0));
        var bounds = shape.Bounds;
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return null;
        var pad = style.Outline * size + 4;
        if (style.Shadow) pad += (style.ShadowDistance + style.ShadowSpread + style.ShadowBlur) * size;
        return new Words(shape, pad, bounds.Width + pad * 2, bounds.Height + pad * 2);
    }

    private (BitmapSource Picture, double Width, double Height)? RenderWords(TextStyle style, double size, int largest = 4096)
    {
        if (Measure(style, size) is not { } words) return null;
        var scale = Math.Min(1, largest / Math.Max(words.Width, words.Height));
        var bounds = words.Shape.Bounds;
        var place = new TransformGroup();
        place.Children.Add(new TranslateTransform(words.Pad - bounds.X, words.Pad - bounds.Y));
        place.Children.Add(new ScaleTransform(scale, scale));
        int across = Math.Max(1, (int)Math.Ceiling(words.Width * scale)), down = Math.Max(1, (int)Math.Ceiling(words.Height * scale));
        byte[] Pixelsof(Visual visual)
        {
            var target = new RenderTargetBitmap(across, down, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var bytes = new byte[across * down * 4];
            target.CopyPixels(bytes, across * 4, 0);
            return bytes;
        }

        var edge = style.Outline * size;
        var letters = new DrawingVisual();
        using (var draw = letters.RenderOpen())
        {
            draw.PushTransform(place);
            if (edge > 0)
                draw.DrawGeometry(null, new Pen(new SolidColorBrush(FromArgb(style.OutlineColor)), edge * 2) { LineJoin = PenLineJoin.Round }, words.Shape);
            draw.DrawGeometry(new SolidColorBrush(FromArgb(style.Color)), null, words.Shape);
        }
        var result = Pixelsof(letters);

        if (style.Shadow)
        {
            var angle = style.ShadowAngle * Math.PI / 180;
            var shadow = new DrawingVisual();
            using (var draw = shadow.RenderOpen())
            {
                var brush = new SolidColorBrush(FromArgb(style.ShadowColor));
                var thick = (edge + style.ShadowSpread * size) * 2;
                draw.PushTransform(new ScaleTransform(scale, scale));
                draw.PushTransform(new TranslateTransform(words.Pad - bounds.X + Math.Cos(angle) * style.ShadowDistance * size,
                    words.Pad - bounds.Y - Math.Sin(angle) * style.ShadowDistance * size));
                draw.DrawGeometry(brush, thick > 0 ? new Pen(brush, thick) { LineJoin = PenLineJoin.Round } : null, words.Shape);
            }
            if (style.ShadowBlur > 0) shadow.Effect = new BlurEffect { Radius = style.ShadowBlur * size * scale };
            var under = Pixelsof(shadow);
            // Laid under the letters by hand: its opacity can never reach them. Colours are premultiplied.
            for (var i = 0; i < result.Length; i += 4)
            {
                var open = (255 - result[i + 3]) / 255.0 * style.ShadowOpacity;
                for (var k = 0; k < 4; k++) result[i + k] = (byte)Math.Min(255, result[i + k] + under[i + k] * open + 0.5);
            }
        }
        var bitmap = BitmapSource.Create(across, down, 96, 96, PixelFormats.Pbgra32, null, result, across * 4);
        bitmap.Freeze();
        return (bitmap, words.Width, words.Height);
    }

    // Draws the text and saves it as a picture; the slow part runs in the background.
    private async Task<string?> BuildWords(TextStyle style)
    {
        var json = JsonSerializer.Serialize(style);
        // Named after the words and the settings, so each variation is its own file.
        var safe = new string(style.Words.Trim().Where(c => char.IsLetterOrDigit(c) || c == ' ').Take(24).ToArray()).Trim();
        var id = "~/.textos/" + (safe.Length == 0 ? "texto" : safe) + " "
            + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)), 0, 4) + ".png";
        if (_texts.ContainsKey(id)) return id;
        if (RenderWords(style, LetterSize) is not { } drawn) return null;
        int width = drawn.Picture.PixelWidth, height = drawn.Picture.PixelHeight;
        var data = new byte[width * height * 4];
        drawn.Picture.CopyPixels(data, width * 4, 0);
        var path = AssetLibrary.PathOf(id);
        try
        {
            await Task.Run(() =>
            {
                for (var i = 0; i < data.Length; i += 4)
                {
                    int a = data[i + 3];
                    if (a is 0 or 255) continue;
                    for (var k = 0; k < 3; k++) data[i + k] = (byte)Math.Min(255, (data[i + k] * 255 + a / 2) / a);
                }
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, data, width * 4)));
                using var memory = new MemoryStream();
                encoder.Save(memory);
                var file = memory.ToArray();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, file);
                AssetLibrary.Put(new Picture(id, file, new Pixels(width, height, data)));
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            Ui.Inform(e.Message);
            return null;
        }
        _texts[id] = json;
        return id;
    }

    private async Task UseText()
    {
        _style = _style with { Words = _words.Text };
        Mouse.OverrideCursor = Cursors.Wait;
        string? id;
        try { id = await BuildWords(_style); }
        finally { Mouse.OverrideCursor = null; }
        if (id == null) return;
        _asset = null; // using the same text again must not let go of it
        UseAsset(id);
    }

    // Puts the changed settings on the selected text, or on the one about to be placed.
    private async Task ApplyWords()
    {
        var style = _style;
        var run = ++_wordsRun;
        var editing = EditingWords;
        var wanted = _holdWanted;
        _holdWanted = false;
        if (!editing && !HoldingWords)
        {
            if (wanted && _textTab && !string.IsNullOrWhiteSpace(_words.Text)) await UseText();
            return;
        }
        var (layer, index) = (_selectedLayer, _selectedIndex);
        var before = editing ? Parse(SelectedDecal!.Text!) : Parse(_texts[_asset!]);
        if (await BuildWords(style) is not { } id || run != _wordsRun) return;
        if (before == null || Measure(before, LetterSize) is not { } old || Measure(style, LetterSize) is not { } now) return;

        if (editing)
        {
            if (!EditingWords || layer != _selectedLayer || index != _selectedIndex) return;
            var json = _texts[id];
            Edit(d =>
            {
                // The letters keep their size on the car, however the box around them changes.
                var (oldWidth, oldHeight) = Bender.Size(old.Width, old.Height, d.Bend);
                var (width, height) = Bender.Size(now.Width, now.Height, d.Bend);
                return d with
                {
                    Asset = id, Text = json, Name = TextName(json),
                    Width = (float)(d.Width * width / oldWidth), Height = (float)(d.Height * height / oldHeight)
                };
            }, false);
        }
        else if (HoldingWords)
        {
            _size = Math.Clamp(_size * now.Height / old.Height, 0.001, 20);
            _asset = id;
            _picture = PictureOf(id, _look, 2048);
            FillAdjust();
            _redraw = true;
        }
    }
}
