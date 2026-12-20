using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace Crow.Write;

/// <summary>Surface d'édition : la part de WPF.</summary>
public sealed partial class EditorCanvas : FrameworkElement
{
    Point? grabbed;

    public EditorCanvas() => (ClipToBounds, UseLayoutRounding, Focusable) = (true, true, true);

    /// <summary>Sans lui, un lecteur d'écran n'annoncerait que la fenêtre.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;
    /// <summary>En pixels de l'écran.</summary>
    Size Extent => new(ActualWidth * Dpi, ActualHeight * Dpi);

    void Redraw()
    {
        RenderOptions.SetBitmapScalingMode(this, Scaling);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // reçoit la souris partout
        Draw(dc);
    }

    /// <summary>Points parcourus dans cet élément depuis le dernier message : Windows en regroupe plusieurs quand le geste est rapide.</summary>
    internal static IEnumerable<Point> Passed(UIElement on, MouseEventArgs e)
    {
        if (e.StylusDevice is { } pen) return pen.GetStylusPoints(on).Select(p => p.ToPoint());
        int count = Mouse.GetIntermediatePoints(on, trail); // du plus récent au plus ancien
        return count > 0 ? trail.Take(count).Reverse() : [e.GetPosition(on)];
    }
    static readonly Point[] trail = new Point[64];

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Place(); }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); Place(); }

    // Molette : défilement, horizontal avec Maj, zoom sous le pointeur avec Ctrl. Bouton du milieu : déplacement.
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double notches = e.Delta / 120.0; // fraction de cran sur un pavé tactile
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetZoom(Zoom * Math.Pow(1.25, notches), e.GetPosition(this));
        else Pan(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? new(notches * 48, 0) : new(0, notches * 48));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && CaptureMouse()) grabbed = e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (grabbed is not { } from) return;
        grabbed = e.GetPosition(this);
        Pan(grabbed.Value - from);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Middle) ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => grabbed = null;
}
