using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PegasuStudio;

public partial class CarView
{
    // White shading texture tinted black by the detail texture, as in a black car.
    private static void CheckEdges(Action<bool, string> check)
    {
        var white = Enumerable.Range(0, 16 * 16 * 4).Select(i => i % 4 == 3 ? (byte)0 : (byte)255).ToArray();
        var black = Enumerable.Range(0, 4 * 4 * 4).Select(i => i % 4 == 3 ? (byte)255 : (byte)0).ToArray();
        var doc = new PaintDocument("t", new Pixels(16, 16, white), new Pixels(4, 4, black), 1);
        var layer = new Layer();
        var data = new byte[16 * 16 * 4];
        for (var i = 0; i < 16 * 8; i++) (data[i * 4 + 2], data[i * 4 + 3]) = (255, 255);
        layer.Data["t"] = TileMap.From(16, 16, data);
        doc.Compose(new Int32Rect(0, 0, 16, 16), new[] { layer });
        var texels = Enumerable.Range(0, 16 * 16).ToArray();
        check(texels.All(i => doc.Composed[i * 4 + 3] == 255 && doc.Composed[i * 4] == 0 && doc.Composed[i * 4 + 1] == 0)
            && doc.Composed[2] == 255 && doc.Composed[16 * 15 * 4 + 2] == 0, "no pale edge over tinted paint");
    }

    private static void CheckSharpness(Action<bool, string> check)
    {
        // Enlarged: a hard edge stays narrower than plain smoothing would leave it (64 at this point).
        var step = new byte[] { 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255 };
        var edge = new Picture("edge", step, new Pixels(4, 1, step));
        edge.Sample(1.75f / 4, 0.5f, 0.01f, 0.04f, out var b, out _, out _, out var a);
        check(b < 58 && a == 255, $"enlarged picture stays crisp ({b:0})");

        // No line beside the edge: just inside the dark side it stays dark, just inside the light side light.
        var wide = new byte[] { 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255 };
        var halo = new Picture("halo", wide, new Pixels(4, 1, (byte[])wide.Clone()));
        halo.Sample(1.2f / 4, 0.5f, 0.01f, 0.04f, out var dark, out _, out _, out _);
        halo.Sample(2.8f / 4, 0.5f, 0.01f, 0.04f, out var lit, out _, out _, out _);
        check(dark == 0 && lit == 255, $"no halo beside edges ({dark:0} {lit:0})");

        // Reduced: fine stripes become their average instead of jagged patterns.
        var stripes = Enumerable.Range(0, 64 * 64 * 4).Select(i => i % 4 == 3 || i / 4 % 2 == 0 ? (byte)255 : (byte)0).ToArray();
        var fine = new Picture("fine", stripes, new Pixels(64, 64, stripes));
        fine.Sample(0.31f, 0.5f, 0.2f, 0.2f, out b, out _, out _, out _);
        check(b > 100 && b < 155, $"reduced picture stays smooth ({b:0})");

        // Shading of a tinted texture does not darken the chosen colour where the paint is lit.
        var gray = Enumerable.Range(0, 16 * 16 * 4).Select(i => i % 4 == 3 ? (byte)0 : (byte)180).ToArray();
        var black = Enumerable.Range(0, 4 * 4 * 4).Select(i => i % 4 == 3 ? (byte)255 : (byte)0).ToArray();
        var doc = new PaintDocument("t", new Pixels(16, 16, gray), new Pixels(4, 4, black), 1);
        var layer = new Layer();
        var data = new byte[16 * 16 * 4];
        for (var i = 0; i < 16 * 16; i++) (data[i * 4 + 2], data[i * 4 + 3]) = (240, 255);
        layer.Data["t"] = TileMap.From(16, 16, data);
        doc.Compose(new Int32Rect(0, 0, 16, 16), new[] { layer });
        check(doc.Composed[2] == 240, $"colour kept on shaded paint ({doc.Composed[2]})");
    }

    private static void CheckCompression(Action<bool, string> check)
    {
        // A texture of the size the program really saves: reading it back used to end the program.
        var big = new byte[2048 * 2048 * 4];
        Array.Fill(big, (byte)200);
        var read = Bc7.Decode(Bc7.Encode(new Pixels(2048, 2048, big)), 0, 2048, 2048);
        check(read != null && read.Data[^2] == 200, "large compressed texture is read back");

        // Gradient, hard edges and two alpha levels, opaque in the upper half.
        var data = new byte[64 * 64 * 4];
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            var at = (y * 64 + x) * 4;
            (data[at], data[at + 1], data[at + 2]) = x / 10 % 2 == 0 ? ((byte)(x * 4), (byte)(y * 4), (byte)200) : ((byte)250, (byte)250, (byte)250);
            data[at + 3] = (byte)(y < 32 ? 255 : y * 2);
        }
        var packed = Bc7.Encode(new Pixels(64, 64, data));
        var back = Bc7.Decode(packed, 0, 64, 64);
        var error = back == null ? 999 : data.Zip(back.Data).Average(p => Math.Abs(p.First - p.Second));
        check(packed.Length == 64 * 64 && error < 4, $"compression keeps the picture (mean difference {error:0.00})");
        var opposite = Enumerable.Range(0, 16).SelectMany(i => i % 2 == 0 ? new byte[] { 0, 0, 255, 255 } : new byte[] { 0, 255, 0, 255 }).ToArray();
        var both = Bc7.Decode(Bc7.Encode(new Pixels(4, 4, opposite)), 0, 4, 4);
        check(both != null && opposite.Zip(both.Data).All(p => Math.Abs(p.First - p.Second) <= 3), "opposite colours survive");
        check(back != null && Enumerable.Range(0, 64 * 32).All(i => back.Data[i * 4 + 3] == 255), "opaque stays opaque");
    }

    // Imports images, places one on the car and changes it.
    private async Task ObjectTest(string folder, Point centre, Action<bool, string> check)
    {
        var sources = Path.Combine(folder, "pictures", "inner");
        Directory.CreateDirectory(sources);
        // Left half yellow, right half fully transparent green: the green must never show.
        var bgra = new byte[64 * 32 * 4];
        for (var i = 0; i < 64 * 32; i++)
        {
            var half = i % 64 < 32;
            (bgra[i * 4 + 1], bgra[i * 4 + 2], bgra[i * 4 + 3]) = half ? ((byte)220, (byte)255, (byte)255) : ((byte)255, (byte)0, (byte)0);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 32, 96, 96, PixelFormats.Bgra32, null, bgra, 256)));
        using (var file = File.Create(Path.Combine(sources, "sticker.png"))) encoder.Save(file);

        // 2x1 TGA, 24 bit: blue then white.
        File.WriteAllBytes(Path.Combine(sources, "two.tga"), new byte[]
            { 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 1, 0, 24, 0x20, 255, 0, 0, 255, 255, 255 });
        // 2x1 PSD, RGB, uncompressed: red then green (one plane per channel).
        File.WriteAllBytes(Path.Combine(sources, "two.psd"), new byte[]
        {
            (byte)'8', (byte)'B', (byte)'P', (byte)'S', 0, 1, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 1, 0, 0, 0, 2, 0, 8, 0, 3,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 0, 0, 255, 0, 0
        });
        File.WriteAllText(Path.Combine(sources, "notes.txt"), "not an image");

        var (added, ignored) = AssetLibrary.Import(new[] { Path.Combine(folder, "pictures") }, true);
        check(added == 3 && ignored == 1, $"folder imported ({added} added, {ignored} skipped)");
        var tga = ImageFiles.Load(File.ReadAllBytes(Path.Combine(sources, "two.tga")), ".tga");
        check(tga != null && tga.Data[0] == 255 && tga.Data[2] == 0 && tga.Data[6] == 255, "TGA read");
        var psd = ImageFiles.Load(File.ReadAllBytes(Path.Combine(sources, "two.psd")), ".psd");
        check(psd != null && psd.Data[2] == 255 && psd.Data[5] == 255 && psd.Data[4] == 0, "PSD read");

        // A picture as large as a real photo, read the same ways the editor reads it.
        var big = new byte[3000 * 2000 * 4];
        Array.Fill(big, (byte)255);
        var photo = new PngBitmapEncoder();
        photo.Frames.Add(BitmapFrame.Create(BitmapSource.Create(3000, 2000, 96, 96, PixelFormats.Bgra32, null, big, 12000)));
        var photos = Path.Combine(folder, "photos");
        Directory.CreateDirectory(photos);
        using (var file = File.Create(Path.Combine(photos, "photo.png"))) photo.Save(file);
        AssetLibrary.Import(new[] { photos }, true);
        var thumbnail = await Task.Run(() => AssetLibrary.Thumbnail("~/photos/photo.png", 72));
        var loaded = await Task.Run(() => AssetLibrary.Get("~/photos/photo.png"));
        check(thumbnail != null && loaded != null && loaded.Levels.Count > 10, "large picture loaded");

        check(Folders().Contains(AssetLibrary.Standard), "standard folder listed");
        AssetLibrary.Import(new[] { Path.Combine(sources, "sticker.png") }, false);
        check(File.Exists(Path.Combine(AssetLibrary.Folder, AssetLibrary.Kept, "sticker.png")), "kept image");

        DrawAssetsPanel();
        UseAsset("~/pictures/inner/sticker.png");
        check(_tool == Tool.Image && _picture != null, "image chosen from the inventory");
        SetSize(0.4);
        var at = centre + new System.Windows.Vector(40, -10);
        var before = _session.Layers.Count;
        PaintDown(at);
        check(_session.Layers.Count == before + 1 && _session.ActiveLayer.Objects.Count == 1, "image placed as an object");

        Color Seen(Point p)
        {
            var hit = Raycast(p, IsTarget)!.Value;
            return _session.Documents[hit.Mesh.Diffuse!].Sample(hit.Uv);
        }
        bool Yellow(Color c) => c.R > 200 && c.G > 180 && c.B < 60;
        var pixels = Stage.ActualWidth / 2 / Math.Tan(_fov * Math.PI / 360) / _distance;
        var left = at + new System.Windows.Vector(-0.2 * pixels, 0);
        var right = at + new System.Windows.Vector(0.2 * pixels, 0);
        check(Yellow(Seen(left)) && !Yellow(Seen(right)) && Seen(right).G < 230, $"image the right way round ({Seen(left)} {Seen(right)})");

        SetTool(Tool.Transform);
        Deselect();
        check(Grab(left), "object found under the mouse");
        PaintUp();
        check(Selected && _panels["adjust"].State.Open, "object selected, adjust window shown");
        Grab(left);
        PaintUp();
        check(!Selected && !_panels["adjust"].State.Open, "second click lets go");
        Grab(left);
        PaintUp();
        var steps = _session.Position;
        Edit(d => d with { Flip = true }, true);
        check(_session.Position == steps + 1 && Yellow(Seen(right)) && !Yellow(Seen(left)), "object flipped");
        Undo();
        check(Yellow(Seen(left)) && !Yellow(Seen(right)), "flip undone");
        var layered = _session.Layers.Count;
        SetTool(Tool.Image);
        PaintDown(at + new System.Windows.Vector(0, 60));
        PaintUp();
        check(_session.Layers.Count == layered + 1 && _session.ActiveLayer.Objects.Count == 1, "each object gets its own layer");
        SetTool(Tool.Transform);
        DeleteSelected();
        check(_session.Layers.Count == layered, "its layer leaves with a deleted object");
        Undo();
        check(_session.Layers.Count == layered + 1, "deleted object and layer come back");
        Undo();
        Deselect();
        Grab(left);
        PaintUp();

        // Brightness, on a placed image and on one stamped with it already set.
        SetLook(Adjustments[0].Set, -0.4f);
        CommitDraft();
        check(Seen(left).R is > 60 and < 200, $"brightness of a placed image reaches the texture ({Seen(left)})");
        Undo();
        Deselect();
        SetTool(Tool.Image);
        SetLook(Adjustments[0].Set, -0.4f);
        PaintDown(at);
        PaintUp();
        check(Seen(left).R is > 60 and < 200, $"image stamped with brightness reaches the texture ({Seen(left)})");
        Undo();
        SetLook(Adjustments[0].Set, 0);
        SetBend(60);
        PaintDown(at);
        PaintUp();
        check(_session.ActiveLayer.Objects[^1].Asset == _asset, "curved image keeps pointing at its file");
        Undo();
        SetBend(0);
        SetTool(Tool.Transform);
        Deselect();
        Grab(left);
        PaintUp();
        var width = SelectedDecal!.Width;
        SetWidth(width / 4);
        check(Math.Abs(SelectedDecal!.Width - width / 4) < 1e-4f && !Yellow(Seen(left)), "object resized by number");
        Undo();
        Grab(at);
        DragObject(at + new System.Windows.Vector(0, 60));
        check(_session.Lifted != null && !Yellow(Seen(left)), "moving object leaves no copy behind");
        PaintUp();
        check(_session.Lifted == null, "object back after moving");
        check(_session.HistoryLabels.Count() == _session.Position && SelectedDecal != null, "object dragged");
        Undo();
        check(Yellow(Seen(left)), "drag undone");
        // Handles around the object: a corner resizes, a side stretches, the arrow turns.
        Select(_selectedLayer!, _selectedIndex);
        _redraw = true;
        await Task.Delay(200);
        DrawGizmo();
        check(_handles.Count == 10, $"handles around the object ({_handles.Count})");
        void Pull(Handle kind, int x, int y, System.Windows.Vector by, Func<Decal, Decal, bool> ok, string what)
        {
            DrawGizmo();
            var from = _handles.First(h => h.Kind == kind && h.X == x && h.Y == y).At;
            var old = SelectedDecal!;
            var position = _session.Position;
            check(Grab(from) && _handle == kind, what + ": handle taken");
            DragObject(from + by);
            PaintUp();
            check(_session.Position == position + 1 && ok(old, SelectedDecal!), what);
            Undo();
        }
        Pull(Handle.Corner, 1, 1, new System.Windows.Vector(30, -15), (a, b) => b.Width > a.Width && Math.Abs(b.Width / b.Height - a.Width / a.Height) < 1e-3f, "corner resizes");
        Pull(Handle.Side, 1, 0, new System.Windows.Vector(30, 0), (a, b) => b.Width > a.Width && b.Height == a.Height, "side stretches");
        Pull(Handle.Turn, 0, 0, new System.Windows.Vector(40, 25), (a, b) => Math.Abs(b.Angle - a.Angle) > 0.1f && b.Width == a.Width, "arrow turns");

        // Tinted and flat colour.
        SetColor(Color.FromRgb(0, 0, 255), false);
        Edit(d => d with { Tint = 2, Color = 0xFF0000FF }, true);
        check(Seen(left).B > 200 && Seen(left).R < 60, $"image painted with a colour ({Seen(left)})");
        Undo();
        check(Yellow(Seen(left)), "colour undone");

        // The colour wheel shows a chosen colour and gives it back.
        _wheel.Show(Color.FromRgb(200, 60, 120));
        check(ColorWheel.FromHsv(_wheel.Hue, _wheel.Saturation, _wheel.Value) == Color.FromRgb(200, 60, 120), "colour wheel");

        // Cut out: only what the brush passes over stays.
        var above = left + new System.Windows.Vector(0, -0.14 * pixels);
        check(Yellow(Seen(above)), "second probe is on the picture");
        SetTool(Tool.Cut);
        check(!Yellow(Seen(left)), "not yet kept parts are faint");
        SetSize(0.1);
        check(PaintDown(left), "cut brush starts");
        PaintUp();
        FinishCut();
        check(Yellow(Seen(left)) && !Yellow(Seen(above)), "only the painted part stays");
        Undo();
        check(Yellow(Seen(above)), "cut undone");

        // Cut with a rectangle: drag an area around the lower left of the picture.
        SetTool(Tool.Cut);
        _cutBox = true;
        check(PaintDown(left + new System.Windows.Vector(-0.05 * pixels, -0.05 * pixels)), "rectangle starts");
        BoxTo(left + new System.Windows.Vector(0.05 * pixels, 0.05 * pixels));
        PaintUp();
        FinishCut();
        _cutBox = false;
        check(Yellow(Seen(left)) && !Yellow(Seen(above)), "only the rectangle stays");
        Undo();
        check(Yellow(Seen(above)), "rectangle undone");

        // Object eraser: takes away from the object only.
        SetTool(Tool.ObjectEraser);
        PaintDown(left);
        PaintUp();
        check(!Yellow(Seen(left)) && Yellow(Seen(above)), "object eraser");
        Undo();
        check(Yellow(Seen(left)), "object eraser undone");

        // Brush and eraser in the same layer as the object.
        SetTool(Tool.Brush);
        SetColor(Color.FromRgb(10, 200, 200), true);
        var holder = _session.Layers.Last(l => l.Objects.Count > 0);
        var count = _session.Layers.Count;
        ChooseLayer(null);
        PaintDown(left);
        PaintUp();
        PaintDown(right);
        PaintUp();
        check(_session.Layers.Count == count + 1, "with no layer chosen strokes share one new paint layer");
        Undo();
        Undo();
        check(_session.Layers.Count == count, "that paint layer is undone with its strokes");
        ChooseLayer(holder);
        PaintDown(left);
        PaintUp();
        check(_session.Layers.Count == count && Seen(left).Equals(Color.FromRgb(10, 200, 200)), "brush over object, chosen layer");
        SetTool(Tool.Eraser);
        SetSize(0.14);
        PaintDown(left);
        PaintUp();
        check(Yellow(Seen(left)), "eraser leaves the object");
        Undo();
        Undo();
        check(Yellow(Seen(left)), "paint undone");

        // One erased spot stays for the project test.
        SetTool(Tool.ObjectEraser);
        SetSize(0.06);
        PaintDown(above);
        PaintUp();

        _redraw = true;
        await Task.Delay(600);

        var shot = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        shot.Render(this);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(shot));
        using (var file = File.Create(Path.Combine(folder, "objects.png"))) png.Save(file);
        check(_flat.Source != null, "2D view shows the texture");
        SetTool(Tool.Brush);
    }

    private void MirrorTest(Point centre, Action<bool, string> check)
    {
        // Seen from the other side, the mirrored screen position is the mirrored spot of the car.
        var at = centre + new System.Windows.Vector(-90, -50);
        var other = new Point(Stage.ActualWidth - at.X, at.Y);
        Color There(Point p)
        {
            var yaw = _yaw;
            _yaw = -yaw;
            var hit = Raycast(p, IsTarget)!.Value;
            _yaw = yaw;
            return _session.Documents[hit.Mesh.Diffuse!].Sample(hit.Uv);
        }
        var teal = Color.FromRgb(0, 128, 128);
        // A surface 4 cm further out on the other side, as on an uneven car.
        static Vector3? Uneven(Vector3 from, Vector3 way) => way.X < 0 ? new Vector3(1, 0, 0) : new Vector3(-1.04f, 0, 0);
        check(Symmetry.OntoSurface(new Vector3(1, 0, 0), Vector3.UnitX, Uneven) == new Vector3(-1.04f, 0, 0),
            "copy follows the surface of an uneven car");
        check(Symmetry.OntoSurface(new Vector3(1, 0, 0), Vector3.UnitX, (f, w) => new Vector3(f.X > 0 ? 1 : -1, 0, 0)) == new Vector3(-1, 0, 0),
            "copy stays mirrored on an even car");
        _mirror = true;
        SetTool(Tool.Brush);
        SetSize(0.1);
        SetColor(teal, false);
        PaintDown(at);
        PaintUp();
        check(There(other).Equals(teal), $"brush mirrored ({There(other)})");
        Undo();
        check(!There(other).Equals(teal), "mirrored stroke undone");
        SetTool(Tool.Square);
        SetSize(0.2);
        var before = _session.Layers.Sum(l => l.Objects.Count);
        PaintDown(at);
        check(_session.Layers.Sum(l => l.Objects.Count) == before + 2 && There(other).Equals(teal), "shape placed on both sides");
        Undo();
        _mirror = false;

        SetTool(Tool.Transform);
        Deselect();
        SetTool(Tool.Brush);
        PaintDown(at);
        PaintUp();
        SetTool(Tool.Transform);
        Grab(at);
        PaintUp();
        check(_paintLayer != null, "pointer picks brush paint");
        Deselect();
        Undo();

        // A surface with another one in front of it is covered.
        var shield = new Shield(System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitX,
            System.Numerics.Vector3.UnitY, 0.5f, 0.3f);
        shield.Add(new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0));
        check(shield.Hidden(new(0, 0, -0.2f)) && !shield.Hidden(new(0, 0, 0)) && !shield.Hidden(new(0.45f, 0.45f, -0.2f)),
            "covered surfaces are left alone");
    }

    private async Task TextTest(Action<bool, string> check)
    {
        _textTab = true;
        DrawAssetsPanel();
        SetColor(Color.FromRgb(255, 255, 255), false);
        _words.Text = "PEGASU 7";
        await UseText();
        check(_tool == Tool.Image && _picture != null && _picture.Width > 1500 && FontList().Count > 5,
            $"text becomes a large stamp ({_picture?.Width} x {_picture?.Height})");
        _textTab = false;
        _folderShown = AssetLibrary.Shapes;
        DrawAssetsPanel();
        check(_assetGrid.Children.Count >= ShapeTools.Length && Folders()[0] == "~", "shapes and folders listed");
        _folderShown = null;
        SetTool(Tool.Brush);
    }
}
