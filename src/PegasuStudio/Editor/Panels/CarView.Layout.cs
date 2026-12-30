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

public partial class CarView
{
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
}
