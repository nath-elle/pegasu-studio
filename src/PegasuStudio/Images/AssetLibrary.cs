using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>
/// Stamps come from the "decals" folder next to the program, which stays (the stamps that come with
/// PEGASU are in decals/Padrão), and from temp/workspace, emptied when the program closes.
/// Ids of temporary ones start with "~/".
/// </summary>
public static class AssetLibrary
{
    private static readonly Dictionary<string, Picture> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private const string Imported = "~/";
    public const string Standard = "Estampas padrão", Shapes = "Formas", Kept = "Guardadas";

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "decals");
    public static string Temporary => Path.Combine(AppContext.BaseDirectory, "temp", "workspace");

    public static bool IsImported(string id) => id.StartsWith(Imported, StringComparison.Ordinal);

    /// <summary>Creates the standard folders, keeps what older versions had and empties the workspace.</summary>
    public static void Start()
    {
        try
        {
            var old = Path.Combine(AppContext.BaseDirectory, "library");
            if (Directory.Exists(old) && !Directory.Exists(Folder)) Directory.Move(old, Folder);
            foreach (var name in new[] { "decals", "brushes", "fonts" }) Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, name));
            Upgrade();
            Directory.CreateDirectory(Path.Combine(Folder, Standard));
            Directory.CreateDirectory(Path.Combine(Folder, Shapes));
            Unpack();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
        ForgetImports();
    }

    // 0.6.1 came with trial stamps the owner did not choose. Only files still identical to those are erased.
    private static readonly HashSet<string> Trial = new()
    {
        "43977386888BBE9CD8C9C5140E7124A4E071DAAD8ABA8B050FCD2C62FB535033", "31446C1CDD620BD847367A7D2F71371D0ACE13AC5D89FAA7B9DDD6A8656B4A65",
        "411A69E335EA3097B4DFD2279A1E559EA0BAA4157BED805BA76036630FA0E613", "0D2AF8EDEEEC107127507CB00F5773668E4C5ABAD562919016FCDDBDDA40076F",
        "24A042C1FA38302B1F110A131AE9BA7A3A545D692F3C3C9104512E714046B2A5", "925B9EF5C77B5814AE8A68C3D7EE957337E057545CE690721F4A3FDD6CE65875",
        "FB6B3664CFE64E5F8521B4B3AF741AD56FAB76ABF672BD8AA2346842B6C5DD8C", "937635B5402A7053F764321BA15F8D3D15776B4F2E4F8328D4D0E897FEEA3B15",
        "F8B7D7B116FE102FC4F567B898B5495E01F69CDDA83CBD82F0201373AD61744D", "9E9DDB230C742B1E802E899AF8304F99643BC0408F2D1748933E36E53EDAF0AC",
        "357D2DDC9C079BF6A7A96024287D85AF7329BF9940C827CBFAB6C6C5946DCD92", "8BAA511B8F4DC6F6581AA240FBBCF7CA0F4AD77FACD0F1A1702CC2B42176BB35",
        "DC2BF2B445011D5CC52FB3C93822504BC469595379126E664C66BC8BD88DEE4A", "D1A9894E424AE7A761932CFE10C195643C17389B4BF662CFFF0C88D2DDD59F17",
        "EF21426167C8187A8DAEC34AFD2E75959D0D8F7340769FDDEEE40DCE70DCAC69", "540C5493D2C949905EC0C020E7E7C14EFAE5A7611A8EBD44B21E0A7E893992FB",
        "C5E6BC2314E02D4683DE8971820851F36905EF9D90D182D37D220B4AB93F2752", "819FC1B3512516647008A425AB48EBCBB1C9EC5B0706D651A6E0EE3233774830",
        "67130341DCFA44C3A2BC109AB0CD4EE8E9C3804A621CD94A2F9D9863D3EFAA81", "AF2D24C0C5419916C27C8DEFB90579A9717CA06852F41E3A8A73A1DDAE5D2F4A",
        "4170688152C641135FF62047E3D4950C96B257002B3DF853D294AE56F4DE578B", "75D8B155B7B9277118AA17AF2199D278DA581D73D3B4FA2BD8089A1A042058B3",
        "60E62A3D741D58FB3D6137B8AD8A1E50BF1867114070C7477DD7C7C8511F6367", "2BA87316266E71A35D01509EA20E34D2BEC894FE26CA4CC223B8D3E80113EFBB",
        "85A2E657A2EB8C36ACDF2B87C25244C72C9C1A250CCE79BD5E52C9FBA2F1D5D1", "DE76C5C3E2E77AE497CFA81FCE854A3BC6EA775EA010A391A8E6FA874D5D47DF",
        "82F9F6F4A8A86D84C7E5185F91A3513232E24BB5200FF072FBDA97356697B4F9", "96311F58E38DDE267555C691CBFFE6AC3D7CADC5DC944E69B0E1B54CC33CF5E8",
        "3DED97DED75DCF507C0FEBC55F20DCB1F62F84F7FEBD19DD3555B6CEDAA233A7", "C056D8E8152DA64C8721B9E28320F8EFECC26A061ACCEFD87AE30D3B2EF7219C",
        "35AA833C3192C88A20D0F1B01B4625A7AEF9399052C533A371497DE6F87C7108", "A613BF0A906E211373CFF00543C2899C3F920EBBFD0423DBF112E5BE0DB14488",
    };

    // Folders of 0.6.1 and 0.6.2 get their new names.
    private static void Upgrade()
    {
        var older = Path.Combine(Folder, "Padrão");
        if (Directory.Exists(older))
        {
            RemoveTrialStamps(older);
            var standard = Path.Combine(Folder, Standard);
            if (!Directory.EnumerateFileSystemEntries(older).Any()) Directory.Delete(older);
            else if (!Directory.Exists(standard)) Directory.Move(older, standard);
        }
        var mine = Path.Combine(Folder, "Minhas imagens");
        var kept = Path.Combine(Folder, Kept);
        if (Directory.Exists(mine) && !Directory.Exists(kept)) Directory.Move(mine, kept);
    }

    private static void RemoveTrialStamps(string standard)
    {
        foreach (var file in Directory.GetFiles(standard, "*.png", SearchOption.AllDirectories))
            if (Trial.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))))
                File.Delete(file);
        foreach (var folder in Directory.GetDirectories(standard))
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    // Puts back the official stamps that are missing: the images in the Stamps folder of the source code.
    private static void Unpack()
    {
        var program = typeof(AssetLibrary).Assembly;
        foreach (var resource in program.GetManifestResourceNames())
        {
            if (!resource.StartsWith("stamp.", StringComparison.Ordinal)) continue;
            var relative = resource["stamp.".Length..].Replace('\\', '/');
            var target = Path.Combine(Folder, Standard, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = program.GetManifestResourceStream(resource)!;
            using var file = File.Create(target);
            source.CopyTo(file);
        }
    }

    public static void ForgetImports()
    {
        try
        {
            var older = Path.Combine(AppContext.BaseDirectory, "temp-imports");
            foreach (var folder in new[] { older, Temporary })
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(Temporary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
    }

    private static IEnumerable<string> Under(string root) => !Directory.Exists(root) ? Array.Empty<string>()
        : Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(ImageFiles.Supported)
            .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

    // Folders starting with a dot hold the program's own pictures (written texts) and are not listed.
    public static List<string> List() => Under(Folder).Concat(Under(Temporary).Where(p => !p.StartsWith('.')).Select(p => Imported + p)).ToList();

    public static void Put(Picture picture) { lock (Loaded) Loaded[picture.Id] = picture; }

    public static string PathOf(string id) => Path.Combine(IsImported(id) ? Temporary : Folder,
        (IsImported(id) ? id[Imported.Length..] : id).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Copies files, and everything inside folders. Temporary ones go to the workspace; the others stay:
    /// a folder under its own name, loose files into the folder "into".
    /// </summary>
    public static (int Added, int Ignored) Import(IEnumerable<string> paths, bool temporary, string into = Kept)
    {
        var added = 0;
        var ignored = 0;
        var root0 = temporary ? Temporary : Folder;
        foreach (var path in paths)
        {
            var folder = Directory.Exists(path);
            var files = folder
                ? Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList()
                : new List<string> { path };
            var name = folder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)).TrimEnd(':', '\\') : "";
            foreach (var file in files)
            {
                if (!ImageFiles.Supported(file)) { ignored++; continue; }
                try
                {
                    var relative = folder ? Path.Combine(name, Path.GetRelativePath(path, file))
                        : Path.Combine(temporary ? "" : into.Replace('/', Path.DirectorySeparatorChar), Path.GetFileName(file));
                    if (Store(root0, relative, File.ReadAllBytes(file)).New) added++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ignored++; }
            }
        }
        return (added, ignored);
    }

    // Saves under the wanted name, or a numbered one when another picture already has it.
    private static (string Id, bool New) Store(string root, string relative, byte[] data)
    {
        var target = Path.Combine(root, relative);
        var directory = Path.GetDirectoryName(target)!;
        var name = Path.GetFileNameWithoutExtension(target);
        var extension = Path.GetExtension(target);
        var isNew = true;
        for (var n = 2; File.Exists(target); n++)
        {
            if (new FileInfo(target).Length == data.Length && File.ReadAllBytes(target).AsSpan().SequenceEqual(data))
            {
                isNew = false;
                break;
            }
            target = Path.Combine(directory, $"{name} ({n}){extension}");
        }
        if (isNew)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(target, data);
        }
        return ((root == Temporary ? Imported : "") + Path.GetRelativePath(root, target).Replace('\\', '/'), isNew);
    }

    /// <summary>Makes an image that came inside a project available and returns its name.</summary>
    public static string Adopt(string id, byte[] data)
    {
        // The name comes from a file someone may have shared: never let it leave the two folders.
        var parts = id.Split('/', '\\').Where(p => p.Length > 0 && p != "~" && p != "." && p != ".."
            && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0).ToArray();
        if (parts.Length == 0 || !ImageFiles.Supported(parts[^1])) throw new InvalidDataException(id);
        var relative = Path.Combine(parts);
        var own = Path.Combine(Folder, relative);
        if (File.Exists(own) && File.ReadAllBytes(own).AsSpan().SequenceEqual(data)) return relative.Replace('\\', '/');
        return Store(Temporary, relative, data).Id;
    }

    public static Picture? Get(string id)
    {
        // Kept in memory, so removing from the library does not break what is already on the car.
        if (Loaded.TryGetValue(id, out var picture)) return picture;
        try
        {
            var data = File.ReadAllBytes(PathOf(id));
            if (ImageFiles.Load(data, Path.GetExtension(id)) is not { } image) return null;
            return Loaded[id] = new Picture(id, data, image);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Remove(string id) => File.Delete(PathOf(id));

    public static BitmapSource? Thumbnail(string id, int side)
    {
        try
        {
            var image = ImageFiles.Load(File.ReadAllBytes(PathOf(id)), Path.GetExtension(id));
            if (image == null) return null;
            while (Math.Max(image.Width, image.Height) > side * 2) image = ImageFiles.Half(image);
            return image.ToBitmap(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
