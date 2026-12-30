using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>One layer covers the whole car: it holds pixels for each texture it touched.</summary>
public sealed class Layer
{
    public string Name = "";
    public bool Visible = true;
    public double Opacity = 1;
    public Tool Icon = Tool.Brush;
    public uint Color = 0xFF808080;
    public readonly Dictionary<string, byte[]> Data = new(StringComparer.OrdinalIgnoreCase); // straight-alpha BGRA

    // Objects are kept as they are; their pixels are drawn again whenever one changes.
    public readonly List<Decal> Objects = new();
    public readonly Dictionary<string, byte[]> Raster = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, HashSet<int>> RasterTiles = new(StringComparer.OrdinalIgnoreCase);

    // Brush paint added after the objects: it stays above them, in the same layer.
    public readonly Dictionary<string, byte[]> Top = new(StringComparer.OrdinalIgnoreCase);

    public bool Has(string texture) => Data.ContainsKey(texture) || Raster.ContainsKey(texture) || Top.ContainsKey(texture);
}

// The pixels of one object in one tile, and where in the object each of them comes from.
internal sealed class RasterTile
{
    public readonly byte[] Pixels = new byte[PaintDocument.Tile * PaintDocument.Tile * 4];
    public readonly ushort[] Uv = new ushort[PaintDocument.Tile * PaintDocument.Tile * 2];
}

/// <summary>Where a decal lands: one texture, the parts that use it and the picture, if any.</summary>
public readonly record struct DecalTarget(PaintDocument Document, IReadOnlyList<GpuMesh> Meshes, Picture? Picture);
