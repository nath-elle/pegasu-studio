using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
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

        SetTool(Tool.Circle);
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

        _folderName.Text = "pegasu_selftest";
        SaveSkin();
        Check(File.Exists(Path.Combine(_folder, "skins", "pegasu_selftest", "body.png")), "skin saved");
        var project = Path.Combine(folder, "test.pegasu");
        WriteProject(project);
        Check(LoadProject(project) && _session.Layers.Count == 2, "project reopened");
        foreach (var size in new[] { 1024, 2048 }) SetResolution(size);
        ResetLayout();
        ApplyLanguage();
        await Wait();
        Check(!File.Exists(Path.Combine(AppContext.BaseDirectory, "pegasu-crash.log")), "no errors logged");
    }
}
