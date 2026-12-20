using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Crow.Shell;
using SkiaSharp;
using Pixels = System.Windows.Size;

namespace Crow.Write;

/// <summary>Surface d'édition : la part d'Avalonia. Le dessin est celui des exports, posé tel quel sur sa toile.</summary>
public sealed partial class EditorCanvas : Control
{
    Point? grabbed;
    bool stale = true;
    SKPicture? picture;

    public EditorCanvas() => (ClipToBounds, Focusable) = (true, true);
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    double Dpi => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
    /// <summary>En pixels de l'écran.</summary>
    Pixels Extent => new(Bounds.Width * Dpi, Bounds.Height * Dpi);

    void Redraw() { stale = true; InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        if (stale) // enregistré ici, dans le fil de l'interface : celui du rendu ne fait que le rejouer
        {
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen()) { dc.Scaling = Scaling; Draw(dc); }
            (picture, stale) = (visual.Picture, false);
        }
        context.Custom(new Scene(new(Bounds.Size), picture));
    }

    internal sealed class Scene(Rect bounds, SKPicture? picture) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p); // reçoit la souris partout
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => other is Scene s && s.Picture == picture && s.Bounds == bounds;
        SKPicture? Picture => picture;
        public void Render(ImmediateDrawingContext context)
        {
            if (picture is null || context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            lease.SkCanvas.Save();
            lease.SkCanvas.ClipRect(bounds.ToSKRect());
            lease.SkCanvas.DrawPicture(picture);
            lease.SkCanvas.Restore();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); Place(); }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top) top.ScalingChanged += Rescaled;
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top) top.ScalingChanged -= Rescaled;
    }
    void Rescaled(object? sender, EventArgs e) => Place();

    // Molette : défilement, horizontal avec Maj, zoom sous le pointeur avec Ctrl ou Commande. Bouton du milieu : déplacement.
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | Ui.Command)) != 0) SetZoom(Zoom * Math.Pow(1.25, e.Delta.Y), e.GetPosition(this).Core());
        else Pan(e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0 ? new(e.Delta.Y * 48, 0) : new(e.Delta.X * 48, e.Delta.Y * 48));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed) grabbed = e.GetPosition(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (grabbed is not { } from) return;
        grabbed = e.GetPosition(this);
        Pan(grabbed.Value.Core() - from.Core());
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); if (e.InitialPressMouseButton == MouseButton.Middle) grabbed = null; }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); grabbed = null; }
}
