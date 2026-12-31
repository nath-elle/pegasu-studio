using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>A small colour picker that opens beside a button and closes once a colour is chosen.</summary>
internal static class ColorPopup
{
    private static readonly string[] Basics =
        { "#FFFFFF", "#000000", "#808890", "#E61919", "#FF7A00", "#FFDC00", "#1FB64C", "#00B8D9", "#1E5BFF", "#7828C8", "#FF4FA3" };

    public static void Open(UIElement beside, Color start, IEnumerable<Color> recent, Action<Color> chosen)
    {
        var popup = new Popup { PlacementTarget = beside, Placement = PlacementMode.Left, StaysOpen = false, AllowsTransparency = true };
        void Choose(Color color)
        {
            popup.IsOpen = false;
            chosen(color);
        }
        var wheel = new ColorWheel { Width = 170, Height = 170 };
        wheel.Show(start);
        // The ring only picks the hue; picking the shade finishes.
        wheel.ShadeChosen += () => Choose(ColorWheel.FromHsv(wheel.Hue, wheel.Saturation, wheel.Value));
        var swatches = new WrapPanel { MaxWidth = 176, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var color in Basics.Select(c => (Color)ColorConverter.ConvertFromString(c)).Concat(recent.Take(11)))
        {
            var swatch = new Border
            {
                Width = 14, Height = 14, Margin = new Thickness(1), CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(color), BorderBrush = Ui.Brush("#5A6B82"), BorderThickness = new Thickness(1)
            };
            swatch.MouseLeftButtonUp += (_, _) => Choose(color);
            swatches.Children.Add(swatch);
        }
        var body = new StackPanel();
        body.Children.Add(wheel);
        body.Children.Add(swatches);
        // The exact code: shows the current one and accepts another with Enter.
        var hex = new TextBox
        {
            Text = $"#{start.R:X2}{start.G:X2}{start.B:X2}", MaxLength = 7, Margin = new Thickness(1, 6, 1, 0),
            Background = Ui.Brush("#0F141C"), Foreground = Brushes.White, CaretBrush = Brushes.White,
            BorderBrush = Ui.Brush("#2C3A4D"), ToolTip = "Hex + Enter"
        };
        hex.GotKeyboardFocus += (_, _) => hex.SelectAll();
        hex.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            var text = hex.Text.Trim().TrimStart('#');
            if (text.Length == 6 && int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var v))
                Choose(Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v));
            else hex.Foreground = Brushes.OrangeRed;
        };
        body.Children.Add(hex);
        popup.Child = new Border
        {
            Background = Ui.Brush("#171D27"), BorderBrush = Ui.Brush("#2C3A4D"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8), Child = body
        };
        popup.IsOpen = true;
    }

    /// <summary>A button with a square of its colour; clicking it opens the picker.</summary>
    public static Button Button(string label, Color current, IEnumerable<Color> recent, Action<Color> chosen, bool selected = false, string? tip = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0),
            BorderBrush = Brushes.White, BorderThickness = new Thickness(1), Background = new SolidColorBrush(current)
        });
        row.Children.Add(new TextBlock { Text = label, FontSize = 11 });
        System.Windows.Controls.Button button = null!;
        button = Ui.Button(row, () => Open(button, current, recent, chosen), selected, tip);
        return button;
    }
}
