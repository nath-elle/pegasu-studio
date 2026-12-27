using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PegasuStudio;

/// <summary>Painting and stamping the other side of the car, taken as symmetric around its middle.</summary>
public partial class CarView
{
    private bool _mirror, _mirrorReversed;

    private static Vector3 Across(Vector3 v) => new(-v.X, v.Y, v.Z);

    private static Segment Across(in Segment segment)
    {
        var s = segment.Stamp;
        return new Segment(Across(segment.From), s with
        {
            Center = Across(s.Center), Normal = Across(s.Normal), Right = Across(s.Right), Up = Across(s.Up)
        });
    }

    /// <param name="reversed">A true mirror image. Otherwise texts and logos stay readable.</param>
    private Decal Mirrored(Decal decal, bool reversed)
    {
        var image = decal.Shape == Tool.Image;
        var mask = decal.Mask;
        if (mask != null && (reversed || !image))
        {
            var data = new byte[mask.Data.Length];
            for (var y = 0; y < mask.Height; y++)
            for (var x = 0; x < mask.Width; x++)
                data[y * mask.Width + x] = mask.Data[y * mask.Width + mask.Width - 1 - x];
            mask = new ObjectMask(mask.Width, mask.Height, data);
        }
        return decal with
        {
            Center = Across(decal.Center), Normal = Across(decal.Normal), Up = Across(decal.Up), Angle = -decal.Angle,
            Flip = image && reversed ? !decal.Flip : decal.Flip, Mask = mask, Parts = Counterparts(decal.Parts)
        };
    }

    // The parts on the other side that match the chosen ones.
    private int[]? Counterparts(IReadOnlyList<int>? parts)
    {
        if (parts == null || _renderer == null) return null;
        var meshes = _renderer.Meshes;
        return parts.Where(i => i >= 0 && i < meshes.Count).Select(i =>
        {
            var low = new Vector3(-meshes[i].Max.X, meshes[i].Min.Y, meshes[i].Min.Z);
            var high = new Vector3(-meshes[i].Min.X, meshes[i].Max.Y, meshes[i].Max.Z);
            return Enumerable.Range(0, meshes.Count).Where(k => Paintable(meshes[k]))
                .OrderBy(k => Vector3.Distance(meshes[k].Min, low) + Vector3.Distance(meshes[k].Max, high)).DefaultIfEmpty(i).First();
        }).Distinct().ToArray();
    }

    private void CopyAcross(bool reversed)
    {
        CommitDraft();
        if (SelectedDecal is not { } d) return;
        _session.SetObjects(_selectedLayer!, _selectedLayer!.Objects.Append(Mirrored(d, reversed)),
            L.T("Copiar para o outro lado", "Copy to the other side"));
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }
}
