using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace PegasuStudio;

public partial class CarView
{
    private readonly Dictionary<string, PaintDocument> _documents = new(StringComparer.OrdinalIgnoreCase);
    private PaintDocument? _doc;
    private Tool _tool = Tool.Navigate;
    private Color _color = Color.FromRgb(230, 25, 25);
    private float _aspect = 1, _angle;
    private bool _painting, _previewing, _filling;
    private Stamp? _lastStamp;
    private readonly Dictionary<string, TextBox> _ui = new();
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(60) };
    private bool _changedSinceAutosave;

    private string AutosavePath => Path.Combine(AppContext.BaseDirectory, "autosave", _car.Id + ".pegasu");
    public bool HasUnsavedWork => _documents.Values.Any(d => d.Unsaved);

    private string? SkinFolder => _skin == null ? null : Path.Combine(_folder, "skins", _skin);

    private void SetupPaint()
    {
        Wheel_.Picked += UpdateColor;
        Stage.LostMouseCapture += (_, _) => PaintUp();
        PreviewKeyDown += Shortcut;
        _autosave.Tick += (_, _) => Autosave();
        _autosave.Start();
        UpdateColor();
    }

    public void Shutdown()
    {
        _autosave.Stop();
        Fps.Text = "";
        // Closing on purpose means the recovery copy is no longer wanted.
        try { File.Delete(AutosavePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---------- panel ----------

    private Button Small(string text, Action action, bool selected = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(9, 5, 9, 5) };
        if (selected) button.Background = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xAE));
        button.Click += (_, _) => action();
        return button;
    }

    private void PaintLanguage()
    {
        PaintButton.Content = PaintPanel.Visibility == Visibility.Visible ? L.T("Fechar pintura", "Close paint") : L.T("Pintar", "Paint");
        CameraButton.Content = _firstPerson ? L.T("Câmera: 1ª pessoa (V)", "Camera: 1st person (V)")
            : L.T("Câmera: 3ª pessoa (V)", "Camera: 3rd person (V)");
        ShadeLabel.Text = L.T("Preto  ←  cor  →  branco", "Black  ←  colour  →  white");
        SizeLabel.Text = L.T("Tamanho", "Size");
        LayersLabel.Text = L.T("Camadas", "Layers");
        LayerVisible.Content = L.T("Visível", "Visible");
        OpacityLabel.Text = L.T("Opacidade", "Opacity");
        HistoryLabel.Text = L.T("Histórico", "History");
        DataLabel.Text = L.T("Dados da skin", "Skin data");
        FolderLabel.Text = L.T("Pasta da nova skin", "New skin folder");
        SaveButton.Content = L.T("Salvar como skin", "Save as skin");
        EditTextureButton.Content = L.T("Pintar esta textura", "Paint this texture");

        HistoryButtons.Children.Clear();
        HistoryButtons.Children.Add(Small(L.T("Desfazer", "Undo"), Undo));
        HistoryButtons.Children.Add(Small(L.T("Refazer", "Redo"), Redo));
        ProjectButtons.Children.Clear();
        ProjectButtons.Children.Add(Small(L.T("Salvar projeto", "Save project"), SaveProject));
        ProjectButtons.Children.Add(Small(L.T("Abrir projeto", "Open project"), OpenProject));
        LayerButtons.Children.Clear();
        LayerButtons.Children.Add(Small("+", () => Change(d => d.AddLayer(d.NewLayer(L.T("Camada ", "Layer ") + (d.Layers.Count + 1)), L.T("Nova camada", "New layer")))));
        LayerButtons.Children.Add(Small(L.T("Preencher", "Fill"), FillLayer));
        LayerButtons.Children.Add(Small("↑", () => Change(d => d.MoveActive(1, L.T("Subir camada", "Layer up")))));
        LayerButtons.Children.Add(Small("↓", () => Change(d => d.MoveActive(-1, L.T("Descer camada", "Layer down")))));
        LayerButtons.Children.Add(Small("✕", () => Change(d => d.RemoveActive(L.T("Apagar camada", "Delete layer")))));
        DrawTools();
        FillLists();
    }

    private string ToolName(Tool tool) => tool switch
    {
        Tool.Navigate => L.T("Mover", "Move"),
        Tool.Brush => L.T("Pincel", "Brush"),
        Tool.Rectangle => L.T("Retângulo", "Rectangle"),
        Tool.Square => L.T("Quadrado", "Square"),
        Tool.Triangle => L.T("Triângulo", "Triangle"),
        Tool.Circle => L.T("Círculo", "Circle"),
        _ => L.T("Conta-gotas", "Picker")
    };

    private void DrawTools()
    {
        Tools.Children.Clear();
        foreach (var tool in Enum.GetValues<Tool>())
            Tools.Children.Add(Small(ToolName(tool), () => { EndPreview(); _tool = tool; _aspect = 1; _angle = 0; DrawTools(); }, tool == _tool));
    }

    private void TogglePaint(object sender, RoutedEventArgs e)
    {
        if (_model == null) return;
        var open = PaintPanel.Visibility != Visibility.Visible;
        EndPreview();
        PaintPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) _tool = Tool.Navigate;
        else
        {
            if (_doc == null) SelectTexture(BodyTexture());
            _tool = Tool.Brush;
        }
        ApplyLanguage();
    }

    // The texture that covers most of the painted bodywork.
    private string? BodyTexture()
    {
        if (_model == null) return null;
        var size = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in _model.Meshes)
        {
            if (mesh.MaterialId < 0 || mesh.MaterialId >= _model.Materials.Count) continue;
            var m = _model.Materials[mesh.MaterialId];
            if (!m.Textures.TryGetValue("txDiffuse", out var name)) continue;
            var weight = m.Shader.Contains("damage") || m.Props.GetValueOrDefault("useDetail") > 0.5f ? 100 : 1;
            size[name] = size.GetValueOrDefault(name) + (long)mesh.Indices.Length * weight;
        }
        return size.OrderByDescending(p => p.Value).Select(p => p.Key).FirstOrDefault();
    }

    private PaintDocument? DocumentFor(string name)
    {
        if (_model == null) return null;
        if (_documents.TryGetValue(name, out var existing)) return existing;
        var material = _model.Materials.FirstOrDefault(m => m.Textures.TryGetValue("txDiffuse", out var n)
            && n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (material == null) return null;
        var image = Texture(material, "txDiffuse", SkinFolder);
        if (image == null) return null;
        var detail = material.Props.GetValueOrDefault("useDetail") > 0.5f ? Texture(material, "txDetail", SkinFolder) : null;
        return _documents[name] = new PaintDocument(name, image, detail, material.Props.GetValueOrDefault("detailUVMultiplier", 1));
    }

    private void SelectTexture(string? name)
    {
        EndPreview();
        var doc = name == null ? null : DocumentFor(name);
        if (doc == null)
        {
            MessageBox.Show(L.T("Não consegui abrir essa textura para pintar (formato ainda não suportado).",
                "Could not open that texture for painting (format not supported yet)."), "PEGASU Studio");
            return;
        }
        _doc = doc;
        Render();
        FillLists();
    }

    private void EditSelectedTexture(object sender, RoutedEventArgs e)
    {
        if (_model == null || _selected == null) return;
        var id = _parts[_selected].MaterialId;
        if (id < 0 || id >= _model.Materials.Count || !_model.Materials[id].Textures.TryGetValue("txDiffuse", out var name)) return;
        if (PaintPanel.Visibility != Visibility.Visible) TogglePaint(sender, e);
        SelectTexture(name);
    }

    private void FillLists()
    {
        _filling = true;
        TextureLabel.Text = L.T("Textura: ", "Texture: ") + (_doc == null ? "-" : $"{_doc.TextureName} ({_doc.Width}x{_doc.Height})");
        Layers.Items.Clear();
        History.Items.Clear();
        if (_doc != null)
        {
            // Top layer first, like other editors.
            for (var i = _doc.Layers.Count - 1; i >= 0; i--)
                Layers.Items.Add((_doc.Layers[i].Visible ? "" : "○ ") + _doc.Layers[i].Name);
            Layers.SelectedIndex = _doc.Layers.Count - 1 - _doc.Active;
            LayerVisible.IsChecked = _doc.Layers[_doc.Active].Visible;
            OpacitySlider.Value = _doc.Layers[_doc.Active].Opacity;
            History.Items.Add(L.T("Início", "Start"));
            foreach (var label in _doc.HistoryLabels) History.Items.Add(label);
            History.SelectedIndex = _doc.Position;
            History.ScrollIntoView(History.SelectedItem);
        }
        _filling = false;
    }

    private void Change(Action<PaintDocument> action)
    {
        if (_doc == null) return;
        PaintUp();
        EndPreview();
        action(_doc);
        _changedSinceAutosave = true;
        FillLists();
    }

    private void Undo() => Change(d => d.Undo());
    private void Redo() => Change(d => d.Redo());

    private void FillLayer() => Change(d =>
    {
        var layer = d.NewLayer(L.T("Cor base ", "Base colour ") + Hex.Text);
        for (var i = 0; i < layer.Data.Length; i += 4)
        {
            layer.Data[i] = _color.B; layer.Data[i + 1] = _color.G; layer.Data[i + 2] = _color.R; layer.Data[i + 3] = 255;
        }
        d.AddLayer(layer, L.T("Preencher", "Fill"));
    });

    private void LayerSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _doc == null || Layers.SelectedIndex < 0) return;
        EndPreview();
        _doc.Active = _doc.Layers.Count - 1 - Layers.SelectedIndex;
        FillLists();
    }

    private void HistorySelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && History.SelectedIndex >= 0) Change(d => d.GoTo(History.SelectedIndex));
    }

    private void VisibleChanged(object sender, RoutedEventArgs e) => Change(d =>
    {
        d.Layers[d.Active].Visible = LayerVisible.IsChecked == true;
        d.Dirty = d.Unsaved = true;
        d.Refresh();
    });

    private void OpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_filling || _doc == null) return;
        EndPreview();
        _doc.Layers[_doc.Active].Opacity = e.NewValue;
        _doc.Dirty = _doc.Unsaved = _changedSinceAutosave = true;
        _doc.Refresh();
    }

    // ---------- colour and size ----------

    private void UpdateColor()
    {
        var full = ColorWheel.FromHsv(Wheel_.Hue, Wheel_.Saturation, 1);
        var t = Shade.Value;
        byte Mix(byte v) => (byte)(t < 0 ? v * (1 + t) : v + (255 - v) * t);
        SetColor(Color.FromRgb(Mix(full.R), Mix(full.G), Mix(full.B)));
    }

    private void SetColor(Color color)
    {
        _color = color;
        Swatch.Background = new SolidColorBrush(color);
        Hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private void ShadeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsInitialized && Wheel_ != null && Hex != null) UpdateColor();
    }

    private void HexChanged(object sender, RoutedEventArgs e)
    {
        try { SetColor((Color)ColorConverter.ConvertFromString("#" + Hex.Text.Trim().TrimStart('#'))); }
        catch (FormatException) { SetColor(_color); }
    }

    private void HexKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) HexChanged(sender, e);
    }

    private void SizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { }

    // ---------- painting on the car ----------

    private IEnumerable<Kn5Mesh> PaintMeshes() => _model!.Meshes.Where(m => m.MaterialId >= 0 && m.MaterialId < _model.Materials.Count
        && _model.Materials[m.MaterialId].Textures.TryGetValue("txDiffuse", out var n)
        && n.Equals(_doc!.TextureName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Surface point under the mouse, if it uses the texture being painted.</summary>
    private (Stamp Stamp, Vector2 Uv)? SurfaceAt(Point at, bool anyTexture = false)
    {
        RayMeshGeometry3DHitTestResult? hit = null;
        VisualTreeHelper.HitTest(View, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult r || r.ModelHit is not GeometryModel3D part || !_parts.ContainsKey(part))
                return HitTestResultBehavior.Continue;
            hit = r;
            return HitTestResultBehavior.Stop;
        }, new PointHitTestParameters(at));
        if (hit == null || _doc == null) return null;

        var mesh = _parts[(GeometryModel3D)hit.ModelHit];
        if (!anyTexture && !PaintMeshes().Contains(mesh)) return null;
        int a = hit.VertexIndex1, b = hit.VertexIndex2, c = hit.VertexIndex3;
        float wa = (float)hit.VertexWeight1, wb = (float)hit.VertexWeight2, wc = (float)hit.VertexWeight3;
        var normal = Vector3.Normalize(mesh.Normals[a] * wa + mesh.Normals[b] * wb + mesh.Normals[c] * wc);
        var uv = mesh.Uvs[a] * wa + mesh.Uvs[b] * wb + mesh.Uvs[c] * wc;
        var center = new Vector3((float)hit.PointHit.X, (float)hit.PointHit.Y, (float)hit.PointHit.Z);

        // Upright as seen from the camera, flat against the surface.
        var look = Camera.LookDirection;
        var forward = Vector3.Normalize(new Vector3((float)look.X, (float)look.Y, (float)look.Z));
        var side = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var cameraUp = Vector3.Cross(side, forward);
        var up = cameraUp - normal * Vector3.Dot(cameraUp, normal);
        up = up.LengthSquared() < 1e-4f ? Vector3.Normalize(Vector3.Cross(normal, side)) : Vector3.Normalize(up);
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        if (_angle != 0)
        {
            var turn = System.Numerics.Quaternion.CreateFromAxisAngle(normal, _angle);
            up = Vector3.Transform(up, turn);
            right = Vector3.Transform(right, turn);
        }

        var half = (float)SizeSlider.Value / 2;
        var width = _tool is Tool.Rectangle or Tool.Triangle or Tool.Circle ? half * _aspect : half;
        var shape = _tool == Tool.Brush ? Tool.Circle : _tool;
        if (shape == Tool.Rectangle && _aspect == 1) width = half * 1.6f;
        return (new Stamp(center, normal, right, up, shape, width, half), uv);
    }

    private bool PaintDown(Point at)
    {
        if (_doc == null || _tool == Tool.Navigate) return false;
        EndPreview();
        var surface = SurfaceAt(at, _tool == Tool.Picker);
        if (surface == null) return false;
        if (_tool == Tool.Picker)
        {
            if (!PaintMeshes().Any()) return true;
            var picked = _doc.Sample(surface.Value.Uv);
            SetColor(picked);
            return true;
        }
        if (!_doc.Layers[_doc.Active].Visible) return true;

        _doc.BeginStroke();
        _doc.Paint(PaintMeshes(), surface.Value.Stamp, _color);
        _lastStamp = surface.Value.Stamp;
        if (_tool == Tool.Brush) _painting = true;
        else
        {
            _doc.EndStroke(ToolName(_tool));
            _changedSinceAutosave = true;
            FillLists();
        }
        return true;
    }

    private void PaintMove(Point at)
    {
        if (_doc == null || SurfaceAt(at) is not { } surface) return;
        var stamp = surface.Stamp;
        // Fill the space between two mouse positions.
        var from = _lastStamp?.Center ?? stamp.Center;
        var distance = Vector3.Distance(from, stamp.Center);
        var steps = distance > 0.6f ? 1 : Math.Max(1, (int)(distance / Math.Max(stamp.HalfHeight * 0.4f, 0.002f)));
        var meshes = PaintMeshes().ToList();
        for (var i = 1; i <= Math.Min(steps, 40); i++)
            _doc.Paint(meshes, stamp with { Center = Vector3.Lerp(from, stamp.Center, (float)i / Math.Min(steps, 40)) }, _color);
        _lastStamp = stamp;
    }

    private void PaintUp()
    {
        if (!_painting || _doc == null) return;
        _painting = false;
        _lastStamp = null;
        _doc.EndStroke(ToolName(Tool.Brush));
        _changedSinceAutosave = true;
        FillLists();
    }

    // Shows the shape under the mouse before it is applied.
    private void Preview(Point at)
    {
        EndPreview();
        if (_doc == null || _tool is Tool.Navigate or Tool.Brush or Tool.Picker || !_doc.Layers[_doc.Active].Visible) return;
        if (SurfaceAt(at) is not { } surface) return;
        _doc.BeginStroke();
        _doc.Paint(PaintMeshes(), surface.Stamp, _color);
        _previewing = true;
    }

    private void EndPreview()
    {
        if (!_previewing) return;
        _previewing = false;
        _doc?.CancelStroke();
    }

    private void StageLeft(object sender, MouseEventArgs e) => EndPreview();

    /// <summary>Wheel shortcuts while a painting tool is active.</summary>
    private bool PaintWheel(MouseWheelEventArgs e)
    {
        if (_tool is Tool.Navigate or Tool.Picker) return false;
        var up = e.Delta > 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SizeSlider.Value *= up ? 1.12 : 0.89;
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _aspect = Math.Clamp(_aspect * (up ? 1.12f : 0.89f), 0.1f, 10);
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) _angle += up ? 0.1309f : -0.1309f;
        else return false;
        Preview(e.GetPosition(View));
        return true;
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) Undo();
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) Redo();
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.V) ToggleCamera(sender, e);
        else return;
        e.Handled = true;
    }

    // ---------- saving ----------

    private void LoadUiFields()
    {
        UiFields.Children.Clear();
        _ui.Clear();
        var file = SkinFolder == null ? "" : Path.Combine(SkinFolder, "ui_skin.json");
        var names = new[] { L.T("Nome da skin", "Skin name"), L.T("Piloto", "Driver"), L.T("País", "Country"),
            L.T("Equipe", "Team"), L.T("Número", "Number"), L.T("Prioridade", "Priority") };
        for (var i = 0; i < SkinFiles.UiFields.Length; i++)
        {
            var key = SkinFiles.UiFields[i];
            var value = Car.Field(file, key);
            if (value == null && key == "priority" && File.Exists(file))
                value = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(file), "\"priority\"\\s*:\\s*(\\d+)").Groups[1].Value;
            var box = new TextBox { Text = value ?? "", Margin = new Thickness(0, 0, 0, 4) };
            UiFields.Children.Add(new TextBlock { Text = names[i], Foreground = new SolidColorBrush(Color.FromRgb(0x9D, 0xB4, 0xCC)) });
            UiFields.Children.Add(box);
            _ui[key] = box;
        }
    }

    private Dictionary<string, string> UiValues() => _ui.ToDictionary(p => p.Key, p => p.Value.Text);

    private void SaveSkin(object sender, RoutedEventArgs e)
    {
        EndPreview();
        var name = FolderName.Text.Trim();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            SkinFiles.Save(_folder, _skin, name, _documents.Values, UiValues());
            foreach (var doc in _documents.Values) doc.Unsaved = false;
            if (!_car.Skins.Contains(name, StringComparer.OrdinalIgnoreCase)) _car.Skins.Add(name);
            _filling = true;
            SkinBox.Items.Refresh();
            _filling = false;
            Mouse.OverrideCursor = null;
            MessageBox.Show(L.T($"Skin salva na pasta “{name}”. Ela já aparece no jogo.", $"Skin saved to “{name}”. It now shows up in the game."), "PEGASU Studio");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(ex.Message, L.T("Não foi possível salvar", "Could not save"));
        }
    }

    private void WriteProject(string path)
    {
        var documents = _documents.Values.ToList();
        var meta = new ProjectFile.Meta(_car.Id, _skin, FolderName.Text, UiValues(), documents.Select(d =>
            new ProjectFile.TextureInfo(d.TextureName, d.Width, d.Height,
                d.Layers.Select(l => new ProjectFile.LayerInfo(l.Name, l.Visible, l.Opacity)).ToList())).ToList());
        ProjectFile.Save(path, meta, documents);
    }

    private void SaveProject()
    {
        EndPreview();
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PEGASU (*.pegasu)|*.pegasu", FileName = FolderName.Text };
        if (dialog.ShowDialog() != true) return;
        try
        {
            WriteProject(dialog.FileName);
            foreach (var doc in _documents.Values) doc.Unsaved = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(ex.Message, "PEGASU Studio"); }
    }

    private void OpenProject()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PEGASU (*.pegasu)|*.pegasu" };
        if (dialog.ShowDialog() == true) LoadProject(dialog.FileName);
    }

    private void LoadProject(string path)
    {
        EndPreview();
        try
        {
            var meta = ProjectFile.Load(path, DocumentFor);
            if (!meta.Car.Equals(_car.Id, StringComparison.OrdinalIgnoreCase))
                MessageBox.Show(L.T($"Este projeto foi feito para {meta.Car}.", $"This project was made for {meta.Car}."), "PEGASU Studio");
            FolderName.Text = meta.Folder;
            foreach (var (key, value) in meta.Ui)
                if (_ui.TryGetValue(key, out var box)) box.Text = value;
            _doc ??= _documents.Values.FirstOrDefault();
            Render();
            FillLists();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or NullReferenceException)
        {
            MessageBox.Show(ex.Message, L.T("Não foi possível abrir o projeto", "Could not open the project"));
        }
    }

    private void Autosave()
    {
        if (!_changedSinceAutosave || _painting || _previewing) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AutosavePath)!);
            WriteProject(AutosavePath);
            _changedSinceAutosave = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // Runs after the model is open: a leftover autosave means the last session did not end normally.
    private void OfferRecovery()
    {
        if (!File.Exists(AutosavePath)) return;
        var answer = MessageBox.Show(L.T("Existe um trabalho não finalizado deste carro. Recuperar?",
            "There is unfinished work for this car. Recover it?"), "PEGASU Studio", MessageBoxButton.YesNo);
        if (answer != MessageBoxResult.Yes) return;
        LoadProject(AutosavePath);
        if (_doc != null)
        {
            foreach (var doc in _documents.Values) doc.Unsaved = true;
            if (PaintPanel.Visibility != Visibility.Visible) TogglePaint(this, new RoutedEventArgs());
        }
    }
}
