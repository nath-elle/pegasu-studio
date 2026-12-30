using System;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>Sliders and switches of a stamp, in the adjust window: for the selected object, or the next one.</summary>
public partial class CarView
{
    private bool _flip;
    private int _tint;                       // 0 original colours, 1 multiplied, 2 flat colour
    private readonly StackPanel _stampBody = new();
    private Slider _stampSize = null!, _stampStretch = null!, _stampOpacity = null!, _stampAngle = null!;
    private readonly TextBlock _stampSizeText = new(), _stampStretchText = new(), _stampOpacityText = new(), _stampAngleText = new();
    private readonly WrapPanel _stampToggles = new();
    private bool _fillingStamp;
    private Slider _stampBend = null!;
    private readonly TextBlock _stampBendText = new();
    private bool _fromCamera;                // next stamp projected from the camera
    private bool _outline;                   // next shape as an outline only
    private float _outlineWidth = 0.08f;     // share of its smaller side
    private Slider _stampLine = null!;
    private readonly TextBlock _stampLineText = new();

    private void SetupStamp()
    {
        Slider Make(double min, double max, Action<double> apply) => Ui.Slider(min, max, min, v =>
        {
            if (_fillingStamp) return;
            apply(v);
            FillStamp();
            _redraw = true;
        });

        _stampSize = Make(0, 1, t =>
        {
            var height = 0.01 * Math.Pow(300, t);
            if (Adjusting) Edit(d => d with { Height = (float)height, Width = (float)(d.Width * height / d.Height) }, false);
            else SetSize(height);
        });
        _stampStretch = Make(-1, 1, t =>
        {
            var stretch = Math.Pow(10, t);
            if (Adjusting) Edit(d => d with { Width = (float)(d.Height * RatioOf(d) * stretch) }, false);
            else _aspect = (float)stretch;
        });
        _stampOpacity = Make(0.02, 1, v =>
        {
            if (Adjusting) Edit(d => d with { Opacity = (float)v }, false);
            else SetOpacity(v);
        });
        _stampAngle = Make(-180, 180, v =>
        {
            var radians = (float)(Math.Round(v) * Math.PI / 180);
            if (Adjusting) Edit(d => d with { Angle = radians }, false);
            else _angle = radians;
        });

        _stampToggles.Margin = new Thickness(0, 0, 0, 4);
        _stampBody.Children.Add(_stampToggles);

        void Row(TextBlock label, Slider slider, Action? reset)
        {
            label.FontSize = 11;
            label.Foreground = Ui.Brush("#B9CDE4");
            var row = new DockPanel();
            if (reset != null)
            {
                var back = Ui.Button("↺", () => { reset(); FillStamp(); _redraw = true; }, false, L.T("Voltar ao normal", "Reset"));
                back.Padding = new Thickness(5, 0, 5, 1);
                back.Margin = new Thickness(4, 0, 0, 0);
                DockPanel.SetDock(back, Dock.Right);
                row.Children.Add(back);
            }
            row.Children.Add(slider);
            _stampBody.Children.Add(label);
            _stampBody.Children.Add(row);
        }
        Row(_stampSizeText, _stampSize, null);
        Row(_stampStretchText, _stampStretch, () => { if (Adjusting) Edit(d => d with { Width = (float)(d.Height * RatioOf(d)) }, true); else _aspect = 1; });
        Row(_stampOpacityText, _stampOpacity, null);
        Row(_stampAngleText, _stampAngle, () => { if (Adjusting) Edit(d => d with { Angle = 0 }, true); else _angle = 0; });
        _stampLine = Make(0.01, 0.3, v =>
        {
            if (Adjusting) Edit(d => d with { Line = (float)v }, false);
            else _outlineWidth = (float)v;
        });
        Row(_stampLineText, _stampLine, null);
        _stampBend = Make(-360, 360, v => SetBend((float)(Math.Round(v / 5) * 5)));
        Row(_stampBendText, _stampBend, () => SetBend(0));
        for (var i = 0; i < Adjustments.Length; i++)
        {
            var (_, _, low, set, _) = Adjustments[i];
            var (label, slider) = (new TextBlock(), Make(low, 1, v => SetLook(set, (float)Math.Round(v, 2))));
            _adjustments[i] = (label, slider);
            Row(label, slider, () => SetLook(set, 0));
        }
    }

    private static readonly (string Pt, string En, double Low, Func<Look, float, Look> Set, Func<Look, float> Get)[] Adjustments =
    {
        ("Brilho", "Brightness", -1, (l, v) => l with { Bright = v }, l => l.Bright),
        ("Contraste", "Contrast", -1, (l, v) => l with { Contrast = v }, l => l.Contrast),
        ("Saturação", "Saturation", -1, (l, v) => l with { Saturation = v }, l => l.Saturation),
        ("Nitidez", "Sharpness", 0, (l, v) => l with { Sharp = v }, l => l.Sharp)
    };
    private readonly (TextBlock Label, Slider Slider)[] _adjustments = new (TextBlock, Slider)[4];

    private void SetLook(Func<Look, float, Look> set, float value)
    {
        if (Adjusting)
        {
            Edit(d =>
            {
                var look = set(d.Look, value);
                return d with { Bright = look.Bright, Contrast = look.Contrast, Saturation = look.Saturation, Sharp = look.Sharp };
            }, false);
            return;
        }
        if (_tool != Tool.Image || _asset == null) return;
        _look = set(_look, value);
        _picture = PictureOf(_asset, _look, 2048);
        _redraw = true;
    }

    // Flat on the surface, or the way the camera sees it.
    private void ToggleAlignment()
    {
        if (!Adjusting) { _fromCamera = !_fromCamera; return; }
        Edit(d =>
        {
            Vector3 normal, center = d.Center;
            if (!d.Camera) normal = Vector3.Normalize(Eye - d.Center);
            else
            {
                if (ToScreen(d.Center) is not { } at || Raycast(at, Paintable) is not { } hit) return d;
                normal = Vector3.Dot(hit.Normal, Eye - hit.Point) < 0 ? -hit.Normal : hit.Normal;
                center = hit.Point;
            }
            var up = d.Up - normal * Vector3.Dot(d.Up, normal);
            if (up.LengthSquared() < 1e-4f) return d;
            return d with { Camera = !d.Camera, Center = center, Normal = normal, Up = Vector3.Normalize(up) };
        }, true);
    }

    private double RatioOf(Decal decal) => decal.Shape == Tool.Image && PictureOf(decal.Asset, new Look(decal.Bend), 512) is { } picture
        ? picture.Aspect : decal.Shape == Tool.Rectangle ? 1.6 : 1;

    private void FillStamp()
    {
        if (_stampSize == null) return;
        var decal = Adjusting ? SelectedDecal : null;
        double height = decal?.Height ?? _size;
        double stretch = decal != null ? decal.Width / (decal.Height * RatioOf(decal)) : _aspect;
        double opacity = decal?.Opacity ?? _opacity;
        double degrees = (decal?.Angle ?? _angle) * 180 / Math.PI;
        degrees = Math.IEEERemainder(degrees, 360);

        _fillingStamp = true;
        _stampSize.Value = Math.Clamp(Math.Log(height / 0.01) / Math.Log(300), 0, 1);
        _stampStretch.Value = Math.Clamp(Math.Log10(Math.Max(0.01, stretch)), -1, 1);
        _stampOpacity.Value = opacity;
        _stampAngle.Value = degrees;
        var bend = decal?.Bend ?? _look.Bend;
        var look = decal?.Look ?? _look;
        for (var i = 0; i < Adjustments.Length; i++) _adjustments[i].Slider.Value = Adjustments[i].Get(look);
        _stampBend.Value = bend;
        var shape = decal?.Shape ?? _tool;
        var isShape = shape is Tool.Rectangle or Tool.Square or Tool.Triangle or Tool.Circle;
        var line = decal?.Line ?? (_outline ? _outlineWidth : 0);
        _stampLine.Value = line > 0 ? line : _outlineWidth;
        _fillingStamp = false;
        _stampLineText.Visibility = ((FrameworkElement)_stampLine.Parent).Visibility = isShape && line > 0 ? Visibility.Visible : Visibility.Collapsed;
        _stampLineText.Text = L.T($"Espessura do contorno: {line * 100:0}%", $"Outline width: {line * 100:0}%");
        var curves = decal != null ? decal.Shape == Tool.Image : _tool == Tool.Image;
        _stampBendText.Visibility = ((FrameworkElement)_stampBend.Parent).Visibility = curves ? Visibility.Visible : Visibility.Collapsed;
        _stampBendText.Text = L.T($"Curvar: {bend:0}°", $"Curve: {bend:0}°");
        for (var i = 0; i < Adjustments.Length; i++)
        {
            var (label, slider) = _adjustments[i];
            label.Visibility = ((FrameworkElement)slider.Parent).Visibility = curves ? Visibility.Visible : Visibility.Collapsed;
            label.Text = $"{L.T(Adjustments[i].Pt, Adjustments[i].En)}: {Adjustments[i].Get(look) * 100:0}%";
        }

        _stampSizeText.Text = L.T($"Tamanho: {height * 100:0.0} cm", $"Size: {height * 100:0.0} cm");
        _stampStretchText.Text = L.T($"Esticar: {stretch * 100:0}%", $"Stretch: {stretch * 100:0}%");
        _stampOpacityText.Text = L.T($"Opacidade: {opacity * 100:0}%", $"Opacity: {opacity * 100:0}%");
        _stampAngleText.Text = L.T($"Ângulo: {degrees:0}°", $"Angle: {degrees:0}°");
        FillToggles(decal);
    }

    private void FillToggles(Decal? decal)
    {
        _stampToggles.Children.Clear();
        var flip = decal?.Flip ?? _flip;
        var tint = decal?.Tint ?? _tint;
        _stampToggles.Children.Add(Ui.Button(L.T("Inverter", "Flip"), () =>
        {
            if (Adjusting) Edit(d => d with { Flip = !d.Flip }, true);
            else _flip = !_flip;
            FillStamp();
        }, flip, L.T("Espelha a imagem na horizontal", "Mirrors the image horizontally")));
        _stampToggles.Children.Add(Ui.Button(L.T("Alinhar horizontalmente", "Align horizontally"), () => { _straight = !_straight; DrawOptions(); FillStamp(); }, _straight,
            L.T("Alinhada com o horizonte e o carro", "Level with the horizon and the car")));

        var kind = decal?.Shape ?? _tool;
        if (kind is Tool.Rectangle or Tool.Square or Tool.Triangle or Tool.Circle)
        {
            var hollow = decal != null ? decal.Line > 0 : _outline;
            _stampToggles.Children.Add(Ui.Button(L.T("Só contorno", "Outline only"), () =>
            {
                if (Adjusting) Edit(d => d with { Line = d.Line > 0 ? 0 : _outlineWidth }, true);
                else _outline = !_outline;
                FillStamp();
                _redraw = true;
            }, hollow, L.T("Desenha só a borda da forma", "Draws only the edge of the shape")));
        }

        var camera = decal?.Camera ?? _fromCamera;
        _stampToggles.Children.Add(Ui.Button(camera ? L.T("Alinhar à câmera", "Align to camera") : L.T("Alinhar à superfície", "Align to surface"),
            () => { ToggleAlignment(); FillStamp(); }, true,
            L.T("Mostra o alinhamento ligado. Clique para alternar entre superfície e câmera.",
                "Shows the alignment in use. Click to switch between surface and camera.")));
        _stampToggles.Children.Add(Ui.Button(L.T("Ignorar limites de textura", "Ignore texture limits"), () =>
        {
            Settings.Current.ShowBeyond = !Settings.Current.ShowBeyond;
            Settings.Current.Save();
            _redraw = true;
            FillStamp();
        }, Settings.Current.ShowBeyond, L.T("Mostra a imagem inteira, inclusive o que passa da lataria", "Shows the whole picture, past the bodywork too")));
        if (decal == null)
            _stampToggles.Children.Add(Ui.Button(L.T("Selecionar área a ser aplicada", "Select the area to apply"),
                () => { _cutOnPlace = !_cutOnPlace; FillStamp(); }, _cutOnPlace,
                L.T("Depois de colocar, escolha com pincel ou área o que fica", "After placing, choose what stays with a brush or a rectangle")));

        var front = decal?.Front ?? Settings.Current.FrontOnly;
        _stampToggles.Children.Add(Ui.Button(L.T("Não ultrapassar superfície", "Stay on the surface"), () =>
        {
            if (Adjusting) Edit(d => d with { Front = !d.Front }, true);
            else ToggleFront();
            FillStamp();
        }, front, L.T("Não pinta o que está escondido atrás da lataria", "Leaves surfaces behind the bodywork alone")));

        // Tint and recolour ask for their colour right away.
        var current = decal != null ? Rgb(decal.Color) : _color;
        void Tint(int mode, string text, string tip)
        {
            void Set(System.Windows.Media.Color color)
            {
                if (Adjusting) Edit(d => d with { Tint = mode, Color = Argb(color) }, true);
                else
                {
                    _tint = mode;
                    if (mode != 0) SetColor(color, true);
                }
                FillStamp();
                _redraw = true;
            }
            _stampToggles.Children.Add(mode == 0
                ? Ui.Button(text, () => Set(current), tint == mode, tip)
                : ColorPopup.Button(text, current, _recent, Set, tint == mode, tip));
        }
        Tint(0, L.T("Original", "Original"), L.T("Cores da própria imagem", "The picture's own colours"));
        Tint(1, L.T("Tingir", "Tint"), L.T("Multiplica a imagem pela cor atual: o branco vira a cor, o preto continua preto",
            "Multiplies by the current colour: white takes it, black stays black"));
        Tint(2, L.T("Recolorir", "Recolour"), L.T("Troca todas as cores da imagem pela cor atual, mantendo o formato",
            "Replaces every colour of the picture with the current one, keeping its shape"));
    }
}
