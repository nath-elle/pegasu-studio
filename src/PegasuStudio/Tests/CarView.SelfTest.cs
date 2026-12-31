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
    internal async Task SelfTest(string folder, string log)
    {
        void Say(string text) => File.AppendAllText(log, text + "\n");
        void Check(bool ok, string what)
        {
            Say((ok ? "ok   " : "FAIL ") + what);
            Say("print " + Print());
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

        var maps = _session.Layers.SelectMany(l => l.Data.Values.Concat(l.Raster.Values).Concat(l.Top.Values)).ToList();
        Say($"memory layers: {maps.Sum(m => m.Held) / 1048576.0:0.0} MB, full buffers would be {maps.Sum(m => (long)m.Width * m.Height * 4) / 1048576.0:0.0} MB");
        _folderName.Text = "pegasu_selftest";
        SaveSkin();
        Check(File.Exists(Path.Combine(_folder, "skins", "pegasu_selftest", "body.png")), "skin saved");
        // A skin of a DDS texture is compressed and can be opened again.
        var dds = new PaintDocument("selftest.dds", new Pixels(256, 256, new byte[256 * 256 * 4]), null, 1) { Changed = true };
        var untouched = new PaintDocument("untouched.dds", new Pixels(256, 256, new byte[256 * 256 * 4]), null, 1) { Changed = true };
        var mark = new Layer();
        var dot = new byte[256 * 256 * 4];
        dot[3] = 255;
        mark.Data["selftest.dds"] = TileMap.From(256, 256, dot);
        var big = new TileMap(4096, 4096);
        big.Paste(new Int32Rect(100, 100, 1, 1), new byte[] { 1, 2, 3, 255 });
        Check(big.Held == TileMap.Bytes && big.Alpha(100, 100) == 255, $"a dot on a large layer takes one tile ({big.Held / 1024} KB)");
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
        Check(steps > 2 && count == steps && _session.Layers.Count == 1 && !_session.Layers[0].Data.Any(d => d.Value.Painted()),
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
