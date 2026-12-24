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
    private Point _last, _down;
    private Point3D _target = new(0, 0.55, 0);
    private readonly Dictionary<GeometryModel3D, Kn5Mesh> _parts = new();
    private GeometryModel3D? _selected;
    private Material? _selectedMaterial;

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
        Hint.Text = L.T("Arraste = girar · Botão do meio = mover · W A S D Q E = andar · R = recentrar · Scroll = zoom · Ctrl + scroll = FOV · Clique = inspecionar peça",
            "Drag = rotate · Middle button = pan · W A S D Q E = move · R = reset · Scroll = zoom · Ctrl + scroll = FOV · Click = inspect part");
        Hint.TextWrapping = TextWrapping.Wrap;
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
            var cache = new Dictionary<int, (Material, int)>();
            var opaque = new Model3DGroup();
            var glass = new Model3DGroup();
            var cutout = new Model3DGroup();
            _parts.Clear();
            _selected = null;
            PartPanel.Visibility = Visibility.Collapsed;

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
                var part = new GeometryModel3D(geometry, material.Item1) { BackMaterial = material.Item1 };
                _parts[part] = mesh;
                (material.Item2 == 2 ? glass : material.Item2 == 1 ? cutout : opaque).Children.Add(part);
            }

            // WPF writes depth even for holes, so see-through parts go after solid ones.
            opaque.Children.Add(cutout);
            opaque.Children.Add(glass);
            CarVisual.Content = opaque;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "PEGASU Studio");
        }
        finally { Cursor = null; }
    }

    // Second value: 0 solid, 1 cutout (grilles, nets), 2 glass.
    private (Material, int) BuildMaterial(int id, string? skin)
    {
        var plain = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(160, 165, 172)));
        if (id < 0 || id >= _model!.Materials.Count) return (plain, 0);
        var m = _model.Materials[id];
        if (BareBox.IsChecked == true) return (plain, 0);

        var diffuse = Texture(m, "txDiffuse", skin);
        if (diffuse == null) return (plain, 0);

        var normalAlpha = m.Shader.StartsWith("ksPerPixelMultiMap_AT") || m.Shader == "ksPerPixelAT_NM";
        var kind = normalAlpha || m.AlphaTested || m.BlendMode == 2 ? 1 : m.BlendMode == 1 ? 2 : 0;
        if (kind != 2 && m.Props.GetValueOrDefault("useDetail") > 0.5f && Texture(m, "txDetail", skin) is { } detail)
            diffuse = diffuse.WithDetail(detail, m.Props.GetValueOrDefault("detailUVMultiplier", 1));
        if (kind == 1) diffuse = diffuse.Cutout(normalAlpha ? Texture(m, "txNormal", skin) : null);

        var brush = new ImageBrush(diffuse.ToBitmap(kind != 0))
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1)
        };
        return (new DiffuseMaterial(brush), kind);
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
        _last = _down = e.GetPosition(Stage);
        Stage.Focus();
        Stage.CaptureMouse();
    }

    private void DragEnd(object sender, MouseButtonEventArgs e)
    {
        var click = Stage.IsMouseCaptured && e.ChangedButton == MouseButton.Left
            && (e.GetPosition(Stage) - _down).Length < 4;
        Stage.ReleaseMouseCapture();
        if (click) Inspect(e.GetPosition(View));
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!Stage.IsMouseCaptured) return;
        var p = e.GetPosition(Stage);
        var delta = p - _last;
        _last = p;
        if (e.MiddleButton == MouseButtonState.Pressed)
        {
            var right = new Vector3D(Math.Cos(_yaw), 0, -Math.Sin(_yaw));
            var up = Vector3D.CrossProduct(right, Camera.LookDirection);
            up.Normalize();
            _target += (up * delta.Y - right * delta.X) * (_distance * 0.0012);
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            _yaw -= delta.X * 0.008;
            _pitch = Math.Clamp(_pitch + delta.Y * 0.006, -1.4, 1.4);
        }
        UpdateCamera();
    }

    private void Move(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        var forward = new Vector3D(-Math.Sin(_yaw), 0, -Math.Cos(_yaw)) * 0.15;
        var right = new Vector3D(Math.Cos(_yaw), 0, -Math.Sin(_yaw)) * 0.15;
        switch (e.Key)
        {
            case Key.W: _target += forward; break;
            case Key.S: _target -= forward; break;
            case Key.D: _target += right; break;
            case Key.A: _target -= right; break;
            case Key.E: _target += new Vector3D(0, 0.1, 0); break;
            case Key.Q: _target -= new Vector3D(0, 0.1, 0); break;
            case Key.R: _target = new Point3D(0, 0.55, 0); _distance = 7; Camera.FieldOfView = 35; break;
            default: return;
        }
        e.Handled = true;
        UpdateCamera();
    }

    private void Inspect(Point at)
    {
        GeometryModel3D? hit = null;
        VisualTreeHelper.HitTest(View, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult { ModelHit: GeometryModel3D part } || !_parts.ContainsKey(part))
                return HitTestResultBehavior.Continue;
            hit = part;
            return HitTestResultBehavior.Stop;
        }, new PointHitTestParameters(at));

        if (_selected != null) _selected.Material = _selected.BackMaterial = _selectedMaterial;
        _selected = hit;
        PartPanel.Visibility = hit == null ? Visibility.Collapsed : Visibility.Visible;
        if (hit == null || _model == null) return;

        _selectedMaterial = hit.Material;
        var glow = new MaterialGroup();
        glow.Children.Add(hit.Material);
        glow.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(30, 80, 140))));
        hit.Material = hit.BackMaterial = glow;

        var mesh = _parts[hit];
        var text = $"{L.T("Peça", "Part")}: {mesh.Name}";
        if (mesh.MaterialId >= 0 && mesh.MaterialId < _model.Materials.Count)
        {
            var m = _model.Materials[mesh.MaterialId];
            text += $"\nMaterial: {m.Name}\nShader: {m.Shader}\nBlend {m.BlendMode} · AlphaTest {m.AlphaTested}";
            var skin = SkinBox.SelectedItem is string s ? Path.Combine(_folder, "skins", s) : null;
            foreach (var (slot, name) in m.Textures)
            {
                var file = skin == null ? null : Path.Combine(skin, Path.GetFileName(name));
                var data = file != null && File.Exists(file) ? File.ReadAllBytes(file) : null;
                var source = data != null ? "skin" : "KN5";
                data ??= _model.Textures.GetValueOrDefault(name);
                text += $"\n{slot}: {name} — " + (data == null ? L.T("FALTANDO", "MISSING")
                    : $"{source}, {Pixels.Describe(data)}" + (Pixels.Decode(data) == null ? L.T(" (NÃO SUPORTADO)", " (NOT SUPPORTED)") : ""));
            }
        }
        PartText.Text = text;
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
        var offset = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch)) * _distance;
        Camera.Position = _target + offset;
        Camera.LookDirection = -offset;
        Camera.UpDirection = new Vector3D(0, 1, 0);
    }
}
