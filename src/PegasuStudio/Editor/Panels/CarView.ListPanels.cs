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
        buttons.Children.Add(Ui.Button("＋", () =>
        {
            var layer = new Layer { Name = L.T("Camada ", "Layer ") + (_session.Layers.Count + 1) };
            Change(s => s.AddLayer(layer, L.T("Nova camada", "New layer")));
            ChooseLayer(layer);
        }, false, L.T("Nova camada", "New layer")));
        var up = Ui.Button("▲", () => Change(s => s.MoveActive(1, L.T("Subir camada", "Layer up"))), false, L.T("Subir", "Up"));
        var down = Ui.Button("▼", () => Change(s => s.MoveActive(-1, L.T("Descer camada", "Layer down"))), false, L.T("Descer", "Down"));
        buttons.Children.Add(up);
        buttons.Children.Add(down);
        buttons.Children.Add(Ui.Button(L.T("Preencher", "Fill"), Fill, false, L.T("Cobre a textura com a cor atual", "Covers the texture with the current colour")));
        var delete = Ui.Button("✕", () => Change(s => s.RemoveActive(L.T("Apagar camada", "Delete layer"))), false, L.T("Apagar camada", "Delete layer"));
        buttons.Children.Add(delete);
        _needsLayer.Clear();
        _needsLayer.AddRange(new UIElement[] { up, down, delete, _layerName, _layerOpacity });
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
            if (layer == Chosen) _layerList.SelectedItem = header;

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
        _layerName.Text = Chosen?.Name ?? "";
        _layerOpacity.Value = Chosen?.Opacity ?? 1;
        foreach (var control in _needsLayer) control.IsEnabled = Chosen != null;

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
            var map = new TileMap(doc.Width, doc.Height);
            for (var tile = 0; tile < doc.Columns * doc.Rows; tile++)
            {
                var r = doc.TileRect(tile);
                var data = map.Ensure(tile);
                for (var y = 0; y < r.Height; y++)
                for (var x = 0; x < r.Width; x++)
                {
                    var i = (y * PaintDocument.Tile + x) * 4;
                    data[i] = _color.B; data[i + 1] = _color.G; data[i + 2] = _color.R; data[i + 3] = 255;
                }
            }
            layer.Data[name] = map;
            doc.Changed = true;
        }
        if (layer.Data.Count > 0) Change(s => s.AddLayer(layer, L.T("Preencher", "Fill")));
    }
}
