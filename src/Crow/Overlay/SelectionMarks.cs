using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Crow.Overlay;

/// <summary>Cadre pointillé de la zone, crochets d'angle et repères au milieu des côtés, entièrement à l'extérieur d'elle.</summary>
sealed class SelectionFrame : FrameworkElement
{
    static readonly DashStyle Dashes = Dash();
    (Rect Zone, double Pixel, (bool Right, bool Bottom)? Active) shown;

    public SelectionFrame() => RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);

    static DashStyle Dash() { var d = new DashStyle([4, 4], 0); d.Freeze(); return d; }

    /// <param name="pixel">Taille d'un pixel physique.</param>
    /// <param name="active">Coin que déplacent les flèches ; null pour n'en marquer aucun.</param>
    public void Show(Rect zone, double pixel, (bool Right, bool Bottom)? active)
    {
        Visibility = zone.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (shown == (zone, pixel, active)) return;
        shown = (zone, pixel, active);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (shown.Zone.IsEmpty || shown.Pixel == 0) return;
        foreach (var (brush, r) in Mark.Frame(shown.Zone, shown.Pixel))
        {
            if (brush != Mark.Plume) { dc.DrawRectangle(brush, null, r); continue; }
            // Tirets blancs sur l'encre, qui reste continue : le cadre se voit sur tout fond.
            bool flat = r.Width > r.Height;
            double thick = flat ? r.Height : r.Width, half = thick / 2;
            var pen = new Pen(brush, thick) { DashStyle = Dashes, DashCap = PenLineCap.Flat };
            pen.Freeze();
            dc.DrawLine(pen, new(flat ? r.X : r.X + half, flat ? r.Y + half : r.Y), new(flat ? r.Right : r.X + half, flat ? r.Y + half : r.Bottom));
        }
        if (shown.Active is not { } a) return;
        var (z, t) = (shown.Zone, Math.Round(1 / shown.Pixel) * shown.Pixel);
        var center = new Point(a.Right ? z.Right + 5 * t : z.X - 5 * t, a.Bottom ? z.Bottom + 5 * t : z.Y - 5 * t);
        dc.DrawEllipse(Mark.Ink, null, center, 6.5 * t, 6.5 * t);
        dc.DrawEllipse(Mark.Amber, null, center, 5.5 * t, 5.5 * t);
    }
}

/// <summary>Ligne de repère, interrompue autour du point visé. Dessinée une fois, puis seulement déplacée : c'est ce qui la garde fluide.</summary>
sealed class Guide : FrameworkElement
{
    const int Gap = 16; // laisse voir le pointeur
    readonly bool vertical;
    (double Reach, double Scale) shown;

    public Guide(bool vertical)
    {
        this.vertical = vertical;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    /// <param name="at">Coin haut gauche du pixel visé.</param>
    /// <param name="reach">Plus grand côté de l'écran : la ligne le traverse où que soit le point.</param>
    public void Show(Point at, double reach, double scale)
    {
        Canvas.SetLeft(this, at.X);
        Canvas.SetTop(this, at.Y);
        Visibility = Visibility.Visible;
        if (shown == (reach, scale)) return;
        shown = (reach, scale);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (shown.Scale == 0) return;
        double p = 1 / shown.Scale, core = Mark.Core(shown.Scale) * p, from = (p - core) / 2, gap = Gap;
        foreach (double start in new[] { -shown.Reach, gap })
        {
            Draw(Mark.Ink, start, from - p, core + 2 * p);
            Draw(Mark.Amber, start, from, core);
        }
        void Draw(Brush brush, double start, double across, double thick) =>
            dc.DrawRectangle(brush, null, vertical ? new(across, start, thick, shown.Reach - gap) : new(start, across, shown.Reach - gap, thick));
    }
}
