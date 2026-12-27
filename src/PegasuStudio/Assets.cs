using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>An image of the library, ready to be stuck on the car: the picture and its smaller copies.</summary>
public sealed class Picture
{
    public readonly string Id;
    public readonly byte[] File;
    public readonly List<Pixels> Levels = new();

    public int Width => Levels[0].Width;
    public int Height => Levels[0].Height;
    public float Aspect => (float)Width / Height;

    public Picture(string id, byte[] file, Pixels image)
    {
        Id = id;
        File = file;
        Levels.Add(image);
        while (Math.Max(image.Width, image.Height) > 1) Levels.Add(image = ImageFiles.Half(image));
    }

    /// <summary>
    /// Colour of the picture under one texel of the car texture, centred at (u, v) and du by dv large.
    /// Enlarged pictures use a bicubic curve, which keeps edges crisp. Reduced ones average the whole area.
    /// Transparent pixels never leak their hidden colour into the edges.
    /// </summary>
    public void Sample(float u, float v, float du, float dv, out float b, out float g, out float r, out float a)
    {
        float rx = du * Width, ry = dv * Height; // picture pixels per texel
        var sum = new Vector4(); // colour times alpha, and alpha
        if (rx <= 1.5f && ry <= 1.5f) sum = Cubic(Levels[0], u, v);
        else
        {
            int nx = Math.Clamp((int)MathF.Ceiling(rx), 1, 4), ny = Math.Clamp((int)MathF.Ceiling(ry), 1, 4);
            var lod = (int)MathF.Log2(MathF.Max(1, MathF.Max(rx / nx, ry / ny)));
            var image = Levels[Math.Clamp(lod, 0, Levels.Count - 1)];
            for (var j = 0; j < ny; j++)
            for (var i = 0; i < nx; i++)
                sum += Linear(image, u + ((i + 0.5f) / nx - 0.5f) * du, v + ((j + 0.5f) / ny - 0.5f) * dv);
            sum /= nx * ny;
        }
        a = Math.Clamp(sum.W, 0, 255);
        if (sum.W < 0.5f) { a = b = g = r = 0; return; }
        b = Math.Clamp(sum.X / sum.W, 0, 255);
        g = Math.Clamp(sum.Y / sum.W, 0, 255);
        r = Math.Clamp(sum.Z / sum.W, 0, 255);
    }

    private static Vector4 Texel(Pixels image, int x, int y)
    {
        var at = (Math.Clamp(y, 0, image.Height - 1) * image.Width + Math.Clamp(x, 0, image.Width - 1)) * 4;
        var data = image.Data;
        float alpha = data[at + 3];
        return new Vector4(data[at] * alpha, data[at + 1] * alpha, data[at + 2] * alpha, alpha);
    }

    private static Vector4 Linear(Pixels image, float u, float v)
    {
        var x = Math.Clamp(u * image.Width - 0.5f, 0, image.Width - 1);
        var y = Math.Clamp(v * image.Height - 0.5f, 0, image.Height - 1);
        int x0 = (int)x, y0 = (int)y;
        float tx = x - x0, ty = y - y0;
        return Vector4.Lerp(Vector4.Lerp(Texel(image, x0, y0), Texel(image, x0 + 1, y0), tx),
            Vector4.Lerp(Texel(image, x0, y0 + 1), Texel(image, x0 + 1, y0 + 1), tx), ty);
    }

    // Catmull-Rom curve over the 4x4 pixels around the point.
    private static Vector4 Cubic(Pixels image, float u, float v)
    {
        var x = Math.Clamp(u * image.Width - 0.5f, 0, image.Width - 1);
        var y = Math.Clamp(v * image.Height - 0.5f, 0, image.Height - 1);
        int x0 = (int)x, y0 = (int)y;
        static Vector4 Weights(float t) => new(
            t * (-0.5f + t * (1 - 0.5f * t)), 1 + t * t * (-2.5f + 1.5f * t),
            t * (0.5f + t * (2 - 1.5f * t)), t * t * (-0.5f + 0.5f * t));
        Vector4 wx = Weights(x - x0), wy = Weights(y - y0);
        Vector4 Line(int row) => Texel(image, x0 - 1, row) * wx.X + Texel(image, x0, row) * wx.Y
            + Texel(image, x0 + 1, row) * wx.Z + Texel(image, x0 + 2, row) * wx.W;
        var value = Line(y0 - 1) * wy.X + Line(y0) * wy.Y + Line(y0 + 1) * wy.Z + Line(y0 + 2) * wy.W;
        // The curve can overshoot and draw a thin darker or lighter line beside an edge:
        // never go beyond the four pixels around the point.
        Vector4 a = Texel(image, x0, y0), b = Texel(image, x0 + 1, y0), c = Texel(image, x0, y0 + 1), d = Texel(image, x0 + 1, y0 + 1);
        return Vector4.Clamp(value, Vector4.Min(Vector4.Min(a, b), Vector4.Min(c, d)), Vector4.Max(Vector4.Max(a, b), Vector4.Max(c, d)));
    }
}

/// <summary>Reads every image format the editor accepts.</summary>
public static class ImageFiles
{
    public const int Largest = 8192;

    public static readonly string[] Extensions =
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".dib", ".tif", ".tiff", ".ico",
        ".webp", ".wdp", ".jxr", ".heic", ".avif", ".tga", ".psd", ".dds"
    };

    public static bool Supported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static Pixels? Load(byte[] file, string extension)
    {
        try
        {
            var image = extension.Equals(".tga", StringComparison.OrdinalIgnoreCase) ? Tga(file)
                : file.Length > 26 && file[0] == '8' && file[1] == 'B' && file[2] == 'P' && file[3] == 'S' ? Psd(file)
                : file.Length > 128 && file[0] == 'D' && file[1] == 'D' && file[2] == 'S' ? Pixels.Decode(file)
                : Windows(file);
            if (image == null) return null;
            var side = Math.Max(image.Width, image.Height);
            if (side <= Largest) return image;
            return image.Resize(Math.Max(1, (int)((long)image.Width * Largest / side)), Math.Max(1, (int)((long)image.Height * Largest / side)));
        }
        // A broken or unusual file must never take the editor down.
        catch (Exception) { return null; }
    }

    /// <summary>Half the size, weighting colour by alpha.</summary>
    public static Pixels Half(Pixels image)
    {
        int w = image.Width, h = image.Height, nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
        var data = image.Data;
        var next = new byte[nw * nh * 4];
        for (var y = 0; y < nh; y++)
        for (var x = 0; x < nw; x++)
        {
            int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1);
            int y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
            int b = 0, g = 0, r = 0, a = 0;
            void Add(int at)
            {
                int alpha = data[at + 3];
                b += data[at] * alpha;
                g += data[at + 1] * alpha;
                r += data[at + 2] * alpha;
                a += alpha;
            }
            Add((y0 * w + x0) * 4);
            Add((y0 * w + x1) * 4);
            Add((y1 * w + x0) * 4);
            Add((y1 * w + x1) * 4);
            var to = (y * nw + x) * 4;
            if (a == 0) continue;
            next[to] = (byte)((b + a / 2) / a);
            next[to + 1] = (byte)((g + a / 2) / a);
            next[to + 2] = (byte)((r + a / 2) / a);
            next[to + 3] = (byte)((a + 2) / 4);
        }
        return new Pixels(nw, nh, next);
    }

    // PNG, JPG, BMP, GIF, TIFF, ICO, WEBP and whatever else this Windows can open.
    private static Pixels? Windows(byte[] file)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        // Icons hold several sizes: take the largest.
        var frame = decoder is IconBitmapDecoder ? decoder.Frames.OrderByDescending(f => f.PixelWidth).First() : decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 16384L * 16384) return null;
        BitmapSource source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

        // Photos record how the camera was held.
        var turn = 0;
        if (frame.Metadata is BitmapMetadata meta)
            foreach (var query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
            {
                try
                {
                    if (meta.GetQuery(query) is ushort o) turn = o == 3 ? 180 : o == 6 ? 90 : o == 8 ? 270 : 0;
                }
                catch (Exception) { } // this format has no such field
            }
        if (turn != 0) source = new TransformedBitmap(source, new RotateTransform(turn));

        var data = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(data, source.PixelWidth * 4, 0);
        return new Pixels(source.PixelWidth, source.PixelHeight, data);
    }

    private static Pixels? Tga(byte[] f)
    {
        if (f.Length < 18) return null;
        int type = f[2], mapStart = BitConverter.ToUInt16(f, 3), mapLength = BitConverter.ToUInt16(f, 5), mapBits = f[7];
        int w = BitConverter.ToUInt16(f, 12), h = BitConverter.ToUInt16(f, 14), bits = f[16], description = f[17];
        var packed = type >= 9;
        var kind = packed ? type - 8 : type; // 1 palette, 2 colour, 3 grey
        if (kind is < 1 or > 3 || w == 0 || h == 0 || w > 16384 || h > 16384) return null;
        var size = (bits + 7) / 8;
        if (size is < 1 or > 4) return null;

        var at = 18 + f[0];
        var mapSize = (mapBits + 7) / 8;
        var map = at;
        if (f[1] == 1) at += mapLength * mapSize;

        (byte B, byte G, byte R, byte A) Colour(int offset, int length)
        {
            if (length >= 3) return (f[offset], f[offset + 1], f[offset + 2], length == 4 ? f[offset + 3] : (byte)255);
            var v = f[offset] | f[offset + 1] << 8;
            return ((byte)((v & 31) * 255 / 31), (byte)(((v >> 5) & 31) * 255 / 31), (byte)(((v >> 10) & 31) * 255 / 31), 255);
        }

        var o = new byte[w * h * 4];
        var pixel = new byte[4];
        int run = 0, raw = 0;
        for (var i = 0; i < w * h; i++)
        {
            var read = true;
            if (packed)
            {
                if (run == 0 && raw == 0)
                {
                    int head = f[at++];
                    if (head >= 128) { run = head - 127; }
                    else raw = head + 1;
                    read = true;
                }
                else read = raw > 0;
                if (run > 0) run--; else raw--;
            }
            if (read)
            {
                Array.Copy(f, at, pixel, 0, size);
                at += size;
            }
            (byte B, byte G, byte R, byte A) c;
            if (kind == 3) c = (pixel[0], pixel[0], pixel[0], size == 2 ? pixel[1] : (byte)255);
            else if (kind == 1)
            {
                var index = (size == 2 ? pixel[0] | pixel[1] << 8 : pixel[0]) - mapStart;
                if (index < 0 || index >= mapLength) return null;
                c = Colour(map + index * mapSize, mapSize);
            }
            else if (size >= 3) c = (pixel[0], pixel[1], pixel[2], size == 4 ? pixel[3] : (byte)255);
            else
            {
                var v = pixel[0] | pixel[1] << 8;
                c = ((byte)((v & 31) * 255 / 31), (byte)(((v >> 5) & 31) * 255 / 31), (byte)(((v >> 10) & 31) * 255 / 31), 255);
            }
            var x = i % w;
            var y = i / w;
            if ((description & 0x10) != 0) x = w - 1 - x;
            if ((description & 0x20) == 0) y = h - 1 - y; // stored bottom up
            var to = (y * w + x) * 4;
            (o[to], o[to + 1], o[to + 2], o[to + 3]) = (c.B, c.G, c.R, c.A);
        }
        return new Pixels(w, h, o);
    }

    // Photoshop files carry a flattened copy of the picture after the layers; that is what is read.
    private static Pixels? Psd(byte[] f)
    {
        int U16(int o) => f[o] << 8 | f[o + 1];
        int U32(int o) => f[o] << 24 | f[o + 1] << 16 | f[o + 2] << 8 | f[o + 3];
        int version = U16(4), channels = U16(12), h = U32(14), w = U32(18), depth = U16(22), mode = U16(24);
        if (version != 1 || depth is not (8 or 16) || mode is not (1 or 3) || w <= 0 || h <= 0 || w > 16384 || h > 16384) return null;
        var at = 26;
        for (var section = 0; section < 3; section++) at += 4 + U32(at);
        var compression = U16(at);
        at += 2;
        if (compression > 1) return null;

        var bytes = depth / 8;
        var row = w * bytes;
        var colours = mode == 1 ? 1 : 3;
        var used = Math.Min(channels, colours + 1);
        var lengths = at;
        if (compression == 1) at += h * channels * 2;

        var o = new byte[w * h * 4];
        for (var i = 3; i < o.Length; i += 4) o[i] = 255;
        var line = new byte[row];
        for (var channel = 0; channel < used; channel++)
        for (var y = 0; y < h; y++)
        {
            if (compression == 0)
            {
                Array.Copy(f, at, line, 0, row);
                at += row;
            }
            else
            {
                var end = at + U16(lengths + (channel * h + y) * 2);
                var x = 0;
                while (at < end && x < row)
                {
                    var n = (sbyte)f[at++];
                    if (n >= 0) for (var k = 0; k <= n && x < row; k++) line[x++] = f[at++];
                    else if (n != -128)
                    {
                        var value = f[at++];
                        for (var k = 0; k < 1 - n && x < row; k++) line[x++] = value;
                    }
                }
                at = end;
            }
            for (var x = 0; x < w; x++)
            {
                var to = (y * w + x) * 4;
                var value = line[x * bytes];
                if (channel == colours) o[to + 3] = value;
                else if (colours == 1) o[to] = o[to + 1] = o[to + 2] = value;
                else o[to + 2 - channel] = value;
            }
        }
        return new Pixels(w, h, o);
    }
}

/// <summary>
/// Stamps come from the "decals" folder next to the program, which stays (the stamps that come with
/// PEGASU are in decals/Padrão), and from temp/workspace, emptied when the program closes.
/// Ids of temporary ones start with "~/".
/// </summary>
public static class AssetLibrary
{
    private static readonly Dictionary<string, Picture> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private const string Imported = "~/";
    public const string Standard = "Padrão";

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
            Unpack();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
        ForgetImports();
    }

    // Puts back the standard stamps that are missing.
    private static void Unpack()
    {
        var program = typeof(AssetLibrary).Assembly;
        foreach (var resource in program.GetManifestResourceNames())
        {
            if (!resource.StartsWith("stamp.", StringComparison.Ordinal)) continue;
            var relative = resource["stamp.".Length..].Replace('\\', '/').Replace("Numeros/", "Números/");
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

    public static List<string> List() => Under(Folder).Concat(Under(Temporary).Select(p => Imported + p)).ToList();

    public static string PathOf(string id) => Path.Combine(IsImported(id) ? Temporary : Folder,
        (IsImported(id) ? id[Imported.Length..] : id).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Copies files, and everything inside folders. Temporary ones go to the workspace; the others stay:
    /// a folder under its own name, loose files into the folder "into".
    /// </summary>
    public static (int Added, int Ignored) Import(IEnumerable<string> paths, bool temporary, string into = "Minhas imagens")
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
