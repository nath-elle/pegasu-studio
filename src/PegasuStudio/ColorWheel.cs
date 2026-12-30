using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>
/// Hue ring around a triangle: its corners are the pure hue, white and black, and it turns with the hue.
/// Drawn at the real pixel size of the space it is given.
/// </summary>
public sealed class ColorWheel : FrameworkElement
{
    private const double Inner = 0.80; // ring from here to the rim, as parts of the radius
    private BitmapSource? _ring, _triangle;
    private (int Size, double Hue) _drawn;
    private int _dragging; // 1 ring, 2 triangle

    public event Action? Picked;
    public event Action? ShadeChosen;         // the mouse was let go inside the triangle
    public double Hue { get; private set; }
    public double Saturation { get; private set; } = 0.9;
    public double Value { get; private set; } = 0.9;

    private double Side => Math.Min(ActualWidth, ActualHeight);
    private Point Centre => new(ActualWidth / 2, ActualHeight / 2);

    public void Set(double hue, double saturation, double value)
    {
        (Hue, Saturation, Value) = (hue, saturation, value);
        InvalidateVisual();
    }

    /// <summary>Shows a colour chosen elsewhere. Greys and black keep the hue that was there.</summary>
    public void Show(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), span = max - min;
        var hue = Hue;
        if (span > 0)
            hue = max == r ? (60 * ((g - b) / span) + 360) % 360 : max == g ? 60 * ((b - r) / span) + 120 : 60 * ((r - g) / span) + 240;
        Set(hue, max > 0 ? span / max : Saturation, max);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }

    // The corners, as distances from the centre in parts of the radius: hue, white, black.
    private (Point Hue, Point White, Point Black) Corners()
    {
        Point At(double degrees) => new(Math.Cos(degrees * Math.PI / 180) * Inner * 0.96, Math.Sin(degrees * Math.PI / 180) * Inner * 0.96);
        return (At(Hue), At(Hue + 120), At(Hue - 120));
    }

    private static (double H, double W) Weights(Point p, (Point Hue, Point White, Point Black) c)
    {
        double ux = c.Hue.X - c.Black.X, uy = c.Hue.Y - c.Black.Y, vx = c.White.X - c.Black.X, vy = c.White.Y - c.Black.Y;
        double px = p.X - c.Black.X, py = p.Y - c.Black.Y, det = ux * vy - vx * uy;
        return ((px * vy - vx * py) / det, (ux * py - px * uy) / det);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var side = Side;
        if (side < 8) return;
        // The whole area takes clicks.
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var size = Math.Clamp((int)Math.Round(side * VisualTreeHelper.GetDpi(this).DpiScaleX), 8, 900);
        if (_ring == null || _ring.PixelWidth != size) _ring = DrawRing(size);
        if (_triangle == null || _drawn != (size, Hue)) { _triangle = DrawTriangle(size); _drawn = (size, Hue); }

        var centre = Centre;
        var area = new Rect(centre.X - side / 2, centre.Y - side / 2, side, side);
        drawing.DrawImage(_ring, area);
        drawing.DrawImage(_triangle, area);

        void Marker(double x, double y)
        {
            var at = new Point(centre.X + x * side / 2, centre.Y + y * side / 2);
            drawing.DrawEllipse(null, new Pen(Brushes.Black, 1), at, 5.5, 5.5);
            drawing.DrawEllipse(null, new Pen(Brushes.White, 1.6), at, 4.5, 4.5);
        }
        var angle = Hue * Math.PI / 180;
        Marker(Math.Cos(angle) * (1 + Inner) / 2, Math.Sin(angle) * (1 + Inner) / 2);
        var c = Corners();
        double h = Saturation * Value, w = Value * (1 - Saturation), k = 1 - Value;
        Marker(c.Hue.X * h + c.White.X * w + c.Black.X * k, c.Hue.Y * h + c.White.Y * w + c.Black.Y * k);
    }

    private static BitmapSource Bitmap(int size, byte[] data)
    {
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, data, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource DrawRing(int size)
    {
        var data = new byte[size * size * 4];
        var half = size / 2.0;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            double dx = x + 0.5 - half, dy = y + 0.5 - half, distance = Math.Sqrt(dx * dx + dy * dy);
            var cover = Math.Clamp(Math.Min(half - distance, distance - half * Inner), 0, 1); // smooth edges
            if (cover <= 0) continue;
            var color = FromHsv((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, 1, 1);
            var at = (y * size + x) * 4;
            data[at] = color.B; data[at + 1] = color.G; data[at + 2] = color.R; data[at + 3] = (byte)(cover * 255);
        }
        return Bitmap(size, data);
    }

    private BitmapSource DrawTriangle(int size)
    {
        var data = new byte[size * size * 4];
        var half = size / 2.0;
        var c = Corners();
        var pure = FromHsv(Hue, 1, 1);
        // Height of the triangle in pixels, to smooth its edges over one pixel.
        var height = Inner * 0.96 * 1.5 * half;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var (h, w) = Weights(new Point((x + 0.5 - half) / half, (y + 0.5 - half) / half), c);
            var cover = Math.Clamp(Math.Min(h, Math.Min(w, 1 - h - w)) * height + 0.5, 0, 1);
            if (cover <= 0) continue;
            h = Math.Clamp(h, 0, 1);
            w = Math.Clamp(w, 0, 1 - h);
            var at = (y * size + x) * 4;
            data[at] = (byte)(h * pure.B + w * 255 + 0.5);
            data[at + 1] = (byte)(h * pure.G + w * 255 + 0.5);
            data[at + 2] = (byte)(h * pure.R + w * 255 + 0.5);
            data[at + 3] = (byte)(cover * 255);
        }
        return Bitmap(size, data);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Side < 8) return;
        var p = Relative(e.GetPosition(this));
        _dragging = Math.Sqrt(p.X * p.X + p.Y * p.Y) > Inner * 0.98 ? 1 : 2;
        CaptureMouse();
        Pick(p);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && _dragging != 0) Pick(Relative(e.GetPosition(this)));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var shade = _dragging == 2;
        _dragging = 0;
        ReleaseMouseCapture();
        if (shade) ShadeChosen?.Invoke();
    }

    private Point Relative(Point p) => new((p.X - Centre.X) / (Side / 2), (p.Y - Centre.Y) / (Side / 2));

    private void Pick(Point p)
    {
        if (_dragging == 1) Set((Math.Atan2(p.Y, p.X) * 180 / Math.PI + 360) % 360, Saturation, Value);
        else
        {
            var (h, w) = Weights(p, Corners());
            // Outside the triangle: the nearest sensible point of it.
            h = Math.Clamp(h, 0, 1);
            w = Math.Clamp(w, 0, 1);
            if (h + w > 1) (h, w) = (h / (h + w), w / (h + w));
            var value = h + w;
            Set(Hue, value > 0.001 ? h / value : Saturation, value);
        }
        Picked?.Invoke();
    }

    public static Color FromHsv(double h, double s, double v)
    {
        double F(int n)
        {
            var k = (n + h / 60) % 6;
            return v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return Color.FromRgb((byte)(F(5) * 255 + 0.5), (byte)(F(3) * 255 + 0.5), (byte)(F(1) * 255 + 0.5));
    }
}
