using System;
using System.Windows;
using System.Windows.Controls;

namespace PegasuStudio;

/// <summary>Outline and shadow controls, for the selected object or the next one.</summary>
public partial class CarView
{
    private Effects _fx = new();
    private readonly StackPanel _fxBody = new();
    private readonly WrapPanel _fxButtons = new();
    private Slider? _fxEdge, _fxShadow, _fxDistance, _fxAngle, _fxBlur;
    private readonly TextBlock _fxEdgeText = new(), _fxShadowText = new(), _fxDistanceText = new(), _fxAngleText = new(), _fxBlurText = new();

    private static System.Windows.Media.Color Rgb(uint v) =>
        System.Windows.Media.Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    private Effects? PendingFx => _fx.Any ? _fx : null;

    private void SetupEffects()
    {
        Slider Row(TextBlock label, double min, double max, Func<Effects, double, Effects> set)
        {
            var slider = Ui.Slider(min, max, min, v =>
            {
                if (_fillingStamp) return;
                SetFx(f => set(f, v), false);
            });
            label.FontSize = 11;
            label.Foreground = Ui.Brush("#B9CDE4");
            _fxBody.Children.Add(label);
            _fxBody.Children.Add(slider);
            return slider;
        }
        _fxEdge = Row(_fxEdgeText, 0, 5, (f, v) => f with { Edge = (float)Math.Round(v, 1) / 100 });
        _fxShadow = Row(_fxShadowText, 0, 1, (f, v) => f with { Shadow = v < 0.03 ? 0 : (float)Math.Round(v, 2) });
        _fxDistance = Row(_fxDistanceText, 0, 10, (f, v) => f with { Distance = (float)Math.Round(v, 1) / 100 });
        _fxAngle = Row(_fxAngleText, -180, 180, (f, v) => f with { Angle = (float)Math.Round(v) });
        _fxBlur = Row(_fxBlurText, 0, 5, (f, v) => f with { Blur = (float)Math.Round(v, 1) / 100 });
        _fxBody.Children.Add(_fxButtons);
    }

    private void SetFx(Func<Effects, Effects> change, bool now)
    {
        if (Adjusting)
            Edit(d =>
            {
                var next = change(d.Fx ?? new Effects());
                return d with { Fx = next.Any ? next : null };
            }, now);
        else _fx = change(_fx);
        FillEffects();
    }

    private void FillEffects()
    {
        if (_fxEdge == null) return;
        var decal = Adjusting ? SelectedDecal : null;
        var show = decal != null || IsStamp(_tool) || _tool == Tool.Line || (_tool == Tool.Brush && _editableStroke);
        _fxBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var fx = decal != null ? decal.Fx ?? new Effects() : _fx;
        var was = _fillingStamp;
        _fillingStamp = true;
        _fxEdge.Value = fx.Edge * 100;
        _fxShadow!.Value = fx.Shadow;
        _fxDistance!.Value = fx.Distance * 100;
        _fxAngle!.Value = fx.Angle;
        _fxBlur!.Value = fx.Blur * 100;
        _fillingStamp = was;
        _fxEdgeText.Text = L.T($"Contorno: {fx.Edge * 100:0.0} cm", $"Outline: {fx.Edge * 100:0.0} cm");
        _fxShadowText.Text = L.T($"Sombra: {fx.Shadow * 100:0}%", $"Shadow: {fx.Shadow * 100:0}%");
        _fxDistanceText.Text = L.T($"Distância da sombra: {fx.Distance * 100:0.0} cm", $"Shadow distance: {fx.Distance * 100:0.0} cm");
        _fxAngleText.Text = L.T($"Direção da sombra: {fx.Angle:0}°", $"Shadow direction: {fx.Angle:0}°");
        _fxBlurText.Text = L.T($"Desfoque da sombra: {fx.Blur * 100:0.0} cm", $"Shadow blur: {fx.Blur * 100:0.0} cm");
        foreach (var element in new FrameworkElement[] { _fxDistance, _fxAngle, _fxBlur, _fxDistanceText, _fxAngleText, _fxBlurText })
            element.Visibility = fx.Shadow > 0 ? Visibility.Visible : Visibility.Collapsed;
        _fxButtons.Children.Clear();
        _fxButtons.Children.Add(ColorPopup.Button(L.T("Cor do contorno", "Outline colour"), Rgb(fx.EdgeColor), _recent,
            c => SetFx(f => f with { EdgeColor = Argb(c), Edge = f.Edge > 0 ? f.Edge : 0.01f }, true)));
        _fxButtons.Children.Add(ColorPopup.Button(L.T("Cor da sombra", "Shadow colour"), Rgb(fx.ShadowColor), _recent,
            c => SetFx(f => f with { ShadowColor = Argb(c), Shadow = f.Shadow > 0 ? f.Shadow : 0.6f }, true)));
    }
}
