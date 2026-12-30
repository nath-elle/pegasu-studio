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
    // ---------- colour ----------

    private readonly StackPanel _colorControls = new();

    private void DrawColorPanel()
    {
        _colorBody.Children.Clear();
        _colorControls.Children.Clear();
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_swatch, Dock.Left);
        row.Children.Add(Fresh(_swatch));
        row.Children.Add(Fresh(_hex));
        _colorControls.Children.Add(row);
        _colorControls.Children.Add(Fresh(_recentBox));
        _colorBody.Children.Add(Fresh(_wheel));
        _colorBody.Children.Add(_colorControls);
        DrawRecent();
        ArrangeColor();
    }

    // Wheel above the controls in a tall window, beside them in a wide one.
    private void ArrangeColor()
    {
        double width = _colorBody.ActualWidth, height = _colorBody.ActualHeight;
        var wide = width > 300 && width > height * 1.2;
        _colorBody.RowDefinitions.Clear();
        _colorBody.ColumnDefinitions.Clear();
        if (wide)
        {
            _colorBody.ColumnDefinitions.Add(new ColumnDefinition());
            _colorBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _colorControls.Width = Math.Clamp(width * 0.45, 160, 360);
            _colorControls.Margin = new Thickness(10, 0, 0, 0);
        }
        else
        {
            _colorBody.RowDefinitions.Add(new RowDefinition { MinHeight = 60 });
            _colorBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _colorControls.Width = double.NaN;
            _colorControls.Margin = new Thickness(0, 8, 0, 0);
        }
        Grid.SetRow(_colorControls, wide ? 0 : 1);
        Grid.SetColumn(_colorControls, wide ? 1 : 0);
        _colorControls.VerticalAlignment = wide ? VerticalAlignment.Center : VerticalAlignment.Top;
    }

    // Lets an element that is kept between redraws be placed again.
    private static T Fresh<T>(T element) where T : FrameworkElement
    {
        if (element.Parent is Panel panel) panel.Children.Remove(element);
        return element;
    }

    private void DrawRecent()
    {
        _recentBox.Children.Clear();
        var colours = "FFFFFF CCCCCC 999999 FF0000 FF8000 FFFF00 80FF00 00FF00 00FF80 00FFFF 0080FF 0000FF 8000FF FF00FF FF0080 000000 333333 666666 802020 804020 806020 206020 206060 203060"
            .Split(' ').Select(h => (Color)ColorConverter.ConvertFromString("#" + h));
        foreach (var color in colours.Concat(_recent.Take(12)))
        {
            var box = new Border
            {
                Width = 13, Height = 13, Margin = new Thickness(0, 0, 1, 1),
                Background = new SolidColorBrush(color), Cursor = Cursors.Hand
            };
            box.MouseLeftButtonDown += (_, _) => SetColor(color, true);
            _recentBox.Children.Add(box);
        }
    }

    private void FromWheel() => SetColor(ColorWheel.FromHsv(_wheel.Hue, _wheel.Saturation, _wheel.Value), false, true);

    private void SetColor(Color color, bool remember, bool fromWheel = false)
    {
        _color = color;
        if (!fromWheel) _wheel.Show(color);
        _swatch.Background = new SolidColorBrush(color);
        WordsColour(color);
        _hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        if (!remember) return;
        _recent.Remove(color);
        _recent.Insert(0, color);
        DrawRecent();
    }

    private void FromHex()
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString("#" + _hex.Text.Trim().TrimStart('#'));
            SetColor(Color.FromRgb(color.R, color.G, color.B), true);
        }
        catch (FormatException) { SetColor(_color, false); }
    }
}
