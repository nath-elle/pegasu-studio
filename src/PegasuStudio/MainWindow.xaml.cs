using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace PegasuStudio;

public partial class MainWindow : Window
{
    private readonly List<UserControl> _tabs = new();
    private UserControl? _active;

    public MainWindow()
    {
        InitializeComponent();
        Title = "PEGASU Studio " + typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        SourceInitialized += (_, _) => DarkTitleBar();
        LanguageButton.Content = Settings.Current.Language.ToUpperInvariant();
        KeyDown += Shortcuts;
        PreviewKeyDown += IgnoreAlt;
        PreviewKeyUp += IgnoreAlt;
        ContentRendered += (_, _) => FirstRun();
        if (Settings.Current.CarsFolder == null || !Directory.Exists(Settings.Current.CarsFolder))
        {
            Settings.Current.CarsFolder = Car.FindCarsFolder();
            Settings.Current.Save();
        }
        NewHome();
    }

    private bool _asked;

    private void FirstRun()
    {
        if (_asked) return;
        _asked = true;
        if (Settings.Current.CarsFolder == null) AskFolder();
    }

    private async void AskFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = L.T("Escolha a pasta do Assetto Corsa", "Choose the Assetto Corsa folder")
        };
        if (dialog.ShowDialog() != true) return;
        var chosen = dialog.FolderName;
        foreach (var candidate in new[] { Path.Combine(chosen, "content", "cars"), Path.Combine(chosen, "cars"), chosen })
        {
            if (!Directory.Exists(candidate) || !Path.GetFileName(candidate).Equals("cars", StringComparison.OrdinalIgnoreCase)) continue;
            Settings.Current.CarsFolder = candidate;
            Settings.Current.Save();
            foreach (var tab in _tabs)
                if (tab is HomeView home) await home.Reload();
            return;
        }
        MessageBox.Show(this, L.T("Essa pasta não parece ser do Assetto Corsa.", "That does not look like the Assetto Corsa folder."));
    }

    private void NewHome()
    {
        var home = new HomeView();
        home.OpenRequested += (car, skin) => OpenCar(car, skin, false);
        home.TemplateRequested += (car, skin) => OpenCar(car, skin, true);
        home.FolderChangeRequested += AskFolder;
        Add(home);
    }

    private void OpenCar(CarInfo car, string? skin, bool template)
    {
        var view = new CarView(car, skin) { StartWithTemplate = template };
        view.TitleChanged += _ => DrawTabs();
        Add(view);
    }

    private void Add(UserControl tab)
    {
        _tabs.Add(tab);
        Select(tab);
    }

    private void Select(UserControl tab)
    {
        _active = tab;
        Body.Content = tab;
        DrawTabs();
    }

    private bool MayDiscard() => MessageBox.Show(this,
        L.T("Há pintura não salva. Fechar mesmo assim?\n\nUma cópia fica em Arquivo → Recuperar versão.", "There is unsaved painting. Close anyway?\n\nA copy stays under File → Recover version."),
        "PEGASU Studio", MessageBoxButton.YesNo) == MessageBoxResult.Yes;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_tabs.Exists(t => t is CarView { HasUnsavedWork: true }) && !MayDiscard()) e.Cancel = true;
        else foreach (var tab in _tabs) (tab as CarView)?.Shutdown();
        base.OnClosing(e);
    }

    private void Close(UserControl tab)
    {
        if (tab is CarView view)
        {
            if (view.HasUnsavedWork && !MayDiscard()) return;
            view.Shutdown();
        }
        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (_tabs.Count == 0) NewHome();
        else if (_active == tab) Select(_tabs[Math.Min(index, _tabs.Count - 1)]);
        else DrawTabs();
    }

    private void DrawTabs()
    {
        TabStrip.Children.Clear();
        foreach (var tab in _tabs)
        {
            var target = tab;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = tab is CarView car ? car.TabTitle : "Home",
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var close = new TextBlock { Text = "  ✕", Opacity = 0.6, Cursor = Cursors.Hand };
            close.MouseLeftButtonDown += (_, e) => { e.Handled = true; Close(target); };
            close.MouseLeftButtonUp += (_, e) => e.Handled = true;
            row.Children.Add(close);

            var button = new Button { Content = row, Margin = new Thickness(0, 0, 4, 0) };
            button.Background = new SolidColorBrush(tab == _active ? Color.FromRgb(0x2F, 0x6F, 0xAE) : Color.FromRgb(0x1A, 0x21, 0x2C));
            button.Click += (_, _) => Select(target);
            TabStrip.Children.Add(button);
        }
        var plus = new Button { Content = "+" };
        plus.Click += (_, _) => NewHome();
        TabStrip.Children.Add(plus);
    }

    private static void IgnoreAlt(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt) e.Handled = true;
    }

    private void Shortcuts(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.T) NewHome();
        else if (e.Key == Key.W && _active != null) Close(_active);
        else return;
        e.Handled = true;
    }

    private void ToggleLanguage(object sender, RoutedEventArgs e)
    {
        Settings.Current.Language = Settings.Current.Language == "pt" ? "en" : "pt";
        Settings.Current.Save();
        LanguageButton.Content = Settings.Current.Language.ToUpperInvariant();
        foreach (var tab in _tabs)
        {
            if (tab is HomeView home) home.ApplyLanguage();
            if (tab is CarView car) car.ApplyLanguage();
        }
    }

    private void ShowSettings(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, L.T("Ainda não há opções aqui.", "No options here yet."), L.T("Configurações", "Settings"));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void DarkTitleBar()
    {
        var on = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
    }
}
