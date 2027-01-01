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
    // ---------- skins and saving ----------

    private void StartSession(PaintSession session)
    {
        if (_tool == Tool.Cut) SetTool(Tool.Brush);
        _draft = null;
        _settle.Stop();
        _selectedLayer = null;
        _chosenLayer = null;
        _lineDraft = _editingLine = false;
        _session = session;
        _session.Resolve = Resolve;
        _session.Occluders = () => _renderer?.Meshes ?? (IReadOnlyList<GpuMesh>)Array.Empty<GpuMesh>();
        _paintLayer = null;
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
            App.ReleaseMemory(); // what was only needed while reading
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
}
