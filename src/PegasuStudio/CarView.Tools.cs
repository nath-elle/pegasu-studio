using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>Paint bucket, blank template and brush strokes that stay editable.</summary>
public partial class CarView
{
    private bool _bucketTint = true, _editableStroke;
    private readonly List<Segment> _strokePath = new();

    // The texture that holds the paint of the body.
    private List<string> BodyTexture() => _renderer == null ? new List<string>()
        : _renderer.Meshes.Where(m => Paintable(m) && m.Material != null)
            .GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(m => (long)m.Mesh.Indices.Length
                * (m.Material!.Shader.Contains("damage") || m.Material.Props.GetValueOrDefault("useDetail") > 0.5f ? 100 : 1)))
            .Select(g => g.Key).Take(1).ToList();

    // Where the surfaces that use a texture lie on it.
    private IEnumerable<(Vector2, Vector2, Vector2)> Triangles(string texture)
    {
        if (_model == null) yield break;
        foreach (var mesh in _model.Meshes)
        {
            if (mesh.MaterialId < 0 || mesh.MaterialId >= _model.Materials.Count
                || !_model.Materials[mesh.MaterialId].Textures.TryGetValue("txDiffuse", out var name)
                || !name.Equals(texture, StringComparison.OrdinalIgnoreCase)) continue;
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
                yield return (mesh.Uvs[mesh.Indices[i]], mesh.Uvs[mesh.Indices[i + 1]], mesh.Uvs[mesh.Indices[i + 2]]);
        }
    }

    // A click fills the part under the mouse, or all the chosen parts when it is one of them.
    private bool BucketDown(Point at)
    {
        if (_renderer == null || Raycast(at, m => m.Diffuse != null) is not { } hit) return false;
        var parts = _chosen.Contains(hit.Mesh) ? _chosen.ToList() : new List<GpuMesh> { hit.Mesh };
        if (_mirror && Counterparts(parts.Select(m => _renderer.Meshes.IndexOf(m)).ToArray()) is { } others)
            parts = parts.Concat(others.Select(i => _renderer.Meshes[i])).Distinct().ToList();
        parts = parts.Where(Paintable).ToList();
        if (parts.Count == 0)
        {
            Ui.Inform(L.T("Esta peça usa uma textura repetida ou transparente, que ainda não dá para pintar.",
                "This part uses a repeated or transparent texture, which cannot be painted yet."));
            return true;
        }
        _session.Begin();
        foreach (var group in parts.GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase))
            if (DocumentFor(group.Key) is { } doc)
                _session.Fill(doc, group.ToList(), _color, (float)_opacity, _bucketTint ? 1 : 0);
        _session.End(ToolName(Tool.Bucket));
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        return true;
    }

    // White body with its shading, as a layer of its own, like the templates of a showroom.
    private void BlankPaint()
    {
        if (_renderer == null) return;
        PaintUp();
        _session.Begin(new Layer { Name = L.T("Base branca", "White base"), Icon = Tool.Bucket, Color = 0xFFFFFFFF });
        foreach (var name in BodyTexture())
            if (DocumentFor(name) is { } doc)
                _session.Fill(doc, _renderer.Meshes.Where(m => name.Equals(m.Diffuse, StringComparison.OrdinalIgnoreCase)).ToList(),
                    Colors.White, 1, 2);
        _session.End(L.T("Pintura em branco", "Blank paint"));
        _changedSinceAutosave = _redraw = true;
        FillLayers();
        FillAdjust();
    }

    // Replaces the stroke just painted by an object with the same shape, seen from its average direction.
    private void StrokeToObject()
    {
        if (_strokePath.Count == 0) return;
        var normal = Vector3.Normalize(_strokePath.Aggregate(Vector3.Zero, (v, s) => v + s.Stamp.Normal));
        var origin = _strokePath.Aggregate(Vector3.Zero, (v, s) => v + s.Stamp.Center) / _strokePath.Count;
        var forward = Vector3.Normalize(-Offset());
        var cameraUp = Vector3.Cross(Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY)), forward);
        var up = cameraUp - normal * Vector3.Dot(cameraUp, normal);
        if (!(up.LengthSquared() > 1e-4f)) return;
        up = Vector3.Normalize(up);
        var right = Vector3.Normalize(Vector3.Cross(up, normal));
        Vector2 Local(Vector3 p) => new(Vector3.Dot(p - origin, right), Vector3.Dot(p - origin, up));
        var lines = _strokePath.Select(s => (A: Local(s.From), B: Local(s.Stamp.Center), Radius: s.Stamp.HalfWidth)).ToList();
        var low = lines.Aggregate(new Vector2(float.MaxValue), (v, l) => Vector2.Min(v, Vector2.Min(l.A, l.B) - new Vector2(l.Radius)));
        var high = lines.Aggregate(new Vector2(float.MinValue), (v, l) => Vector2.Max(v, Vector2.Max(l.A, l.B) + new Vector2(l.Radius)));
        var size = high - low;
        var scale = MathF.Min(2000, 2048 / MathF.Max(size.X, size.Y)); // picture pixels per metre
        int width = Math.Max(1, (int)(size.X * scale)), height = Math.Max(1, (int)(size.Y * scale));
        var data = new byte[width * height * 4];
        Array.Fill(data, (byte)255);
        for (var i = 3; i < data.Length; i += 4) data[i] = 0;
        foreach (var (a, b, radius) in lines)
        {
            Vector2 p0 = (a - low) * scale, p1 = (b - low) * scale;
            var r = radius * scale;
            var soft = MathF.Max((1 - (float)_hardness) * r, 1);
            var sweep = p1 - p0;
            var length = sweep.LengthSquared();
            int left = Math.Max(0, (int)(MathF.Min(p0.X, p1.X) - r)), last = Math.Min(width - 1, (int)(MathF.Max(p0.X, p1.X) + r) + 1);
            int bottom = Math.Max(0, (int)(MathF.Min(p0.Y, p1.Y) - r)), top = Math.Min(height - 1, (int)(MathF.Max(p0.Y, p1.Y) + r) + 1);
            for (var y = bottom; y <= top; y++)
            for (var x = left; x <= last; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var along = length > 0 ? Math.Clamp(Vector2.Dot(p - p0, sweep) / length, 0, 1) : 1;
                var cover = Math.Clamp((r - Vector2.Distance(p, p0 + sweep * along)) / soft, 0, 1);
                var at = ((height - 1 - y) * width + x) * 4 + 3;
                data[at] = Math.Max(data[at], (byte)(cover * 255 + 0.5f));
            }
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, data, width * 4)));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        var file = memory.ToArray();
        var id = "~/.textos/traco " + Convert.ToHexString(SHA256.HashData(file), 0, 4) + ".png";
        try
        {
            var path = AssetLibrary.PathOf(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return; }
        AssetLibrary.Put(new Picture(id, file, new Pixels(width, height, data)));

        _session.GoTo(_session.Position - 1); // the painted stroke gives way to the object
        var middle = (low + high) / 2;
        AddObjects(new Decal
        {
            Name = L.T("Traço", "Stroke"), Shape = Tool.Image, Asset = id, Color = Argb(_color), Tint = 2, Opacity = (float)_opacity,
            Center = origin + right * middle.X + up * middle.Y, Normal = normal, Up = up,
            Width = width / scale, Height = height / scale, Front = Settings.Current.FrontOnly, Camera = true,
            Parts = _isolate ? _chosen.Select(m => _renderer!.Meshes.IndexOf(m)).ToArray() : null
        }, L.T("Traço", "Stroke"));
    }
}
