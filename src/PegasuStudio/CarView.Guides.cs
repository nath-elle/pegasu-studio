using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PegasuStudio;

/// <summary>Grids and rulers that float over the car, only to help the eye. Never painted or saved in the skin.</summary>
public partial class CarView
{
    private enum GuideKind { Grid, Thirds, Ruler }

    private sealed class Guide
    {
        public GuideKind Kind;
        public Vector3 Center, Normal, Up;
        public float Width = 0.8f, Height = 0.5f, Lift = 0.05f, Angle; // metres, radians
        public int Cells = 8;                                           // squares across
        public bool Mirrored;
    }

    private readonly List<Guide> _guides = new();
    private Guide? _guide;          // the one being changed
    private bool _guidesHidden;
    private int _guideDrag;         // 0 none, 1 moving, 2 resizing
    private GuideKind _guideKind;

    private (Vector3 Center, Vector3 Right, Vector3 Up) GuideFrame(Guide g)
    {
        var right = Vector3.Normalize(Vector3.Cross(g.Up, g.Normal));
        var turn = Quaternion.CreateFromAxisAngle(g.Normal, g.Angle);
        return (g.Center + g.Normal * g.Lift, Vector3.Transform(right, turn), Vector3.Transform(g.Up, turn));
    }

    private bool GuideDown(Point at)
    {
        foreach (var g in _guides)
        {
            var (center, right, up) = GuideFrame(g);
            if (ToScreen(center + right * (g.Width / 2) - up * (g.Height / 2)) is { } corner && (at - corner).Length <= 12)
            {
                (_guide, _guideDrag) = (g, 2);
                DrawOptions();
                return true;
            }
            if (ToScreen(center) is { } middle && (at - middle).Length <= 12)
            {
                (_guide, _guideDrag) = (g, 1);
                DrawOptions();
                return true;
            }
        }
        if (Raycast(at, Paintable) is not { } hit) return false;
        var fresh = new Guide { Kind = _guideKind };
        Settle(fresh, hit);
        _guides.Add(fresh);
        (_guide, _guideDrag) = (fresh, 1);
        _guidesHidden = false;
        _redraw = true;
        DrawOptions();
        return true;
    }

    // Lays a guide over a spot, level with the car.
    private void Settle(Guide g, in Hit hit)
    {
        var normal = Vector3.Dot(hit.Normal, Eye - hit.Point) < 0 ? -hit.Normal : hit.Normal;
        var reference = MathF.Abs(normal.Y) < 0.8f ? Vector3.UnitY : Vector3.UnitZ;
        g.Center = hit.Point;
        g.Normal = normal;
        g.Up = Vector3.Normalize(reference - normal * Vector3.Dot(reference, normal));
    }

    private void GuideDrag(Point at)
    {
        if (_guide == null) return;
        if (_guideDrag == 1)
        {
            if (Raycast(at, Paintable) is { } hit) Settle(_guide, hit);
        }
        else
        {
            var (center, right, up) = GuideFrame(_guide);
            if (OnPlane(at, center, _guide.Normal) is not { } point) return;
            _guide.Width = Math.Clamp(MathF.Abs(Vector3.Dot(point - center, right)) * 2, 0.05f, 6);
            _guide.Height = Math.Clamp(MathF.Abs(Vector3.Dot(point - center, up)) * 2, 0.05f, 6);
        }
        _redraw = true;
    }

    private void GuideOptions()
    {
        var g = _guide;
        void Kind(GuideKind kind)
        {
            _guideKind = kind;
            if (_guide != null) _guide.Kind = kind;
            _redraw = true;
            DrawOptions();
        }
        var current = g?.Kind ?? _guideKind;
        Options.Children.Add(Ui.Group(L.T("Tipo", "Type"),
            Ui.Button(L.T("Grade", "Grid"), () => Kind(GuideKind.Grid), current == GuideKind.Grid),
            Ui.Button(L.T("Terços", "Thirds"), () => Kind(GuideKind.Thirds), current == GuideKind.Thirds,
                L.T("Como o enquadramento da câmera do celular", "Like the framing lines of a phone camera")),
            Ui.Button(L.T("Régua", "Ruler"), () => Kind(GuideKind.Ruler), current == GuideKind.Ruler)));
        if (g == null)
        {
            Options.Children.Add(Ui.Group("", Ui.Label(L.T("Clique no carro para colocar", "Click the car to place one"))));
        }
        else
        {
            if (g.Kind == GuideKind.Grid)
                Options.Children.Add(Ui.Group(L.T("Divisões", "Divisions"),
                    Ui.Slider(2, 30, g.Cells, v => { g.Cells = (int)Math.Round(v); _redraw = true; }, 80)));
            Options.Children.Add(Ui.Group(L.T("Distância", "Distance"),
                Ui.Slider(0, 0.5, g.Lift, v => { g.Lift = (float)v; _redraw = true; }, 80)));
            Options.Children.Add(Ui.Group(L.T("Giro", "Turn"),
                Ui.Slider(-180, 180, g.Angle * 180 / Math.PI, v => { g.Angle = (float)(Math.Round(v) * Math.PI / 180); _redraw = true; }, 80)));
            Options.Children.Add(Ui.Group("",
                Ui.Button(L.T("Espelhar", "Mirror"), () => { g.Mirrored = !g.Mirrored; _redraw = true; DrawOptions(); }, g.Mirrored),
                Ui.Button(L.T("Apagar", "Delete"), () => { _guides.Remove(g); _guide = null; _redraw = true; DrawOptions(); })));
        }
        if (_guides.Count > 0)
            Options.Children.Add(Ui.Group("", Ui.Button(L.T("Esconder todas", "Hide all"),
                () => { _guidesHidden = !_guidesHidden; _redraw = true; DrawOptions(); }, _guidesHidden)));
    }

    private void DrawGuides()
    {
        if (_guidesHidden) return;
        foreach (var g in _guides)
        {
            var (center, right, up) = GuideFrame(g);
            DrawGuide(g, center, g.Normal, right, up, g == _guide && _tool == Tool.Guide);
            if (g.Mirrored)
            {
                static Vector3 Flip(Vector3 v) => new(-v.X, v.Y, v.Z);
                DrawGuide(g, Flip(center), Flip(g.Normal), Flip(right), Flip(up), false);
            }
            if (_tool != Tool.Guide || Vector3.Dot(g.Normal, Eye - center) <= 0) continue;
            if (ToScreen(center) is { } middle) Knob(middle);
            if (ToScreen(center + right * (g.Width / 2) - up * (g.Height / 2)) is { } corner) Knob(corner);
        }
    }

    private void DrawGuide(Guide g, Vector3 center, Vector3 normal, Vector3 right, Vector3 up, bool selected)
    {
        if (Vector3.Dot(normal, Eye - center) <= 0) return; // on the far side of the car
        var colour = selected ? "#E0FFD24A" : "#B058D0FF";
        float w = g.Width / 2, h = g.Height / 2;
        void Draw(float x0, float y0, float x1, float y1, double thickness = 1)
        {
            if (ToScreen(center + right * x0 + up * y0) is { } a && ToScreen(center + right * x1 + up * y1) is { } b)
                Line(a, b, colour, thickness);
        }
        void Write(float x, float y, string text)
        {
            if (ToScreen(center + right * x + up * y) is not { } at) return;
            var label = new TextBlock { Text = text, FontSize = 10, Foreground = Ui.Brush("#EAF4FF"), Background = Ui.Brush("#A0182030") };
            Canvas.SetLeft(label, at.X + 3);
            Canvas.SetTop(label, at.Y + 2);
            Gizmo.Children.Add(label);
        }

        if (g.Kind == GuideKind.Ruler)
        {
            Draw(-w, 0, w, 0, 1.5);
            // A mark every centimetre, or every 5 when the ruler is long.
            var step = g.Width > 1 ? 0.05f : 0.01f;
            for (var i = 0; i * step <= g.Width + 0.001f; i++)
            {
                var x = -w + i * step;
                var big = i % (step > 0.02f ? 2 : 10) == 0;
                Draw(x, 0, x, big ? 0.03f : 0.012f);
                if (big) Write(x, 0, $"{i * step * 100:0}");
            }
            return;
        }

        int across = g.Kind == GuideKind.Thirds ? 3 : g.Cells;
        var cell = g.Width / across;
        var down = g.Kind == GuideKind.Thirds ? 3 : Math.Max(1, (int)MathF.Round(g.Height / cell));
        for (var i = 0; i <= across; i++)
        {
            var x = -w + g.Width * i / across;
            Draw(x, -h, x, h, i == 0 || i == across || i * 2 == across ? 1.6 : 0.8);
        }
        for (var i = 0; i <= down; i++)
        {
            var y = -h + g.Height * i / down;
            Draw(-w, y, w, y, i == 0 || i == down || i * 2 == down ? 1.6 : 0.8);
        }
        if (selected) Write(-w, -h, $"{g.Width * 100:0} × {g.Height * 100:0} cm");
    }
}
