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

public partial class CarView
{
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
