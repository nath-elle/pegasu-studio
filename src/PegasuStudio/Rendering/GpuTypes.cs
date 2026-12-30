// The D3D11 to WPF surface sharing follows Vortice.Wpf (https://github.com/amerkoleci/Vortice.Windows), MIT.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using D9 = Vortice.Direct3D9;
using Format = Vortice.DXGI.Format;

namespace PegasuStudio;

public readonly record struct Chunk(Vector3 Min, Vector3 Max, int Start, int End);

public sealed class GpuMesh
{
    public Chunk[] Chunks = Array.Empty<Chunk>(); // runs of triangles, to skip far ones quickly
    public required Kn5Mesh Mesh;
    public Kn5Material? Material;
    public required ID3D11Buffer Vertices, Indices;
    public Vector3 Min, Max;
    public int Kind;           // 0 solid, 1 cutout, 2 glass
    public bool Tiled;         // texture repeats over the part
    public string? Diffuse;
}

/// <summary>What the screen should show on top of the plain model.</summary>
public struct BrushPreview
{
    public bool Active;
    public Stamp Stamp;
    public Vector3 Color;
    public Picture? Picture;
    public float Opacity;
    public bool Flip;
    public int Tint;
    public bool Outline; // only the border, to mark the selected object
    public bool NoEdge;  // the screen draws a flat frame instead of a border that follows the surface
}
