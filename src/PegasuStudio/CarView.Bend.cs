using System;
using System.Collections.Generic;

namespace PegasuStudio;

/// <summary>Curved stamps.</summary>
public partial class CarView
{
    private readonly List<(string Id, float Bend, int Largest, Picture Picture)> _bent = new();

    // The picture of a stamp as it goes on the car.
    private Picture? PictureOf(string? id, float bend, int largest = 4096)
    {
        if (id == null || AssetLibrary.Get(id) is not { } source) return null;
        if (MathF.Abs(bend) < 1) return source;
        foreach (var known in _bent)
            if (known.Id == id && known.Bend == bend && known.Largest == largest) return known.Picture;
        var made = Bender.Make(source, bend, largest);
        _bent.Add((id, bend, largest, made));
        if (_bent.Count > 10)
        {
            _renderer?.Forget(_bent[0].Picture);
            _bent.RemoveAt(0);
        }
        return made;
    }

    // Curving changes the box around the picture; the picture itself keeps its size on the car.
    private void SetBend(float degrees)
    {
        if (Adjusting)
        {
            Edit(d =>
            {
                if (d.Asset == null || AssetLibrary.Get(d.Asset) is not { } flat) return d;
                var (oldWidth, oldHeight) = Bender.Size(flat.Width, flat.Height, d.Bend);
                var (width, height) = Bender.Size(flat.Width, flat.Height, degrees);
                return d with { Bend = degrees, Width = (float)(d.Width * width / oldWidth), Height = (float)(d.Height * height / oldHeight) };
            }, false);
            return;
        }
        if (_tool != Tool.Image || _asset == null || AssetLibrary.Get(_asset) is not { } source) return;
        var before = Bender.Size(source.Width, source.Height, _bend).Height;
        _size = Math.Clamp(_size * Bender.Size(source.Width, source.Height, degrees).Height / before, 0.001, 20);
        _bend = degrees;
        _picture = PictureOf(_asset, _bend, 2048);
        _redraw = true;
    }
}
