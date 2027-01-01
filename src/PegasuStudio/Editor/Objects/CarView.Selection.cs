using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace PegasuStudio;

public partial class CarView
{
    // ---------- selecting and moving ----------

    // Topmost object under a point of the car.
    private (Layer Layer, int Index)? Find(in Hit hit)
    {
        var part = _renderer!.Meshes.IndexOf(hit.Mesh);
        for (var l = _session.Layers.Count - 1; l >= 0; l--)
        {
            var layer = _session.Layers[l];
            if (!layer.Visible) continue;
            for (var i = layer.Objects.Count - 1; i >= 0; i--)
            {
                var decal = layer.Objects[i];
                if (!decal.Visible || (decal.Parts != null && !decal.Parts.Contains(part))) continue;
                var s = decal.ToStamp();
                var d = hit.Point - s.Center;
                if (MathF.Abs(Vector3.Dot(d, s.Normal)) > s.Depth || MathF.Abs(Vector3.Dot(hit.Normal, s.Normal)) < 0.15f) continue;
                float x = Vector3.Dot(d, s.Right), y = Vector3.Dot(d, s.Up);
                if (s.Distance(x, y) > 0.005f) continue;
                // Parts that were erased or cut away cannot be clicked.
                if (decal.Mask != null && decal.Mask.Sample(x / decal.Width + 0.5f, y / decal.Height + 0.5f) < 0.1f) continue;
                return (layer, i);
            }
        }
        return null;
    }

    private void Select(Layer layer, int index)
    {
        CommitDraft();
        _paintLayer = null;
        if (_chosenLayer != layer) _chosenLayer = null;
        _selectedLayer = layer;
        _selectedIndex = index;
        _session.Active = _session.Layers.IndexOf(layer);
        _redraw = true;
        LoadWords();
        FillLayers();
        FillAdjust();
        ShowAdjust(true);
    }

    private void Deselect()
    {
        CommitDraft();
        _selectedLayer = null;
        _paintLayer = null;
        _preview.Active = false;
        _redraw = true;
        FillLayers();
        FillAdjust();
        ShowAdjust(false);
    }

    private void ShowAdjust(bool on)
    {
        if (_panels.TryGetValue("adjust", out var panel) && panel.State.Open != on) panel.SetOpen(on);
    }

    // The top layer with brush paint or fill at a point of the car.
    private Layer? PaintAt(in Hit hit)
    {
        if (!_session.Documents.TryGetValue(hit.Mesh.Diffuse!, out var doc)) return null;
        var x = PaintDocument.Wrap((int)MathF.Floor(hit.Uv.X * doc.Width), doc.Width);
        var y = PaintDocument.Wrap((int)MathF.Floor(hit.Uv.Y * doc.Height), doc.Height);
        for (var l = _session.Layers.Count - 1; l >= 0; l--)
        {
            var layer = _session.Layers[l];
            if (!layer.Visible) continue;
            foreach (var buffers in new[] { layer.Top, layer.Data })
                if (buffers.TryGetValue(doc.TextureName, out var data) && data.Alpha(x, y) > 16) return layer;
        }
        return null;
    }

    private void PickPaint(Layer layer)
    {
        CommitDraft();
        _selectedLayer = null;
        _paintLayer = layer;
        _session.Active = _session.Layers.IndexOf(layer);
        _redraw = true;
        FillLayers();
        FillAdjust();
        ShowAdjust(true);
    }

    // Press with the adjust tool: choose an object and get ready to drag it.
    private bool Grab(Point at)
    {
        CommitDraft();
        _handle = Handle.None;
        _snappedX = _snappedY = false;
        if (GrabHandle(at)) return true;
        if (Raycast(at, m => m.Diffuse != null) is not { } hit)
        {
            // Off the car: lets go of what was chosen.
            if (SelectedDecal != null || _paintLayer != null) Deselect();
            return false;
        }
        if (Find(hit) is not { } found)
        {
            if (PaintAt(hit) is { } paint && paint != _paintLayer) PickPaint(paint);
            else Deselect();
            return true;
        }
        // A second click on the same object lets go of it.
        _reclick = SelectedDecal != null && found.Layer == _selectedLayer && found.Index == _selectedIndex;
        Select(found.Layer, found.Index);
        _grab = SelectedDecal!.Center - hit.Point;
        _dragFrom = at;
        _dragging = true;
        _moved = false;
        return true;
    }

    private void DragObject(Point at)
    {
        if (!_moved && (at - _dragFrom).Length < 3) return;
        _moved = true;
        if (_handle != Handle.None) { DragHandle(at); return; }
        if (SelectedDecal is not { } current) return;
        bool Under(GpuMesh m) => current.Parts == null ? Paintable(m) : current.Parts.Contains(_renderer!.Meshes.IndexOf(m));
        if (Raycast(at, Under) is not { } hit) return;
        var (normal, cameraUp) = SurfaceFrame(hit);
        if (current.Camera) normal = current.Normal;
        var up = current.Up - normal * Vector3.Dot(current.Up, normal);
        up = up.LengthSquared() < 0.01f ? cameraUp : Vector3.Normalize(up);
        var offset = _grab - normal * Vector3.Dot(_grab, normal);
        _draft = current with { Center = Snapped(hit.Point + offset, normal, up), Normal = normal, Up = up };
        Lift();
        _redraw = true;
    }

    // Draws the pending change into the texture, as one history step.
    private void CommitDraft()
    {
        _settle.Stop();
        if (_draft is not { } draft) return;
        _draft = null;
        _redraw = true;
        var lifted = _session.Lifted;
        _session.Lifted = null;
        if (!Selected || draft == _selectedLayer!.Objects[_selectedIndex])
        {
            if (lifted is { } back) _session.Refresh(back.Layer);
            return;
        }
        var list = _selectedLayer.Objects.ToList();
        list[_selectedIndex] = draft;
        SyncPair(list, _selectedIndex);
        _session.SetObjects(_selectedLayer, list, L.T("Ajustar ", "Adjust ") + draft.Name);
        _changedSinceAutosave = true;
        FillLayers();
        FillAdjust();
    }

    // Changes the selected object. Without "now", quick repeats join into one history step.
    private void Edit(Func<Decal, Decal> change, bool now)
    {
        if (SelectedDecal is not { } decal) return;
        _draft = change(decal);
        _redraw = true;
        if (now) CommitDraft();
        else { Lift(); _settle.Stop(); _settle.Start(); }
        FillAdjust();
    }

    // At rest the handles mark the object; while it changes, its picture shows without a border on the surface.
    private BrushPreview SelectionPreview() => _draft == null || SelectedDecal is not { } d ? default : new BrushPreview
    {
        Active = true,
        Stamp = d.ToStamp(),
        NoEdge = true,
        Picture = LivePicture(d),
        Opacity = d.Opacity,
        Flip = d.Flip,
        Tint = d.Tint,
        Color = new Vector3((d.Color >> 16) & 255, (d.Color >> 8) & 255, d.Color & 255) / 255
    };

    private void Nudge(int x, int y, bool fast = false)
    {
        var step = (float)(_step / 1000) * (fast ? 10 : 1);
        Edit(d =>
        {
            var right = Vector3.Normalize(Vector3.Cross(d.Up, d.Normal));
            return d with { Center = d.Center + (right * x + d.Up * y) * step };
        }, false);
    }

    private void DuplicateSelected()
    {
        CommitDraft();
        if (SelectedDecal is not { } d) return;
        var right = Vector3.Normalize(Vector3.Cross(d.Up, d.Normal));
        var copy = d with { Center = d.Center + (right - d.Up) * MathF.Min(0.05f, d.Width / 4), Pair = null, Loose = false };
        var list = _selectedLayer!.Objects.ToList();
        if (PartnerOf(list, _selectedIndex) >= 0 && !d.Loose)
        {
            copy = copy with { Pair = Guid.NewGuid().ToString("N") };
            list.Add(copy);
            list.Add(Mirrored(copy));
        }
        else list.Add(copy);
        _session.SetObjects(_selectedLayer!, list, L.T("Duplicar", "Duplicate"));
        _selectedIndex = list.IndexOf(copy);
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }

    private void DeleteSelected()
    {
        CommitDraft();
        if (!Selected) return;
        var list = _selectedLayer!.Objects.ToList();
        var partner = list[_selectedIndex].Loose ? -1 : PartnerOf(list, _selectedIndex);
        list.RemoveAt(_selectedIndex);
        if (partner >= 0) list.RemoveAt(partner > _selectedIndex ? partner - 1 : partner);
        var label = L.T("Apagar objeto", "Delete object");
        // A layer that only held this object goes with it; undo brings both back.
        if (list.Count == 0 && _session.Layers.Count > 1 && !_selectedLayer.Data.Values.Any(m => m.Painted())
            && !_selectedLayer.Top.Values.Any(m => m.Painted()))
        {
            _session.Active = _session.Layers.IndexOf(_selectedLayer);
            _session.RemoveActive(label);
        }
        else _session.SetObjects(_selectedLayer, list, label);
        _selectedLayer = null;
        _preview.Active = false;
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
        ShowAdjust(false);
    }
}
