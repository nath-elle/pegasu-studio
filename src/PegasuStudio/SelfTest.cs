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

/// <summary>Opens the real editor on a made-up car and exercises it. Run by the build server.</summary>
internal static class SelfTest
{
    public static async void Run(Application app, string folder)
    {
        Ui.Unattended = true;
        var log = Path.Combine(folder, "selftest.log");
        var code = 1;
        try
        {
            Directory.CreateDirectory(folder);
            var car = Path.Combine(folder, "cars", "selftest_car");
            Directory.CreateDirectory(Path.Combine(car, "skins", "base"));
            WriteModel(Path.Combine(car, "selftest.kn5"));
            var view = new CarView(new CarInfo { Folder = car, Name = "Self test", Skins = { "base" } }, "base");
            var window = new Window { Content = view, Width = 1280, Height = 800, Background = Ui.Brush("#11161E") };
            window.Show();
            await view.SelfTest(folder, log);
            view.Shutdown();
            code = 0;
        }
        catch (Exception e) { File.AppendAllText(log, "FAILED\n" + e + "\n"); }
        app.Shutdown(code);
    }

    // A box with a different piece of the texture on each side.
    private static void WriteModel(string path)
    {
        var png = new MemoryStream();
        var gray = Enumerable.Repeat((byte)200, 256 * 256 * 4).ToArray();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(256, 256, 96, 96, PixelFormats.Bgra32, null, gray, 1024)));
        encoder.Save(png);

        using var w = new BinaryWriter(File.Create(path));
        void Str(string s) { w.Write(s.Length); w.Write(System.Text.Encoding.ASCII.GetBytes(s)); }
        w.Write("sc6969".ToCharArray());
        w.Write(5);
        w.Write(1); w.Write(1); Str("body.png"); w.Write((int)png.Length); w.Write(png.ToArray());
        w.Write(1); Str("paint"); Str("ksPerPixel"); w.Write((byte)0); w.Write(false); w.Write(0);
        w.Write(0); w.Write(1); Str("txDiffuse"); w.Write(0); Str("body.png");

        w.Write(1); Str("root"); w.Write(1); w.Write(true);
        for (var i = 0; i < 16; i++) w.Write(i % 5 == 0 ? 1f : 0f);

        w.Write(2); Str("box"); w.Write(0); w.Write(true);
        w.Write(true); w.Write(true); w.Write(false);
        var half = new Vector3(1, 0.6f, 2);
        var faces = new[]
        {
            (Vector3.UnitX, -Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitZ, Vector3.UnitX),
            (-Vector3.UnitZ, -Vector3.UnitX), (Vector3.UnitY, Vector3.UnitX), (-Vector3.UnitY, Vector3.UnitX)
        };
        w.Write(24);
        for (var f = 0; f < 6; f++)
        {
            var (normal, right) = faces[f];
            var up = Vector3.Cross(normal, right);
            foreach (var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
            {
                var p = (normal + right * x + up * y) * half + new Vector3(0, 0.6f, 0);
                w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
                w.Write(normal.X); w.Write(normal.Y); w.Write(normal.Z);
                w.Write((f % 3 + 0.5f + x * 0.48f) / 3); w.Write((f / 3 + 0.5f - y * 0.48f) / 2);
                w.Write(new byte[12]);
            }
        }
        w.Write(36);
        for (var f = 0; f < 6; f++)
            foreach (var i in new[] { 0, 1, 2, 0, 2, 3 }) w.Write((ushort)(f * 4 + i));
        w.Write(0); w.Write(new byte[12]); w.Write(new byte[16]); w.Write(true);
    }
}

public partial class CarView
{
    // White shading texture tinted black by the detail texture, as in a black car.
    private static void CheckEdges(Action<bool, string> check)
    {
        var white = Enumerable.Range(0, 16 * 16 * 4).Select(i => i % 4 == 3 ? (byte)0 : (byte)255).ToArray();
        var black = Enumerable.Range(0, 4 * 4 * 4).Select(i => i % 4 == 3 ? (byte)255 : (byte)0).ToArray();
        var doc = new PaintDocument("t", new Pixels(16, 16, white), new Pixels(4, 4, black), 1);
        var layer = new Layer();
        var data = layer.Data["t"] = new byte[16 * 16 * 4];
        for (var i = 0; i < 16 * 8; i++) (data[i * 4 + 2], data[i * 4 + 3]) = (255, 255);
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
        var data = layer.Data["t"] = new byte[16 * 16 * 4];
        for (var i = 0; i < 16 * 16; i++) (data[i * 4 + 2], data[i * 4 + 3]) = (240, 255);
        doc.Compose(new Int32Rect(0, 0, 16, 16), new[] { layer });
        check(doc.Composed[2] == 240, $"colour kept on shaded paint ({doc.Composed[2]})");
    }

    private static void CheckCompression(Action<bool, string> check)
    {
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
        var count = _session.Layers.Count;
        PaintDown(left);
        PaintUp();
        check(_session.Layers.Count == count && Seen(left).Equals(Color.FromRgb(10, 200, 200)), "brush over object, same layer");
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

    private async Task NewTest(Point centre, Action<bool, string> check)
    {
        check(!_firstPerson, "third person camera by default");
        DrawOptions();
        UpdateLayout();
        check(Options.DesiredSize.Height <= OptionsScroll.ActualHeight + 0.5, $"options bar not cut ({Options.DesiredSize.Height:0} in {OptionsScroll.ActualHeight:0})");
        var start = _session.Position;
        var at = centre + new System.Windows.Vector(-90, -50);
        List<Decal> Objects() => _session.ActiveLayer.Objects;

        // A linked pair changes together; unlinked, each half is alone.
        _mirror = true;
        SetTool(Tool.Square);
        SetSize(0.3);
        PaintDown(at);
        _mirror = false;
        var count = Objects().Count;
        check(count >= 2 && Objects()[count - 1].Pair == Objects()[count - 2].Pair && Objects()[count - 1].Pair != null, "mirrored objects are linked");
        SetTool(Tool.Transform);
        Select(_session.ActiveLayer, count - 2);
        Edit(d => d with { Width = 0.4f }, true);
        check(Objects()[count - 1].Width == 0.4f, "linked copy follows");
        ToggleLink(_session.ActiveLayer, count - 2);
        Select(_session.ActiveLayer, count - 2);
        Edit(d => d with { Width = 0.5f }, true);
        check(Objects()[count - 1].Width == 0.4f, "unlinked copy stays");

        // Two rectangles kept add up, on an object and on its copy.
        ToggleLink(_session.ActiveLayer, count - 2);
        Select(_session.ActiveLayer, count - 2);
        _cutBox = true;
        _cutRemoves = false;
        SetTool(Tool.Cut);
        float Kept() => Objects()[count - 2].Mask is { } m ? m.Data.Count(v => v > 127) / (float)m.Data.Length : 1;
        void DragBox(double x, double y, double toX, double toY)
        {
            // Corners as fractions of the object, whatever its size on screen.
            var s = Objects()[count - 2].ToStamp();
            Point Spot(double u, double v) => ToScreen(s.Center + s.Right * (float)(u * 2 * s.HalfWidth) + s.Up * (float)(v * 2 * s.HalfHeight))!.Value;
            PaintDown(Spot(x, y));
            BoxTo(Spot(toX, toY));
            PaintUp();
        }
        DragBox(-0.4, -0.4, -0.05, 0.4);
        var first = Kept();
        check(first > 0.01f && first < 0.9f, $"first rectangle keeps a part ({first:0.00})");
        DragBox(0.05, -0.4, 0.4, 0.4);
        check(Kept() > first * 1.4f, $"second rectangle adds ({Kept():0.00})");
        check(Objects()[count - 1].Mask != null, "copy is cut too");
        FinishCut();
        _cutBox = false;

        // Curving keeps the picture and widens or heightens its box.
        _textTab = true;
        DrawAssetsPanel();
        _words.Text = "CURVA";
        await UseText();
        var flat = _picture!.Aspect;
        SetBend(120);
        check(_picture!.Aspect < flat * 0.9f, $"curved picture ({flat:0.00} to {_picture.Aspect:0.00})");
        _redraw = true;
        await Task.Delay(300);
        SetBend(0);

        // A placed text can be changed afterwards.
        PaintDown(centre);
        SetTool(Tool.Transform);
        Select(_session.ActiveLayer, Objects().Count - 1);
        var placed = SelectedDecal!;
        _words.Text = "CURVA MAIOR";
        Restyle(_style with { Shadow = true, Outline = 0.1, ShadowBlur = 0.05 });
        await Task.Delay(1500);
        CommitDraft();
        check(SelectedDecal!.Asset != placed.Asset && SelectedDecal.Width > placed.Width * 1.3f,
            $"placed text changed ({placed.Width:0.00} to {SelectedDecal.Width:0.00})");
        Settings.Current.ShowBeyond = true;
        _redraw = true;
        await Task.Delay(300);
        check(Gizmo.Children.OfType<Image>().Any(), "whole picture shown over the car");
        Settings.Current.ShowBeyond = false;
        Deselect();
        SetTool(Tool.Brush);
        _textTab = false;
        DrawAssetsPanel();
        Change(s => s.GoTo(start));
    }

    private async Task ToolsTest(Point centre, Action<bool, string> check)
    {
        StartSession(new PaintSession()); // without the stickers of the earlier checks
        var hit = Raycast(centre, IsTarget)!.Value;
        Color Here() => _session.Documents[hit.Mesh.Diffuse!].Sample(hit.Uv);
        var purple = Color.FromRgb(120, 40, 200);
        SetTool(Tool.Bucket);
        SetColor(purple, false);
        _bucketTint = false;
        PaintDown(centre);
        check(Here().Equals(purple), $"bucket fills the part ({Here()})");
        Undo();
        check(!Here().Equals(purple), "bucket undone");

        // Paint reaches the unused texels beside a surface, so it holds when seen from far away.
        var doc = new PaintDocument("gutter.dds", new Pixels(256, 256, new byte[256 * 256 * 4]), null, 1);
        doc.SetCoverage(new[] { (new System.Numerics.Vector2(0.4f, 0.4f), new System.Numerics.Vector2(0.6f, 0.4f), new System.Numerics.Vector2(0.4f, 0.6f)) });
        var layer = new Layer();
        var data = layer.Data["gutter.dds"] = new byte[256 * 256 * 4];
        for (var y = 90; y < 170; y++)
        for (var x = 90; x < 170; x++) { data[(y * 256 + x) * 4 + 2] = 255; data[(y * 256 + x) * 4 + 3] = 255; }
        for (var i = 0; i < 256 * 256; i++) if (i % 256 < 101 || i / 256 < 101) data[i * 4 + 3] = 0;
        doc.Compose(new Int32Rect(0, 0, 256, 256), new[] { layer });
        check(doc.Composed[(110 * 256 + 90) * 4 + 2] == 255 && doc.Composed[(110 * 256 + 20) * 4 + 2] == 0, "paint padded around surfaces");

        _editableStroke = true;
        SetTool(Tool.Brush);
        SetSize(0.1);
        var objects = _session.Layers.Sum(l => l.Objects.Count);
        PaintDown(centre);
        PaintMove(centre + new System.Windows.Vector(80, 0));
        PaintUp();
        check(_session.Layers.Sum(l => l.Objects.Count) == objects + 1 && Here().Equals(purple), $"stroke becomes an object ({Here()})");
        _editableStroke = false;
        Undo();
        check(_session.Layers.Sum(l => l.Objects.Count) == objects, "stroke object undone");


        SetTool(Tool.Transform);
        SetColor(purple, false);
        var picture = new Picture("x", Array.Empty<byte>(), new Pixels(2, 2, new byte[] { 100, 100, 100, 255, 100, 100, 100, 255, 100, 100, 100, 255, 100, 100, 100, 255 }));
        check(Adjuster.Make(picture, new Look(Bright: 0.2f), 4096).Levels[0].Data[0] == 151, "brightness adjusts the picture");
        var camera = new Stamp(default, System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY,
            Tool.Image, 0.2f, 0.1f);
        check((camera with { Deep = true }).Depth > camera.Depth * 2, "camera projection reaches deeper");
        StartSession(new PaintSession());
        SetTool(Tool.Brush);

        check(BodyTexture().Count > 0, "body texture found");
        var ring = new Stamp(default, System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY,
            Tool.Rectangle, 0.2f, 0.1f) { Line = 0.02f };
        check(ring.Distance(0, 0) > 0 && ring.Distance(0.19f, 0) < 0 && ring.Distance(0.3f, 0) > 0, "outline shape is hollow");

        SetTool(Tool.Line);
        SetColor(purple, false);
        PaintDown(centre - new System.Windows.Vector(40, 0));
        LineDrag(centre + new System.Windows.Vector(40, 0));
        PaintUp();
        check(_lineDraft && _session.Position == 0, "line waits before painting");
        DrawGizmo();
        ApplyLine();
        check(_session.Position == 1 && Here().Equals(purple), $"straight line painted ({Here()})");
        check(SelectedDecal is { Curve: not null }, "line is an object that keeps its points");
        var ends = (_anchorA, _anchorB);
        EditCurve();
        check(_lineDraft && _session.Layers.Sum(l => l.Objects.Count) == 0
            && System.Numerics.Vector3.Distance(ends.Item1, _anchorA) < 0.03f && System.Numerics.Vector3.Distance(ends.Item2, _anchorB) < 0.03f,
            "line can be bent again from the same points");
        CancelLine();
        check(_session.Layers.Sum(l => l.Objects.Count) == 1, "cancel puts the line back");
        Undo();
        check(!Here().Equals(purple), "line undone in one step");

        // A tilted picture looks the same from both sides of the car.
        var tilted = new Decal
        {
            Shape = Tool.Image, Center = new System.Numerics.Vector3(1, 0.6f, 0), Normal = System.Numerics.Vector3.UnitX,
            Up = new System.Numerics.Vector3(0, 0.866f, 0.5f), Width = 0.3f, Height = 0.1f
        };
        var other = Mirrored(tilted);
        (float, float) Seen(Decal d) => (d.Up.Y, System.Numerics.Vector3.Dot(d.Up,
            System.Numerics.Vector3.Cross(System.Numerics.Vector3.UnitY, d.Normal)));
        var (mine, theirs) = (Seen(tilted), Seen(other));
        check(other.Center.X == -1 && MathF.Abs(mine.Item1 - theirs.Item1) < 0.001f && MathF.Abs(mine.Item2 - theirs.Item2) < 0.001f,
            $"mirrored copy keeps the tilt ({mine} {theirs})");

        // Outline and shadow around an object.
        int Count(Color color)
        {
            var document = _session.Documents[hit.Mesh.Diffuse!];
            return Enumerable.Range(0, document.Width * document.Height).Count(i =>
                document.Composed[i * 4] == color.B && document.Composed[i * 4 + 1] == color.G && document.Composed[i * 4 + 2] == color.R);
        }
        var red = Color.FromRgb(255, 0, 0);
        var blue = Color.FromRgb(0, 0, 255);
        SetTool(Tool.Square);
        SetSize(0.2);
        _fx = new Effects { Edge = 0.03f, EdgeColor = 0xFFFF0000 };
        PaintDown(centre);
        check(Count(red) > 50 && Count(purple) > 50, $"outline around a shape ({Count(red)})");
        SetTool(Tool.Transform);
        Edit(d => d with { Fx = d.Fx! with { Shadow = 1, ShadowColor = 0xFF0000FF, Distance = 0.08f, Blur = 0 } }, true);
        check(Count(blue) > 50, $"shadow beside a shape ({Count(blue)})");
        Undo();
        Undo();
        check(Count(red) == 0, "effects undone");
        var dot = Enumerable.Repeat((byte)255, 8 * 8 * 4).ToArray();
        var field = DistanceField.For(new Picture("dot", dot, new Pixels(8, 8, dot)), 0.2f, 0.2f, 0.05f);
        check(field.At(0, 0) < -0.08f && MathF.Abs(field.At(0.13f, 0) - 0.03f) < 0.006f, $"distance to a picture ({field.At(0.13f, 0):0.000})");

        // A written text keeps exactly the colour chosen.
        _fx = new Effects();
        _textTab = true;
        DrawAssetsPanel();
        _words.Text = "888";
        _style = new TextStyle { Words = "888", Color = 0xFFFFFF00, Bold = true };
        await UseText();
        SetSize(0.3);
        PaintDown(centre);
        check(Count(Color.FromRgb(255, 255, 0)) > 100, $"text colour is exact ({Count(Color.FromRgb(255, 255, 0))})");
        Undo();
        _words.Text = "";
        SetTool(Tool.Brush);
        await HoldWords();
        check(HoldingWords && _words.Text.Length > 0, "text tool puts a text in hand");
        _textTab = false;
        DrawAssetsPanel();
        SetTool(Tool.Brush);

        SetTool(Tool.Square);
        SetSize(0.1);
        _stampStretch.Value = 0.5;
        check(PendingWidth > 0.3 && PendingWidth < 0.33, $"square stretched ({PendingWidth:0.00})");
        _aspect = 1;

        var plain = new TextStyle { Words = "67", Color = 0xFFFFFF00, Shadow = true, ShadowOpacity = 1 };
        byte[] Written(TextStyle style)
        {
            var picture = RenderWords(style, 90)!.Value.Picture;
            var data = new byte[picture.PixelWidth * picture.PixelHeight * 4];
            picture.CopyPixels(data, picture.PixelWidth * 4, 0);
            return data;
        }
        byte[] strong = Written(plain), faint = Written(plain with { ShadowOpacity = 0.1 }), none = Written(plain with { ShadowOpacity = 0 });
        check(Enumerable.Range(0, none.Length / 4).Where(i => none[i * 4 + 3] == 255)
            .All(i => strong[i * 4 + 2] == none[i * 4 + 2] && faint[i * 4 + 2] == none[i * 4 + 2] && faint[i * 4 + 3] == 255), "shadow opacity leaves the letters alone");

        var skinBefore = _skin;
        GenerateTemplate();
        var made = Path.Combine(_folder, "skins", _skin!);
        var sheet = Path.Combine(made, Path.GetFileName(BodyTexture()[0]));
        var blank = File.Exists(sheet) ? Pixels.Decode(File.ReadAllBytes(sheet)) : null;
        var texels = blank == null ? 0 : blank.Width * blank.Height;
        var white = blank == null ? 0 : Enumerable.Range(0, texels).Count(i => blank.Data[i * 4] == 255 && blank.Data[i * 4 + 1] == 255);
        var black = blank == null ? 0 : Enumerable.Range(0, texels).Count(i => blank.Data[i * 4] == 188 && blank.Data[i * 4 + 3] == 255);
        check(_skin != skinBefore && white > texels / 2 && black > texels / 100 && white + black == texels,
            $"template is a new skin, white only on the UV map ({white}/{black}/{texels})");

        SetTool(Tool.Guide);
        PaintDown(centre);
        PaintUp();
        DrawGizmo();
        check(_guides.Count == 1 && Gizmo.Children.Count > 4 && _session.Position == 0, "grid placed without painting");
        _guides.Clear();
        SetTool(Tool.Brush);
    }

    internal async Task SelfTest(string folder, string log)
    {
        void Say(string text) => File.AppendAllText(log, text + "\n");
        void Check(bool ok, string what)
        {
            Say((ok ? "ok   " : "FAIL ") + what);
            if (!ok) throw new InvalidOperationException(what);
        }
        async Task Wait(int milliseconds = 500) => await Task.Delay(milliseconds);

        for (var i = 0; i < 100 && _model == null; i++) await Wait(100);
        await Wait(1500);
        Check(_model != null && _renderer != null, "model loaded and renderer created: " + Busy.Text);
        Check(Settings.Current.TextureSize == 4096 && _panels["view2d"].State.Open && _panels["parts"].State.Open,
            "standard resolution and window layout");
        Settings.Current.TextureSize = 2048; // the checks below were written for this size
        CheckSharpness(Check);
        CheckCompression(Check);

        var centre = new Point(Stage.ActualWidth * 0.45, Stage.ActualHeight * 0.5);
        Check(Raycast(centre, _ => true) != null, "ray hits the model");

        SetTool(Tool.Brush);
        SetSize(0.15);
        SetColor(Color.FromRgb(230, 25, 25), true);
        Check(PaintDown(centre), "brush starts");
        PaintMove(centre + new System.Windows.Vector(120, -30));
        PaintUp();
        var doc = _session.Documents.Values.First();
        int Red() => Enumerable.Range(0, doc.Width * doc.Height).Count(i => doc.Composed[i * 4 + 2] > 180 && doc.Composed[i * 4 + 1] < 80);
        var painted = Red();
        Check(painted > 100 && doc.Width == 2048, $"painted {painted} pixels at {doc.Width}");
        Undo();
        Check(Red() == 0, "undo");
        Redo();
        Check(Red() == painted, "redo");

        _shapeLayer = true;
        SetTool(Tool.Circle);
        _panels["view2d"].SetOpen(true);
        SetColor(Color.FromRgb(30, 110, 230), true);
        SetSize(0.5);
        PaintDown(centre + new System.Windows.Vector(-60, 40));
        Check(_session.Layers.Count == 2, "shape goes to a new layer");
        SetTool(Tool.Triangle);
        Hover(centre + new System.Windows.Vector(150, 60));
        Check(_preview.Active, "preview follows the mouse");
        _redraw = true;
        await Wait(800);

        var shot = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
        shot.Render(this);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(shot));
        using (var file = File.Create(Path.Combine(folder, "editor.png"))) encoder.Save(file);
        Say("ok   screenshot");

        // One fast mouse jump must still give an unbroken line.
        SetTool(Tool.Brush);
        SetColor(Color.FromRgb(20, 220, 40), true);
        SetSize(0.08);
        Point from = centre + new System.Windows.Vector(-110, -20), to = centre + new System.Windows.Vector(110, 20);
        PaintDown(from);
        PaintMove(to);
        PaintUp();
        var holes = 0;
        for (var i = 0; i <= 40; i++)
        {
            if (Raycast(from + (to - from) * i / 40.0, IsTarget) is not { } h) continue;
            if (!_session.Documents[h.Mesh.Diffuse!].Sample(h.Uv).Equals(Color.FromRgb(20, 220, 40))) holes++;
        }
        Check(holes == 0, $"fast stroke without gaps ({holes} holes)");

        CheckEdges(Check);

        SetIsolate(true);
        TogglePart(_renderer!.Meshes[0]);
        Check(_chosen.Count == 1 && IsTarget(_renderer.Meshes[0]), "part chosen");
        _redraw = true;
        await Wait();
        SetIsolate(false);

        await ObjectTest(folder, centre, Check);
        MirrorTest(centre, Check);
        await TextTest(Check);
        await NewTest(centre, Check);
        var layers = _session.Layers.Count;

        _folderName.Text = "pegasu_selftest";
        SaveSkin();
        Check(File.Exists(Path.Combine(_folder, "skins", "pegasu_selftest", "body.png")), "skin saved");
        // A skin of a DDS texture is compressed and can be opened again.
        var dds = new PaintDocument("selftest.dds", new Pixels(256, 256, new byte[256 * 256 * 4]), null, 1) { Changed = true };
        var untouched = new PaintDocument("untouched.dds", new Pixels(256, 256, new byte[256 * 256 * 4]), null, 1) { Changed = true };
        var mark = new Layer();
        (mark.Data["selftest.dds"] = new byte[256 * 256 * 4])[3] = 255;
        var (textures, bytes) = SkinFiles.Save(_folder, _skin, "pegasu_dds", new[] { dds, untouched }, new[] { mark }, UiValues(), false);
        var written = Path.Combine(_folder, "skins", "pegasu_dds", "selftest.dds");
        Check(textures.Count == 1 && bytes < 100_000 && Pixels.Decode(File.ReadAllBytes(written)) is { Width: 256 }
            && !File.Exists(Path.Combine(_folder, "skins", "pegasu_dds", "untouched.dds")), $"compressed skin, only painted textures ({bytes} bytes)");
        var project = Path.Combine(folder, "test.pegasu");
        var steps = _session.Position;
        WriteProject(project);
        var objects = _session.Layers.Sum(l => l.Objects.Count);
        Check(LoadProject(project) && _session.Layers.Count == layers && _session.Layers.Sum(l => l.Objects.Count) == objects,
            "project reopened with its objects");
        Check(_session.Layers.SelectMany(l => l.Objects).Any(o => o.Mask != null), "erased parts reopened");
        // The history comes back too: everything can be undone and done again.
        byte[] Picture() => _session.Documents.Values.OrderBy(d => d.TextureName).SelectMany(d => d.Composed).ToArray();
        var full = Picture();
        var count = _session.Position;
        Change(s => s.GoTo(0));
        Check(steps > 2 && count == steps && _session.Layers.Count == 1 && !_session.Layers[0].Data.Any(d => d.Value.Any(v => v != 0)),
            $"history reopened and undone ({count} steps)");
        Change(s => s.GoTo(count));
        Check(_session.Layers.Count == layers && full.SequenceEqual(Picture()), "history done again");
        _changedSinceAutosave = true;
        Autosave();
        Check(RecoveryFiles().Count > 0 && ProjectFile.Peek(RecoveryFiles()[0]).Position == count, "recovery copy written");
        // A higher resolution keeps everything that was painted and draws the objects again.
        Color[] Probe() => Enumerable.Range(0, 9).Select(i => Raycast(centre + new System.Windows.Vector((i % 3 - 1) * 50, (i / 3 - 1) * 50), IsTarget)!.Value)
            .Select(h => _session.Documents[h.Mesh.Diffuse!].Sample(h.Uv)).ToArray();
        var seen = Probe();
        SetResolution(4096);
        var sharper = Probe();
        var same = seen.Zip(sharper).Count(p => Math.Abs(p.First.R - p.Second.R) + Math.Abs(p.First.G - p.Second.G) + Math.Abs(p.First.B - p.Second.B) < 40);
        Check(_session.Documents.Values.All(d => d.Width == 4096) && same >= 8, $"resolution raised keeping the painting ({same}/9)");
        SetResolution(2048);
        Check(_session.Documents.Values.All(d => d.Width == 2048), "resolution lowered");
        await ToolsTest(centre, Check);
        ResetLayout();
        ApplyLanguage();
        await Wait();
        Check(!File.Exists(Path.Combine(AppContext.BaseDirectory, "pegasu-crash.log")), "no errors logged");
    }
}
