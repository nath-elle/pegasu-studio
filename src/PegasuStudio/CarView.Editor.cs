using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PegasuStudio;

/// <summary>Menus, toolbar, floating panels, skins and saving.</summary>
public partial class CarView
{
    private PaintSession _session = new();
    private Color _color = Color.FromRgb(230, 25, 25);
    private readonly List<Color> _recent = new();
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(10) };
    private DateTime _lastTouch, _lastSaved = DateTime.Now;
    private bool _changedSinceAutosave, _filling;

    private readonly Dictionary<string, FloatPanel> _panels = new();
    private readonly ColorWheel _wheel = new();
    private readonly Border _swatch = new() { Width = 40, Height = 30, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox _hex = new();
    private readonly WrapPanel _recentBox = new();
    private readonly ListBox _layerList = new();
    private readonly ListBox _historyList = new();
    private readonly ListBox _partList = new();
    private readonly TextBox _layerName = new();
    private Slider _layerOpacity = null!;
    private readonly TextBox _folderName = new();
    private readonly Dictionary<string, TextBox> _ui = new();
    private Slider? _sizeSlider;
    private TextBlock? _sizeText;

    public bool HasUnsavedWork => _session.Unsaved;
    private string? SkinFolder => _skin == null ? null : Path.Combine(_folder, "skins", _skin);
    private static uint Argb(Color c) => 0xFF000000 | (uint)(c.R << 16 | c.G << 8 | c.B);

    private void SetupEditor()
    {
        SetupStamp();
        _layerOpacity = Ui.Slider(0, 1, 1, value =>
        {
            if (_filling) return;
            PaintUp();
            _session.ActiveLayer.Opacity = value;
            _session.Recompose(_session.ActiveLayer);
            _session.Unsaved = _changedSinceAutosave = _redraw = true;
        });
        _wheel.Picked += FromWheel;
        // The wheel moves the options sideways when they do not fit; over a slider it still adjusts the value.
        OptionsScroll.SizeChanged += (_, _) => FitOptions();
        Options.SizeChanged += (_, _) => FitOptions();
        OptionsScroll.MouseWheel += (_, e) => { OptionsScroll.ScrollToHorizontalOffset(OptionsScroll.HorizontalOffset - e.Delta); e.Handled = true; };
        ScrollViewer.SetHorizontalScrollBarVisibility(_layerList, ScrollBarVisibility.Disabled);
        _colorBody.SizeChanged += (_, _) => ArrangeColor();
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) FromHex(); };
        _hex.LostFocus += (_, _) => FromHex();
        _layerName.KeyDown += (_, e) => { if (e.Key == Key.Enter) Rename(); };
        _layerName.LostFocus += (_, _) => Rename();
        _layerList.SelectionChanged += (_, _) =>
        {
            if (_filling || _layerList.SelectedItem is not ListBoxItem item) return;
            var tag = item.Tag;
            // Later, because the list is rebuilt and must not change while it reports a selection.
            Dispatcher.BeginInvoke(() =>
            {
                PaintUp();
                if (tag is ValueTuple<Layer, int> (var layer, var index) && _session.Layers.Contains(layer))
                {
                    if (_tool != Tool.Transform) SetTool(Tool.Transform);
                    Select(layer, index);
                }
                else if (tag is Layer only && _session.Layers.Contains(only))
                {
                    _session.Active = _session.Layers.IndexOf(only);
                    _selectedLayer = null;
                    _redraw = true;
                    FillLayers();
                    FillAdjust();
                }
            });
        };
        _historyList.SelectionChanged += (_, _) =>
        {
            if (!_filling && _historyList.SelectedIndex >= 0) Change(s => s.GoTo(_historyList.SelectedIndex));
        };
        Stage.LostMouseCapture += (_, _) => PaintUp();
        PreviewKeyDown += Shortcut;
        _session.Resolve = Resolve;
        _session.Occluders = () => _renderer?.Meshes ?? (IReadOnlyList<GpuMesh>)Array.Empty<GpuMesh>();
        SetupObjects();
        SetupDrop();
        SetupView2D();
        _autosave.Tick += (_, _) =>
        {
            // Writing a version takes a moment: it waits for the hands to rest.
            if (DateTime.Now - _lastSaved < TimeSpan.FromSeconds(90) || DateTime.Now - _lastTouch < TimeSpan.FromSeconds(5)) return;
            Autosave();
            _lastSaved = DateTime.Now;
        };
        PreviewMouseMove += (_, _) => _lastTouch = DateTime.Now;
        PreviewMouseDown += (_, _) => _lastTouch = DateTime.Now;
        PreviewKeyDown += (_, _) => _lastTouch = DateTime.Now;
        _autosave.Start();

        BuildPanels();
        LoadUiFields();
        _folderName.Text = "pegasu_" + (_skin ?? "skin");
        SetColor(_color, false);
        ApplyLanguage();
    }

    public void Shutdown()
    {
        _autosave.Stop();
        _settle.Stop();
        _flatTimer.Stop();
        CompositionTarget.Rendering -= Frame;
        PaintUp();
        if (_tool == Tool.Cut) FinishCut();
        CloseRecovery();
        Settings.Current.Save();
        _renderer?.Dispose();
        _renderer = null;
        App.ReleaseMemory();
    }

    // ---------- layout ----------

    private static readonly string[] PanelIds = { "color", "layers", "assets", "adjust", "view2d", "parts", "history", "skin" };

    private string PanelName(string id) => id switch
    {
        "color" => L.T("Cor", "Colour"),
        "layers" => L.T("Camadas", "Layers"),
        "assets" => L.T("Estampa", "Stamp"),
        "adjust" => L.T("Ajustes", "Adjust"),
        "view2d" => L.T("Textura 2D", "2D texture"),
        "parts" => L.T("Peças", "Parts"),
        "history" => L.T("Histórico", "History"),
        _ => L.T("Salvar skin", "Save skin")
    };

    // The standard layout, made for a maximised window on a 1366x768 screen; panels keep to their sides on larger ones.
    private static PanelState Default(string id) => id switch
    {
        "view2d" => new PanelState { X = 1, Y = 1, Width = 184, Height = 238 },
        "assets" => new PanelState { X = 1, Y = 244, Width = 184, Height = 252 },
        "color" => new PanelState { X = -191, Y = 1, Width = 190, Height = 286 },
        "layers" => new PanelState { X = -190, Y = 288, Width = 189, Height = 256 },
        "parts" => new PanelState { X = -421, Y = -145, Width = 226, Height = 130 },
        "adjust" => new PanelState { X = -450, Y = 8, Width = 250, Height = 480, Open = false },
        "history" => new PanelState { X = 192, Y = 1, Width = 200, Height = 260, Open = false },
        _ => new PanelState { X = -450, Y = 8, Width = 250, Height = 520, Open = false }
    };

    private readonly Grid _colorBody = new();
    private readonly DockPanel _layersBody = new();
    private readonly DockPanel _partsBody = new();
    private readonly DockPanel _historyBody = new();
    private readonly StackPanel _skinBody = new();

    private void BuildPanels()
    {
        foreach (var id in PanelIds)
        {
            UIElement content = id switch
            {
                "color" => _colorBody, "layers" => _layersBody, "assets" => _assetsBody, "adjust" => _adjustBody,
                "view2d" => _viewBody, "parts" => _partsBody, "history" => _historyBody, _ => _skinBody
            };
            _panels[id] = new FloatPanel(Panels, id, Default(id), content,
                id is "skin" or "adjust" ? PanelFit.Scroll : PanelFit.Fill);
        }
    }

    public void ApplyLanguage()
    {
        foreach (var (id, panel) in _panels) panel.Title = PanelName(id).ToUpperInvariant();
        WarningText.Text = L.T("Este modelo parece estar protegido pelo autor, por isso aparece deformado. O PEGASU não remove essa proteção.",
            "This model appears to be protected by its author, so it shows up distorted. PEGASU does not remove that protection.");
        DrawTopBar();
        DrawToolbar();
        DrawOptions();
        DrawColorPanel();
        DrawLayersPanel();
        DrawAssetsPanel();
        DrawAdjustPanel();
        DrawViewPanel();
        DrawPartsPanel();
        DrawHistoryPanel();
        DrawSkinPanel();
        FillLayers();
        FillParts();
    }

    private void DrawTopBar()
    {
        TopBar.Children.Clear();
        var save = Ui.Button(Ui.Shape("M3,3 L17,3 L21,7 L21,21 L3,21 Z M7,3 L7,9 L15,9 L15,3 M7,21 L7,13 L17,13 L17,21", Ui.Brush("#FFFFFF"), 16),
            () => _panels["skin"].SetOpen(true), true, L.T("Salvar skin", "Save skin"));
        save.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(save, Dock.Right);
        TopBar.Children.Add(save);

        var skins = Ui.Menu($"Skin: {_skin ?? "-"}  ▾", () => _car.Skins.Select(s =>
            (s, string.Equals(s, _skin, StringComparison.OrdinalIgnoreCase), (Action)(() => ChangeSkin(s)))));
        skins.Background = Ui.Brush(Ui.Idle);
        skins.Padding = new Thickness(10, 4, 10, 4);
        DockPanel.SetDock(skins, Dock.Right);
        TopBar.Children.Add(skins);

        var menus = new StackPanel { Orientation = Orientation.Horizontal };
        menus.Children.Add(Ui.Menu(L.T("Arquivo", "File"), () => new (string, bool, Action)[]
        {
            (L.T("Salvar como skin   Ctrl+S", "Save as skin   Ctrl+S"), false, SaveSkin),
            (L.T("Salvar projeto…", "Save project…"), false, SaveProject),
            (L.T("Gerar template de skin", "Generate skin template"), false, GenerateTemplate),
            (L.T("Abrir projeto…", "Open project…"), false, OpenProject)
        }.Concat(RecoveryItems())));
        menus.Children.Add(Ui.Menu(L.T("Editar", "Edit"), () => new (string, bool, Action)[]
        {
            (L.T("Desfazer   Ctrl+Z", "Undo   Ctrl+Z"), false, Undo),
            (L.T("Refazer   Ctrl+Y", "Redo   Ctrl+Y"), false, Redo)
        }));
        menus.Children.Add(Ui.Menu(L.T("Exibir", "View"), () => new (string, bool, Action)[]
        {
            (L.T("Câmera livre em 1ª pessoa   V", "First-person free camera   V"), _firstPerson, ToggleCamera),
            (L.T("Recentrar o carro   R", "Recentre the car   R"), false, () => { _fov = 35; Recentre(); }),
            (L.T("Modelo sem textura", "Bare model"), _bare, () => { _bare = !_bare; _redraw = true; }),
            (L.T("Cores reais (sem sombra)", "True colours (no shading)"), _renderer?.TrueColours == true,
                () => { if (_renderer != null) _renderer.TrueColours = !_renderer.TrueColours; _redraw = true; }),
            (L.T("Contador de FPS", "FPS counter"), _showFps, () => _showFps = !_showFps)
        }));
        menus.Children.Add(Ui.Menu(L.T("Janela", "Window"), () => PanelIds
            .Select(id => (PanelName(id), _panels[id].State.Open, (Action)(() => _panels[id].SetOpen(!_panels[id].State.Open))))
            .Append((L.T("Restaurar posições", "Reset layout"), false, ResetLayout))));
        menus.Children.Add(Ui.Menu(L.T("Ajuda", "Help"), () => new (string, bool, Action)[]
        {
            (L.T("Atalhos", "Shortcuts"), false, ShowHelp)
        }));
        menus.Children.Add(new TextBlock
        {
            Text = $"{_car.Name} · {_car.Subtitle}", Foreground = Ui.Brush("#6F859C"),
            Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12
        });
        TopBar.Children.Add(menus);
    }

    private void ResetLayout()
    {
        Panels.Children.Clear();
        _panels.Clear();
        Settings.Current.Panels.Clear();
        Detach(_colorBody);
        foreach (var body in new Panel[] { _layersBody, _assetsBody, _adjustBody, _viewBody, _partsBody, _historyBody, _skinBody })
            Detach(body);
        BuildPanels();
        ApplyLanguage();
        Settings.Current.Save();
    }

    private static void Detach(FrameworkElement element)
    {
        if (element.Parent is ContentControl c) c.Content = null;
        else if (element.Parent is Decorator d) d.Child = null;
        else if (element.Parent is Panel p) p.Children.Remove(element);
    }

    private void ShowHelp() => MessageBox.Show(L.T(
        "Pintar / escolher peça: botão esquerdo\nGirar: botão direito\nArrastar a câmera: botão do meio\nVoar: W A S D Q E (Shift rápido, Ctrl devagar)\nRecentrar: R ou duplo clique no vazio\n1ª/3ª pessoa: V\n\nPincel: B   Borracha: X   Conta-gotas: I   Selecionar peça: P\nTamanho: Ctrl+scroll ou [ ]\nLargura da forma: Shift+scroll\nGirar a forma: Alt+scroll\nAjustar objeto: T (arraste para mover; setas para ajuste fino; Delete; Ctrl+D duplica)\nBorracha de objetos: O   Recortar objeto: C (Enter conclui)\nZoom (FOV): Ctrl+scroll com a ferramenta Selecionar peça\nDesfazer / refazer: Ctrl+Z / Ctrl+Y",
        "Paint / choose part: left button\nRotate: right button\nPan: middle button\nFly: W A S D Q E (Shift fast, Ctrl slow)\nRecentre: R or double click on empty space\n1st/3rd person: V\n\nBrush: B   Eraser: X   Picker: I   Select part: P\nSize: Ctrl+scroll or [ ]\nShape width: Shift+scroll\nRotate shape: Alt+scroll\nAdjust object: T (drag to move; arrows nudge; Delete; Ctrl+D duplicates)\nObject eraser: O   Cut out object: C (Enter finishes)\nZoom (FOV): Ctrl+scroll with the Select part tool\nUndo / redo: Ctrl+Z / Ctrl+Y"), "PEGASU Studio");

    private void ToggleCamera()
    {
        _firstPerson = !_firstPerson;
        DrawOptions();
    }

    private string ToolName(Tool tool) => tool switch
    {
        Tool.Navigate => L.T("Selecionar peça", "Select part"),
        Tool.Brush => L.T("Pincel", "Brush"),
        Tool.Eraser => L.T("Borracha", "Eraser"),
        Tool.Picker => L.T("Conta-gotas", "Picker"),
        Tool.Image => L.T("Imagem", "Image"),
        Tool.Transform => L.T("Ponteiro", "Pointer"),
        Tool.ObjectEraser => L.T("Borracha de objetos", "Object eraser"),
        Tool.Cut => L.T("Selecionar área", "Select area"),
        Tool.Bucket => L.T("Balde de tinta", "Paint bucket"),
        Tool.Line => L.T("Linha (L)", "Line (L)"),
        Tool.Guide => L.T("Grade e régua (H)", "Grid and ruler (H)"),
        Tool.Rectangle => L.T("Retângulo", "Rectangle"),
        Tool.Square => L.T("Quadrado", "Square"),
        Tool.Triangle => L.T("Triângulo", "Triangle"),
        _ => L.T("Círculo", "Circle")
    };

    private void SetTool(Tool tool)
    {
        PaintUp();
        if (_tool == Tool.Line && tool != Tool.Line) ApplyLine(); // a line drawn is not lost
        var previous = _tool;
        _tool = tool;
        MaskToolChanged(previous);
        _aspect = 1;
        _angle = 0;
        _preview.Active = false;
        _redraw = true;
        if (tool != Tool.Transform) _paintLayer = null;
        DrawToolbar();
        DrawOptions();
        MarkAssets();
        FillAdjust();
        if (IsStamp(tool)) ShowAdjust(true);
        else if (tool is not (Tool.Transform or Tool.Cut)) ShowAdjust(false);
    }

    private void DrawToolbar()
    {
        Toolbar.Children.Clear();
        // Shapes and images live in the inventory.
        foreach (var tool in new[] { Tool.Transform, Tool.Navigate, Tool.Brush, Tool.Line, Tool.Guide, Tool.Bucket, Tool.Eraser, Tool.ObjectEraser, Tool.Cut, Tool.Picker })
        {
            var button = Ui.Button(Ui.Shape(Ui.Icon(tool), Ui.Brush("#EAF4FF")), () => SetTool(tool), tool == _tool, ToolName(tool));
            button.Padding = new Thickness(8);
            button.Margin = new Thickness(0, 0, 0, 3);
            Toolbar.Children.Add(button);
        }
    }

    private void FitOptions()
    {
        if (Options.ActualWidth < 1 || OptionsScroll.ActualWidth < 1) return;
        var scale = Math.Clamp(OptionsScroll.ActualWidth / Options.ActualWidth, 0.75, 1);
        if (Options.LayoutTransform is not ScaleTransform now || Math.Abs(now.ScaleX - scale) > 0.001)
            Options.LayoutTransform = new ScaleTransform(scale, scale);
    }

    // Options of the current tool, like the bar on top of image editors.
    private void DrawOptions()
    {
        Options.Children.Clear();
        Stage.Cursor = _tool == Tool.Cut && _cutBox ? Cursors.Cross : null;
        _sizeSlider = null;
        _sizeText = null;
        Options.Children.Add(Ui.Group(ToolName(_tool).ToUpperInvariant()));
        if (_tool == Tool.Guide)
        {
            GuideOptions();
            return;
        }
        if (_tool == Tool.Line)
            Options.Children.Add(_lineDraft
                ? Ui.Group("", Ui.Button(L.T("Aplicar (Enter)", "Apply (Enter)"), ApplyLine, true),
                    Ui.Button(L.T("Endireitar", "Straighten"), StraightenLine), Ui.Button(L.T("Cancelar (Esc)", "Cancel (Esc)"), CancelLine))
                : Ui.Group("", Ui.Label(L.T("Arraste no carro. Shift trava o ângulo", "Drag on the car. Shift locks the angle"))));

        if (_tool == Tool.Bucket)
            Options.Children.Add(Ui.Group(L.T("Modo", "Mode"),
                Ui.Button(L.T("Tingir", "Tint"), () => { _bucketTint = true; DrawOptions(); }, _bucketTint,
                    L.T("Colore mantendo sombras e costuras da textura", "Colours keeping the shading and seams of the texture")),
                Ui.Button(L.T("Recolorir", "Recolour"), () => { _bucketTint = false; DrawOptions(); }, !_bucketTint,
                    L.T("Troca tudo pela cor atual", "Replaces everything with the current colour"))));
        if (_tool == Tool.Bucket)
            Options.Children.Add(Ui.Group(L.T("Opacidade", "Opacity"), Ui.Slider(0.02, 1, _opacity, v => _opacity = v, 80)));
        if (_tool == Tool.Brush)
            Options.Children.Add(Ui.Group("", Ui.Button(L.T("Traço editável", "Editable stroke"), () => { _editableStroke = !_editableStroke; DrawOptions(); FillAdjust(); },
                _editableStroke, L.T("Cada traço vira um objeto: depois dá para mover, girar, redimensionar e recolorir",
                    "Each stroke becomes an object: move, turn, resize and recolour it later"))));
        if (_tool is not (Tool.Navigate or Tool.Picker or Tool.Transform or Tool.Bucket) && !IsStamp(_tool) && !(_tool == Tool.Cut && _cutBox))
        {
            // Logarithmic: fine control from 1 mm to 2 m.
            _sizeSlider = Ui.Slider(0, 1, Math.Log(_size / 0.001) / Math.Log(2000), t => SetSize(0.001 * Math.Pow(2000, t), false), 130);
            _sizeSlider.PreviewMouseWheel += (_, e) => { SetSize(_size + (e.Delta > 0 ? 0.001 : -0.001)); e.Handled = true; };
            _sizeSlider.ToolTip = L.T("Rodinha do mouse aqui: ajuste de 1 em 1 mm", "Mouse wheel here: 1 mm steps");
            _sizeText = Ui.Label(SizeText(), "#EAF4FF");
            _sizeText.Width = 54;
            _sizeText.Margin = new Thickness(8, 0, 0, 0);
            Options.Children.Add(Ui.Group(L.T("Tamanho", "Size"), _sizeSlider, _sizeText));
            if (_tool is Tool.Brush or Tool.Eraser || IsMaskTool(_tool))
                Options.Children.Add(Ui.Group(L.T("Dureza", "Hardness"), Ui.Slider(0, 1, _hardness, v => _hardness = v, 80)));
            Options.Children.Add(Ui.Group(L.T("Opacidade", "Opacity"), Ui.Slider(0.02, 1, _opacity, v => _opacity = v, 80)));
        }
        if (_tool == Tool.Cut)
            Options.Children.Add(Ui.Group(L.T("Aplicar", "Apply"),
                Ui.Button(L.T("Pincel", "Brush"), () => { _cutBox = false; DrawOptions(); }, !_cutBox),
                Ui.Button(L.T("Retângulo", "Rectangle"), () => { _cutBox = true; DrawOptions(); }, _cutBox,
                    L.T("Arraste para marcar uma área", "Drag to mark an area")),
                Ui.Label("   "),
                Ui.Button(L.T("Manter", "Keep"), () => { _cutRemoves = false; DrawOptions(); }, !_cutRemoves),
                Ui.Button(L.T("Tirar", "Remove"), () => { _cutRemoves = true; DrawOptions(); }, _cutRemoves),
                Ui.Button(L.T("Mostrar tudo", "Show all"), ClearMask),
                Ui.Button(L.T("Concluir (Enter)", "Done (Enter)"), FinishCut, true)));
        if (_tool is not (Tool.Picker or Tool.Transform or Tool.Bucket) && !IsMaskTool(_tool))
        {
            var parts = new List<UIElement>
            {
                Ui.Button(L.T("Todas", "All"), () => SetIsolate(false), !_isolate),
                Ui.Button(L.T("Escolhidas", "Chosen") + (_chosen.Count > 0 ? $" ({_chosen.Count})" : ""), () => SetIsolate(true), _isolate)
            };
            if (_chosen.Count > 0) parts.Add(Ui.Button(L.T("Limpar", "Clear"), ClearParts));
            else if (_isolate) parts.Add(Ui.Label(L.T("  clique numa peça", "  click a part")));
            Options.Children.Add(Ui.Group(L.T("Peças", "Parts"), parts.ToArray()));
        }
        if (_tool == Tool.Transform)
            Options.Children.Add(Ui.Group("", Ui.Button(L.T("Alinhar", "Align"), ToggleSnap, Settings.Current.Snap,
                L.T("Ligado: ao mover, encaixa na altura e no eixo de outras estampas e no meio do carro; ao girar, encaixa de 45° em 45°.",
                    "On: while moving, it catches the height and axis of other stamps and the middle of the car; while turning, every 45°."))));
        if (_tool is Tool.Navigate or Tool.Transform || IsMaskTool(_tool)) return;

        var sides = new List<UIElement>
        {
            Ui.Button(L.T("Espelhar", "Mirror"), () => { _mirror = !_mirror; DrawOptions(); }, _mirror,
                L.T("Pinta ou cola também no outro lado do carro", "Also paints or places on the other side of the car"))
        };
        if (!IsStamp(_tool) && _tool != Tool.Bucket) // stamps have it in the adjust window
            sides.Add(Ui.Button(L.T("Não ultrapassar superfície", "Stay on the surface"), ToggleFront, Settings.Current.FrontOnly,
                L.T("Não pinta o que está escondido atrás da lataria", "Leaves surfaces behind the bodywork alone")));
        if (_mirror && IsStamp(_tool))
            sides.Insert(1, Ui.Button(L.T("Invertido", "Reversed"), () => { _mirrorReversed = !_mirrorReversed; DrawOptions(); }, _mirrorReversed,
                L.T("Desligado, texto e logo continuam legíveis do outro lado", "Off, text and logos stay readable on the other side")));
        Options.Children.Add(Ui.Group("", sides.ToArray()));

        if (_tool == Tool.Image && _picture != null) Options.Children.Add(Ui.Group("", Fresh(_density)));
        Options.Children.Add(Ui.Group("", Ui.Menu(L.T($"Textura {Settings.Current.TextureSize} px  ▾", $"Texture {Settings.Current.TextureSize} px  ▾"), () =>
            new[] { 2048, 4096, 8192 }.Select(size => (
                size + size switch
                {
                    2048 => L.T("   (leve)", "   (light)"),
                    4096 => L.T("   (padrão, nítido)", "   (default, sharp)"),
                    _ => L.T("   (máximo, muito pesado)", "   (maximum, very heavy)")
                },
                Settings.Current.TextureSize == size,
                (Action)(() => SetResolution(size)))))));
    }

    private void ToggleFront()
    {
        Settings.Current.FrontOnly = !Settings.Current.FrontOnly;
        Settings.Current.Save();
        DrawOptions();
    }

    private void ToggleSnap()
    {
        Settings.Current.Snap = !Settings.Current.Snap;
        Settings.Current.Save();
        DrawOptions();
    }

    private void SetResolution(int size)
    {
        PaintUp();
        if (!Ui.Unattended)
        {
            if (size == 8192 && MessageBox.Show(L.T("Em 8192 cada textura pintada passa de 750 MB de RAM e a skin ganha cerca de 340 MB por textura. Continuar?",
                    "At 8192 each painted texture takes over 750 MB of RAM and adds about 340 MB to the skin. Continue?"),
                    "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            if (_session.Position > 0 && MessageBox.Show(L.T("A pintura será refeita na nova resolução e o histórico de desfazer será zerado. Continuar?",
                    "The painting is redone at the new resolution and the undo history starts over. Continue?"),
                    "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        }
        if (_tool == Tool.Cut) FinishCut();
        CommitDraft();
        Settings.Current.TextureSize = size;
        Settings.Current.Save();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _session.Resize(old => CreateDocument(old.TextureName, 0, 0));
        }
        finally { Mouse.OverrideCursor = null; }
        App.ReleaseMemory();
        _renderer?.SetSkin(SkinFolder);
        _redraw = true;
        FillLayers();
        FillAdjust();
        DrawOptions();
    }

    private readonly TextBlock _density = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("#B9CDE4") };

    // How many texture pixels the picture about to be placed gets at this spot.
    private void ShowDensity(in Hit hit)
    {
        if (_tool != Tool.Image || _picture == null) return;
        var size = _session.Documents.TryGetValue(hit.Mesh.Diffuse!, out var doc)
            ? Math.Sqrt((double)doc.Width * doc.Height) : Settings.Current.TextureSize;
        var texel = hit.MetresPerUv / size;
        if (!(texel > 0)) return;
        var across = PendingWidth / texel;
        _density.Text = $"{across:0} / {_picture.Width} px"; // short, so the bar stays on one line
        _density.ToolTip = L.T($"Neste ponto a imagem ganha {across:0} px de largura na textura. O arquivo tem {_picture.Width} px.",
            $"At this spot the picture gets {across:0} px of width on the texture. The file has {_picture.Width} px.");
    }

    private string SizeText() => _size < 0.01 ? $"{_size * 1000:0.0} mm" : $"{_size * 100:0.0} cm";

    private void SetSize(double size, bool moveSlider = true)
    {
        _size = Math.Clamp(size, 0.001, 2);
        FillAdjust();
        if (_sizeText != null) _sizeText.Text = SizeText();
        if (moveSlider && _sizeSlider != null) _sizeSlider.Value = Math.Log(_size / 0.001) / Math.Log(2000);
    }

    private void SetIsolate(bool on)
    {
        _isolate = on;
        if (!on) _chosen.Clear();
        else _panels["parts"].SetOpen(true);
        PartsChanged();
    }

    private void TogglePart(GpuMesh mesh)
    {
        if (!_chosen.Remove(mesh))
        {
            _chosen.Add(mesh);
            if (mesh.Diffuse != null) _sharp.Add(mesh.Diffuse);
            Warm(mesh.Diffuse);
        }
        PartsChanged();
    }

    private readonly HashSet<string> _warming = new(StringComparer.OrdinalIgnoreCase);

    // Gets the texture of a chosen part ready in the background, so the first stroke does not wait for it.
    private async void Warm(string? name)
    {
        if (name == null || _session.Documents.ContainsKey(name) || _unsupported.Contains(name) || !_warming.Add(name)) return;
        var session = _session;
        var size = Settings.Current.TextureSize;
        try
        {
            var doc = await Task.Run(() => CreateDocument(name, 0, 0));
            if (doc != null && session == _session && size == Settings.Current.TextureSize) session.Documents.TryAdd(name, doc);
        }
        catch (Exception e) { App.Log(e); }
        finally { _warming.Remove(name); }
    }

    private void ClearParts()
    {
        _chosen.Clear();
        PartsChanged();
    }

    private void PartsChanged()
    {
        _preview.Active = false;
        _redraw = true;
        DrawOptions();
        DrawPartsPanel();
        MarkParts();
    }

    // ---------- colour ----------

    private readonly StackPanel _colorControls = new();

    private void DrawColorPanel()
    {
        _colorBody.Children.Clear();
        _colorControls.Children.Clear();
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_swatch, Dock.Left);
        row.Children.Add(Fresh(_swatch));
        row.Children.Add(Fresh(_hex));
        _colorControls.Children.Add(row);
        _colorControls.Children.Add(Fresh(_recentBox));
        _colorBody.Children.Add(Fresh(_wheel));
        _colorBody.Children.Add(_colorControls);
        DrawRecent();
        ArrangeColor();
    }

    // Wheel above the controls in a tall window, beside them in a wide one.
    private void ArrangeColor()
    {
        double width = _colorBody.ActualWidth, height = _colorBody.ActualHeight;
        var wide = width > 300 && width > height * 1.2;
        _colorBody.RowDefinitions.Clear();
        _colorBody.ColumnDefinitions.Clear();
        if (wide)
        {
            _colorBody.ColumnDefinitions.Add(new ColumnDefinition());
            _colorBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _colorControls.Width = Math.Clamp(width * 0.45, 160, 360);
            _colorControls.Margin = new Thickness(10, 0, 0, 0);
        }
        else
        {
            _colorBody.RowDefinitions.Add(new RowDefinition { MinHeight = 60 });
            _colorBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _colorControls.Width = double.NaN;
            _colorControls.Margin = new Thickness(0, 8, 0, 0);
        }
        Grid.SetRow(_colorControls, wide ? 0 : 1);
        Grid.SetColumn(_colorControls, wide ? 1 : 0);
        _colorControls.VerticalAlignment = wide ? VerticalAlignment.Center : VerticalAlignment.Top;
    }

    // Lets an element that is kept between redraws be placed again.
    private static T Fresh<T>(T element) where T : FrameworkElement
    {
        if (element.Parent is Panel panel) panel.Children.Remove(element);
        return element;
    }

    private void DrawRecent()
    {
        _recentBox.Children.Clear();
        var colours = "FFFFFF CCCCCC 999999 FF0000 FF8000 FFFF00 80FF00 00FF00 00FF80 00FFFF 0080FF 0000FF 8000FF FF00FF FF0080 000000 333333 666666 802020 804020 806020 206020 206060 203060"
            .Split(' ').Select(h => (Color)ColorConverter.ConvertFromString("#" + h));
        foreach (var color in colours.Concat(_recent.Take(12)))
        {
            var box = new Border
            {
                Width = 13, Height = 13, Margin = new Thickness(0, 0, 1, 1),
                Background = new SolidColorBrush(color), Cursor = Cursors.Hand
            };
            box.MouseLeftButtonDown += (_, _) => SetColor(color, true);
            _recentBox.Children.Add(box);
        }
    }

    private void FromWheel() => SetColor(ColorWheel.FromHsv(_wheel.Hue, _wheel.Saturation, _wheel.Value), false, true);

    private void SetColor(Color color, bool remember, bool fromWheel = false)
    {
        _color = color;
        if (!fromWheel) _wheel.Show(color);
        _swatch.Background = new SolidColorBrush(color);
        WordsColour(color);
        _hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        if (!remember) return;
        _recent.Remove(color);
        _recent.Insert(0, color);
        DrawRecent();
    }

    private void FromHex()
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString("#" + _hex.Text.Trim().TrimStart('#'));
            SetColor(Color.FromRgb(color.R, color.G, color.B), true);
        }
        catch (FormatException) { SetColor(_color, false); }
    }

    // ---------- layers, history, parts ----------

    private void DrawLayersPanel()
    {
        _layersBody.Children.Clear();
        var top = new StackPanel();
        top.Children.Add(Ui.Label(L.T("Opacidade da camada", "Layer opacity")));
        top.Children.Add(Fresh(_layerOpacity));
        DockPanel.SetDock(top, Dock.Top);
        _layersBody.Children.Add(top);

        var bottom = new StackPanel();
        bottom.Children.Add(Fresh(_layerName));
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(Ui.Button("＋", () => Change(s => s.AddLayer(new Layer { Name = L.T("Camada ", "Layer ") + (s.Layers.Count + 1) },
            L.T("Nova camada", "New layer"))), false, L.T("Nova camada", "New layer")));
        buttons.Children.Add(Ui.Button("▲", () => Change(s => s.MoveActive(1, L.T("Subir camada", "Layer up"))), false, L.T("Subir", "Up")));
        buttons.Children.Add(Ui.Button("▼", () => Change(s => s.MoveActive(-1, L.T("Descer camada", "Layer down"))), false, L.T("Descer", "Down")));
        buttons.Children.Add(Ui.Button(L.T("Preencher", "Fill"), Fill, false, L.T("Cobre a textura com a cor atual", "Covers the texture with the current colour")));
        buttons.Children.Add(Ui.Button("✕", () => Change(s => s.RemoveActive(L.T("Apagar camada", "Delete layer"))), false, L.T("Apagar camada", "Delete layer")));
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        _layersBody.Children.Add(bottom);
        _layersBody.Children.Add(Fresh(_layerList));
    }

    private void DrawHistoryPanel()
    {
        _historyBody.Children.Clear();
        var buttons = new WrapPanel();
        buttons.Children.Add(Ui.Button(L.T("Desfazer", "Undo"), Undo));
        buttons.Children.Add(Ui.Button(L.T("Refazer", "Redo"), Redo));
        DockPanel.SetDock(buttons, Dock.Top);
        _historyBody.Children.Add(buttons);
        _historyBody.Children.Add(Fresh(_historyList));
    }

    private void DrawPartsPanel()
    {
        _partsBody.Children.Clear();
        var buttons = new WrapPanel();
        buttons.Children.Add(Ui.Button(L.T("Todas", "All"), () => SetIsolate(false), !_isolate));
        buttons.Children.Add(Ui.Button(L.T("Escolhidas", "Chosen"), () => SetIsolate(true), _isolate));
        buttons.Children.Add(Ui.Button(L.T("Limpar", "Clear"), ClearParts));
        DockPanel.SetDock(buttons, Dock.Top);
        _partsBody.Children.Add(buttons);
        _partsBody.Children.Add(Fresh(_partList));
    }

    private void FillLayers()
    {
        _filling = true;
        _layerList.Items.Clear();
        // Top layer first, like other editors.
        for (var i = _session.Layers.Count - 1; i >= 0; i--)
        {
            var layer = _session.Layers[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var eye = new TextBlock { Text = layer.Visible ? "●" : "○", Width = 20, Foreground = Ui.Brush("#B9CDE4"), Cursor = Cursors.Hand,
                ToolTip = L.T("Mostrar/ocultar", "Show/hide"), VerticalAlignment = VerticalAlignment.Center };
            eye.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                PaintUp();
                layer.Visible = !layer.Visible;
                _session.Recompose(layer);
                _session.Unsaved = _changedSinceAutosave = _redraw = true;
                FillLayers();
            };
            row.Children.Add(eye);
            var color = Color.FromRgb((byte)(layer.Color >> 16), (byte)(layer.Color >> 8), (byte)layer.Color);
            row.Children.Add(new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(4), Background = Ui.Brush("#0E131B"),
                Child = Ui.Shape(Ui.Icon(layer.Icon), new SolidColorBrush(color), 17), Margin = new Thickness(0, 0, 8, 0)
            });
            row.Children.Add(new TextBlock { Text = layer.Name, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 90, TextTrimming = TextTrimming.CharacterEllipsis });
            var header = new ListBoxItem { Content = row, Tag = layer };
            _layerList.Items.Add(header);
            if (i == _session.Active) _layerList.SelectedItem = header;

            for (var o = layer.Objects.Count - 1; o >= 0; o--)
            {
                var decal = layer.Objects[o];
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(30, 0, 0, 0) };
                if (PartnerOf(layer.Objects, o) >= 0)
                {
                    var (of, at) = (layer, o);
                    var chain = new Border
                    {
                        Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(-18, 0, 4, 0), Width = 14,
                        Child = Ui.Shape(decal.Loose ? "M9,7 L6,7 A5,5 0 0 0 6,17 L9,17 M15,7 L18,7 A5,5 0 0 1 18,17 L15,17"
                            : "M10,7 L6,7 A5,5 0 0 0 6,17 L10,17 M14,7 L18,7 A5,5 0 0 1 18,17 L14,17 M8,12 L16,12",
                            Ui.Brush(decal.Loose ? "#5C6F86" : "#39E05A"), 13),
                        ToolTip = decal.Loose ? L.T("Separados: clique para vincular os dois lados", "Unlinked: click to link both sides")
                            : L.T("Vinculados: clique para mexer em cada um sozinho", "Linked: click to move each on its own")
                    };
                    chain.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = true; Dispatcher.BeginInvoke(() => ToggleLink(of, at)); };
                    line.Children.Add(chain);
                }
                var tint = decal.Shape == Tool.Image ? Color.FromRgb(185, 205, 228)
                    : Color.FromRgb((byte)(decal.Color >> 16), (byte)(decal.Color >> 8), (byte)decal.Color);
                line.Children.Add(Ui.Shape(Ui.Icon(decal.Shape), new SolidColorBrush(tint), 13));
                line.Children.Add(new TextBlock
                {
                    Text = decal.Name + (decal.Mask != null ? "  ✂" : "") + (decal.Visible ? "" : L.T("  (oculto)", "  (hidden)")), FontSize = 11,
                    Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 86, TextTrimming = TextTrimming.CharacterEllipsis
                });
                var item = new ListBoxItem { Content = line, Tag = (layer, o) };
                _layerList.Items.Add(item);
                if (Adjusting && layer == _selectedLayer && o == _selectedIndex) _layerList.SelectedItem = item;
            }
        }
        _layerName.Text = _session.ActiveLayer.Name;
        _layerOpacity.Value = _session.ActiveLayer.Opacity;

        _historyList.Items.Clear();
        _historyList.Items.Add(L.T("Início", "Start"));
        foreach (var label in _session.HistoryLabels) _historyList.Items.Add(label);
        _historyList.SelectedIndex = _session.Position;
        _historyList.ScrollIntoView(_historyList.SelectedItem);
        _filling = false;
    }

    private void Rename()
    {
        var name = _layerName.Text.Trim();
        if (_filling || name.Length == 0 || name == _session.ActiveLayer.Name) return;
        _session.ActiveLayer.Name = name;
        _session.Unsaved = _changedSinceAutosave = true;
        FillLayers();
    }

    private void FillParts()
    {
        if (_renderer == null) return;
        _partList.Items.Clear();
        foreach (var mesh in _renderer.Meshes.Where(m => m.Diffuse != null).OrderBy(m => m.Mesh.Name, StringComparer.OrdinalIgnoreCase))
        {
            var item = new ListBoxItem { Tag = mesh, ToolTip = mesh.Diffuse, Foreground = Ui.Brush("#D5E6F7") };
            item.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                _isolate = true;
                TogglePart(mesh);
            };
            _partList.Items.Add(item);
        }
        MarkParts();
    }

    private void MarkParts()
    {
        foreach (var item in _partList.Items.OfType<ListBoxItem>())
            if (item.Tag is GpuMesh mesh) item.Content = (_chosen.Contains(mesh) ? "☑  " : "☐  ") + mesh.Mesh.Name;
    }

    private void Change(Action<PaintSession> action)
    {
        PaintUp();
        action(_session);
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }

    private void Undo() => Change(s => s.GoTo(s.Position - 1));
    private void Redo() => Change(s => s.GoTo(s.Position + 1));

    // Fills the textures of the chosen parts, or the body paint texture.
    private void Fill()
    {
        if (_renderer == null) return;
        var names = _isolate && _chosen.Count > 0
            ? _chosen.Where(m => m.Diffuse != null).Select(m => m.Diffuse!).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : BodyTexture();
        var layer = new Layer { Name = L.T("Cor base ", "Base colour ") + _hex.Text, Icon = Tool.Square, Color = Argb(_color) };
        foreach (var name in names)
        {
            if (DocumentFor(name) is not { } doc) continue;
            var data = new byte[doc.Width * doc.Height * 4];
            for (var i = 0; i < data.Length; i += 4)
            {
                data[i] = _color.B; data[i + 1] = _color.G; data[i + 2] = _color.R; data[i + 3] = 255;
            }
            layer.Data[name] = data;
            doc.Changed = true;
        }
        if (layer.Data.Count > 0) Change(s => s.AddLayer(layer, L.T("Preencher", "Fill")));
    }

    // ---------- textures ----------

    private PaintDocument? DocumentFor(string name)
    {
        if (_session.Documents.TryGetValue(name, out var existing)) return existing;
        var doc = CreateDocument(name, 0, 0);
        if (doc != null) _session.Documents[name] = doc;
        else if (_unsupported.Add(name))
            MessageBox.Show(L.T($"A textura {name} está num formato que ainda não consigo pintar.",
                $"Texture {name} uses a format that cannot be painted yet."), "PEGASU Studio");
        return doc;
    }

    // Width 0 means: choose the painting resolution from the settings. Negative: keep the original size.
    private PaintDocument? CreateDocument(string name, int width, int height)
    {
        if (_model == null || _unsupported.Contains(name)) return null;
        var material = _model.Materials.FirstOrDefault(m => m.Textures.TryGetValue("txDiffuse", out var n)
            && n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (material == null) return null;

        Pixels? Read(string texture)
        {
            var file = SkinFolder == null ? null : Path.Combine(SkinFolder, Path.GetFileName(texture));
            if (file != null && File.Exists(file)) return Pixels.Decode(File.ReadAllBytes(file));
            return _model.Textures.TryGetValue(texture, out var data) ? Pixels.Decode(data) : null;
        }

        var image = Read(name);
        if (image == null) return null;
        if (width < 0) (width, height) = (image.Width, image.Height);
        else if (width == 0)
        {
            // Full resolution for the paint; small inner textures get less, or painting the whole car fills the memory.
            var longest = Math.Max(image.Width, image.Height);
            var chosen = Settings.Current.TextureSize;
            var target = _sharp.Count == 0 || _sharp.Contains(name) ? chosen : Math.Min(Math.Min(chosen, 2048), longest * 4);
            var scale = Math.Max(1.0, (double)target / longest);
            width = (int)(image.Width * scale);
            height = (int)(image.Height * scale);
        }
        var detail = material.Props.GetValueOrDefault("useDetail") > 0.5f && material.BlendMode != 1
            && material.Textures.TryGetValue("txDetail", out var d) ? Read(d) : null;
        var document = new PaintDocument(name, image.Resize(width, height), detail, material.Props.GetValueOrDefault("detailUVMultiplier", 1));
        document.SetCoverage(Triangles(name));
        return document;
    }

    // ---------- skins and saving ----------

    private void StartSession(PaintSession session)
    {
        if (_tool == Tool.Cut) SetTool(Tool.Brush);
        _draft = null;
        _settle.Stop();
        _selectedLayer = null;
        _lineDraft = _editingLine = false;
        _session = session;
        _session.Resolve = Resolve;
        _session.Occluders = () => _renderer?.Meshes ?? (IReadOnlyList<GpuMesh>)Array.Empty<GpuMesh>();
        _paintLayer = null;
        _session.Caching = IsMaskTool(_tool);
        App.ReleaseMemory();
        _renderer?.SetSkin(SkinFolder);
        _unsupported.Clear();
        _flatUnpainted = null;
        _flatShown = default;
        _changedSinceAutosave = false;
        _redraw = true;
        FillLayers();
        FillAdjust();
    }

    private void ChangeSkin(string skin)
    {
        if (skin == _skin) return;
        PaintUp();
        if (HasUnsavedWork && MessageBox.Show(L.T("Descartar a pintura que não foi salva?", "Discard the unsaved painting?"),
                "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _skin = skin;
        StartSession(new PaintSession());
        LoadUiFields();
        _folderName.Text = "pegasu_" + skin;
        DrawTopBar();
        TitleChanged?.Invoke(TabTitle);
    }

    private void LoadUiFields()
    {
        _ui.Clear();
        var file = SkinFolder == null ? "" : Path.Combine(SkinFolder, "ui_skin.json");
        foreach (var key in SkinFiles.UiFields)
        {
            var value = Car.Field(file, key);
            if (value == null && key == "priority" && File.Exists(file))
                value = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(file), "\"priority\"\\s*:\\s*(\\d+)").Groups[1].Value;
            _ui[key] = new TextBox { Text = value ?? "", Margin = new Thickness(0, 0, 0, 4) };
        }
        DrawSkinPanel();
    }

    private void DrawSkinPanel()
    {
        _skinBody.Children.Clear();
        if (_ui.Count == 0) return;
        var names = new[] { L.T("Nome da skin", "Skin name"), L.T("Piloto", "Driver"), L.T("País", "Country"),
            L.T("Equipe", "Team"), L.T("Número", "Number"), L.T("Prioridade", "Priority") };
        for (var i = 0; i < SkinFiles.UiFields.Length; i++)
        {
            _skinBody.Children.Add(Ui.Label(names[i]));
            _skinBody.Children.Add(Fresh(_ui[SkinFiles.UiFields[i]]));
        }
        _skinBody.Children.Add(Ui.Label(L.T("Pasta da nova skin", "New skin folder")));
        _skinBody.Children.Add(Fresh(_folderName));
        _skinBody.Children.Add(Ui.Label(L.T("Tamanho dos arquivos", "File size")));
        var formats = new WrapPanel();
        formats.Children.Add(Ui.Button(L.T("Compactada", "Compressed"), () => SetLossless(false), !Settings.Current.LosslessSkins,
            L.T("BC7: um quarto do tamanho, diferença quase invisível", "BC7: a quarter of the size, hardly any visible difference")));
        formats.Children.Add(Ui.Button(L.T("Sem perdas", "Lossless"), () => SetLossless(true), Settings.Current.LosslessSkins,
            L.T("32 bits: arquivos quatro vezes maiores", "32-bit: files four times larger")));
        _skinBody.Children.Add(formats);
        var save = Ui.Button(L.T("Salvar como skin", "Save as skin"), SaveSkin, true);
        save.Margin = new Thickness(0, 8, 0, 0);
        _skinBody.Children.Add(save);
    }

    private void SetLossless(bool on)
    {
        Settings.Current.LosslessSkins = on;
        Settings.Current.Save();
        DrawSkinPanel();
    }

    private Dictionary<string, string> UiValues() => _ui.ToDictionary(p => p.Key, p => p.Value.Text);

    private void SaveSkin()
    {
        if (_tool == Tool.Cut) FinishCut(); // the faint preview must not go into the skin
        PaintUp();
        ApplyLine();
        var name = _folderName.Text.Trim();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var (textures, bytes) = SkinFiles.Save(_folder, _skin, name, _session.Documents.Values, _session.Layers, UiValues(), Settings.Current.LosslessSkins);
            _session.Unsaved = false;
            _changedSinceAutosave = true;
            Autosave();
            if (!_car.Skins.Contains(name, StringComparer.OrdinalIgnoreCase)) _car.Skins.Add(name);
            Mouse.OverrideCursor = null;
            var list = string.Join("\n", textures.Take(12)) + (textures.Count > 12 ? "\n…" : "");
            Ui.Inform(L.T($"Skin salva na pasta “{name}”. Ela já aparece no jogo.\n\n{textures.Count} textura(s), {bytes / 1048576.0:0} MB:\n{list}",
                $"Skin saved to “{name}”. It now shows up in the game.\n\n{textures.Count} texture(s), {bytes / 1048576.0:0} MB:\n{list}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(ex.Message, L.T("Não foi possível salvar", "Could not save"));
        }
    }

    private void WriteProject(string path) =>
        ProjectFile.Save(path, _car.Id, _skin, _folderName.Text, UiValues(), _session);

    private void SaveProject()
    {
        PaintUp();
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PEGASU (*.pegasu)|*.pegasu", FileName = _folderName.Text };
        if (dialog.ShowDialog() != true) return;
        try
        {
            WriteProject(dialog.FileName);
            _session.Unsaved = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(ex.Message, "PEGASU Studio"); }
    }

    private void OpenProject()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PEGASU (*.pegasu)|*.pegasu" };
        if (dialog.ShowDialog() != true) return;
        if (HasUnsavedWork && MessageBox.Show(L.T("Descartar a pintura que não foi salva?", "Discard the unsaved painting?"),
                "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        LoadProject(dialog.FileName);
    }

    private bool LoadProject(string path)
    {
        if (_model == null) return false;
        PaintUp();
        try
        {
            var peek = ProjectFile.Peek(path);
            if (!peek.Car.Equals(_car.Id, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(L.T($"Este projeto foi feito para {peek.Car}.", $"This project was made for {peek.Car}."), "PEGASU Studio");
                return false;
            }
            if (peek.Skin != null && _car.Skins.Contains(peek.Skin, StringComparer.OrdinalIgnoreCase)) _skin = peek.Skin;
            var (meta, session) = ProjectFile.Load(path, CreateDocument);
            StartSession(session);
            // Objects are stored as objects: draw them into the textures again.
            foreach (var layer in session.Layers.Where(l => l.Objects.Count > 0)) session.Refresh(layer);
            LoadUiFields();
            _folderName.Text = meta.Folder;
            foreach (var (key, value) in meta.Ui)
                if (_ui.TryGetValue(key, out var box)) box.Text = value;
            DrawTopBar();
            TitleChanged?.Invoke(TabTitle);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or NullReferenceException)
        {
            MessageBox.Show(ex.Message, L.T("Não foi possível abrir o projeto", "Could not open the project"));
            return false;
        }
    }

    // Recovery copies, with the undo history, in temp/recovery/<car>. They stay after closing.
    private const int Versions = 8;
    private static readonly Dictionary<string, int> OpenCars = new(StringComparer.OrdinalIgnoreCase);
    private bool _registered;

    private string RecoveryFolder => Path.Combine(AppContext.BaseDirectory, "temp", "recovery", _car.Id);
    private string LockPath => Path.Combine(RecoveryFolder, "open.lock");

    private List<string> RecoveryFiles() => !Directory.Exists(RecoveryFolder) ? new List<string>()
        : Directory.GetFiles(RecoveryFolder, "*.pegasu").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList();

    private void Autosave()
    {
        if (!_changedSinceAutosave || _painting || _dragging || _model == null) return;
        try
        {
            Directory.CreateDirectory(RecoveryFolder);
            WriteProject(Path.Combine(RecoveryFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}.pegasu"));
            foreach (var old in RecoveryFiles().Skip(Versions)) File.Delete(old);
            _changedSinceAutosave = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
    }

    private IEnumerable<(string, bool, Action)> RecoveryItems() => RecoveryFiles().Select(file =>
    {
        var when = File.GetLastWriteTime(file);
        return (L.T($"Recuperar versão de {when:dd/MM HH:mm:ss}", $"Recover version of {when:dd/MM HH:mm:ss}"), false, (Action)(() => Recover(file)));
    });

    private void Recover(string file)
    {
        if (HasUnsavedWork && MessageBox.Show(L.T("Trocar o que está na tela por essa versão?", "Replace what is on screen with that version?"),
                "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _changedSinceAutosave = HasUnsavedWork;
        Autosave(); // what is on screen stays available as a version
        if (LoadProject(file)) _session.Unsaved = true;
    }

    // The lock file is removed on a normal close: finding one means the last session crashed.
    private void OfferRecovery()
    {
        var crashed = !OpenCars.ContainsKey(_car.Id) && File.Exists(LockPath);
        OpenCars[_car.Id] = OpenCars.GetValueOrDefault(_car.Id) + 1;
        _registered = true;
        try
        {
            Directory.CreateDirectory(RecoveryFolder);
            File.WriteAllText(LockPath, "open");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
        if (!crashed || Ui.Unattended || RecoveryFiles().FirstOrDefault() is not { } latest) return;
        var answer = MessageBox.Show(L.T("O programa não foi fechado direito da última vez. Recuperar o trabalho deste carro?",
            "The program did not close properly last time. Recover the work on this car?"), "PEGASU Studio", MessageBoxButton.YesNo);
        if (answer == MessageBoxResult.Yes && LoadProject(latest)) _session.Unsaved = true;
    }

    private void CloseRecovery()
    {
        Autosave();
        if (!_registered) return;
        _registered = false;
        if (--OpenCars[_car.Id] > 0) return;
        OpenCars.Remove(_car.Id);
        try { File.Delete(LockPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
    }
}
