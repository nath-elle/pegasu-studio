using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>Hue and saturation wheel, drawn at the real pixel size of the space it is given.</summary>
public sealed class ColorWheel : FrameworkElement
{
    private BitmapSource? _bitmap;
    public event Action? Picked;
    public double Hue { get; private set; }
    public double Saturation { get; private set; } = 0.9;

    private double Side => Math.Min(ActualWidth, ActualHeight);
    private Point Centre => new(ActualWidth / 2, ActualHeight / 2);

    public void Set(double hue, double saturation)
    {
        Hue = hue;
        Saturation = saturation;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var side = Side;
        if (side < 8) return;
        // The whole area takes clicks.
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var size = Math.Clamp((int)Math.Round(side * VisualTreeHelper.GetDpi(this).DpiScaleX), 8, 1600);
        if (_bitmap == null || _bitmap.PixelWidth != size) _bitmap = Draw(size);
        var centre = Centre;
        drawing.DrawImage(_bitmap, new Rect(centre.X - side / 2, centre.Y - side / 2, side, side));
        var angle = Hue * Math.PI / 180;
        var marker = new Point(centre.X + Math.Cos(angle) * Saturation * side / 2, centre.Y + Math.Sin(angle) * Saturation * side / 2);
        drawing.DrawEllipse(null, new Pen(Brushes.Black, 1), marker, 7, 7);
        drawing.DrawEllipse(null, new Pen(Brushes.White, 2), marker, 6, 6);
    }

    private static BitmapSource Draw(int size)
    {
        var data = new byte[size * size * 4];
        var half = size / 2.0;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            double dx = x + 0.5 - half, dy = y + 0.5 - half, distance = Math.Sqrt(dx * dx + dy * dy);
            var cover = Math.Clamp(half - distance, 0, 1); // smooth rim
            if (cover <= 0) continue;
            var c = FromHsv((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, distance / half), 1);
            var at = (y * size + x) * 4;
            data[at] = c.B; data[at + 1] = c.G; data[at + 2] = c.R; data[at + 3] = (byte)(cover * 255);
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, data, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { CaptureMouse(); Pick(e.GetPosition(this)); }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Pick(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    private void Pick(Point p)
    {
        if (Side < 8) return;
        double dx = p.X - Centre.X, dy = p.Y - Centre.Y;
        Set((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (Side / 2)));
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
