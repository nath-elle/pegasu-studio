using System;
using System.Collections.Generic;
using System.Windows;

namespace PegasuStudio;

/// <summary>
/// The pixels of a layer on one texture, straight-alpha BGRA, kept in tiles. Only tiles that hold paint
/// take memory, as in other image editors: an almost empty layer on a 4096 texture costs a few hundred KB, not 64 MB.
/// Every tile has full size and full-tile rows, also at the edges of the texture.
/// </summary>
public sealed class TileMap
{
    public const int Side = PaintDocument.Tile, Bytes = Side * Side * 4;
    public readonly int Width, Height, Columns;
    private readonly byte[]?[] _tiles;

    public TileMap(int width, int height)
    {
        (Width, Height, Columns) = (width, height, (width + Side - 1) / Side);
        _tiles = new byte[]?[Columns * ((height + Side - 1) / Side)];
    }

    /// <summary>A tile, or nothing where there is no paint.</summary>
    public byte[]? this[int tile] => _tiles[tile];

    /// <summary>A tile to write into.</summary>
    public byte[] Ensure(int tile) => _tiles[tile] ??= new byte[Bytes];

    public IEnumerable<int> Present
    {
        get
        {
            for (var i = 0; i < _tiles.Length; i++)
                if (_tiles[i] != null) yield return i;
        }
    }

    public long Held
    {
        get
        {
            long total = 0;
            foreach (var tile in _tiles)
                if (tile != null) total += Bytes;
            return total;
        }
    }

    public void Clear() => Array.Clear(_tiles);

    public byte Alpha(int x, int y)
    {
        var tile = _tiles[y / Side * Columns + x / Side];
        return tile == null ? (byte)0 : tile[(y % Side * Side + x % Side) * 4 + 3];
    }

    /// <summary>Whether anything can be seen in it.</summary>
    public bool Painted()
    {
        foreach (var tile in _tiles)
            if (tile != null)
                for (var i = 3; i < tile.Length; i += 4)
                    if (tile[i] != 0) return true;
        return false;
    }

    /// <summary>Gives back the memory of a tile that became completely empty.</summary>
    public void DropIfClear(int tile)
    {
        if (_tiles[tile] is { } data && !data.AsSpan().ContainsAnyExcept((byte)0)) _tiles[tile] = null;
    }

    /// <summary>Writes the pixels of a rectangle, given row after row.</summary>
    public void Paste(Int32Rect area, ReadOnlySpan<byte> pixels)
    {
        for (var y = 0; y < area.Height; y++)
        for (var x = area.X; x < area.X + area.Width;)
        {
            var run = Math.Min(Side - x % Side, area.X + area.Width - x);
            var from = pixels.Slice((y * area.Width + x - area.X) * 4, run * 4);
            var tile = (area.Y + y) / Side * Columns + x / Side;
            var to = ((area.Y + y) % Side * Side + x % Side) * 4;
            // Empty pixels never make a tile exist.
            if (_tiles[tile] != null || from.ContainsAnyExcept((byte)0)) from.CopyTo(Ensure(tile).AsSpan(to));
            x += run;
        }
    }

    /// <summary>One row of the whole texture.</summary>
    public void ReadRow(int y, Span<byte> row)
    {
        for (var x = 0; x < Width; x += Side)
        {
            var length = Math.Min(Side, Width - x) * 4;
            var target = row.Slice(x * 4, length);
            if (_tiles[y / Side * Columns + x / Side] is { } tile) tile.AsSpan(y % Side * Side * 4, length).CopyTo(target);
            else target.Clear();
        }
    }

    public byte[] ToArray()
    {
        var data = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++) ReadRow(y, data.AsSpan(y * Width * 4, Width * 4));
        return data;
    }

    public static TileMap From(int width, int height, byte[] data)
    {
        var map = new TileMap(width, height);
        map.Paste(new Int32Rect(0, 0, width, height), data);
        return map;
    }
}
