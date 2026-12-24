using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PegasuStudio;

public static class Car
{
    public static string? MainModel(string folder) => new DirectoryInfo(folder).GetFiles("*.kn5")
        .Where(f => f.Extension.Equals(".kn5", StringComparison.OrdinalIgnoreCase) && f.Name != "collider.kn5")
        .OrderByDescending(f => f.Length).FirstOrDefault()?.FullName;

    public static List<string> Skins(string folder)
    {
        var skins = Path.Combine(folder, "skins");
        return Directory.Exists(skins)
            ? Directory.GetDirectories(skins).Select(d => Path.GetFileName(d)!).OrderBy(n => n).ToList()
            : new List<string>();
    }

    // Many ui_car.json files are not strictly valid JSON, so read single fields.
    public static string? Field(string file, string key)
    {
        if (!File.Exists(file)) return null;
        var m = Regex.Match(File.ReadAllText(file), "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>content\cars of the Steam install, searching every Steam library.</summary>
    public static string? FindCarsFolder()
    {
        var steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (steam == null) return null;
        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libraries.AddRange(Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s*\"([^\"]+)\"")
                .Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        return libraries.Select(l => Path.GetFullPath(Path.Combine(l, "steamapps", "common", "assettocorsa", "content", "cars")))
            .FirstOrDefault(Directory.Exists);
    }
}

public sealed class CarInfo
{
    public string Folder { get; init; } = "";
    public string Id => Path.GetFileName(Folder);
    public string Name { get; init; } = "";
    public string Brand { get; init; } = "";
    public List<string> Skins { get; init; } = new();
    public bool PackedData { get; init; }
    public bool Favorite => Settings.Current.Favorites.Contains(Id);
    public string Title => (Favorite ? "★ " : "") + Name;
    public string Subtitle => $"{Skins.Count} skins" +
        (PackedData ? L.T(" · 🔒 dados empacotados", " · 🔒 packed data") : "");

    public static List<CarInfo> Scan(string carsFolder, IProgress<(int Done, int Total)>? progress = null)
    {
        var cars = new List<CarInfo>();
        var folders = Directory.GetDirectories(carsFolder);
        var done = 0;
        foreach (var folder in folders)
        {
            if (++done % 10 == 0) progress?.Report((done, folders.Length));
            try
            {
                if (Car.MainModel(folder) == null) continue;
                var ui = Path.Combine(folder, "ui", "ui_car.json");
                cars.Add(new CarInfo
                {
                    Folder = folder,
                    Name = Car.Field(ui, "name") ?? Path.GetFileName(folder),
                    Brand = Car.Field(ui, "brand") ?? "?",
                    Skins = Car.Skins(folder),
                    PackedData = File.Exists(Path.Combine(folder, "data.acd"))
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return cars.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
