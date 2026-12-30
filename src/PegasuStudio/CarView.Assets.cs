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

/// <summary>The stamp panel: pictures, ready-made shapes and text.</summary>
public partial class CarView
{
    private readonly DockPanel _assetsBody = new();
    private readonly WrapPanel _assetGrid = new();
    private bool _textTab;
    private string? _folderShown;            // folder of the list being shown; null shows everything
    private string? _asset;                  // highlighted image of the inventory
    private static readonly SemaphoreSlim Thumbnails = new(2);
    private static readonly Tool[] ShapeTools = { Tool.Rectangle, Tool.Square, Tool.Triangle, Tool.Circle };

    private void DrawAssetsPanel()
    {
        _assetsBody.Children.Clear();
        var top = new StackPanel();
        var bar = new WrapPanel();
        void Add(string path, Action run, bool selected, string tip)
        {
            var button = Ui.Button(Ui.Shape(path, Ui.Brush("#EAF4FF"), 15), run, selected, tip);
            button.Padding = new Thickness(4);
            button.Margin = new Thickness(0, 0, 2, 3);
            bar.Children.Add(button);
        }
        async void Show(bool text)
        {
            _textTab = text;
            DrawAssetsPanel();
            if (text) await HoldWords();
        }
        Add("M3,4 L21,4 L21,20 L3,20 Z M5,17 L10,11 L14,15 L16,13 L19,17", () => Show(false), !_textTab, L.T("Estampas", "Stamps"));
        Add("M4,7 L4,4 L20,4 L20,7 M12,4 L12,20 M9,20 L15,20", () => Show(true), _textTab, L.T("Escrever texto", "Write text"));
        if (!_textTab)
        {
            Add("M3,6 L15,6 L15,20 L3,20 Z M5,17 L8,13 L10,15 L11,14 L13,17 M19,2 L19,12 M14,7 L24,7", PickImages, false,
                L.T("Importar imagens", "Import images"));
            Add("M2,5 L9,5 L11,8 L22,8 L22,19 L2,19 Z M12,10 L12,17 M8.5,13.5 L15.5,13.5", PickFolder, false,
                L.T("Importar uma pasta (fica guardada)", "Import a folder (it is kept)"));
            Add("M2,19 L5,9 L22,9 L19,19 L2,19 L2,5 L9,5 L11,7 L19,7 L19,9", OpenShownFolder, false,
                L.T("Abrir no Windows a pasta que está na lista", "Open the listed folder in Windows"));
            Add("M12,15 L12,3 M7,8 L12,3 L17,8 M4,14 L4,21 L20,21 L20,14", ExportAsset, false,
                L.T("Exportar: salva uma cópia da imagem escolhida", "Export a copy of the chosen image"));
            Add("M4,6 L20,6 M9,6 L9,3 L15,3 L15,6 M6,6 L7,21 L17,21 L18,6 M10,10 L10,17 M14,10 L14,17", RemoveAsset, false,
                L.T("Remover a imagem escolhida", "Remove the chosen image"));
        }
        top.Children.Add(bar);
        if (!_textTab)
        {
            var folders = Folders();
            if (_folderShown != null && !folders.Contains(_folderShown)) _folderShown = null;
            var menu = Ui.Menu(FolderName(_folderShown) + "  ▾", () => folders.Prepend(null!).Select(f =>
                (FolderName(f), f == _folderShown, (Action)(() => { _folderShown = f; DrawAssetsPanel(); }))));
            menu.Margin = new Thickness(0, 0, 0, 4);
            menu.HorizontalAlignment = HorizontalAlignment.Stretch;
            top.Children.Add(menu);
        }
        DockPanel.SetDock(top, Dock.Top);
        _assetsBody.Children.Add(top);

        Detach(_assetGrid);
        Detach(_textBody);
        _assetsBody.Children.Add(new ScrollViewer
        {
            Content = _textTab ? _textBody : _assetGrid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        });
        if (_textTab) DrawText();
        else FillImages();
    }

    private static string FolderName(string? folder) => folder == null ? L.T("Todas as pastas", "All folders")
        : folder == "~" ? L.T("Minhas imagens", "My images")
        : folder.StartsWith("~/", StringComparison.Ordinal) ? L.T("Minhas imagens/", "My images/") + folder[2..] : folder;

    private void OpenShownFolder()
    {
        var path = _folderShown == null ? AssetLibrary.Folder
            : _folderShown == "~" ? AssetLibrary.Temporary : AssetLibrary.PathOf(_folderShown);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { MessageBox.Show(e.Message, "PEGASU Studio"); }
    }

    private static string FolderOf(string id) => id.Contains('/') ? id[..id.LastIndexOf('/')] : "";

    // Every folder with images and the folders above them; the three standard ones even when empty.
    private static List<string> Folders()
    {
        var first = new List<string> { "~", AssetLibrary.Shapes, AssetLibrary.Standard };
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in AssetLibrary.List())
            for (var folder = FolderOf(id); folder.Length > 0; folder = FolderOf(folder)) all.Add(folder);
        all.ExceptWith(first);
        return first.Concat(all.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)).ToList();
    }

    private static bool Within(string id, string? folder) => folder == null
        || FolderOf(id).Equals(folder, StringComparison.OrdinalIgnoreCase)
        || FolderOf(id).StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private void AddShapes()
    {
        foreach (var tool in ShapeTools)
        {
            var tile = new StackPanel { Width = 64 };
            tile.Children.Add(new Border { Child = Ui.Shape(Ui.Icon(tool), Ui.Brush("#EAF4FF"), 34), Height = 54 });
            var label = Ui.Label(ToolName(tool), "#D5E6F7");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.FontSize = 10;
            tile.Children.Add(label);
            var button = Ui.Button(tile, () => { if (_tool == tool) Disarm(); else SetTool(tool); }, tool == _tool);
            button.Padding = new Thickness(2);
            button.Margin = new Thickness(0, 0, 3, 3);
            button.Tag = tool;
            _assetGrid.Children.Add(button);
        }
    }

    private void FillImages()
    {
        _assetGrid.Children.Clear();
        if (_folderShown == null || _folderShown == AssetLibrary.Shapes) AddShapes();
        var ids = AssetLibrary.List().Where(i => Within(i, _folderShown)).ToList();
        if (ids.Count == 0 && _folderShown != AssetLibrary.Shapes)
        {
            var hint = Ui.Label(L.T("Nada aqui ainda. Importe ou arraste imagens.", "Nothing here yet. Import or drag images."));
            hint.TextWrapping = TextWrapping.Wrap;
            _assetGrid.Children.Add(hint);
            return;
        }
        foreach (var id in ids)
        {
            var picture = new Image { Width = 62, Height = 50, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            var name = Ui.Label(Path.GetFileNameWithoutExtension(id), "#D5E6F7");
            name.Width = 64;
            name.FontSize = 10;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var tile = new StackPanel();
            tile.Children.Add(new Border { Child = picture, Background = Ui.Brush("#0E131B"), CornerRadius = new CornerRadius(5), Padding = new Thickness(2) });
            tile.Children.Add(name);
            var button = Ui.Button(tile, () => UseAsset(id), id == _asset && _tool == Tool.Image,
                AssetLibrary.IsImported(id) ? id[2..] : id);
            button.Padding = new Thickness(2);
            button.Margin = new Thickness(0, 0, 3, 3);
            button.Tag = id;
            _assetGrid.Children.Add(button);
            LoadThumbnail(picture, id);
        }
    }

    // Only the highlight changes: the thumbnails stay loaded.
    private void MarkAssets()
    {
        foreach (var button in _assetGrid.Children.OfType<Button>())
        {
            var on = button.Tag is Tool shape ? shape == _tool : _tool == Tool.Image && button.Tag as string == _asset;
            button.Background = Ui.Brush(on ? Ui.Accent : Ui.Idle);
        }
    }

    // Puts the chosen stamp down: nothing is placed by the next click.
    private void Disarm()
    {
        _asset = null;
        SetTool(Tool.Transform);
        Deselect();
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
        if (id == _asset && _tool == Tool.Image)
        {
            Disarm(); // a second click lets go of it
            return;
        }
        var picture = AssetLibrary.Get(id);
        if (picture == null)
        {
            Ui.Inform(L.T("Não consegui ler esta imagem.", "This image could not be read."));
            return;
        }
        _picture = picture;
        _asset = id;
        _look = default;
        if (_size < 0.2) _size = 0.35; // brush sizes are too small for a sticker
        SetTool(Tool.Image);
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
            // Loose images join the folder on screen; otherwise they are temporary, in "My images".
            var into = _folderShown != null && !_folderShown.StartsWith('~') ? _folderShown : null;
            var folders = paths.Where(Directory.Exists).ToList();
            var files = paths.Except(folders).ToList();
            var (added, ignored) = await Task.Run(() =>
            {
                var kept = AssetLibrary.Import(folders, false);
                var loose = AssetLibrary.Import(files, into == null, into ?? "");
                return (kept.Added + loose.Added, kept.Ignored + loose.Ignored);
            });
            Mouse.OverrideCursor = null;
            _textTab = false;
            _folderShown = folders.Count > 0 ? null : into ?? "~";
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
        if (!Ui.Unattended && MessageBox.Show(L.T($"Apagar {_asset}? Se for da pasta decals, o arquivo é excluído.", $"Delete {_asset}? A file in the decals folder is erased."),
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
