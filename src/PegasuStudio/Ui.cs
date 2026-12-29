using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PegasuStudio;

/// <summary>Small building blocks of the editor interface.</summary>
public static class Ui
{
    /// <summary>Set by the self test so that no window waits for a click.</summary>
    public static bool Unattended;

    public static void Inform(string text)
    {
        if (!Unattended) MessageBox.Show(text, "PEGASU Studio");
    }

    public static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
    public const string Accent = "#2F6FAE", Idle = "#1F2836";

    /// <summary>A boxed section of the options bar.</summary>
    public static Border Group(string title, params UIElement[] content)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 28 };
        if (title.Length > 0)
        {
            var label = Label(title, content.Length == 0 ? "#EAF4FF" : "#7F96AF");
            label.Margin = new Thickness(0, 0, content.Length == 0 ? 0 : 8, 0);
            row.Children.Add(label);
        }
        foreach (var element in content)
        {
            if (element is Button button) button.Margin = new Thickness(0, 0, 3, 0);
            row.Children.Add(element);
        }
        return new Border
        {
            Child = row, Background = Brush("#141B26"), BorderBrush = Brush("#16FFFFFF"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 6, 2), Margin = new Thickness(0, 2, 6, 2)
        };
    }

    // Icons drawn for PEGASU on a 24x24 grid.
    public static string Icon(Tool tool) => tool switch
    {
        Tool.Navigate => "M3,21 L3,11 L11,3 L21,3 L21,21 Z M6,11 L12,5.5 L18.5,5.5 L18.5,11 Z M15,15 L18,15", // a car door
        Tool.Brush => "M20,3 L9,14 M7,14 C3,14 4,19 2,21 C7,22 11,20 10,17 C10,15 9,14 7,14 Z",
        Tool.Eraser => "M3,16 L13,5 L21,12 L13,21 L8,21 Z M8,11 L16,18 M13,21 L22,21",
        Tool.Line => "M4,20 L20,4 M3,19 L5,21 M19,3 L21,5",
        Tool.Guide => "M3,3 L21,3 L21,21 L3,21 Z M9,3 L9,21 M15,3 L15,21 M3,9 L21,9 M3,15 L21,15",
        Tool.Bucket => "M4,12 L12,4 L20,12 L12,20 Z M4,12 L20,12 M12,4 L9,1 M21,15 C19,18 19,20 21,20 C23,20 23,18 21,15 Z",
        Tool.Picker => "M14,4 L20,10 M17,7 L7,17 L3,21 L4,16 L14,6 M15,3 C19,0 24,5 21,9",
        Tool.Image => "M3,4 L21,4 L21,20 L3,20 Z M5,18 L10,11 L14,16 L16,13 L19,18 M16,7 L17,8",
        Tool.Transform => "M6,2 L6,19 L10.5,15 L13.5,22 L16.5,20.7 L13.5,14 L19,14 Z", // pointer
        Tool.ObjectEraser => "M3,16 L13,5 L21,12 L13,21 L8,21 Z M8,11 L16,18 M2,2 L8,2 L8,8 L2,8 Z",
        Tool.Cut => "M6,3 L16,16 M18,3 L8,16 M6,19 m-3,0 a3,3 0 1 0 6,0 a3,3 0 1 0 -6,0 M18,19 m-3,0 a3,3 0 1 0 6,0 a3,3 0 1 0 -6,0",
        Tool.Rectangle => "M2,6 L22,6 L22,18 L2,18 Z",
        Tool.Square => "M4,4 L20,4 L20,20 L4,20 Z",
        Tool.Triangle => "M12,3 L22,20 L2,20 Z",
        _ => "M12,3 A9,9 0 1 1 11.99,3 Z"
    };

    public static Path Shape(string data, Brush stroke, double size = 18) => new()
    {
        Data = Geometry.Parse(data),
        Stroke = stroke,
        StrokeThickness = 1.7,
        StrokeLineJoin = PenLineJoin.Round,
        Stretch = Stretch.Uniform,
        Width = size,
        Height = size
    };

    public static Button Button(object content, Action click, bool selected = false, string? tip = null)
    {
        var button = new Button
        {
            Content = content,
            Background = Brush(selected ? Accent : Idle),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(0, 0, 4, 4),
            Focusable = false,
            ToolTip = tip
        };
        button.Click += (_, _) => click();
        return button;
    }

    public static TextBlock Label(string text, string color = "#8FA7C0") =>
        new() { Text = text, Foreground = Brush(color), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };

    public static Slider Slider(double min, double max, double value, Action<double> changed, double width = double.NaN)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = width, Focusable = false, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        slider.ValueChanged += (_, e) => changed(e.NewValue);
        return slider;
    }

    /// <summary>A button that opens a list of choices.</summary>
    public static Button Menu(string title, Func<IEnumerable<(string Text, bool Checked, Action Run)>> items)
    {
        Button button = null!;
        button = Button(title, () =>
        {
            var list = new StackPanel { MinWidth = 210 };
            var popup = new Popup { PlacementTarget = button, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            foreach (var (text, on, run) in items())
            {
                var item = Button((on ? "✓  " : "     ") + text, () => { popup.IsOpen = false; run(); });
                item.HorizontalContentAlignment = HorizontalAlignment.Left;
                item.Margin = new Thickness(0, 0, 0, 2);
                list.Children.Add(item);
            }
            popup.Child = new Border
            {
                Background = Brush("#171D27"), BorderBrush = Brush("#2C3A4D"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(6),
                Child = new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
            };
            popup.IsOpen = true;
        });
        button.Background = Brushes.Transparent;
        button.Margin = new Thickness(0);
        return button;
    }
}
