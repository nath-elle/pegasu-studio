using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace PegasuStudio;

/// <summary>Shapes and images placed on the car: placing, selecting and fine adjustment.</summary>
public partial class CarView
{
    private Picture? _picture;               // the library image being placed
    private Layer? _selectedLayer;
    private int _selectedIndex;
    private Decal? _draft;                   // the selected object with changes not yet drawn into the texture
    private bool _dragging, _moved, _reclick;
    private Layer? _paintLayer;                // brush paint or fill picked with the pointer
    private Vector3 _grab;
    private Point _dragFrom;
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(450) };

    private bool _keepShape = true;
    private bool _straight = true;            // stamps level with the car, whatever the view angle
    private double _step = 5;                // millimetres
    private readonly StackPanel _adjustBody = new();
    private readonly TextBlock _adjustTitle = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBox _objectName = new(), _widthBox = new(), _heightBox = new(), _angleBox = new(), _opacityBox = new(), _stepBox = new();
    private readonly List<UIElement> _onlySelected = new();

    private static bool IsStamp(Tool tool) => tool is Tool.Rectangle or Tool.Square or Tool.Triangle or Tool.Circle or Tool.Image;

    private bool Selected => _selectedLayer != null && _session.Layers.Contains(_selectedLayer)
        && _selectedIndex >= 0 && _selectedIndex < _selectedLayer.Objects.Count;

    private Decal? SelectedDecal => Selected ? _draft ?? _selectedLayer!.Objects[_selectedIndex] : null;

    private void SetupObjects()
    {
        _settle.Tick += (_, _) => CommitDraft();
        Commits(_widthBox, v => SetWidth(v / 100));
        Commits(_heightBox, v => SetHeight(v / 100));
        Commits(_angleBox, v => SetAngle((float)(v * Math.PI / 180)));
        Commits(_opacityBox, v => SetOpacity(v / 100));
        Commits(_stepBox, v => _step = Math.Clamp(v, 0.1, 500));
        SetupEffects();
        void Rename()
        {
            var name = _objectName.Text.Trim();
            if (SelectedDecal is { } d && name.Length > 0 && name != d.Name) Edit(o => o with { Name = name }, true);
        }
        _objectName.KeyDown += (_, e) => { if (e.Key == Key.Enter) Rename(); };
        _objectName.LostFocus += (_, _) => Rename();
    }

    // A number box applies on Enter or when it loses focus, and only if it was really changed.
    private void Commits(TextBox box, Action<double> apply)
    {
        void Run()
        {
            if (box.Text == box.Tag as string) return;
            if (double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value)) apply(value);
            FillAdjust();
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Run(); };
        box.LostFocus += (_, _) => Run();
    }

    // ---------- placing ----------

    private void Place(in Hit hit)
    {
        var (normal, up) = SurfaceFrame(hit);
        var stamp = StampAt(hit);
        var name = _tool == Tool.Image ? System.IO.Path.GetFileNameWithoutExtension(_picture!.Id) : ToolName(_tool);
        var decal = new Decal
        {
            Name = name,
            Shape = _tool,
            Asset = _tool == Tool.Image ? _picture!.Id : null,
            Color = Argb(_color),
            Flip = _tool == Tool.Image && _flip,
            Tint = _tool == Tool.Image ? _tint : 0,
            Opacity = (float)_opacity,
            Center = hit.Point,
            Normal = normal,
            Up = up,
            Angle = _angle,
            Width = stamp.HalfWidth * 2,
            Height = stamp.HalfHeight * 2,
            Parts = _isolate ? _chosen.Select(m => _renderer!.Meshes.IndexOf(m)).ToArray() : null,
            Front = Settings.Current.FrontOnly,
            Bend = _tool == Tool.Image ? _look.Bend : 0,
            Bright = _tool == Tool.Image ? _look.Bright : 0,
            Contrast = _tool == Tool.Image ? _look.Contrast : 0,
            Saturation = _tool == Tool.Image ? _look.Saturation : 0,
            Sharp = _tool == Tool.Image ? _look.Sharp : 0,
            Text = _tool == Tool.Image && _asset != null ? _texts.GetValueOrDefault(_asset) : null,
            Camera = _fromCamera,
            Fx = PendingFx,
            Line = _tool != Tool.Image && _outline ? _outlineWidth : 0
        };
        AddObjects(decal, name);
        if (_cutOnPlace) SetTool(Tool.Cut);
    }

    // Puts a new object in place, and its mirrored copy when mirroring.
    private void AddObjects(Decal decal, string name)
    {
        if (decal.Text != null) decal = decal with { Name = TextName(decal.Text) };
        var placed = new List<Decal> { decal };
        // Something in the middle of the car would only land on top of itself.
        var apart = _tool is Tool.Brush or Tool.Line ? decal.Width / 4 : MathF.Min(decal.Width * 0.15f, 0.05f);
        if (_mirror && (MathF.Abs(decal.Center.X) > apart || MathF.Abs(decal.Normal.X) > 0.5f))
        {
            placed[0] = decal = decal with { Pair = Guid.NewGuid().ToString("N"), Reversed = _mirrorReversed || _tool is Tool.Brush or Tool.Line };
            placed.Add(Mirrored(decal));
        }
        var into = Chosen;
        // Above paint that already covers this spot, the object needs a layer of its own.
        if (into is { Visible: true } && !_session.CoversTopPaint(into, decal))
        {
            _session.Active = _session.Layers.IndexOf(into);
            _session.SetObjects(into, into.Objects.Concat(placed), ToolName(_tool));
        }
        else
        {
            _session.Active = into == null ? _session.Layers.Count - 1 : _session.Layers.IndexOf(into);
            // An empty layer on top is used before another one is made.
            if (into == null && Empty(_session.ActiveLayer)) _session.SetObjects(_session.ActiveLayer, placed, ToolName(_tool));
            else
            {
                var layer = new Layer { Name = $"{name} {_session.Layers.Count}", Icon = decal.Shape, Color = decal.Color };
                layer.Objects.AddRange(placed);
                _session.AddObjectLayer(layer, ToolName(_tool));
            }
        }
        _selectedLayer = _session.ActiveLayer;
        _selectedIndex = _selectedLayer.Objects.Count - placed.Count;
        _changedSinceAutosave = _redraw = true;
        _preview.Active = false;
        FillLayers();
        FillAdjust();
    }

    private IEnumerable<DecalTarget> Resolve(Decal decal)
    {
        if (_renderer == null) yield break;
        Picture? picture = null;
        if (decal.Shape == Tool.Image && (picture = PictureOf(decal.Asset, decal.Look)) == null) yield break;
        var stamp = decal.ToStamp();
        var reach = stamp.Bound + (decal.Fx?.Margin ?? 0);
        var low = stamp.Center - new Vector3(reach);
        var high = stamp.Center + new Vector3(reach);
        var meshes = decal.Parts != null
            ? decal.Parts.Where(i => i >= 0 && i < _renderer.Meshes.Count).Select(i => _renderer.Meshes[i])
            : _renderer.Meshes.Where(Paintable);
        Shield? shield = null;
        var groups = meshes.Where(m => m.Diffuse != null
                && m.Max.X >= low.X && m.Min.X <= high.X && m.Max.Y >= low.Y && m.Min.Y <= high.Y
                && m.Max.Z >= low.Z && m.Min.Z <= high.Z)
            .GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var group in groups)
        {
            var list = group.ToList();
            if (!_session.Documents.ContainsKey(group.Key))
            {
                if (decal.Front) shield ??= Shield.Build(_renderer.Meshes, stamp.Center, stamp.Normal, stamp.Right, stamp.Up, stamp.Reach, stamp.Depth);
                if (!list.Any(m => Near(m, low, high, stamp, shield))) continue;
            }
            _sharp.Add(group.Key); // something placed on purpose always gets the full resolution
            if (DocumentFor(group.Key) is { } doc) yield return new DecalTarget(doc, list, picture);
        }
    }
}
