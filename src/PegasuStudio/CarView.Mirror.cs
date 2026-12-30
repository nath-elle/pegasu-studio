using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Controls;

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

    // The copy for the other side. Unless it is a true mirror image, texts and logos stay readable and,
    // by default, look the same from their side: same tilt.
    private Decal Mirrored(Decal decal)
    {
        var image = decal.Shape == Tool.Image;
        var mask = decal.Mask;
        if (mask != null && (decal.Reversed || !image))
        {
            var data = new byte[mask.Data.Length];
            for (var y = 0; y < mask.Height; y++)
            for (var x = 0; x < mask.Width; x++)
                data[y * mask.Width + x] = mask.Data[y * mask.Width + mask.Width - 1 - x];
            mask = new ObjectMask(mask.Width, mask.Height, data);
        }
        var up = Across(decal.Up);
        if (image && !decal.Reversed && !decal.Follow)
        {
            // The part of the tilt that leans sideways is turned around, so both sides look alike on screen.
            var normal = Vector3.Normalize(decal.Normal);
            var level = MathF.Abs(normal.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitZ;
            level = Vector3.Normalize(level - normal * Vector3.Dot(level, normal));
            var side = Vector3.Cross(level, normal);
            // Seen from the other side the sideways direction is reversed, so its part changes sign before mirroring.
            up = Across(level * Vector3.Dot(decal.Up, level) - side * Vector3.Dot(decal.Up, side));
        }
        return decal with
        {
            Center = Across(decal.Center), Normal = Across(decal.Normal), Up = up,
            Angle = !image || decal.Reversed || decal.Follow ? -decal.Angle : decal.Angle,
            Flip = image && decal.Reversed ? !decal.Flip : decal.Flip,
            Fx = !image || decal.Reversed ? decal.Fx?.Mirrored() : decal.Fx, Mask = mask, Parts = Counterparts(decal.Parts)
        };
    }

    private static int PartnerOf(IReadOnlyList<Decal> list, int index)
    {
        if (list[index].Pair is not { } pair) return -1;
        for (var i = 0; i < list.Count; i++)
            if (i != index && list[i].Pair == pair) return i;
        return -1;
    }

    // The other half of a linked pair follows this one.
    private void SyncPair(List<Decal> list, int index)
    {
        if (list[index].Loose || PartnerOf(list, index) is not (>= 0 and var other)) return;
        list[other] = Mirrored(list[index]) with { Name = list[index].Name };
    }

    // Links or unlinks a pair; linking again brings the other half to this one.
    private void ToggleLink(Layer layer, int index)
    {
        CommitDraft();
        if (!_session.Layers.Contains(layer) || index >= layer.Objects.Count) return;
        var list = layer.Objects.ToList();
        var other = PartnerOf(list, index);
        if (other < 0) return;
        var loose = !list[index].Loose;
        list[index] = list[index] with { Loose = loose };
        list[other] = list[other] with { Loose = loose };
        SyncPair(list, index);
        _session.SetObjects(layer, list, loose ? L.T("Separar o par", "Unlink the pair") : L.T("Juntar o par", "Link the pair"));
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }

    // Changes how a pair relates: same tilt, or tilt that follows the car.
    private void ToggleFollow()
    {
        if (SelectedDecal is { } d) Edit(o => o with { Follow = !d.Follow }, true);
    }

    private readonly WrapPanel _pairRow = new();

    private void FillPair(Decal? decal)
    {
        _pairRow.Children.Clear();
        _editText.Visibility = decal?.Text != null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        _editText.Children.Clear();
        _editCurve.Children.Clear();
        if (decal?.Curve != null) _editCurve.Children.Add(Ui.Button(L.T("Editar curva", "Edit curve"), EditCurve, true,
            L.T("Volta aos três pontos da linha. Enter aplica, Esc desfaz.", "Back to the three points of the line. Enter applies, Esc undoes.")));
        if (decal?.Text != null) _editText.Children.Add(Ui.Button(L.T("Editar texto", "Edit text"), OpenWords, true));
        if (decal == null || !Selected || PartnerOf(_selectedLayer!.Objects, _selectedIndex) < 0) return;
        _pairRow.Children.Add(Ui.Button(decal.Loose ? L.T("Separados", "Unlinked") : L.T("Vinculados", "Linked"),
            () => ToggleLink(_selectedLayer!, _selectedIndex), !decal.Loose,
            L.T("Vinculados: mover, redimensionar, recortar e apagar vale para os dois lados", "Linked: changes apply to both sides")));
        if (decal.Shape == Tool.Image && !decal.Reversed && !decal.Loose)
            _pairRow.Children.Add(Ui.Button(decal.Follow ? L.T("Inclina com o carro", "Tilt follows car") : L.T("Mesma inclinação", "Same tilt"),
                ToggleFollow, false, L.T("Como o outro lado inclina: igual a este, ou espelhado para acompanhar as linhas do carro",
                    "How the other side tilts: like this one, or mirrored to follow the lines of the car")));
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
        var list = _selectedLayer!.Objects.ToList();
        var mine = d with { Pair = Guid.NewGuid().ToString("N"), Loose = false, Reversed = reversed };
        list[_selectedIndex] = mine;
        list.Add(Mirrored(mine));
        _session.SetObjects(_selectedLayer, list, L.T("Copiar para o outro lado", "Copy to the other side"));
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }
}
