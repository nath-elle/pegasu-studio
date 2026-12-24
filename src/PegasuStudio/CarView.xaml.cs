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
    private bool _free, _moving, _firstPerson = true;
    private string? _skin;
    private int _frames;
    private TimeSpan _lastFrame, _fpsSince;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private Material? _selectedMaterial;

    public event Action<string>? TitleChanged;
    public string TabTitle => _skin != null ? $"{_car.Name} · {_skin}" : _car.Name;

    public CarView(CarInfo car, string? skin)
    {
        InitializeComponent();
        _car = car;
        _folder = car.Folder;
        SkinBox.ItemsSource = car.Skins;
        SkinBox.SelectedItem = skin ?? car.Skins.FirstOrDefault();
        _skin = SkinBox.SelectedItem as string;
        SetupPaint();
        LoadUiFields();
        FolderName.Text = "pegasu_" + (_skin ?? "skin");
        ApplyLanguage();
        UpdateCamera();
        Loaded += LoadOnce;
        Loaded += (_, _) => CompositionTarget.Rendering += CountFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= CountFrame;
    }

    public void ApplyLanguage()
    {
        SkinsLabel.Text = "Skins";
        BareBox.Content = L.T("Modelo sem textura", "Bare model");
        Hint.Text = L.T("Girar: arraste (direito na pintura) · Mover: botão do meio · W A S D Q E voar (Shift/Ctrl) · R recentrar · V 1ª/3ª pessoa · Pintando: Ctrl+scroll tamanho, Shift+scroll largura, Alt+scroll girar · Ctrl+Z / Ctrl+Y",
            "Rotate: drag (right button while painting) · Pan: middle button · W A S D Q E fly (Shift/Ctrl) · R recentre · V 1st/3rd person · Painting: Ctrl+scroll size, Shift+scroll width, Alt+scroll rotate · Ctrl+Z / Ctrl+Y");
        Info.Text = $"{_car.Name} · {_car.Subtitle}";
        PaintLanguage();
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
            OfferRecovery();
        }
        catch (Exception ex)
        {
            Busy.Text = L.T("Não foi possível abrir o modelo. Ele pode estar protegido ou danificado.\n",
                "Could not open the model. It may be protected or damaged.\n") + ex.Message;
        }
    }

    private void SkinChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _car == null || _filling) return;
        var skin = SkinBox.SelectedItem as string;
        if (skin != _skin)
        {
            if (HasUnsavedWork && MessageBox.Show(L.T("Descartar a pintura que não foi salva?", "Discard the unsaved painting?"),
                    "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                _filling = true;
                SkinBox.SelectedItem = _skin;
                _filling = false;
                return;
            }
            EndPreview();
            var current = _doc?.TextureName;
            _skin = skin;
            _documents.Clear();
            _doc = null;
            _changedSinceAutosave = false;
            if (current != null && PaintPanel.Visibility == Visibility.Visible) _doc = DocumentFor(current);
            LoadUiFields();
            FolderName.Text = "pegasu_" + (_skin ?? "skin");
            FillLists();
        }
        Render();
        TitleChanged?.Invoke(TabTitle);
    }

    private void Render()
    {
        if (_model == null) return;
        try
        {
            Cursor = Cursors.Wait;
            var skin = SkinFolder;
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

        // A texture being painted is shown from its live bitmap.
        if (m.Textures.TryGetValue("txDiffuse", out var painted) && _documents.TryGetValue(painted, out var doc))
        {
            var live = new ImageBrush(doc.Display)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 1)
            };
            return (new DiffuseMaterial(live), m.BlendMode == 1 ? 2 : 0);
        }

        var diffuse = Texture(m, "txDiffuse", skin);
        if (diffuse == null) return (plain, 0);

        var normalAlpha = m.Shader.StartsWith("ksPerPixelMultiMap_AT") || m.Shader == "ksPerPixelAT_NM";
        var kind = normalAlpha || m.AlphaTested || m.BlendMode == 2 ? 1 : m.BlendMode == 1 ? 2 : 0;
        if (kind != 2 && m.Props.GetValueOrDefault("useDetail") > 0.5f && Texture(m, "txDetail", skin) is { } detail)
            diffuse = diffuse.WithDetail(detail, m.Props.GetValueOrDefault("detailUVMultiplier", 1));
        if (kind == 1) diffuse = diffuse.Cutout(normalAlpha ? Texture(m, "txNormal", skin) : null);

        if (m.Props.TryGetValue("ksAmbient", out var ambient) && m.Props.TryGetValue("ksDiffuse", out var light))
        {
            var factor = Math.Clamp((ambient + light) / 0.4f, 0.04f, 1f);
            if (factor < 1) diffuse = diffuse.Shade(factor);
        }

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
        if (e.ChangedButton == MouseButton.Left && PaintDown(e.GetPosition(View)))
        {
            if (_painting) Stage.CaptureMouse();
            return;
        }
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && HitPart(e.GetPosition(View)) == null)
        {
            Recentre();
            return;
        }
        Stage.CaptureMouse();
    }

    private void DragEnd(object sender, MouseButtonEventArgs e)
    {
        if (_painting)
        {
            PaintUp();
            Stage.ReleaseMouseCapture();
            return;
        }
        var click = _tool == Tool.Navigate && Stage.IsMouseCaptured && e.ChangedButton == MouseButton.Left
            && (e.GetPosition(Stage) - _down).Length < 4;
        Stage.ReleaseMouseCapture();
        if (click) Inspect(e.GetPosition(View));
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_painting) { PaintMove(e.GetPosition(View)); return; }
        if (!Stage.IsMouseCaptured) { Preview(e.GetPosition(View)); return; }
        EndPreview();
        var p = e.GetPosition(Stage);
        var delta = p - _last;
        _last = p;
        if (e.MiddleButton == MouseButtonState.Pressed)
        {
            var right = new Vector3D(Math.Cos(_yaw), 0, -Math.Sin(_yaw));
            var up = Vector3D.CrossProduct(right, Camera.LookDirection);
            up.Normalize();
            _target += (up * delta.Y - right * delta.X) * (_distance * 0.0012);
            _free = true;
        }
        else if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
        {
            var position = _target + Offset();
            var look = _free && _firstPerson;
            var speed = look ? 0.5 : 1;
            _yaw -= delta.X * 0.008 * speed;
            _pitch = Math.Clamp(_pitch + delta.Y * 0.006 * speed, -1.4, 1.4);
            if (look) _target = position - Offset(); // first person: look around from where the camera is
        }
        UpdateCamera();
    }

    private static readonly Key[] MoveKeys = { Key.W, Key.A, Key.S, Key.D, Key.Q, Key.E };

    private Vector3D Offset() =>
        new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch)) * _distance;

    private void Recentre()
    {
        _free = false;
        _target = new Point3D(0, 0.55, 0);
        _distance = 7;
        _pitch = Math.Clamp(_pitch, -0.2, 0.8);
        UpdateCamera();
    }

    private void Move(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.R) { Camera.FieldOfView = 35; Recentre(); e.Handled = true; return; }
        if (!MoveKeys.Contains(e.Key)) return;
        e.Handled = true; // Ctrl+W means "walk slowly" here, not "close tab"
        if (_moving) return;
        _moving = _free = true;
        _clock.Restart();
        CompositionTarget.Rendering += Step;
    }

    // Runs once per screen frame while a movement key is held.
    private void Step(object? sender, EventArgs e)
    {
        var seconds = Math.Min(_clock.Elapsed.TotalSeconds, 0.1);
        _clock.Restart();
        if (!Stage.IsKeyboardFocused || !MoveKeys.Any(Keyboard.IsKeyDown))
        {
            _moving = false;
            CompositionTarget.Rendering -= Step;
            return;
        }

        var forward = -Offset() / _distance;
        var right = new Vector3D(Math.Cos(_yaw), 0, -Math.Sin(_yaw));
        var direction = new Vector3D();
        if (Keyboard.IsKeyDown(Key.W)) direction += forward;
        if (Keyboard.IsKeyDown(Key.S)) direction -= forward;
        if (Keyboard.IsKeyDown(Key.D)) direction += right;
        if (Keyboard.IsKeyDown(Key.A)) direction -= right;
        if (Keyboard.IsKeyDown(Key.E)) direction.Y += 1;
        if (Keyboard.IsKeyDown(Key.Q)) direction.Y -= 1;
        if (direction.LengthSquared < 0.01) return;
        direction.Normalize();

        var speed = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 6.0
            : Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 0.5 : 2.0; // metres per second
        _target += direction * speed * seconds;
        UpdateCamera();
    }

    private GeometryModel3D? HitPart(Point at)
    {
        GeometryModel3D? hit = null;
        VisualTreeHelper.HitTest(View, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult { ModelHit: GeometryModel3D part } || !_parts.ContainsKey(part))
                return HitTestResultBehavior.Continue;
            hit = part;
            return HitTestResultBehavior.Stop;
        }, new PointHitTestParameters(at));
        return hit;
    }

    private void Inspect(Point at)
    {
        var hit = HitPart(at);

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
            text += $"\nMaterial: {m.Name}\nShader: {m.Shader}\nBlend {m.BlendMode} · AlphaTest {m.AlphaTested}\nksAmbient {m.Props.GetValueOrDefault("ksAmbient")} · ksDiffuse {m.Props.GetValueOrDefault("ksDiffuse")}";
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
        if (PaintWheel(e)) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            Camera.FieldOfView = Math.Clamp(Camera.FieldOfView - Math.Sign(e.Delta) * 3, 5, 100);
        else if (_free && _firstPerson)
            _target += -Offset() / _distance * Math.Sign(e.Delta) * 0.35;
        else
            _distance = Math.Clamp(_distance * (e.Delta > 0 ? 0.88 : 1.14), 0.1, 60);
        UpdateCamera();
    }

    private void ToggleCamera(object sender, RoutedEventArgs e)
    {
        _firstPerson = !_firstPerson;
        PaintLanguage();
    }

    private void CountFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        _lastFrame = now;
        _frames++;
        var span = (now - _fpsSince).TotalSeconds;
        if (span < 0.5) return;
        Fps.Text = $"{_frames / span:0} FPS";
        _frames = 0;
        _fpsSince = now;
    }

    private void UpdateCamera()
    {
        var offset = Offset();
        Camera.Position = _target + offset;
        Camera.LookDirection = -offset;
        Camera.UpDirection = new Vector3D(0, 1, 0);
    }
}
