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
        if (_mirror && (MathF.Abs(decal.Center.X) > decal.Width / 4 || MathF.Abs(decal.Normal.X) > 0.5f))
        {
            placed[0] = decal = decal with { Pair = Guid.NewGuid().ToString("N"), Reversed = _mirrorReversed || _tool is Tool.Brush or Tool.Line };
            placed.Add(Mirrored(decal));
        }
        // Above paint that already covers this spot, the object needs a layer of its own.
        if (_shapeLayer || _session.CoversTopPaint(_session.ActiveLayer, decal))
        {
            var layer = new Layer { Name = $"{name} {_session.Layers.Count}", Icon = decal.Shape, Color = decal.Color };
            layer.Objects.AddRange(placed);
            _session.AddObjectLayer(layer, ToolName(_tool));
        }
        else _session.SetObjects(_session.ActiveLayer, _session.ActiveLayer.Objects.Concat(placed), ToolName(_tool));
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

    // ---------- selecting and moving ----------

    // Topmost object under a point of the car.
    private (Layer Layer, int Index)? Find(in Hit hit)
    {
        var part = _renderer!.Meshes.IndexOf(hit.Mesh);
        for (var l = _session.Layers.Count - 1; l >= 0; l--)
        {
            var layer = _session.Layers[l];
            if (!layer.Visible) continue;
            for (var i = layer.Objects.Count - 1; i >= 0; i--)
            {
                var decal = layer.Objects[i];
                if (!decal.Visible || (decal.Parts != null && !decal.Parts.Contains(part))) continue;
                var s = decal.ToStamp();
                var d = hit.Point - s.Center;
                if (MathF.Abs(Vector3.Dot(d, s.Normal)) > s.Depth || MathF.Abs(Vector3.Dot(hit.Normal, s.Normal)) < 0.15f) continue;
                float x = Vector3.Dot(d, s.Right), y = Vector3.Dot(d, s.Up);
                if (s.Distance(x, y) > 0.005f) continue;
                // Parts that were erased or cut away cannot be clicked.
                if (decal.Mask != null && decal.Mask.Sample(x / decal.Width + 0.5f, y / decal.Height + 0.5f) < 0.1f) continue;
                return (layer, i);
            }
        }
        return null;
    }

    private void Select(Layer layer, int index)
    {
        CommitDraft();
        _paintLayer = null;
        _selectedLayer = layer;
        _selectedIndex = index;
        _session.Active = _session.Layers.IndexOf(layer);
        _redraw = true;
        LoadWords();
        FillLayers();
        FillAdjust();
        ShowAdjust(true);
    }

    private void Deselect()
    {
        CommitDraft();
        _selectedLayer = null;
        _paintLayer = null;
        _preview.Active = false;
        _redraw = true;
        FillLayers();
        FillAdjust();
        ShowAdjust(false);
    }

    private void ShowAdjust(bool on)
    {
        if (_panels.TryGetValue("adjust", out var panel) && panel.State.Open != on) panel.SetOpen(on);
    }

    // The top layer with brush paint or fill at a point of the car.
    private Layer? PaintAt(in Hit hit)
    {
        if (!_session.Documents.TryGetValue(hit.Mesh.Diffuse!, out var doc)) return null;
        var x = PaintDocument.Wrap((int)MathF.Floor(hit.Uv.X * doc.Width), doc.Width);
        var y = PaintDocument.Wrap((int)MathF.Floor(hit.Uv.Y * doc.Height), doc.Height);
        var at = (y * doc.Width + x) * 4 + 3;
        for (var l = _session.Layers.Count - 1; l >= 0; l--)
        {
            var layer = _session.Layers[l];
            if (!layer.Visible) continue;
            foreach (var buffers in new[] { layer.Top, layer.Data })
                if (buffers.TryGetValue(doc.TextureName, out var data) && data[at] > 16) return layer;
        }
        return null;
    }

    private void PickPaint(Layer layer)
    {
        CommitDraft();
        _selectedLayer = null;
        _paintLayer = layer;
        _session.Active = _session.Layers.IndexOf(layer);
        _redraw = true;
        FillLayers();
        FillAdjust();
        ShowAdjust(true);
    }

    // Press with the adjust tool: choose an object and get ready to drag it.
    private bool Grab(Point at)
    {
        CommitDraft();
        _handle = Handle.None;
        _snappedX = _snappedY = false;
        if (GrabHandle(at)) return true;
        if (Raycast(at, m => m.Diffuse != null) is not { } hit) return false;
        if (Find(hit) is not { } found)
        {
            if (PaintAt(hit) is { } paint && paint != _paintLayer) PickPaint(paint);
            else Deselect();
            return true;
        }
        // A second click on the same object lets go of it.
        _reclick = SelectedDecal != null && found.Layer == _selectedLayer && found.Index == _selectedIndex;
        Select(found.Layer, found.Index);
        _grab = SelectedDecal!.Center - hit.Point;
        _dragFrom = at;
        _dragging = true;
        _moved = false;
        return true;
    }

    private void DragObject(Point at)
    {
        if (!_moved && (at - _dragFrom).Length < 3) return;
        _moved = true;
        if (_handle != Handle.None) { DragHandle(at); return; }
        if (SelectedDecal is not { } current) return;
        bool Under(GpuMesh m) => current.Parts == null ? Paintable(m) : current.Parts.Contains(_renderer!.Meshes.IndexOf(m));
        if (Raycast(at, Under) is not { } hit) return;
        var (normal, cameraUp) = SurfaceFrame(hit);
        if (current.Camera) normal = current.Normal;
        var up = current.Up - normal * Vector3.Dot(current.Up, normal);
        up = up.LengthSquared() < 0.01f ? cameraUp : Vector3.Normalize(up);
        var offset = _grab - normal * Vector3.Dot(_grab, normal);
        _draft = current with { Center = Snapped(hit.Point + offset, normal, up), Normal = normal, Up = up };
        Lift();
        _redraw = true;
    }

    // Draws the pending change into the texture, as one history step.
    private void CommitDraft()
    {
        _settle.Stop();
        if (_draft is not { } draft) return;
        _draft = null;
        _redraw = true;
        var lifted = _session.Lifted;
        _session.Lifted = null;
        if (!Selected || draft == _selectedLayer!.Objects[_selectedIndex])
        {
            if (lifted is { } back) _session.Refresh(back.Layer);
            return;
        }
        var list = _selectedLayer.Objects.ToList();
        list[_selectedIndex] = draft;
        SyncPair(list, _selectedIndex);
        _session.SetObjects(_selectedLayer, list, L.T("Ajustar ", "Adjust ") + draft.Name);
        _changedSinceAutosave = true;
        FillLayers();
        FillAdjust();
    }

    // Changes the selected object. Without "now", quick repeats join into one history step.
    private void Edit(Func<Decal, Decal> change, bool now)
    {
        if (SelectedDecal is not { } decal) return;
        _draft = change(decal);
        _redraw = true;
        if (now) CommitDraft();
        else { Lift(); _settle.Stop(); _settle.Start(); }
        FillAdjust();
    }

    // At rest the handles mark the object; while it changes, its picture shows without a border on the surface.
    private BrushPreview SelectionPreview() => _draft == null || SelectedDecal is not { } d ? default : new BrushPreview
    {
        Active = true,
        Stamp = d.ToStamp(),
        NoEdge = true,
        Picture = LivePicture(d),
        Opacity = d.Opacity,
        Flip = d.Flip,
        Tint = d.Tint,
        Color = new Vector3((d.Color >> 16) & 255, (d.Color >> 8) & 255, d.Color & 255) / 255
    };

    private void Nudge(int x, int y, bool fast = false)
    {
        var step = (float)(_step / 1000) * (fast ? 10 : 1);
        Edit(d =>
        {
            var right = Vector3.Normalize(Vector3.Cross(d.Up, d.Normal));
            return d with { Center = d.Center + (right * x + d.Up * y) * step };
        }, false);
    }

    private void DuplicateSelected()
    {
        CommitDraft();
        if (SelectedDecal is not { } d) return;
        var right = Vector3.Normalize(Vector3.Cross(d.Up, d.Normal));
        var copy = d with { Center = d.Center + (right - d.Up) * MathF.Min(0.05f, d.Width / 4), Pair = null, Loose = false };
        var list = _selectedLayer!.Objects.ToList();
        if (PartnerOf(list, _selectedIndex) >= 0 && !d.Loose)
        {
            copy = copy with { Pair = Guid.NewGuid().ToString("N") };
            list.Add(copy);
            list.Add(Mirrored(copy));
        }
        else list.Add(copy);
        _session.SetObjects(_selectedLayer!, list, L.T("Duplicar", "Duplicate"));
        _selectedIndex = list.IndexOf(copy);
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }

    private void DeleteSelected()
    {
        CommitDraft();
        if (!Selected) return;
        var list = _selectedLayer!.Objects.ToList();
        var partner = list[_selectedIndex].Loose ? -1 : PartnerOf(list, _selectedIndex);
        list.RemoveAt(_selectedIndex);
        if (partner >= 0) list.RemoveAt(partner > _selectedIndex ? partner - 1 : partner);
        _session.SetObjects(_selectedLayer, list, L.T("Apagar objeto", "Delete object"));
        _selectedLayer = null;
        _preview.Active = false;
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
        ShowAdjust(false);
    }

    // ---------- values: of the selected object, or of what is about to be placed ----------

    private bool Adjusting => _tool == Tool.Transform && SelectedDecal != null;

    private double ShapeRatio => _tool == Tool.Image && _picture != null ? _picture.Aspect : _tool == Tool.Rectangle ? 1.6 : 1;
    private double PendingWidth => _size * ShapeRatio * _aspect;

    private void SetWidth(double metres)
    {
        metres = Math.Clamp(metres, 0.002, 20);
        if (Adjusting) Edit(d => d with { Width = (float)metres, Height = _keepShape ? (float)(d.Height * metres / d.Width) : d.Height }, true);
        else if (IsStamp(_tool))
        {
            if (_keepShape) SetSize(metres / (ShapeRatio * _aspect));
            else _aspect = (float)Math.Clamp(metres / (_size * ShapeRatio), 0.02, 50);
        }
    }

    private void SetHeight(double metres)
    {
        metres = Math.Clamp(metres, 0.002, 20);
        if (Adjusting) Edit(d => d with { Height = (float)metres, Width = _keepShape ? (float)(d.Width * metres / d.Height) : d.Width }, true);
        else
        {
            var width = PendingWidth;
            SetSize(metres);
            if (!_keepShape) _aspect = (float)Math.Clamp(width / (_size * ShapeRatio), 0.02, 50);
        }
    }

    private void SetAngle(float radians)
    {
        if (Adjusting) Edit(d => d with { Angle = radians }, true);
        else _angle = radians;
    }

    private void SetOpacity(double value)
    {
        value = Math.Clamp(value, 0.02, 1);
        if (Adjusting) Edit(d => d with { Opacity = (float)value }, true);
        else
        {
            _opacity = value;
            DrawOptions();
        }
    }

    // ---------- the adjust panel: everything about the stamp or paint that is selected ----------

    private readonly StackPanel _objectExtras = new(), _paintExtras = new();
    private Slider? _paintOpacity;

    private void DrawAdjustPanel()
    {
        _adjustBody.Children.Clear();
        _objectExtras.Children.Clear();
        _paintExtras.Children.Clear();
        _onlySelected.Clear();
        _adjustTitle.Foreground = Ui.Brush("#B9CDE4");
        _adjustBody.Children.Add(Fresh(_adjustTitle));
        _adjustBody.Children.Add(Fresh(_objectName));
        _onlySelected.Add(_objectName);
        _adjustBody.Children.Add(Fresh(_stampBody));

        void Row(Panel into, string label, TextBox box)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var text = Ui.Label(label);
            text.Width = 96;
            DockPanel.SetDock(text, Dock.Left);
            row.Children.Add(text);
            row.Children.Add(Fresh(box));
            into.Children.Add(row);
        }
        WrapPanel Buttons(Panel into, params Button[] buttons)
        {
            var panel = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var button in buttons) panel.Children.Add(button);
            into.Children.Add(panel);
            return panel;
        }

        Buttons(_objectExtras,
            Ui.Button(L.T("Selecionar área a ser aplicada", "Select the area to apply"), () => SetTool(Tool.Cut), false,
                L.T("Escolha com pincel ou área o que fica da estampa (C)", "Choose with a brush or a rectangle what stays (C)")));
        _objectExtras.Children.Add(Fresh(_pairRow));
        _objectExtras.Children.Add(Fresh(_editText));
        _objectExtras.Children.Add(Fresh(_editCurve));
        _objectExtras.Children.Add(Ui.Label(L.T("Outro lado do carro", "Other side of the car")));
        Buttons(_objectExtras,
            Ui.Button(L.T("Copiar", "Copy"), () => CopyAcross(false), false, L.T("Texto e logo continuam legíveis", "Text and logos stay readable")),
            Ui.Button(L.T("Copiar invertido", "Copy reversed"), () => CopyAcross(true), false, L.T("Espelho de verdade: chamas e faixas apontam para o mesmo lado", "A true mirror: flames and stripes point the same way")));
        Row(_objectExtras, L.T("Largura (cm)", "Width (cm)"), _widthBox);
        Row(_objectExtras, L.T("Altura (cm)", "Height (cm)"), _heightBox);
        Row(_objectExtras, L.T("Rotação (°)", "Rotation (°)"), _angleBox);
        Buttons(_objectExtras, Ui.Button(L.T("Manter proporção", "Keep proportions"), () => { _keepShape = !_keepShape; DrawAdjustPanel(); }, _keepShape));
        Row(_objectExtras, L.T("Passo (mm)", "Step (mm)"), _stepBox);
        Buttons(_objectExtras, Ui.Button("◀", () => Nudge(-1, 0)), Ui.Button("▲", () => Nudge(0, 1)),
            Ui.Button("▼", () => Nudge(0, -1)), Ui.Button("▶", () => Nudge(1, 0)));
        Buttons(_objectExtras,
            ColorPopup.Button(L.T("Cor", "Colour"), SelectedDecal is { } held ? Rgb(held.Color) : _color, _recent,
                c => { Edit(d => d with { Color = Argb(c) }, true); DrawAdjustPanel(); }),
            Ui.Button(L.T("Mostrar/ocultar", "Show/hide"), () => Edit(d => d with { Visible = !d.Visible }, true)),
            Ui.Button(L.T("Duplicar", "Duplicate"), DuplicateSelected, false, "Ctrl+D"),
            Ui.Button(L.T("Apagar", "Delete"), DeleteSelected, false, "Delete"));
        _adjustBody.Children.Add(Fresh(_fxBody));
        _adjustBody.Children.Add(_objectExtras);

        _paintExtras.Children.Add(Ui.Label(L.T("Opacidade da camada", "Layer opacity")));
        _paintOpacity = Ui.Slider(0, 1, 1, v => { if (_paintLayer != null) _layerOpacity.Value = v; });
        _paintExtras.Children.Add(_paintOpacity);
        Buttons(_paintExtras,
            Ui.Button(L.T("Ocultar camada", "Hide layer"), () =>
            {
                if (_paintLayer is not { } layer) return;
                layer.Visible = false;
                _session.Recompose(layer);
                _session.Unsaved = _changedSinceAutosave = _redraw = true;
                Deselect();
            }),
            Ui.Button(L.T("Apagar camada", "Delete layer"), () =>
            {
                if (_paintLayer == null) return;
                Change(s => s.RemoveActive(L.T("Apagar camada", "Delete layer")));
                Deselect();
            }));
        _adjustBody.Children.Add(_paintExtras);
        FillAdjust();
    }

    private void FillAdjust()
    {
        FillStamp();
        FillEffects();
        static void Show(TextBox box, string text) => box.Tag = box.Text = text;
        static string N(double v) => v.ToString("0.#", CultureInfo.CurrentCulture);

        var decal = Adjusting ? SelectedDecal : null;
        FillPair(decal);
        var pending = decal == null && IsStamp(_tool);
        foreach (var element in _onlySelected) element.Visibility = decal != null ? Visibility.Visible : Visibility.Collapsed;
        _objectExtras.Visibility = decal != null ? Visibility.Visible : Visibility.Collapsed;
        _stampBody.Visibility = decal != null || pending ? Visibility.Visible : Visibility.Collapsed;
        var paint = decal == null && !pending && _paintLayer != null && _session.Layers.Contains(_paintLayer);
        _paintExtras.Visibility = paint ? Visibility.Visible : Visibility.Collapsed;
        if (paint && _paintOpacity != null && _paintOpacity.Value != _paintLayer!.Opacity) _paintOpacity.Value = _paintLayer.Opacity;
        foreach (var box in new[] { _widthBox, _heightBox, _angleBox, _opacityBox }) box.IsEnabled = decal != null || pending;
        _adjustTitle.Text = decal != null ? L.T("Objeto selecionado", "Selected object")
            : pending ? L.T("Antes de aplicar: ", "Before applying: ") + ToolName(_tool)
            : paint ? L.T("Pintura da camada “", "Paint of layer “") + _paintLayer!.Name + "”"
            : L.T("Com o Ponteiro (T), clique em algo pintado ou numa estampa.", "With the Pointer (T), click paint or a stamp.");
        Show(_stepBox, N(_step));
        if (decal != null)
        {
            Show(_objectName, decal.Name);
            Show(_widthBox, N(decal.Width * 100));
            Show(_heightBox, N(decal.Height * 100));
            Show(_angleBox, N(decal.Angle * 180 / Math.PI));
            Show(_opacityBox, N(decal.Opacity * 100));
        }
        else
        {
            Show(_widthBox, pending ? N(PendingWidth * 100) : "");
            Show(_heightBox, pending ? N(_size * 100) : "");
            Show(_angleBox, pending ? N(_angle * 180 / Math.PI) : "");
            Show(_opacityBox, pending ? N(_opacity * 100) : "");
        }
    }
}
