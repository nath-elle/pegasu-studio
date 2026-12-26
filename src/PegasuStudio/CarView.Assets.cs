using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>The inventory panel: imported images and ready-made shapes.</summary>
public partial class CarView
{
    private readonly DockPanel _assetsBody = new();
    private readonly WrapPanel _assetGrid = new();
    private bool _shapesTab;
    private string? _asset;                  // highlighted image of the inventory
    private static readonly SemaphoreSlim Thumbnails = new(2);

    private void DrawAssetsPanel()
    {
        _assetsBody.Children.Clear();
        var top = new StackPanel();
        var tabs = new WrapPanel();
        tabs.Children.Add(Ui.Button(L.T("Imagens", "Images"), () => { _shapesTab = false; DrawAssetsPanel(); }, !_shapesTab));
        tabs.Children.Add(Ui.Button(L.T("Formas", "Shapes"), () => { _shapesTab = true; DrawAssetsPanel(); }, _shapesTab));
        top.Children.Add(tabs);
        if (!_shapesTab)
        {
            var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
            actions.Children.Add(Ui.Button(L.T("Importar imagens", "Import images"), PickImages));
            actions.Children.Add(Ui.Button(L.T("Importar pasta", "Import folder"), PickFolder));
            actions.Children.Add(Ui.Button(L.T("Exportar", "Export"), ExportAsset, false, L.T("Salva uma cópia da imagem escolhida", "Saves a copy of the chosen image")));
            actions.Children.Add(Ui.Button(L.T("Remover", "Remove"), RemoveAsset, false, L.T("Tira do inventário (o original não é apagado)", "Takes it out of the inventory (your original stays)")));
            top.Children.Add(actions);
        }
        DockPanel.SetDock(top, Dock.Top);
        _assetsBody.Children.Add(top);

        Detach(_assetGrid);
        var scroll = new ScrollViewer
        {
            Content = _assetGrid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        _assetsBody.Children.Add(scroll);
        if (_shapesTab) FillShapes();
        else FillImages();
    }

    private void FillShapes()
    {
        _assetGrid.Children.Clear();
        foreach (var tool in new[] { Tool.Rectangle, Tool.Square, Tool.Triangle, Tool.Circle })
        {
            var tile = new StackPanel { Width = 64 };
            tile.Children.Add(Ui.Shape(Ui.Icon(tool), Ui.Brush("#EAF4FF"), 34));
            var label = Ui.Label(ToolName(tool));
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.FontSize = 10;
            tile.Children.Add(label);
            _assetGrid.Children.Add(Ui.Button(tile, () => SetTool(tool), tool == _tool));
        }
    }

    private void FillImages()
    {
        _assetGrid.Children.Clear();
        var ids = AssetLibrary.List();
        if (ids.Count == 0)
        {
            var hint = Ui.Label(L.T("O inventário está vazio.\nImporte imagens ou uma pasta, ou arraste arquivos até aqui.",
                "The inventory is empty.\nImport images or a folder, or drag files here."));
            hint.TextWrapping = TextWrapping.Wrap;
            _assetGrid.Children.Add(hint);
            return;
        }
        foreach (var id in ids)
        {
            var picture = new Image { Width = 72, Height = 60, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            var name = Ui.Label(Path.GetFileNameWithoutExtension(id), "#D5E6F7");
            name.Width = 74;
            name.FontSize = 10;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var tile = new StackPanel();
            tile.Children.Add(new Border { Child = picture, Background = Ui.Brush("#0E131B"), CornerRadius = new CornerRadius(5), Padding = new Thickness(2) });
            tile.Children.Add(name);
            var button = Ui.Button(tile, () => UseAsset(id), id == _asset, id);
            button.Padding = new Thickness(3);
            button.Tag = id;
            _assetGrid.Children.Add(button);
            LoadThumbnail(picture, id);
        }
    }

    // In the background, so a large folder does not freeze the editor.
    private static async void LoadThumbnail(Image target, string id)
    {
        await Thumbnails.WaitAsync();
        try { target.Source = await Task.Run(() => AssetLibrary.Thumbnail(id, 72)); }
        catch (Exception e) { App.Log(e); }
        finally { Thumbnails.Release(); }
    }

    private void UseAsset(string id)
    {
        var picture = AssetLibrary.Get(id);
        if (picture == null)
        {
            Ui.Inform(L.T("Não consegui ler esta imagem.", "This image could not be read."));
            return;
        }
        _picture = picture;
        _asset = id;
        if (_size < 0.2) _size = 0.35; // brush sizes are too small for a sticker
        SetTool(Tool.Image);
        // Only the highlight changes: the thumbnails stay loaded.
        foreach (var button in _assetGrid.Children.OfType<Button>())
            button.Background = Ui.Brush(button.Tag as string == id ? Ui.Accent : Ui.Idle);
    }

    private void PickImages()
    {
        var all = string.Join(";", ImageFiles.Extensions.Select(e => "*" + e));
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = L.T("Imagens", "Images") + $"|{all}|" + L.T("Todos os arquivos", "All files") + "|*.*"
        };
        if (dialog.ShowDialog() == true) ImportAssets(dialog.FileNames);
    }

    private void PickFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Pasta com imagens", "Folder with images") };
        if (dialog.ShowDialog() == true) ImportAssets(new[] { dialog.FolderName });
    }

    private async void ImportAssets(IReadOnlyList<string> paths)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var (added, ignored) = await Task.Run(() => AssetLibrary.Import(paths));
            Mouse.OverrideCursor = null;
            _shapesTab = false;
            DrawAssetsPanel();
            if (ignored > 0 || added == 0)
                Ui.Inform(L.T($"{added} imagem(ns) importada(s). {ignored} arquivo(s) ignorado(s) por não serem imagens aceitas.",
                    $"{added} image(s) imported. {ignored} file(s) skipped because they are not supported images."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(e.Message, "PEGASU Studio");
        }
    }

    private void ExportAsset()
    {
        if (_asset == null) { Ui.Inform(L.T("Escolha uma imagem primeiro.", "Choose an image first.")); return; }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Path.GetFileName(_asset),
            Filter = "*" + Path.GetExtension(_asset) + "|*" + Path.GetExtension(_asset)
        };
        if (dialog.ShowDialog() != true) return;
        try { File.Copy(AssetLibrary.PathOf(_asset), dialog.FileName, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(e.Message, "PEGASU Studio"); }
    }

    private void RemoveAsset()
    {
        if (_asset == null) { Ui.Inform(L.T("Escolha uma imagem primeiro.", "Choose an image first.")); return; }
        if (!Ui.Unattended && MessageBox.Show(L.T($"Tirar {_asset} do inventário?", $"Remove {_asset} from the inventory?"),
                "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { AssetLibrary.Remove(_asset); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(e.Message, "PEGASU Studio"); }
        _asset = null;
        DrawAssetsPanel();
    }

    private void SetupDrop()
    {
        _assetsBody.AllowDrop = true;
        _assetsBody.Background = Brushes.Transparent;
        _assetsBody.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        _assetsBody.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) ImportAssets(files);
            e.Handled = true;
        };
    }
}
