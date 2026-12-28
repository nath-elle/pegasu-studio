using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PegasuStudio;

/// <summary>Saved next to the exe, so the app stays portable.</summary>
/// <summary>Place of a floating panel. Negative X counts from the right edge.</summary>
public sealed class PanelState
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Open { get; set; } = true;
}

public sealed class Settings
{
    public string? CarsFolder { get; set; }
    public string Language { get; set; } = "pt";
    public HashSet<string> Favorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "pegasu-settings.json");
    public Dictionary<string, PanelState> Panels { get; set; } = new();
    public bool LosslessSkins { get; set; } // 32-bit skins: four times larger
    public int TextureSize { get; set; } = 4096; // longest side of a painted texture, at least
    public bool FrontOnly { get; set; } = true; // paint does not go through to covered surfaces
    public bool Snap { get; set; } = true; // guides that align objects while they are moved
    public bool ShowBeyond { get; set; } // stamps show whole on screen, past the bodywork

    public static Settings Current { get; } = Load();

    private static Settings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            s.Favorites = new HashSet<string>(s.Favorites, StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Settings(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public static class L
{
    public static string T(string pt, string en) => Settings.Current.Language == "en" ? en : pt;
}
