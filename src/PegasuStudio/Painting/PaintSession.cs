using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace PegasuStudio;

/// <summary>Layers, history and painted textures of one car and skin.</summary>
public sealed partial class PaintSession
{
    // Only the tiles a stroke reaches are copied, so starting one is instant.
    private sealed class Touched
    {
        public required PaintDocument Document;
        public required TileMap Buffer;
        public readonly Dictionary<int, (byte[] Before, byte[] Mask)> Tiles = new();
    }

    public readonly Dictionary<string, PaintDocument> Documents = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<Layer> Layers = new();
    public int Active;
    public bool Unsaved;
    private readonly List<Step> _history = new();
    public int Position { get; private set; }
    public IReadOnlyList<Step> History => _history;
    public IEnumerable<string> HistoryLabels => _history.Select(h => h.Label);

    /// <summary>Puts back a history that was saved with the project.</summary>
    public void Restore(IEnumerable<Step> steps, int position)
    {
        _history.Clear();
        _history.AddRange(steps);
        Position = Math.Clamp(position, 0, _history.Count);
    }

    private readonly Dictionary<(PaintDocument, bool), Touched> _stroke = new();
    private Layer? _newLayer;

    public PaintSession() => Layers.Add(new Layer { Name = L.T("Camada 1", "Layer 1") });

    public Layer ActiveLayer => Layers[Active];
    public bool Painting { get; private set; }

    /// <summary>Every surface of the car, to know what is covered.</summary>
    public Func<IReadOnlyList<GpuMesh>>? Occluders;

    /// <summary>The brush leaves covered surfaces alone.</summary>
    public bool FrontOnly;

    // Building one is costly, so a shield covers a generous area and serves the steps that follow.
    private readonly List<(Shield Shield, Vector3 Center, Vector3 Normal, float Half, float Depth)> _shields = new();

    internal Shield ShieldOf(in Segment segment)
    {
        var s = segment.Stamp;
        var middle = (segment.From + s.Center) / 2;
        var half = MathF.Max(s.HalfWidth, s.HalfHeight) + Vector3.Distance(segment.From, s.Center) / 2;
        for (var i = _shields.Count - 1; i >= 0; i--)
        {
            var k = _shields[i];
            if (Vector3.Dot(k.Normal, s.Normal) < 0.98f) continue;
            var away = middle - k.Center;
            var off = Vector3.Dot(away, k.Normal);
            if ((away - k.Normal * off).Length() + half <= k.Half && MathF.Abs(off) + s.Depth <= k.Depth) return k.Shield;
        }
        float wide = MathF.Max(half * 2, 0.3f), deep = s.Depth + 0.15f;
        var shield = Shield.Build(Occluders?.Invoke() ?? Array.Empty<GpuMesh>(), middle, s.Normal, s.Right, s.Up, wide, deep);
        if (_shields.Count >= 24) _shields.RemoveAt(0);
        _shields.Add((shield, middle, s.Normal, wide, deep));
        return shield;
    }
}
