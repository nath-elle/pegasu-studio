using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PegasuStudio;

public partial class MainWindow : Window
{
    private Kn5Model? _model;
    private string _folder = "";
    private double _yaw = 0.7, _pitch = 0.25, _distance = 7;
    private Point _last;

    public MainWindow()
    {
        InitializeComponent();
        Info.Text = "Arraste para girar · Scroll = zoom · Ctrl + scroll = FOV";
        UpdateCamera();
    }

    private void OpenCar(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Escolha a pasta de um carro" };
        var cars = Car.FindCarsFolder();
        if (cars != null) dialog.InitialDirectory = cars;
        if (dialog.ShowDialog() != true) return;

        try
        {
            var kn5 = Car.MainModel(dialog.FolderName) ?? throw new FileNotFoundException("Nenhum .kn5 nesta pasta.");
            _model = Kn5Model.Load(kn5);
            _folder = dialog.FolderName;
            SkinBox.ItemsSource = Car.Skins(_folder);
            SkinBox.SelectedIndex = SkinBox.Items.Count > 0 ? 0 : -1;
            if (SkinBox.Items.Count == 0) Render();

            var ui = Path.Combine(_folder, "ui", "ui_car.json");
            var data = File.Exists(Path.Combine(_folder, "data.acd")) ? "dados empacotados (data.acd)" : "dados abertos";
            Info.Text = $"{Car.Field(ui, "name") ?? Path.GetFileName(_folder)} · {Car.Field(ui, "weight") ?? "peso ?"} · {data}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível abrir o carro");
        }
    }

    private void SkinChanged(object sender, RoutedEventArgs e) => Render();

    private void Render()
    {
        if (_model == null) return;
        try
        {
            Cursor = Cursors.Wait;
            var skin = SkinBox.SelectedItem is string s ? Path.Combine(_folder, "skins", s) : null;
            var cache = new Dictionary<int, (Material, bool)>();
            var opaque = new Model3DGroup();
            var glass = new Model3DGroup();

            foreach (var mesh in _model.Meshes)
            {
                if (!cache.TryGetValue(mesh.MaterialId, out var material))
                    cache[mesh.MaterialId] = material = BuildMaterial(mesh.MaterialId, skin);

                var geometry = new MeshGeometry3D
                {
                    Positions = new Point3DCollection(mesh.Positions.Select(p => new Point3D(p.X, p.Y, p.Z))),
                    Normals = new Vector3DCollection(mesh.Normals.Select(n => new Vector3D(n.X, n.Y, n.Z))),
                    TextureCoordinates = new PointCollection(mesh.Uvs.Select(u => new Point(u.X, u.Y))),
                    TriangleIndices = new Int32Collection(mesh.Indices.Select(i => (int)i))
                };
                (material.Item2 ? glass : opaque).Children.Add(
                    new GeometryModel3D(geometry, material.Item1) { BackMaterial = material.Item1 });
            }

            opaque.Children.Add(glass); // transparent parts must be drawn last
            CarVisual.Content = opaque;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Erro ao desenhar");
        }
        finally { Cursor = null; }
    }

    private (Material, bool) BuildMaterial(int id, string? skin)
    {
        var plain = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(160, 165, 172)));
        if (id < 0 || id >= _model!.Materials.Count) return (plain, false);
        var m = _model.Materials[id];
        var transparent = m.BlendMode == 1;
        if (BareBox.IsChecked == true) return (plain, false);

        var diffuse = Texture(m, "txDiffuse", skin);
        if (diffuse == null) return (plain, false);
        if (!transparent && m.Props.GetValueOrDefault("useDetail") > 0.5f && Texture(m, "txDetail", skin) is { } detail)
            diffuse = diffuse.WithDetail(detail, m.Props.GetValueOrDefault("detailUVMultiplier", 1));

        var brush = new ImageBrush(diffuse.ToBitmap(transparent || m.AlphaTested))
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1)
        };
        return (new DiffuseMaterial(brush), transparent);
    }

    // A file in the skin folder with the same name replaces the texture inside the KN5.
    private Pixels? Texture(Kn5Material m, string slot, string? skin)
    {
        if (!m.Textures.TryGetValue(slot, out var name)) return null;
        var file = skin == null ? null : Path.Combine(skin, Path.GetFileName(name));
        if (file != null && File.Exists(file)) return Pixels.Decode(File.ReadAllBytes(file));
        return _model!.Textures.TryGetValue(name, out var data) ? Pixels.Decode(data) : null;
    }

    private void DragStart(object sender, MouseButtonEventArgs e)
    {
        _last = e.GetPosition(Stage);
        Stage.CaptureMouse();
    }

    private void DragEnd(object sender, MouseButtonEventArgs e) => Stage.ReleaseMouseCapture();

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!Stage.IsMouseCaptured) return;
        var p = e.GetPosition(Stage);
        _yaw -= (p.X - _last.X) * 0.008;
        _pitch = Math.Clamp(_pitch + (p.Y - _last.Y) * 0.006, -1.4, 1.4);
        _last = p;
        UpdateCamera();
    }

    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            Camera.FieldOfView = Math.Clamp(Camera.FieldOfView - Math.Sign(e.Delta) * 3, 5, 100);
        else
            _distance = Math.Clamp(_distance * (e.Delta > 0 ? 0.88 : 1.14), 0.1, 60);
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        var target = new Point3D(0, 0.55, 0);
        var offset = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch)) * _distance;
        Camera.Position = target + offset;
        Camera.LookDirection = -offset;
        Camera.UpDirection = new Vector3D(0, 1, 0);
    }
}
