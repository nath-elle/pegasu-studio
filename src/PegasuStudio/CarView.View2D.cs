using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PegasuStudio;

/// <summary>The flat texture, updated while painting.</summary>
public partial class CarView
{
    private readonly DockPanel _viewBody = new();
    private readonly Image _flat = new() { Stretch = Stretch.Uniform };
    private readonly Border _flatStage = new() { ClipToBounds = true, Background = Ui.Brush("#0E131B"), CornerRadius = new CornerRadius(6) };
    private readonly DispatcherTimer _flatTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private string? _flatName;
    private (PaintSession, string, int) _flatShown;
    private WriteableBitmap? _flatBitmap;
    private Matrix _flatMatrix = Matrix.Identity;
    private Point _flatDrag;
    private PaintDocument? _flatUnpainted; // what the view shows of a texture nobody painted yet

    private void SetupView2D()
    {
        RenderOptions.SetBitmapScalingMode(_flat, BitmapScalingMode.HighQuality);
        _flatStage.Child = _flat;
        _flatStage.MouseWheel += (_, e) =>
        {
            e.Handled = true;
            var at = e.GetPosition(_flatStage);
            var factor = e.Delta > 0 ? 1.25 : 0.8;
            var zoom = _flatMatrix.M11 * factor;
            if (zoom < 0.5 || zoom > 40) return;
            _flatMatrix.ScaleAt(factor, factor, at.X, at.Y);
            ShowFlatMatrix();
        };
        _flatStage.MouseDown += (_, e) =>
        {
            if (e.ClickCount == 2) { _flatMatrix = Matrix.Identity; ShowFlatMatrix(); return; }
            _flatDrag = e.GetPosition(_flatStage);
            _flatStage.CaptureMouse();
        };
        _flatStage.MouseMove += (_, e) =>
        {
            if (!_flatStage.IsMouseCaptured) return;
            var at = e.GetPosition(_flatStage);
            _flatMatrix.Translate(at.X - _flatDrag.X, at.Y - _flatDrag.Y);
            _flatDrag = at;
            ShowFlatMatrix();
        };
        _flatStage.MouseUp += (_, _) => _flatStage.ReleaseMouseCapture();
        _flatTimer.Tick += (_, _) => RefreshFlat();
        _flatTimer.Start();
    }

    private void ShowFlatMatrix() => _flat.RenderTransform = new MatrixTransform(_flatMatrix);

    private bool _bodyMissing;

    // The textures of the body first, then everything else that can be painted.
    private List<string> TextureNames() => Ranked().Select(t => t.Name).ToList();

    // Looks for the bodywork: the largest surface, favouring car paint materials and telling names.
    private List<(string Name, bool Body)> Ranked() => _renderer == null ? new() : _renderer.Meshes
        .Where(m => Paintable(m) && m.Material != null)
        .GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase)
        .Select(g =>
        {
            var name = g.Key.ToLowerInvariant();
            bool Has(params string[] words) => words.Any(name.Contains);
            var paint = g.Any(m => m.Material!.Shader.Contains("damage") || m.Material.Props.GetValueOrDefault("useDetail") > 0.5f);
            var told = Has("body", "skin", "livery", "carpaint", "paint");
            var other = Has("int_", "interior", "cockpit", "glass", "window", "rim", "wheel", "tyre", "tire", "driver", "engine", "seat", "light");
            double area = 0;
            foreach (var m in g)
            {
                var p = m.Mesh.Positions;
                var x = m.Mesh.Indices;
                for (var i = 0; i + 2 < x.Length; i += 3)
                    area += Vector3.Cross(p[x[i + 1]] - p[x[i]], p[x[i + 2]] - p[x[i]]).Length() / 2;
            }
            return (Name: g.Key, Body: (paint || told) && !other, Score: area * (paint ? 4 : 1) * (told ? 6 : 1) * (other ? 0.05 : 1));
        })
        .OrderByDescending(t => t.Score)
        .Select(t => (t.Name, t.Body)).ToList();

    private void DrawViewPanel()
    {
        _viewBody.Children.Clear();
        var menu = Ui.Menu((_flatName ?? L.T("Textura do carro", "Body texture")) + "  ▾", () => TextureNames().Select(name =>
            (name, string.Equals(name, _flatName, StringComparison.OrdinalIgnoreCase), (Action)(() =>
            {
                _flatName = name;
                _flatMatrix = Matrix.Identity;
                ShowFlatMatrix();
                DrawViewPanel();
                RefreshFlat();
            }))));
        menu.Background = Ui.Brush(Ui.Idle);
        menu.Padding = new Thickness(8, 3, 8, 3);
        menu.Margin = new Thickness(0, 0, 0, 6);
        menu.HorizontalAlignment = HorizontalAlignment.Left;
        DockPanel.SetDock(menu, Dock.Top);
        _viewBody.Children.Add(menu);
        if (_bodyMissing)
        {
            var warning = Ui.Label(L.T("Textura BODY (lataria) não encontrada.", "Body texture not found."), "#FFC46B");
            warning.TextWrapping = TextWrapping.Wrap;
            DockPanel.SetDock(warning, Dock.Top);
            _viewBody.Children.Add(warning);
        }
        Detach(_flatStage);
        _viewBody.Children.Add(_flatStage);
    }

    private void RefreshFlat()
    {
        if (_model == null || !_panels.TryGetValue("view2d", out var panel) || !panel.State.Open) return;
        if (_flatName == null)
        {
            var ranked = Ranked();
            if (ranked.Count == 0) return;
            _flatName = ranked[0].Name;
            _bodyMissing = !ranked[0].Body;
            DrawViewPanel();
        }
        // Looking at a texture must not prepare it for painting, which costs memory.
        if (!_session.Documents.TryGetValue(_flatName, out var doc))
        {
            if (_flatUnpainted?.TextureName != _flatName) _flatUnpainted = CreateDocument(_flatName, -1, -1);
            doc = _flatUnpainted;
        }
        if (doc == null) { _flat.Source = null; return; }
        if (_flatShown == (_session, doc.TextureName, doc.Version) && _flat.Source != null) return;
        _flatShown = (_session, doc.TextureName, doc.Version);

        var scale = Math.Min(1.0, 2048.0 / Math.Max(doc.Width, doc.Height));
        int width = Math.Max(1, (int)(doc.Width * scale)), height = Math.Max(1, (int)(doc.Height * scale));
        var data = new byte[width * height * 4];
        System.Threading.Tasks.Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                // Colours as seen on the car, paint tint included.
                var c = doc.Sample(new Vector2((x + 0.5f) / width, (y + 0.5f) / height));
                var at = (y * width + x) * 4;
                data[at] = c.B; data[at + 1] = c.G; data[at + 2] = c.R; data[at + 3] = 255;
            }
        });
        if (_flatBitmap == null || _flatBitmap.PixelWidth != width || _flatBitmap.PixelHeight != height)
            _flatBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        _flatBitmap.WritePixels(new Int32Rect(0, 0, width, height), data, width * 4, 0);
        _flat.Source = _flatBitmap;
    }
}
