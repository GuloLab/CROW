using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace Crow.Record;

/// <summary>La vidéo à plat : gardé en plein, retiré en hachures. Glisser sélectionne ; les deux poignées déplacent le début et la fin.</summary>
public sealed class Timeline : FrameworkElement
{
    const double Side = 14, Top = 14, Thick = 34, Grip = 10;
    VideoSession? session;
    Point pressed;
    (bool Trim, bool Start, bool Dragged)? gesture;

    /// <summary>Le repère, la sélection ou la découpe a changé à la souris. Vrai : l'utilisateur tient encore le bouton.</summary>
    public event Action<bool>? Changed;

    public Timeline() => (Focusable, Height, UseLayoutRounding, Cursor) = (true, Top + Thick + 12, true, Cursors.IBeam);

    public VideoSession? Session { get => session; set { session = value; InvalidateVisual(); } }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    double Wide => Math.Max(1, ActualWidth - 2 * Side);
    double X(int frame) => Side + Wide * frame / session!.Frames;
    int FrameAt(double x) => (int)Math.Round((x - Side) / Wide * session!.Frames);

    Rect Handle(bool start) => new(start ? X(session!.Cut.Span.From) - Grip : X(session!.Cut.Span.To), Top - 4, Grip, Thick + 8);

    /// <summary>Saisie un peu plus large que la poignée.</summary>
    bool? HandleAt(Point p)
    {
        foreach (bool start in new[] { true, false })
        {
            var r = Handle(start);
            r.Inflate(3, 6);
            if (r.Contains(p)) return start;
        }
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (session is null || !CaptureMouse()) return;
        Focus();
        pressed = e.GetPosition(this);
        if (HandleAt(pressed) is { } start) { gesture = (true, start, false); session.Grab(); }
        else
        {
            gesture = (false, false, false);
            if (e.ClickCount == 2 && session.Cut.Removed.FirstOrDefault(r => r.Contains(FrameAt(pressed.X))) is { Count: > 0 } removed) { session.MoveTo(removed.From); session.MoveTo(removed.To, extend: true); }
            else session.MoveTo(FrameAt(pressed.X), (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }
        e.Handled = true;
        Changed?.Invoke(true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (session is null) return;
        var p = e.GetPosition(this);
        if (gesture is not { } g) { Cursor = HandleAt(p) is null ? Cursors.IBeam : Cursors.SizeWE; return; }
        if (!g.Dragged && Math.Abs(p.X - pressed.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        gesture = g with { Dragged = true };
        int frame = FrameAt(g.Trim ? p.X + (g.Start ? Grip : -Grip) / 2 : p.X);
        if (g.Trim) session.Trim(g.Start, frame); else session.MoveTo(frame, extend: true);
        Changed?.Invoke(true);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (gesture is null) return;
        gesture = null;
        session!.Drop();
        Changed?.Invoke(false);
    }

    protected override void OnRender(DrawingContext d)
    {
        d.DrawRectangle(Brushes.Transparent, null, new(0, 0, ActualWidth, ActualHeight));
        if (session is null) return;
        Brush Find(string key) => (Brush)FindResource(key);
        Brush text = Find("TextFillColorPrimaryBrush"), back = Find(Shell.Palette.BackgroundKey), kept = Find("AccentFillColorDefaultBrush");
        var faint = new Pen(text, 1) { };
        Rect Part(FrameRange r) => new(new Point(X(r.From), Top), new Point(X(r.To), Top + Thick));

        d.PushOpacity(0.4);
        d.DrawRectangle(Hatch(text), faint, Part(new(0, session.Frames)));
        d.Pop();
        foreach (var r in session.Cut.Kept) { d.DrawRectangle(back, null, Part(r)); d.DrawRectangle(kept, null, Part(r)); }
        if (session.Selection is { } s)
        {
            d.PushOpacity(0.35);
            d.DrawRectangle(text, null, Part(s));
            d.Pop();
            var edge = Part(s); edge.Inflate(0, 3);
            d.DrawRectangle(null, new Pen(text, 2), edge);
        }
        foreach (bool start in new[] { true, false })
        {
            var r = Handle(start);
            d.DrawRoundedRectangle(text, new Pen(back, 1), r, 3, 3);
            double x = r.X + r.Width / 2, y = r.Y + r.Height / 2;
            d.DrawLine(new Pen(back, 2), new(x, y - 7), new(x, y + 7));
        }
        double at = X(session.Position);
        d.DrawLine(new Pen(back, 5), new(at, 6), new(at, Top + Thick + 9));
        d.DrawLine(new Pen(text, 2), new(at, 6), new(at, Top + Thick + 9));
        d.DrawEllipse(text, new Pen(back, 1.5), new(at, 6), 5.5, 5.5);
    }

    static DrawingBrush Hatch(Brush color) => new(new GeometryDrawing(null, new Pen(color, 1.5), Geometry.Parse("M0 8L8 0M-2 2L2 -2M6 10L10 6")))
    {
        TileMode = TileMode.Tile, Viewport = new(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new(0, 0, 8, 8), ViewboxUnits = BrushMappingMode.Absolute,
    };
}
