using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PegasuStudio;

/// <summary>Hue and saturation wheel.</summary>
public sealed class ColorWheel : Canvas
{
    private const int Size = 180;
    private readonly Ellipse _marker = new() { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    public event Action? Picked;
    public double Hue { get; private set; }
    public double Saturation { get; private set; } = 0.9;

    public ColorWheel()
    {
        Width = Height = Size;
        var data = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            double dx = x - Size / 2.0, dy = y - Size / 2.0, r = Math.Sqrt(dx * dx + dy * dy) / (Size / 2.0);
            if (r > 1) continue;
            var c = FromHsv((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, r, 1);
            var at = (y * Size + x) * 4;
            data[at] = c.B; data[at + 1] = c.G; data[at + 2] = c.R; data[at + 3] = 255;
        }
        Children.Add(new Image { Source = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, data, Size * 4) });
        Children.Add(_marker);
        Set(0, 0.9);
    }

    public void Set(double hue, double saturation)
    {
        Hue = hue;
        Saturation = saturation;
        var angle = hue * Math.PI / 180;
        SetLeft(_marker, Size / 2.0 + Math.Cos(angle) * saturation * Size / 2 - 6);
        SetTop(_marker, Size / 2.0 + Math.Sin(angle) * saturation * Size / 2 - 6);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { CaptureMouse(); Pick(e.GetPosition(this)); }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Pick(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    private void Pick(Point p)
    {
        double dx = p.X - Size / 2.0, dy = p.Y - Size / 2.0;
        Set((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (Size / 2.0)));
        Picked?.Invoke();
    }

    public static Color FromHsv(double h, double s, double v)
    {
        double F(int n)
        {
            var k = (n + h / 60) % 6;
            return v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return Color.FromRgb((byte)(F(5) * 255), (byte)(F(3) * 255), (byte)(F(1) * 255));
    }
}
