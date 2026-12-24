using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PegasuStudio;

public partial class CarView : UserControl
{
    private Kn5Model? _model;
    private readonly CarInfo _car;
    private readonly string _folder;
    private double _yaw = 0.7, _pitch = 0.25, _distance = 7;
    private Point _last;

    public event Action<string>? TitleChanged;
    public string TabTitle => SkinBox.SelectedItem is string s ? $"{_car.Name} · {s}" : _car.Name;

    public CarView(CarInfo car, string? skin)
    {
        InitializeComponent();
        _car = car;
        _folder = car.Folder;
        SkinBox.ItemsSource = car.Skins;
        SkinBox.SelectedItem = skin ?? car.Skins.FirstOrDefault();
        ApplyLanguage();
        UpdateCamera();
        Loaded += LoadOnce;
    }

    public void ApplyLanguage()
    {
        SkinsLabel.Text = "Skins";
        BareBox.Content = L.T("Modelo sem textura", "Bare model");
        Hint.Text = L.T("Arraste para girar · Scroll = zoom · Ctrl + scroll = FOV",
            "Drag to rotate · Scroll = zoom · Ctrl + scroll = FOV");
        Info.Text = $"{_car.Name} · {_car.Subtitle}";
        WarningText.Text = L.T("Este modelo parece estar protegido pelo autor, por isso aparece deformado. O PEGASU não remove essa proteção.",
            "This model appears to be protected by its author, so it shows up distorted. PEGASU does not remove that protection.");
    }

    private async void LoadOnce(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadOnce;
        Busy.Text = L.T("Abrindo modelo…", "Loading model…");
        try
        {
            var kn5 = Car.MainModel(_folder) ?? throw new FileNotFoundException(".kn5");
            _model = await Task.Run(() => Kn5Model.Load(kn5));
            var scrambled = await Task.Run(_model.LooksProtected);
            Warning.Visibility = scrambled ? Visibility.Visible : Visibility.Collapsed;
            Busy.Text = "";
            Render();
        }
        catch (Exception ex)
        {
            Busy.Text = L.T("Não foi possível abrir o modelo. Ele pode estar protegido ou danificado.\n",
                "Could not open the model. It may be protected or damaged.\n") + ex.Message;
        }
    }

    private void SkinChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _car == null) return;
        Render();
        TitleChanged?.Invoke(TabTitle);
    }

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
            MessageBox.Show(ex.Message, "PEGASU Studio");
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
