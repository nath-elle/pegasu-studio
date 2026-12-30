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
