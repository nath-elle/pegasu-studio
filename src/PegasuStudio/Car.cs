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
