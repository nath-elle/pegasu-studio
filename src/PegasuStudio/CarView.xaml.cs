using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>Viewport and camera.</summary>
public partial class CarView : UserControl
{
    private Kn5Model? _model;
    private Renderer? _renderer;
    private readonly CarInfo _car;
    private readonly string _folder;
    private string? _skin;

    private float _yaw = 0.7f, _pitch = 0.25f, _distance = 7, _fov = 35;
    private Vector3 _target = new(0, 0.55f, 0);
    private Point _last, _down;
    private bool _free, _moving, _firstPerson, _bare, _showFps = true;
    private bool _redraw = true;
    private int _frames;
    private TimeSpan _lastFrame, _fpsSince;
    private readonly System.Diagnostics.Stopwatch _clock = new();

    // Asked for on the home screen: paint the body white as soon as the model is in.
    public bool StartWithTemplate { get; init; }

    public event Action<string>? TitleChanged;
    public string TabTitle => _skin != null ? $"{_car.Name} · {_skin}" : _car.Name;

    public CarView(CarInfo car, string? skin)
    {
        InitializeComponent();
        _car = car;
        _folder = car.Folder;
        _skin = skin ?? car.Skins.FirstOrDefault();
        SetupEditor();
        Stage.SizeChanged += (_, _) => ResizeTarget();
        Loaded += LoadOnce;
        Loaded += (_, _) => CompositionTarget.Rendering += Frame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= Frame;
    }

    private async void LoadOnce(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadOnce;
        Busy.Text = L.T("Abrindo modelo…", "Loading model…");
        try
        {
            var kn5 = Car.MainModel(_folder) ?? throw new FileNotFoundException(".kn5");
            var model = await Task.Run(() => Kn5Model.Load(kn5));
            var scrambled = await Task.Run(model.LooksProtected);
            Warning.Visibility = scrambled ? Visibility.Visible : Visibility.Collapsed;

            _renderer = new Renderer();
            _renderer.SetModel(model);
            _renderer.SetSkin(SkinFolder);
            _renderer.Image.IsFrontBufferAvailableChanged += (_, _) => { _renderer?.Attach(); _redraw = true; };
            View.Source = _renderer.Image;
            _model = model;
            ResizeTarget();
            Busy.Text = "";
            FindBody();
            FillParts();
            OfferRecovery();
            if (StartWithTemplate && !_session.Unsaved) GenerateTemplate(); // never over recovered work
            else if (!Ui.Unattended) foreach (var name in BodyTexture()) Warm(name); // the first stroke starts at once
        }
        catch (Exception ex)
        {
            App.Log(ex);
            Busy.Text = L.T("Não foi possível abrir o modelo.\n", "Could not open the model.\n") + ex.Message;
        }
    }

    private void ResizeTarget()
    {
        if (_renderer == null || Stage.ActualWidth < 1 || Stage.ActualHeight < 1) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        _renderer.Resize((int)Math.Round(Stage.ActualWidth * dpi.DpiScaleX), (int)Math.Round(Stage.ActualHeight * dpi.DpiScaleY));
        _redraw = true;
    }

    // ---------- camera ----------

    private Vector3 Offset() => new Vector3(MathF.Sin(_yaw) * MathF.Cos(_pitch), MathF.Sin(_pitch),
        MathF.Cos(_yaw) * MathF.Cos(_pitch)) * _distance;

    private Vector3 Eye => _target + Offset();

    private Matrix4x4 ViewProjection()
    {
        var aspect = (float)(Math.Max(1, Stage.ActualWidth) / Math.Max(1, Stage.ActualHeight));
        var vertical = 2 * MathF.Atan(MathF.Tan(_fov * MathF.PI / 360) / aspect);
        return Matrix4x4.CreateLookAt(Eye, _target, Vector3.UnitY)
            * Matrix4x4.CreatePerspectiveFieldOfView(Math.Clamp(vertical, 0.02f, 3f), aspect, 0.03f, 300);
    }

    private void Recentre()
    {
        _free = false;
        _target = new Vector3(0, 0.55f, 0);
        _distance = 7;
        _pitch = Math.Clamp(_pitch, -0.2f, 0.8f);
        _redraw = true;
    }

    private static readonly Key[] MoveKeys = { Key.W, Key.A, Key.S, Key.D, Key.Q, Key.E };

    private void Move(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.R) { _fov = 35; Recentre(); e.Handled = true; return; }
        if (!MoveKeys.Contains(e.Key)) return;
        e.Handled = true; // Ctrl+W means "walk slowly" here, not "close tab"
        if (_moving) return;
        _moving = _free = true;
        _clock.Restart();
    }

    private void Walk()
    {
        var seconds = (float)Math.Min(_clock.Elapsed.TotalSeconds, 0.1);
        _clock.Restart();
        if (!Stage.IsKeyboardFocused || !MoveKeys.Any(Keyboard.IsKeyDown)) { _moving = false; return; }

        var forward = -Offset() / _distance;
        var right = new Vector3(MathF.Cos(_yaw), 0, -MathF.Sin(_yaw));
        var direction = Vector3.Zero;
        if (Keyboard.IsKeyDown(Key.W)) direction += forward;
        if (Keyboard.IsKeyDown(Key.S)) direction -= forward;
        if (Keyboard.IsKeyDown(Key.D)) direction += right;
        if (Keyboard.IsKeyDown(Key.A)) direction -= right;
        if (Keyboard.IsKeyDown(Key.E)) direction.Y += 1;
        if (Keyboard.IsKeyDown(Key.Q)) direction.Y -= 1;
        if (direction.LengthSquared() < 0.01f) return;

        var speed = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 6f
            : Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 0.5f : 2f; // metres per second
        _target += Vector3.Normalize(direction) * speed * seconds;
        _redraw = true;
    }

    // Draws only when something changed, so an idle editor costs next to nothing.
    private void Frame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        _lastFrame = now;
        if (_moving) Walk();
        FlushStroke();
        if (_tool == Tool.Transform) _preview = SelectionPreview();

        if (_redraw && _renderer != null)
        {
            _redraw = false;
            try
            {
                foreach (var doc in _session.Documents.Values) _renderer.Update(doc);
                _renderer.Render(ViewProjection(), Eye, _bare, _chosen, _isolate && _chosen.Count > 0 && _tool != Tool.Navigate,
                    _tool == Tool.Navigate, _preview, IsTarget);
                DrawGizmo();
                _frames++;
            }
            catch (Exception ex)
            {
                App.Log(ex);
                Busy.Text = L.T("Falha no desenho 3D: ", "3D drawing failed: ") + ex.Message;
            }
        }

        var span = (now - _fpsSince).TotalSeconds;
        if (span < 0.5) return;
        Fps.Text = !_showFps ? "" : (_frames > 1 ? $"{_frames / span:0} FPS" : L.T("em repouso", "idle"))
                + $" · RAM {Environment.WorkingSet / 1073741824.0:0.0} GB";
        _frames = 0;
        _fpsSince = now;
    }
}
