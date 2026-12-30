using System;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Input;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

/// <summary>Paint bucket, blank template and brush strokes that stay editable.</summary>
public partial class CarView
{
    private bool _bucketTint, _editableStroke;
    private readonly List<Segment> _strokePath = new();

    // The texture that holds the paint of the body.
    private List<string>? _body;          // the paint of the car, biggest first
    private HashSet<string> _sharp = new(StringComparer.OrdinalIgnoreCase); // textures worth the full resolution

    private List<string> BodyTexture()
    {
        FindBody();
        return _body ?? new List<string>();
    }

    // The body paint is what is seen from outside, wherever the interior has more triangles or the same shader.
    private void FindBody()
    {
        if (_body != null || _renderer == null) return;
        var all = _renderer.Meshes;
        if (all.Count == 0) return;
        var low = all.Aggregate(new Vector3(float.MaxValue), (v, m) => Vector3.Min(v, m.Min));
        var high = all.Aggregate(new Vector3(float.MinValue), (v, m) => Vector3.Max(v, m.Max));
        var centre = (low + high) / 2;
        var size = high - low;
        var half = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) / 2 + 0.1f;
        var sides = new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitY };
        var seen = sides.AsParallel().AsOrdered().Select(n =>
        {
            var up = MathF.Abs(n.Y) > 0.5f ? Vector3.UnitZ : Vector3.UnitY;
            return Shield.Build(all, centre, n, Vector3.Cross(up, n), up, half, half);
        }).ToArray();

        // Textures that the skins of the car replace are the ones meant to be painted.
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var skins = Path.Combine(_folder, "skins");
            if (Directory.Exists(skins))
                foreach (var skin in Directory.GetDirectories(skins))
                    if (!File.Exists(Path.Combine(skin, "pegasu.skin")))
                        foreach (var file in Directory.GetFiles(skin))
                            replaced.Add(Path.GetFileName(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }

        var found = new List<(string Name, double Score, bool Likely, double Area)>();
        foreach (var group in all.Where(m => Paintable(m) && m.Material != null).GroupBy(m => m.Diffuse!, StringComparer.OrdinalIgnoreCase))
        {
            double area = 0;
            foreach (var gpu in group)
            {
                var mesh = gpu.Mesh;
                for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
                {
                    int ia = mesh.Indices[i], ib = mesh.Indices[i + 1], ic = mesh.Indices[i + 2];
                    Vector3 a = mesh.Positions[ia], b = mesh.Positions[ib], c = mesh.Positions[ic];
                    var normal = Vector3.Normalize(mesh.Normals[ia] + mesh.Normals[ib] + mesh.Normals[ic]);
                    var middle = (a + b + c) / 3;
                    for (var k = 0; k < sides.Length; k++)
                        if (Vector3.Dot(normal, sides[k]) > 0.5f && !seen[k].Hidden(middle))
                        {
                            area += Vector3.Cross(b - a, c - a).Length() / 2;
                            break;
                        }
                }
            }
            var damage = group.Any(m => m.Material!.Shader.Contains("damage", StringComparison.OrdinalIgnoreCase));
            var named = group.Key.ToLowerInvariant();
            var inSkins = replaced.Contains(Path.GetFileName(group.Key));
            var score = area * (inSkins ? 5 : 1) * (damage ? 3 : 1)
                * (group.Any(m => m.Material!.Props.GetValueOrDefault("useDetail") > 0.5f) ? 2 : 1)
                * (Regex.IsMatch(named, "skin|body|paint|livery|carpaint") ? 2 : 1)
                * (Regex.IsMatch(named, "interior|cockpit|(?<![a-z])int(?![a-z])|glass|tyre|tire|(?<![a-z])rim|wheel|light|engine|chassis|carbon|plate|badge|seat|dash") ? 0.15 : 1);
            found.Add((group.Key, score, inSkins || damage, area));
        }
        var best = found.Count == 0 ? 0 : found.Max(f => f.Score);
        _body = found.OrderByDescending(f => f.Score)
            .Where(f => f.Score > 0 && (f.Score >= best || (f.Likely && f.Score >= best * 0.25)))
            .Select(f => f.Name).ToList();
        if (_body.Count == 0 && found.Count > 0) _body.Add(found[0].Name);
        // Only textures hidden inside the car are painted in less detail.
        _sharp = new HashSet<string>(found.Where(f => f.Likely || f.Area > 0.02).Select(f => f.Name).Concat(_body),
            StringComparer.OrdinalIgnoreCase);
    }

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

    // Like a showroom template: a new skin folder where the paint of the car is plain white, nothing on it.
    private void GenerateTemplate()
    {
        if (_renderer == null || _model == null) return;
        PaintUp();
        var body = BodyTexture();
        if (body.Count == 0)
        {
            Ui.Inform(L.T("Não achei a textura da lataria deste carro.", "Could not find the paint texture of this car."));
            return;
        }
        // Asked before anything is created: the new skin takes the place of what is on screen.
        if (HasUnsavedWork && !Ui.Unattended && MessageBox.Show(L.T("Descartar a pintura que não foi salva?", "Discard the unsaved painting?"),
                "PEGASU Studio", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        var skins = Path.Combine(_folder, "skins");
        var name = "pegasu_template";
        for (var i = 2; Directory.Exists(Path.Combine(skins, name)); i++) name = $"pegasu_template_{i}";

        // Logos some cars keep on a separate see-through sheet are emptied too.
        var sheets = _renderer.Meshes.Where(m => m.Kind != 0 && m.Diffuse != null
                && Regex.IsMatch(m.Diffuse, "decal|sticker|sponsor|logo|number|livery", RegexOptions.IgnoreCase))
            .Select(m => m.Diffuse!).Distinct(StringComparer.OrdinalIgnoreCase).Where(t => !body.Contains(t)).ToList();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var textures = new List<(string, int, int, bool[]?)>();
            foreach (var (texture, white) in body.Select(t => (t, true)).Concat(sheets.Select(t => (t, false))))
            {
                var file = SkinFolder == null ? null : Path.Combine(SkinFolder, Path.GetFileName(texture));
                var image = file != null && File.Exists(file) ? Pixels.Decode(File.ReadAllBytes(file))
                    : _model.Textures.TryGetValue(texture, out var data) ? Pixels.Decode(data) : null;
                int width = image?.Width ?? 2048, height = image?.Height ?? 2048;
                textures.Add((texture, width, height, white ? Islands(texture, width, height) : null));
            }
            SkinFiles.Blank(_folder, name, textures);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            MessageBox.Show(e.Message, L.T("Não foi possível criar a skin", "Could not create the skin"));
            return;
        }
        finally { Mouse.OverrideCursor = null; }
        _car.Skins.Add(name);
        _session.Unsaved = false; // already answered above
        ChangeSkin(name);
        _folderName.Text = name; // saving keeps working on this new skin
        Ui.Inform(L.T($"Skin nova em branco criada na pasta “{name}”.", $"New blank skin created in the folder “{name}”."));
    }

    // The texels of a texture that some part of the car shows, grown a little so edges stay white from far away.
    private bool[] Islands(string texture, int width, int height)
    {
        var used = new bool[width * height];
        var grow = Math.Max(2f, Math.Max(width, height) / 512f);
        var size = new Vector2(width, height);
        foreach (var gpu in _renderer!.Meshes.Where(m => string.Equals(m.Diffuse, texture, StringComparison.OrdinalIgnoreCase)))
        {
            var mesh = gpu.Mesh;
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                Vector2 a = mesh.Uvs[mesh.Indices[i]] * size, b = mesh.Uvs[mesh.Indices[i + 1]] * size, c = mesh.Uvs[mesh.Indices[i + 2]] * size;
                var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (!(MathF.Abs(area) > 1e-6f)) continue;
                int left = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - grow), right = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X)) + grow);
                int top = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - grow), bottom = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + grow);
                if (right - left > width * 2 || bottom - top > height * 2) continue;
                var ea = -grow * Vector2.Distance(b, c) / MathF.Abs(area);
                var eb = -grow * Vector2.Distance(c, a) / MathF.Abs(area);
                var ec = -grow * Vector2.Distance(a, b) / MathF.Abs(area);
                for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    var wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area;
                    var wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                    if (wa < ea || wb < eb || 1 - wa - wb < ec) continue;
                    used[PaintDocument.Wrap(y, height) * width + PaintDocument.Wrap(x, width)] = true;
                }
            }
        }
        return used;
    }

    // Replaces the stroke just painted by an object with the same shape, seen from its average direction.
    private void StrokeToObject(string? called = null, (Vector3 A, Vector3 M, Vector3 B)? curve = null)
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
        var label = called ?? L.T("Traço", "Stroke");
        var center = origin + right * middle.X + up * middle.Y;
        // The points of a line, measured on the object: they follow it when it is moved, resized or turned.
        float[]? points = null;
        if (curve is { } c)
        {
            float X(Vector3 p) => Vector3.Dot(p - center, right) / (width / scale);
            float Y(Vector3 p) => Vector3.Dot(p - center, up) / (height / scale);
            points = new[] { X(c.A), Y(c.A), X(c.M), Y(c.M), X(c.B), Y(c.B), (float)_size / (height / scale) };
        }
        AddObjects(new Decal
        {
            Name = label, Curve = points, Fx = PendingFx, Shape = Tool.Image, Asset = id, Color = Argb(_color), Tint = 2, Opacity = (float)_opacity,
            Center = center, Normal = normal, Up = up,
            Width = width / scale, Height = height / scale, Front = Settings.Current.FrontOnly, Camera = true,
            Parts = _isolate ? _chosen.Select(m => _renderer!.Meshes.IndexOf(m)).ToArray() : null
        }, label);
    }
}
