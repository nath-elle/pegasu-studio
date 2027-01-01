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
        // A second click on the chosen layer, or a click on empty space, lets go of it.
        _layerList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var at = e.OriginalSource as DependencyObject;
            while (at != null && at is not ListBoxItem && at != _layerList && at is not System.Windows.Controls.Primitives.ScrollBar)
                at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
            if (at != _layerList && !(at is ListBoxItem { Tag: Layer layer } && layer == Chosen)) return;
            // The eye of a layer keeps its own click.
            if (e.OriginalSource is TextBlock { Cursor: not null }) return;
            e.Handled = at != _layerList;
            ChooseLayer(null);
        };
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
                    _selectedLayer = null;
                    _redraw = true;
                    ChooseLayer(only);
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
}
