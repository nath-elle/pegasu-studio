using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PegasuStudio;

/// <summary>A panel over the viewport that can be moved, resized, closed and reopened.</summary>
public sealed class FloatPanel : Border
{
    public readonly string Id;
    public readonly PanelState State;
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, FontSize = 11 };
    private readonly Canvas _host;
    private Point _start;
    private double _x, _y, _w, _h;

    public FloatPanel(Canvas host, string id, PanelState fallback, UIElement content, bool scroll = true)
    {
        _host = host;
        Id = id;
        if (!Settings.Current.Panels.TryGetValue(id, out var state))
            Settings.Current.Panels[id] = state = fallback;
        State = state;

        Background = Ui.Brush("#F2171D27");
        BorderBrush = Ui.Brush("#2C3A4D");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);

        var close = new TextBlock { Text = "✕", Cursor = Cursors.Hand, Foreground = Ui.Brush("#7F96AF"), FontSize = 11 };
        close.MouseLeftButtonDown += (_, e) => { e.Handled = true; SetOpen(false); };
        var bar = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        _title.Foreground = Ui.Brush("#B9CDE4");
        bar.Children.Add(_title);
        var header = new Border { Child = bar, Padding = new Thickness(10, 6, 10, 6), Background = Ui.Brush("#1F2836"), CornerRadius = new CornerRadius(8, 8, 0, 0), Cursor = Cursors.SizeAll };
        header.MouseLeftButtonDown += (_, e) => Begin(header, e);
        header.MouseMove += (_, e) =>
        {
            if (!header.IsMouseCaptured) return;
            var d = e.GetPosition(_host) - _start;
            Store(Math.Clamp(_x + d.X, 0, Math.Max(0, _host.ActualWidth - 60)), Math.Clamp(_y + d.Y, 0, Math.Max(0, _host.ActualHeight - 30)));
            Place();
        };
        header.MouseLeftButtonUp += (_, _) => End(header);

        var grip = new Path
        {
            Data = Geometry.Parse("M10,2 L2,10 M10,6 L6,10"),
            Stroke = Ui.Brush("#6F859C"), StrokeThickness = 1, Width = 14, Height = 14,
            Fill = Brushes.Transparent, Cursor = Cursors.SizeNWSE,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        grip.MouseLeftButtonDown += (_, e) => Begin(grip, e);
        grip.MouseMove += (_, e) =>
        {
            if (!grip.IsMouseCaptured) return;
            var d = e.GetPosition(_host) - _start;
            var right = _x + _w;
            State.Width = Math.Clamp(_w + d.X, 160, 700);
            State.Height = Math.Clamp(_h + d.Y, 80, 900);
            Store(_x, _y);
            Place();
        };
        grip.MouseLeftButtonUp += (_, _) => End(grip);

        var body = new Grid();
        body.Children.Add(scroll
            ? new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10), Focusable = false }
            : new Border { Child = content, Padding = new Thickness(10) });
        body.Children.Add(grip);
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(body);
        Child = layout;

        host.Children.Add(this);
        host.SizeChanged += (_, _) => Place();
        Place();
    }

    public string Title { get => _title.Text; set => _title.Text = value; }

    public void SetOpen(bool open)
    {
        State.Open = open;
        Place();
        if (open) { _host.Children.Remove(this); _host.Children.Add(this); } // bring to front
        Settings.Current.Save();
    }

    private void Begin(UIElement element, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _start = e.GetPosition(_host);
        _x = Canvas.GetLeft(this);
        _y = Canvas.GetTop(this);
        _w = State.Width;
        _h = State.Height;
        _host.Children.Remove(this);
        _host.Children.Add(this);
        element.CaptureMouse();
    }

    private static void End(UIElement element)
    {
        element.ReleaseMouseCapture();
        Settings.Current.Save();
    }

    // Panels on the right half stick to the right edge when the window changes size.
    private void Store(double x, double y)
    {
        State.X = x + State.Width / 2 > _host.ActualWidth / 2 && _host.ActualWidth > 0 ? Math.Min(x - _host.ActualWidth, -1) : x;
        State.Y = y;
    }

    private void Place()
    {
        Visibility = State.Open ? Visibility.Visible : Visibility.Collapsed;
        double width = _host.ActualWidth, height = _host.ActualHeight;
        Width = State.Width;
        var x = State.X < 0 ? width + State.X : State.X;
        var y = State.Y < 0 ? height + State.Y : State.Y;
        if (width > 0) x = Math.Clamp(x, 0, Math.Max(0, width - 60));
        if (height > 0) y = Math.Clamp(y, 0, Math.Max(0, height - 30));
        Height = height > 0 ? Math.Min(State.Height, Math.Max(60, height - y)) : State.Height;
        Canvas.SetLeft(this, x);
        Canvas.SetTop(this, y);
    }
}
