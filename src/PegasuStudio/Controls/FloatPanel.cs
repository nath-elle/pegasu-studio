using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PegasuStudio;

public enum PanelFit { Fill, Scroll }

/// <summary>A panel over the viewport that can be moved, resized, closed and reopened.</summary>
public sealed class FloatPanel : Border
{
    public readonly string Id;
    public readonly PanelState State;
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, FontSize = 11 };
    private readonly Canvas _host;
    private Point _start;
    private double _x, _y, _w, _h;

    public FloatPanel(Canvas host, string id, PanelState fallback, UIElement content, PanelFit fit)
    {
        _host = host;
        Id = id;
        if (!Settings.Current.Panels.TryGetValue(id, out var state))
            Settings.Current.Panels[id] = state = fallback;
        State = state;

        Background = Ui.Brush("#F7182030");
        BorderBrush = Ui.Brush("#24FFFFFF");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);

        var close = new TextBlock { Text = "✕", Cursor = Cursors.Hand, Foreground = Ui.Brush("#7F96AF"), FontSize = 11 };
        close.MouseLeftButtonDown += (_, e) => { e.Handled = true; SetOpen(false); };
        var bar = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        _title.Foreground = Ui.Brush("#B9CDE4");
        bar.Children.Add(_title);
        var header = new Border
        {
            Child = bar, Padding = new Thickness(10, 7, 10, 7), Background = Ui.Brush("#212B3B"), CornerRadius = new CornerRadius(9, 9, 0, 0),
            BorderBrush = Ui.Brush("#18FFFFFF"), BorderThickness = new Thickness(0, 0, 0, 1), Cursor = Cursors.SizeAll
        };
        header.MouseLeftButtonDown += (_, e) => Begin(header, e);
        header.MouseMove += (_, e) =>
        {
            if (!header.IsMouseCaptured) return;
            var d = e.GetPosition(_host) - _start;
            Store(Math.Clamp(_x + d.X, 0, Math.Max(0, _host.ActualWidth - 60)), Math.Clamp(_y + d.Y, 0, Math.Max(0, _host.ActualHeight - 30)));
            Place();
        };
        header.MouseLeftButtonUp += (_, _) => End(header);

        var body = new Grid();
        body.Children.Add(fit == PanelFit.Scroll
            ? new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10), Focusable = false }
            : new Border { Child = content, Padding = new Thickness(10) });
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(body);

        // Invisible handles on every side and corner.
        var all = new Grid();
        all.Children.Add(layout);
        all.Children.Add(Handle(-1, 0, Cursors.SizeWE, HorizontalAlignment.Left, VerticalAlignment.Stretch, 7, double.NaN));
        all.Children.Add(Handle(1, 0, Cursors.SizeWE, HorizontalAlignment.Right, VerticalAlignment.Stretch, 7, double.NaN));
        all.Children.Add(Handle(0, -1, Cursors.SizeNS, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, 5));
        all.Children.Add(Handle(0, 1, Cursors.SizeNS, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, 7));
        // Top corners stay small so they do not cover the close button.
        all.Children.Add(Handle(-1, -1, Cursors.SizeNWSE, HorizontalAlignment.Left, VerticalAlignment.Top, 9, 9));
        all.Children.Add(Handle(1, -1, Cursors.SizeNESW, HorizontalAlignment.Right, VerticalAlignment.Top, 9, 7));
        all.Children.Add(Handle(-1, 1, Cursors.SizeNESW, HorizontalAlignment.Left, VerticalAlignment.Bottom, 16, 16));
        all.Children.Add(Handle(1, 1, Cursors.SizeNWSE, HorizontalAlignment.Right, VerticalAlignment.Bottom, 16, 16));
        all.Children.Add(new Path
        {
            Data = Geometry.Parse("M10,2 L2,10 M10,6 L6,10"), Stroke = Ui.Brush("#6F859C"), StrokeThickness = 1,
            Width = 12, Height = 12, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        });
        Child = all;

        host.Children.Add(this);
        host.SizeChanged += (_, _) => Place();
        Place();
    }

    // horizontal: -1 drags the left side, 1 the right side. vertical: -1 drags the top, 1 the bottom.
    private Border Handle(int horizontal, int vertical, Cursor cursor, HorizontalAlignment x, VerticalAlignment y, double width, double height)
    {
        var handle = new Border
        {
            Background = Brushes.Transparent, Cursor = cursor, Width = width, Height = height,
            HorizontalAlignment = x, VerticalAlignment = y
        };
        handle.MouseLeftButtonDown += (_, e) => Begin(handle, e);
        handle.MouseMove += (_, e) =>
        {
            if (!handle.IsMouseCaptured) return;
            var d = e.GetPosition(_host) - _start;
            double left = _x, top = _y;
            if (horizontal != 0) State.Width = Math.Clamp(_w + d.X * horizontal, 170, 1600);
            if (horizontal < 0) left = Math.Max(0, _x + _w - State.Width);
            if (vertical > 0) State.Height = Math.Clamp(_h + d.Y, 100, 1400);
            if (vertical < 0)
            {
                State.Height = Math.Clamp(_h - d.Y, 100, Math.Max(100, _y + _h));
                top = _y + _h - State.Height;
            }
            Store(left, top);
            Place();
        };
        handle.MouseLeftButtonUp += (_, _) => End(handle);
        return handle;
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
        _h = ActualHeight;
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
