using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

public partial class HomeView : UserControl
{
    private List<CarInfo> _cars = new();
    private bool _refreshing;

    public event Action<CarInfo, string?>? OpenRequested;
    public event Action<CarInfo, string?>? TemplateRequested;
    public event Action? FolderChangeRequested;

    public HomeView()
    {
        InitializeComponent();
        ApplyLanguage();
        _ = Reload();
        Loaded += (_, _) => ShowCar(); // skins saved meanwhile show up
    }

    public void ApplyLanguage()
    {
        FolderButton.Content = L.T("Mudar pasta", "Change folder");
        PublishButton.Content = L.T("Publicar skins · WIP", "Publish skins · WIP");
        WheelsButton.Content = L.T("Rodas · WIP", "Wheels · WIP");
        OpenButton.Content = L.T("Abrir em nova aba", "Open in new tab");
        TemplateButton.Content = L.T("Gerar template de skin", "Generate skin template");
        SearchHint.Text = L.T("Buscar carro ou marca…", "Search car or brand…");
        FillFilters();
        Refresh();
    }

    public async Task Reload()
    {
        var folder = Settings.Current.CarsFolder;
        _cars = new();
        Refresh();
        Notice.Text = L.T("Procurando carros…", "Searching for cars…");
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (Notice.Text.Length > 0)
                Notice.Text = L.T($"Procurando carros… {p.Done} de {p.Total}", $"Searching for cars… {p.Done} of {p.Total}");
        });
        string? error = null;
        try
        {
            if (folder != null && Directory.Exists(folder))
                _cars = await Task.Run(() => CarInfo.Scan(folder, progress));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
        Notice.Text = "";
        FillFilters();
        Refresh();
        if (_cars.Count == 0)
            Notice.Text = L.T("Não consegui encontrar carros. Use o botão “Mudar pasta”.",
                "No cars found. Use the “Change folder” button.") + (error == null ? "" : "\n" + error);
    }

    private void FillFilters()
    {
        var index = Math.Max(Filters.SelectedIndex, 0);
        var items = new List<string> { L.T("Todos", "All"), L.T("★ Favoritos", "★ Favorites"),
            L.T("🔒 Dados empacotados", "🔒 Packed data"), L.T("Dados abertos", "Open data") };
        items.AddRange(_cars.Select(c => c.Brand).Distinct().OrderBy(b => b));
        _refreshing = true;
        Filters.ItemsSource = items;
        Filters.SelectedIndex = Math.Min(index, items.Count - 1);
        _refreshing = false;
    }

    private void Refresh()
    {
        var selected = Cars.SelectedItem as CarInfo;
        var text = Search.Text.Trim();
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        IEnumerable<CarInfo> list = _cars;
        list = Filters.SelectedIndex switch
        {
            1 => list.Where(c => c.Favorite),
            2 => list.Where(c => c.PackedData),
            3 => list.Where(c => !c.PackedData),
            > 3 => list.Where(c => c.Brand == (string)Filters.SelectedItem),
            _ => list
        };
        if (text.Length > 0)
            list = list.Where(c => $"{c.Name} {c.Brand} {c.Id}".Contains(text, StringComparison.CurrentCultureIgnoreCase));
        var result = list.ToList();
        Cars.ItemsSource = result;
        Cars.SelectedItem = selected != null && result.Contains(selected) ? selected : result.FirstOrDefault();
        Status.Text = L.T($"{result.Count} de {_cars.Count} carros", $"{result.Count} of {_cars.Count} cars");
        ShowCar();
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !_refreshing) Refresh();
    }

    private void CarSelected(object sender, SelectionChangedEventArgs e) => ShowCar();

    private void ShowCar()
    {
        var car = Cars.SelectedItem as CarInfo;
        CarTitle.Text = car?.Name ?? L.T("Nenhum carro", "No car");
        FavoriteButton.Content = car?.Favorite == true
            ? L.T("★ Remover dos favoritos", "★ Remove from favorites")
            : L.T("☆ Favoritar", "☆ Add to favorites");
        FavoriteButton.IsEnabled = OpenButton.IsEnabled = TemplateButton.IsEnabled = car != null;
        // A copy: the editor adds to car.Skins when it saves, and a list must not change under the screen.
        var chosen = SkinList.SelectedItem as string;
        var skins = car?.Skins.ToList();
        SkinList.ItemsSource = skins;
        SkinList.SelectedIndex = chosen != null && skins?.Contains(chosen) == true ? skins.IndexOf(chosen) : skins?.Count > 0 ? 0 : -1;
        if (car == null) Preview.Source = null;
    }

    private void SkinSelected(object sender, SelectionChangedEventArgs e)
    {
        Preview.Source = null;
        if (Cars.SelectedItem is not CarInfo car || SkinList.SelectedItem is not string skin) return;
        var file = Path.Combine(car.Folder, "skins", skin, "preview.jpg");
        if (!File.Exists(file)) return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // do not keep the file locked
            image.DecodePixelWidth = 560;
            image.UriSource = new Uri(file);
            image.EndInit();
            Preview.Source = image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or FileFormatException) { }
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (Cars.SelectedItem is not CarInfo car) return;
        if (!Settings.Current.Favorites.Remove(car.Id)) Settings.Current.Favorites.Add(car.Id);
        Settings.Current.Save();
        Refresh();
        Cars.Items.Refresh();
    }

    private void OpenClicked(object sender, RoutedEventArgs e)
    {
        if (Cars.SelectedItem is CarInfo car) OpenRequested?.Invoke(car, SkinList.SelectedItem as string);
    }

    private void TemplateClicked(object sender, RoutedEventArgs e)
    {
        if (Cars.SelectedItem is CarInfo car) TemplateRequested?.Invoke(car, SkinList.SelectedItem as string);
    }

    private void ChangeFolder(object sender, RoutedEventArgs e) => FolderChangeRequested?.Invoke();

    private void ShowPublish(object sender, RoutedEventArgs e) => MessageBox.Show(
        L.T("Em construção: publicar e baixar skins direto na pasta do jogo.",
            "Work in progress: publish and download skins straight into the game folder."), "WIP");

    private void ShowWheels(object sender, RoutedEventArgs e) => MessageBox.Show(
        L.T("Em construção: trocar rodas e ajustar tala, largura e profundidade.",
            "Work in progress: swap wheels and adjust rim width, width and depth."), "WIP");
}
