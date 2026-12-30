using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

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
