using System;
using System.Numerics;
using System.Threading.Tasks;

namespace PegasuStudio;

/// <summary>
/// BC7 compression, mode 6: a quarter of the size of 32-bit pixels, one byte per pixel.
/// Every 4x4 block stores two colours and, for each pixel, one of 16 steps between them.
/// </summary>
internal static class Bc7
{
    private static readonly int[] Weights = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

    public static int Size(int width, int height) => (width + 3) / 4 * ((height + 3) / 4) * 16;

    public static byte[] Encode(Pixels image)
    {
        int w = image.Width, h = image.Height, across = (w + 3) / 4;
        var result = new byte[Size(w, h)];
        Parallel.For(0, (h + 3) / 4, by =>
        {
            var block = new Vector4[16];
            var index = new int[16];
            for (var bx = 0; bx < across; bx++)
            {
                for (var i = 0; i < 16; i++)
                {
                    var at = (Math.Min(by * 4 + i / 4, h - 1) * w + Math.Min(bx * 4 + i % 4, w - 1)) * 4;
                    block[i] = new Vector4(image.Data[at + 2], image.Data[at + 1], image.Data[at], image.Data[at + 3]); // R G B A
                }
                EncodeBlock(block, index, result.AsSpan((by * across + bx) * 16, 16));
            }
        });
        return result;
    }

    private static void EncodeBlock(Vector4[] block, int[] index, Span<byte> output)
    {
        var mean = Vector4.Zero;
        Vector4 low = block[0], high = block[0];
        foreach (var p in block) { mean += p; low = Vector4.Min(low, p); high = Vector4.Max(high, p); }
        mean /= 16;

        // The direction the colours of the block spread along.
        // Starting from the colour farthest from the average also covers opposite colours, such as red and green.
        var axis = Vector4.Zero;
        foreach (var p in block)
            if (Vector4.DistanceSquared(p, mean) > axis.LengthSquared()) axis = p - mean;
        for (var step = 0; step < 6 && axis.LengthSquared() > 0; step++)
        {
            var next = Vector4.Zero;
            foreach (var p in block) { var d = p - mean; next += d * Vector4.Dot(d, axis); }
            if (next.LengthSquared() < 1e-6f) break;
            axis = Vector4.Normalize(next);
        }
        float min = 0, max = 0;
        var length = axis.LengthSquared();
        if (length > 0)
        {
            axis /= MathF.Sqrt(length);
            foreach (var p in block)
            {
                var t = Vector4.Dot(p - mean, axis);
                min = MathF.Min(min, t);
                max = MathF.Max(max, t);
            }
        }
        Vector4 a = mean + axis * min, b = mean + axis * max;

        // Fully opaque or fully clear blocks must stay exactly so.
        int? fixedBit = low.W >= 255 ? 1 : high.W <= 0 ? 0 : null;
        var e0 = Quantize(a, fixedBit);
        var e1 = Quantize(b, fixedBit);
        var error = Choose(block, e0, e1, index);

        // Second pass: the best two colours for the steps just chosen.
        float aa = 0, ab = 0, bb = 0;
        Vector4 ax = Vector4.Zero, bx = Vector4.Zero;
        for (var i = 0; i < 16; i++)
        {
            var t = Weights[index[i]] / 64f;
            aa += (1 - t) * (1 - t);
            ab += (1 - t) * t;
            bb += t * t;
            ax += block[i] * (1 - t);
            bx += block[i] * t;
        }
        var det = aa * bb - ab * ab;
        if (error > 0 && MathF.Abs(det) > 1e-4f)
        {
            var f0 = Quantize((ax * bb - bx * ab) / det, fixedBit);
            var f1 = Quantize((bx * aa - ax * ab) / det, fixedBit);
            Span<int> kept = stackalloc int[16];
            index.CopyTo(kept);
            if (Choose(block, f0, f1, index) < error) (e0, e1) = (f0, f1);
            else kept.CopyTo(index);
        }

        // The first index is stored with one bit less, so it must be in the lower half.
        if (index[0] >= 8)
        {
            (e0, e1) = (e1, e0);
            for (var i = 0; i < 16; i++) index[i] = 15 - index[i];
        }

        ulong lower = 0, upper = 0;
        var position = 0;
        void Put(int value, int bits)
        {
            if (position < 64)
            {
                lower |= (ulong)value << position;
                if (position + bits > 64) upper |= (ulong)value >> (64 - position);
            }
            else upper |= (ulong)value << (position - 64);
            position += bits;
        }
        Put(64, 7); // mode 6
        for (var k = 0; k < 4; k++) { Put(Channel(e0, k) >> 1, 7); Put(Channel(e1, k) >> 1, 7); }
        Put(Channel(e0, 0) & 1, 1);
        Put(Channel(e1, 0) & 1, 1);
        Put(index[0], 3);
        for (var i = 1; i < 16; i++) Put(index[i], 4);
        BitConverter.TryWriteBytes(output, lower);
        BitConverter.TryWriteBytes(output[8..], upper);
    }

    private static int Channel(Vector4 v, int k) => (int)(k == 0 ? v.X : k == 1 ? v.Y : k == 2 ? v.Z : v.W);

    // Seven bits per channel plus one low bit shared by the four channels.
    private static Vector4 Quantize(Vector4 value, int? bit)
    {
        value = Vector4.Clamp(value, Vector4.Zero, new Vector4(255));
        var best = Vector4.Zero;
        var error = float.MaxValue;
        for (var p = 0; p < 2; p++)
        {
            if (bit != null && p != bit) continue;
            float Round(float v) => Math.Clamp((int)MathF.Round((v - p) / 2), 0, 127) * 2 + p;
            var q = new Vector4(Round(value.X), Round(value.Y), Round(value.Z), Round(value.W));
            var e = Vector4.DistanceSquared(q, value);
            if (e < error) (best, error) = (q, e);
        }
        return best;
    }

    private static float Choose(Vector4[] block, Vector4 e0, Vector4 e1, int[] index)
    {
        Span<Vector4> palette = stackalloc Vector4[16];
        for (var i = 0; i < 16; i++)
        {
            float Mix(float x, float y) => ((int)x * (64 - Weights[i]) + (int)y * Weights[i] + 32) >> 6;
            palette[i] = new Vector4(Mix(e0.X, e1.X), Mix(e0.Y, e1.Y), Mix(e0.Z, e1.Z), Mix(e0.W, e1.W));
        }
        float total = 0;
        for (var p = 0; p < 16; p++)
        {
            var best = float.MaxValue;
            for (var i = 0; i < 16; i++)
            {
                var e = Vector4.DistanceSquared(block[p], palette[i]);
                if (e < best) { best = e; index[p] = i; }
            }
            total += best;
        }
        return total;
    }

    /// <summary>Reads mode 6 blocks, which is what PEGASU writes. Null when the file uses other modes.</summary>
    public static Pixels? Decode(byte[] file, int start, int width, int height)
    {
        if (start + (long)Size(width, height) > file.Length) return null;
        var o = new byte[width * height * 4];
        var pos = start;
        // Outside the loop: stack memory is only given back when the method returns.
        Span<int> ends = stackalloc int[8];
        for (var by = 0; by < height; by += 4)
        for (var bx = 0; bx < width; bx += 4, pos += 16)
        {
            ulong lower = BitConverter.ToUInt64(file, pos), upper = BitConverter.ToUInt64(file, pos + 8);
            if ((lower & 127) != 64) return null;
            var position = 7;
            int Get(int bits)
            {
                var value = position >= 64 ? upper >> (position - 64)
                    : position + bits > 64 ? lower >> position | upper << (64 - position) : lower >> position;
                position += bits;
                return (int)(value & ((1UL << bits) - 1));
            }
            for (var i = 0; i < 8; i++) ends[i] = Get(7) << 1;
            int p0 = Get(1), p1 = Get(1);
            for (var k = 0; k < 4; k++) { ends[k * 2] |= p0; ends[k * 2 + 1] |= p1; }
            for (var i = 0; i < 16; i++)
            {
                var weight = Weights[Get(i == 0 ? 3 : 4)];
                int x = bx + i % 4, y = by + i / 4;
                if (x >= width || y >= height) continue;
                var at = (y * width + x) * 4;
                for (var k = 0; k < 4; k++)
                    o[at + (k == 3 ? 3 : 2 - k)] = (byte)((ends[k * 2] * (64 - weight) + ends[k * 2 + 1] * weight + 32) >> 6);
            }
        }
        return new Pixels(width, height, o);
    }
}
