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
}
