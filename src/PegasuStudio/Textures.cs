using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>Raw BGRA image.</summary>
public sealed record Pixels(int Width, int Height, byte[] Data)
{
    public static Pixels? Decode(byte[] file)
    {
        if (file.Length > 128 && file[0] == 'D' && file[1] == 'D' && file[2] == 'S') return Dds(file);
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(file), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var data = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(data, bgra.PixelWidth * 4, 0);
            return new Pixels(bgra.PixelWidth, bgra.PixelHeight, data);
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException) { return null; }
    }

    private static Pixels? Dds(byte[] f)
    {
        int U(int o) => BitConverter.ToInt32(f, o);
        int h = U(12), w = U(16), flags = U(80), fourCc = U(84), bits = U(88);
        if (w <= 0 || h <= 0 || w > 16384 || h > 16384) return null;
        var o = new byte[w * h * 4];
        var start = 128;
        var dx10 = (flags & 4) != 0 && fourCc == 0x30315844 && f.Length > 148;
        var type = (flags & 4) != 0 ? System.Text.Encoding.ASCII.GetString(f, 84, 4) : "";
        uint r = (uint)U(92), g = (uint)U(96), b = (uint)U(100), a = (uint)U(104);
        if (dx10)
        {
            start = 148;
            var dxgi = U(128);
            type = dxgi is 71 or 72 ? "DXT1" : dxgi is 74 or 75 ? "DXT3" : dxgi is 77 or 78 ? "DXT5" : "";
            if (dxgi is 28 or 29) { bits = 32; r = 0xff; g = 0xff00; b = 0xff0000; a = 0xff000000; }
            else if (dxgi is 87 or 88 or 91 or 93) { bits = 32; r = 0xff0000; g = 0xff00; b = 0xff; a = dxgi is 88 or 93 ? 0 : 0xff000000; }
            else if (type == "" && dxgi is not (98 or 99)) return null;
        }

        if (dx10 && U(128) is 98 or 99) return Bc7.Decode(f, 148, w, h);
        if (type != "")
        {
            if (type is not ("DXT1" or "DXT3" or "DXT5")) return null; // other formats: not yet
            var size = type == "DXT1" ? 8 : 16;
            var pos = start;
            var colors = new byte[16];
            var alpha = new byte[16];
            for (var by = 0; by < h; by += 4)
            for (var bx = 0; bx < w; bx += 4, pos += size)
            {
                if (pos + size > f.Length) return null;
                Array.Fill(alpha, (byte)255);
                var c = pos;
                if (type == "DXT3")
                {
                    for (var i = 0; i < 16; i++) alpha[i] = (byte)(((f[pos + i / 2] >> (i % 2 * 4)) & 15) * 17);
                    c += 8;
                }
                else if (type == "DXT5")
                {
                    int a0 = f[pos], a1 = f[pos + 1];
                    ulong code = 0;
                    for (var i = 0; i < 6; i++) code |= (ulong)f[pos + 2 + i] << (8 * i);
                    for (var i = 0; i < 16; i++)
                    {
                        var k = (int)((code >> (3 * i)) & 7);
                        alpha[i] = (byte)(k == 0 ? a0 : k == 1 ? a1
                            : a0 > a1 ? ((8 - k) * a0 + (k - 1) * a1) / 7
                            : k == 6 ? 0 : k == 7 ? 255 : ((6 - k) * a0 + (k - 1) * a1) / 5);
                    }
                    c += 8;
                }

                int c0 = BitConverter.ToUInt16(f, c), c1 = BitConverter.ToUInt16(f, c + 2);
                void Set(int i, int v)
                {
                    colors[i * 4] = (byte)((v & 31) * 255 / 31);
                    colors[i * 4 + 1] = (byte)(((v >> 5) & 63) * 255 / 63);
                    colors[i * 4 + 2] = (byte)(((v >> 11) & 31) * 255 / 31);
                    colors[i * 4 + 3] = 255;
                }
                Set(0, c0);
                Set(1, c1);
                var four = c0 > c1 || type != "DXT1";
                for (var k = 0; k < 3; k++)
                {
                    int x = colors[k], y = colors[4 + k];
                    colors[8 + k] = (byte)(four ? (2 * x + y) / 3 : (x + y) / 2);
                    colors[12 + k] = (byte)(four ? (x + 2 * y) / 3 : 0);
                }
                colors[11] = 255;
                colors[15] = (byte)(four ? 255 : 0);

                var idx = BitConverter.ToUInt32(f, c + 4);
                for (var i = 0; i < 16; i++)
                {
                    int x = bx + i % 4, y = by + i / 4;
                    if (x >= w || y >= h) continue;
                    var s = (int)((idx >> (2 * i)) & 3) * 4;
                    var d = (y * w + x) * 4;
                    o[d] = colors[s];
                    o[d + 1] = colors[s + 1];
                    o[d + 2] = colors[s + 2];
                    o[d + 3] = type == "DXT1" ? colors[s + 3] : alpha[i];
                }
            }
            return new Pixels(w, h, o);
        }

        // Uncompressed, described by channel masks.
        int bytes = bits / 8;
        if (bytes is < 1 or > 4 || start + (long)w * h * bytes > f.Length) return null;
        static byte Channel(uint v, uint mask, byte fallback)
        {
            if (mask == 0) return fallback;
            var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
            return (byte)(((v & mask) >> shift) * 255UL / (mask >> shift));
        }
        for (var i = 0; i < w * h; i++)
        {
            uint v = 0;
            for (var k = 0; k < bytes; k++) v |= (uint)f[start + i * bytes + k] << (8 * k);
            var red = Channel(v, r, 0);
            o[i * 4] = Channel(v, b, red);
            o[i * 4 + 1] = Channel(v, g, red);
            o[i * 4 + 2] = red;
            o[i * 4 + 3] = Channel(v, a, 255);
        }
        return new Pixels(w, h, o);
    }

    /// <summary>AC car paint: diffuse * lerp(detail, white, diffuse alpha).</summary>
    public Pixels WithDetail(Pixels detail, float tiling)
    {
        var o = new byte[Data.Length];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var d = (y * Width + x) * 4;
            var dx = (int)((double)x / Width * tiling * detail.Width) % detail.Width;
            var dy = (int)((double)y / Height * tiling * detail.Height) % detail.Height;
            var s = (dy * detail.Width + dx) * 4;
            int a = Data[d + 3];
            for (var k = 0; k < 3; k++)
                o[d + k] = (byte)(Data[d + k] * (detail.Data[s + k] * (255 - a) + 255 * a) / 65025);
            o[d + 3] = 255;
        }
        return new Pixels(Width, Height, o);
    }

    /// <summary>Cutout: alpha becomes fully on or off, optionally taken from another image.</summary>
    public Pixels Cutout(Pixels? source)
    {
        var o = (byte[])Data.Clone();
        var s = source ?? this;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var from = ((int)((long)y * s.Height / Height) * s.Width + (int)((long)x * s.Width / Width)) * 4;
            o[(y * Width + x) * 4 + 3] = (byte)(s.Data[from + 3] >= 128 ? 255 : 0);
        }
        return new Pixels(Width, Height, o);
    }

    public Pixels Shade(float factor)
    {
        var o = (byte[])Data.Clone();
        for (var i = 0; i < o.Length; i += 4)
            for (var k = 0; k < 3; k++) o[i + k] = (byte)(o[i + k] * factor);
        return new Pixels(Width, Height, o);
    }

    /// <summary>Bilinear resize, used to paint in more detail than the original texture.</summary>
    public Pixels Resize(int width, int height)
    {
        if (width == Width && height == Height) return this;
        var o = new byte[width * height * 4];
        System.Threading.Tasks.Parallel.For(0, height, y =>
        {
            var fy = Math.Clamp((y + 0.5f) * Height / height - 0.5f, 0, Height - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, Height - 1);
            var ty = fy - y0;
            for (var x = 0; x < width; x++)
            {
                var fx = Math.Clamp((x + 0.5f) * Width / width - 0.5f, 0, Width - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, Width - 1);
                var tx = fx - x0;
                for (var k = 0; k < 4; k++)
                {
                    var top = Data[(y0 * Width + x0) * 4 + k] * (1 - tx) + Data[(y0 * Width + x1) * 4 + k] * tx;
                    var bottom = Data[(y1 * Width + x0) * 4 + k] * (1 - tx) + Data[(y1 * Width + x1) * 4 + k] * tx;
                    o[(y * width + x) * 4 + k] = (byte)(top * (1 - ty) + bottom * ty + 0.5f);
                }
            }
        });
        return new Pixels(width, height, o);
    }

    /// <summary>Resize of a paint layer: colour weighted by alpha, so edges get no dark fringe.</summary>
    public Pixels ResizePaint(int width, int height)
    {
        var from = this;
        while (from.Width >= width * 2 && from.Height >= height * 2) from = ImageFiles.Half(from);
        if (from.Width == width && from.Height == height) return from;
        var o = new byte[width * height * 4];
        System.Threading.Tasks.Parallel.For(0, height, y =>
        {
            var fy = Math.Clamp((y + 0.5f) * from.Height / height - 0.5f, 0, from.Height - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, from.Height - 1);
            var ty = fy - y0;
            for (var x = 0; x < width; x++)
            {
                var fx = Math.Clamp((x + 0.5f) * from.Width / width - 0.5f, 0, from.Width - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, from.Width - 1);
                var tx = fx - x0;
                float b = 0, g = 0, r = 0, a = 0;
                void Add(int px, int py, float weight)
                {
                    var at = (py * from.Width + px) * 4;
                    var alpha = from.Data[at + 3] * weight;
                    b += from.Data[at] * alpha;
                    g += from.Data[at + 1] * alpha;
                    r += from.Data[at + 2] * alpha;
                    a += alpha;
                }
                Add(x0, y0, (1 - tx) * (1 - ty));
                Add(x1, y0, tx * (1 - ty));
                Add(x0, y1, (1 - tx) * ty);
                Add(x1, y1, tx * ty);
                if (a <= 0) continue;
                var to = (y * width + x) * 4;
                o[to] = (byte)(b / a + 0.5f);
                o[to + 1] = (byte)(g / a + 0.5f);
                o[to + 2] = (byte)(r / a + 0.5f);
                o[to + 3] = (byte)(a + 0.5f);
            }
        });
        return new Pixels(width, height, o);
    }

    /// <summary>Format name for the part inspector.</summary>
    public static string Describe(byte[] f)
    {
        if (f.Length >= 128 && f[0] == 'D' && f[1] == 'D' && f[2] == 'S')
        {
            var four = System.Text.Encoding.ASCII.GetString(f, 84, 4).Trim('\0');
            var size = $"{BitConverter.ToInt32(f, 16)}x{BitConverter.ToInt32(f, 12)}";
            return four == "DX10" && f.Length > 148 ? $"DDS DXGI {BitConverter.ToInt32(f, 128)} {size}" : $"DDS {(four.Length > 0 ? four : "RGB")} {size}";
        }
        return "PNG/JPG";
    }

    public BitmapSource ToBitmap(bool keepAlpha)
    {
        var bmp = BitmapSource.Create(Width, Height, 96, 96, keepAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, Data, Width * 4);
        bmp.Freeze();
        return bmp;
    }
}
