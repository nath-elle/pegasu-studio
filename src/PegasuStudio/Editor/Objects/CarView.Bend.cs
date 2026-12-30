using System;
using System.Collections.Generic;

namespace PegasuStudio;

/// <summary>Curved stamps.</summary>
public partial class CarView
{
    private readonly List<(string Id, Look Look, int Largest, Picture Picture)> _made = new();
    private Look _look;                      // curve and adjustments of the next stamp

    // The picture of a stamp as it goes on the car.
    private Picture? PictureOf(string? id, Look look, int largest = 4096)
    {
        if (id == null || AssetLibrary.Get(id) is not { } source) return null;
        var curved = MathF.Abs(look.Bend) >= 1;
        if (!curved && !look.Colours) return source;
        foreach (var known in _made)
            if (known.Id == id && known.Look == look && known.Largest == largest) return known.Picture;
        var made = look.Colours ? Adjuster.Make(source, look, largest) : source;
        if (curved) made = Bender.Make(made, look.Bend, largest);
        _made.Add((id, look, largest, made));
        if (_made.Count > 10)
        {
            _renderer?.Forget(_made[0].Picture);
            _made.RemoveAt(0);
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
        var before = Bender.Size(source.Width, source.Height, _look.Bend).Height;
        _size = Math.Clamp(_size * Bender.Size(source.Width, source.Height, degrees).Height / before, 0.001, 20);
        _look = _look with { Bend = degrees };
        _picture = PictureOf(_asset, _look, 2048);
        _redraw = true;
    }
}
