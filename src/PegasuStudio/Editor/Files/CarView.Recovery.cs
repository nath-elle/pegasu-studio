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
