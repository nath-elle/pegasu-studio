using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PegasuStudio;

public partial class CarView
{
    // Shows where the brush or shape will land.
    private void Hover(Point at)
    {
        if (_tool is Tool.Transform or Tool.Guide) return;
        if (_tool == Tool.Line && _lineDraft) { _preview.Active = false; return; }
        var show = _tool is not (Tool.Navigate or Tool.Picker or Tool.Bucket) && (_tool != Tool.Image || _picture != null)
            && (!_isolate || _chosen.Count > 0 || IsMaskTool(_tool));
        if (_tool == Tool.Cut && _cutBox) show = false; // the rectangle shows itself
        if (show && Raycast(at, IsTarget) is { } hit)
        {
            ShowDensity(hit);
            _preview = new BrushPreview
            {
                Active = true,
                Stamp = StampAt(hit),
                Color = _tool == Tool.Eraser || IsMaskTool(_tool) ? Vector3.One : new Vector3(_color.R, _color.G, _color.B) / 255,
                Picture = _tool == Tool.Image ? _picture : null,
                Opacity = (float)_opacity,
                Flip = _flip,
                Tint = _tint,
                NoEdge = _fromCamera && IsStamp(_tool)
            };
        }
        else if (!_preview.Active) return;
        else _preview.Active = false;
        _redraw = true;
    }

    private void StageLeft(object sender, MouseEventArgs e)
    {
        _preview.Active = false;
        _redraw = true;
    }

    // Left button paints or chooses; right and middle buttons move the camera.
    private void DragStart(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Stage);
        Stage.Focus();
        if (_painting || _dragging || _lineDrag >= 0 || _guideDrag != 0) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            if (PaintDown(at))
            {
                if (_painting || _dragging || _lineDrag >= 0 || _guideDrag != 0) Stage.CaptureMouse();
            }
            else if (e.ClickCount == 2 && Raycast(at, _ => true) == null) Recentre();
            else if (_tool == Tool.Navigate && Raycast(at, m => m.Diffuse != null) is { } part)
            {
                if (!_isolate) SetIsolate(true);
                TogglePart(part.Mesh);
            }
            return;
        }
        _last = at;
        Stage.CaptureMouse();
    }

    private void DragEnd(object sender, MouseButtonEventArgs e)
    {
        if ((_painting || _dragging || _lineDrag >= 0 || _guideDrag != 0) && e.ChangedButton != MouseButton.Left) return;
        PaintUp();
        Stage.ReleaseMouseCapture();
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Stage);
        if (_painting) { if (_boxFrom != null) BoxTo(p); else PaintMove(p); return; }
        if (_dragging) { DragObject(p); return; }
        if (_lineDrag >= 0) { LineDrag(p); return; }
        if (_guideDrag != 0) { GuideDrag(p); return; }
        if (!Stage.IsMouseCaptured) { Hover(p); return; }
        var delta = p - _last;
        _last = p;
        _preview.Active = false;
        if (e.MiddleButton == MouseButtonState.Pressed)
        {
            var right = new Vector3(MathF.Cos(_yaw), 0, -MathF.Sin(_yaw));
            var up = Vector3.Normalize(Vector3.Cross(right, -Offset()));
            _target += (up * (float)delta.Y - right * (float)delta.X) * (_distance * 0.0012f);
            _free = true;
        }
        else if (e.RightButton == MouseButtonState.Pressed)
        {
            var position = Eye;
            var look = _free && _firstPerson;
            var speed = look ? 0.5f : 1;
            _yaw -= (float)delta.X * 0.008f * speed;
            _pitch = Math.Clamp(_pitch + (float)delta.Y * 0.006f * speed, -1.4f, 1.4f);
            if (look) _target = position - Offset(); // first person: look around from where the camera is
        }
        _redraw = true;
    }

    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        var up = e.Delta > 0;
        var painting = _tool is not (Tool.Navigate or Tool.Picker or Tool.Transform or Tool.Bucket or Tool.Guide);
        if (Adjusting && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) != 0)
        {
            var factor = up ? 1.01f : 1 / 1.01f;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Edit(d => d with { Width = d.Width * factor, Height = d.Height * factor }, false);
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Edit(d => d with { Width = d.Width * factor }, false);
            else Edit(d => d with { Angle = d.Angle + (up ? 0.01745f : -0.01745f) }, false);
            e.Handled = true;
            return;
        }
        if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetSize(_size * (up ? 1.03 : 1 / 1.03));
        else if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _aspect = Math.Clamp(_aspect * (up ? 1.02f : 1 / 1.02f), 0.05f, 20);
        else if (painting && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) _angle += up ? 0.01745f : -0.01745f;
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _fov = Math.Clamp(_fov - (up ? 3 : -3), 3, 100);
        else if (_free && _firstPerson) _target += -Offset() / _distance * (up ? 0.35f : -0.35f);
        else _distance = Math.Clamp(_distance * (up ? 0.88f : 1.14f), 0.1f, 60);
        Hover(e.GetPosition(Stage));
        FillAdjust();
        _redraw = true;
        e.Handled = true;
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || _painting || _dragging) return;
        if (_lineDraft && (e.Key == Key.Escape || e.Key == Key.Enter || (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)))
        {
            if (e.Key == Key.Enter) ApplyLine();
            else CancelLine();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Adjusting || _paintLayer != null) Deselect();
            else if (Chosen != null) ChooseLayer(null);
            else if (IsStamp(_tool)) Disarm();
            e.Handled = true;
            return;
        }
        if (Adjusting)
        {
            var fast = Keyboard.Modifiers == ModifierKeys.Shift;
            var handled = true;
            if (e.Key == Key.Left) Nudge(-1, 0, fast);
            else if (e.Key == Key.Right) Nudge(1, 0, fast);
            else if (e.Key == Key.Up) Nudge(0, 1, fast);
            else if (e.Key == Key.Down) Nudge(0, -1, fast);
            else if (e.Key == Key.Delete) DeleteSelected();
            else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) DuplicateSelected();
            else handled = false;
            if (handled) { e.Handled = true; return; }
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.Z) Undo();
            else if (e.Key == Key.Y) Redo();
            else if (e.Key == Key.S) SaveSkin();
            else return;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (e.Key == Key.V) ToggleCamera();
            else if (e.Key == Key.B) SetTool(Tool.Brush);
            else if (e.Key == Key.X) SetTool(Tool.Eraser);
            else if (e.Key == Key.I) SetTool(Tool.Picker);
            else if (e.Key == Key.P) SetTool(Tool.Navigate);
            else if (e.Key == Key.T) SetTool(Tool.Transform);
            else if (e.Key == Key.O) SetTool(Tool.ObjectEraser);
            else if (e.Key == Key.C) SetTool(Tool.Cut);
            else if (e.Key == Key.G) SetTool(Tool.Bucket);
            else if (e.Key == Key.L) SetTool(Tool.Line);
            else if (e.Key == Key.H) SetTool(Tool.Guide);
            else if (e.Key == Key.Enter && _tool == Tool.Cut) FinishCut();
            else if (e.Key == Key.OemOpenBrackets) SetSize(_size * 0.87);
            else if (e.Key == Key.Oem6) SetSize(_size * 1.15);
            else return;
        }
        else return;
        e.Handled = true;
    }
}
