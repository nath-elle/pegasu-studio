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

    // Fingerprint of every painted texture: a change in how paint is stored must not change one bit.
    private string Print()
    {
        if (_session.Documents.Count == 0) return "-";
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var d in _session.Documents.Values.OrderBy(d => d.TextureName)) hash.AppendData(d.Composed);
        return Convert.ToHexString(hash.GetHashAndReset())[..16];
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
        var data = new byte[256 * 256 * 4];
        for (var y = 90; y < 170; y++)
        for (var x = 90; x < 170; x++) { data[(y * 256 + x) * 4 + 2] = 255; data[(y * 256 + x) * 4 + 3] = 255; }
        for (var i = 0; i < 256 * 256; i++) if (i % 256 < 101 || i / 256 < 101) data[i * 4 + 3] = 0;
        layer.Data["gutter.dds"] = TileMap.From(256, 256, data);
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

        var onTop = Mirrored(tilted with
        {
            Center = new System.Numerics.Vector3(0.5f, 1.2f, 0), Normal = System.Numerics.Vector3.UnitY, Up = -System.Numerics.Vector3.UnitX
        });
        check(onTop.Up.X == 1, "on the roof the copy mirrors towards the other side");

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
}
