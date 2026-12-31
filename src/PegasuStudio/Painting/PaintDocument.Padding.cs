using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

public sealed partial class PaintDocument
{
    // Texels no surface uses, next to the used ones. Seen from far away the card blends them in, so
    // they take the paint of their neighbour: otherwise small painted parts fade back to the old colour.
    // Only one bit per texel is kept: the nearest used texel is found again for the few tiles that change.
    private const int Gutter = 32;
    private ulong[]? _used;
    private bool[] _free = Array.Empty<bool>(), _nearUsed = Array.Empty<bool>(), _padded = Array.Empty<bool>();

    private bool IsUsed(int at) => (_used![at >> 6] & (1UL << (at & 63))) != 0;

    public void SetCoverage(IEnumerable<(Vector2 A, Vector2 B, Vector2 C)> triangles)
    {
        int width = Width, height = Height;
        var used = new ulong[(width * height + 63) / 64];
        foreach (var (uva, uvb, uvc) in triangles)
        {
            var size = new Vector2(width, height);
            Vector2 a = uva * size, b = uvb * size, c = uvc * size;
            var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (!(MathF.Abs(area) > 1e-6f)) continue;
            int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1, right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1;
            int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1, bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1;
            if (right - left > width * 2 || bottom - top > height * 2) continue;
            var ea = -Vector2.Distance(b, c) / MathF.Abs(area);
            var eb = -Vector2.Distance(c, a) / MathF.Abs(area);
            var ec = -Vector2.Distance(a, b) / MathF.Abs(area);
            for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                if (wa < ea || wb < eb || 1 - wa - wb < ec) continue;
                var at = Wrap(y, height) * width + Wrap(x, width);
                used[at >> 6] |= 1UL << (at & 63);
            }
        }
        _used = used;
        int tiles = Columns * Rows;
        var any = new bool[tiles];
        _free = new bool[tiles];
        _nearUsed = new bool[tiles];
        _padded = new bool[tiles];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var tile = y / Tile * Columns + x / Tile;
            if (IsUsed(y * width + x)) any[tile] = true;
            else _free[tile] = true;
        }
        for (var tile = 0; tile < tiles; tile++)
            foreach (var other in Around(tile))
                if (any[other]) _nearUsed[tile] = true;
    }

    private IEnumerable<int> Around(int tile)
    {
        int cx = tile % Columns, cy = tile / Columns;
        for (var y = Math.Max(0, cy - 1); y <= Math.Min(Rows - 1, cy + 1); y++)
        for (var x = Math.Max(0, cx - 1); x <= Math.Min(Columns - 1, cx + 1); x++)
            yield return y * Columns + x;
    }

    private void Pad(IEnumerable<int> tiles, Stack[] layers)
    {
        if (_used == null) return;
        var wanted = new HashSet<int>();
        foreach (var tile in tiles)
            foreach (var other in Around(tile))
                if (_free[other] && _nearUsed[other]) wanted.Add(other);
        if (wanted.Count == 0) return;
        var list = wanted.ToArray();
        var changed = new bool[list.Length];
        Parallel.For(0, list.Length, i => changed[i] = PadTile(list[i], layers));
        for (var i = 0; i < list.Length; i++)
            if (changed[i]) _pending.Add(list[i]);
    }

    private bool PadTile(int tile, Stack[] layers)
    {
        var rect = TileRect(tile);
        int left = Math.Max(0, rect.X - Gutter), top = Math.Max(0, rect.Y - Gutter);
        int w = Math.Min(Width, rect.X + rect.Width + Gutter) - left, h = Math.Min(Height, rect.Y + rect.Height + Gutter) - top;
        bool Painted(int at)
        {
            int x = at % Width, y = at / Width;
            foreach (var l in layers)
                if ((l.Paint != null && l.Paint.Alpha(x, y) > 0) || (l.Objects != null && l.Objects.Alpha(x, y) > 0) || (l.Top != null && l.Top.Alpha(x, y) > 0))
                    return true;
            return false;
        }

        var pool = System.Buffers.ArrayPool<int>.Shared;
        int[] from = pool.Rent(w * h), queue = pool.Rent(w * h);
        try
        {
            var count = 0;
            var paint = false;
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var at = (top + y) * Width + left + x;
                var local = y * w + x;
                if (!IsUsed(at)) { from[local] = -1; continue; }
                from[local] = at;
                queue[count++] = local;
                if (!paint && Painted(at)) paint = true;
            }
            if (!paint && !_padded[tile]) return false;

            var start = 0;
            for (var ring = 0; ring < Gutter && start < count; ring++)
                for (var end = count; start < end; start++)
                {
                    int local = queue[start], x = local % w, y = local / w;
                    void Grow(int to)
                    {
                        if (from[to] >= 0) return;
                        from[to] = from[local];
                        queue[count++] = to;
                    }
                    if (x > 0) Grow(local - 1);
                    if (x < w - 1) Grow(local + 1);
                    if (y > 0) Grow(local - w);
                    if (y < h - 1) Grow(local + w);
                }

            var padded = false;
            for (var y = rect.Y; y < rect.Y + rect.Height; y++)
            for (var x = rect.X; x < rect.X + rect.Width; x++)
            {
                var at = y * Width + x;
                if (IsUsed(at)) continue;
                var source = from[(y - top) * w + x - left];
                if (source < 0) continue;
                if (Painted(source)) { Buffer.BlockCopy(Composed, source * 4, Composed, at * 4, 4); padded = true; }
                else Row(y, new Int32Rect(x, y, 1, 1), layers);
            }
            var changed = padded || _padded[tile];
            _padded[tile] = padded;
            return changed;
        }
        finally
        {
            pool.Return(from);
            pool.Return(queue);
        }
    }
}
