using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Crow.Overlay;

/// <summary>Traits du sélecteur. Toujours un cœur clair et un bord d'encre : l'un des deux se voit sur n'importe quel fond (NFR-06).</summary>
static class Mark
{
    public static readonly Color InkColor = Color.FromRgb(0x15, 0x18, 0x1E), PlumeColor = Color.FromRgb(0xF6, 0xF7, 0xF9), AmberColor = Color.FromRgb(0xFF, 0xB0, 0x00); // charte
    public static readonly Brush Ink = Solid(InkColor), Plume = Solid(PlumeColor), Amber = Solid(AmberColor),
        Edge = Solid(Color.FromRgb(0x5A, 0x62, 0x70)); // contour des étiquettes, celui de la barre de modes

    public static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Épaisseur d'un trait en pixels physiques : impaire, pour qu'il soit centré sur le pixel visé.</summary>
    public static int Core(double scale) => scale < 2 ? 1 : 3;
}

/// <summary>Cadre de la zone et crochets d'angle, entièrement à l'extérieur d'elle.</summary>
sealed class SelectionFrame : FrameworkElement
{
    (Rect Zone, double Pixel, (bool Right, bool Bottom)? Active) shown;

    public SelectionFrame() => RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);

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
        foreach (var (brush, rect) in Lines(shown.Zone, shown.Pixel)) dc.DrawRectangle(brush, null, rect);
        if (shown.Active is not { } a) return;
        var (z, t) = (shown.Zone, Math.Round(1 / shown.Pixel) * shown.Pixel);
        var center = new Point(a.Right ? z.Right + 5 * t : z.X - 5 * t, a.Bottom ? z.Bottom + 5 * t : z.Y - 5 * t);
        dc.DrawEllipse(Mark.Ink, null, center, 6.5 * t, 6.5 * t);
        dc.DrawEllipse(Mark.Amber, null, center, 5.5 * t, 5.5 * t);
    }

    internal static IEnumerable<(Brush Brush, Rect Rect)> Lines(Rect z, double pixel)
    {
        double t = Math.Max(1, Math.Round(1 / pixel)) * pixel;
        foreach (var r in Around(z, 0, 2 * t)) yield return (Mark.Ink, r);
        foreach (var r in Around(z, 0, t)) yield return (Mark.Plume, r);

        double w = Math.Min(20 * t, z.Width / 3), h = Math.Min(20 * t, z.Height / 3);
        foreach (var (brush, thick, edge) in new[] { (Mark.Ink, 4 * t, t), (Mark.Amber, 3 * t, 0.0) })
            foreach (bool right in new[] { false, true })
                foreach (bool bottom in new[] { false, true })
                {
                    double x = right ? z.Right : z.X - thick, y = bottom ? z.Bottom : z.Y - thick;
                    yield return (brush, new Rect(right ? z.Right - w - edge : z.X - thick, y, w + thick + edge, thick));
                    yield return (brush, new Rect(x, bottom ? z.Bottom - h - edge : z.Y - thick, thick, h + thick + edge));
                }
    }

    /// <summary>Les quatre côtés d'un anneau autour de la zone.</summary>
    static IEnumerable<Rect> Around(Rect z, double gap, double thick)
    {
        double o = gap + thick;
        yield return new(z.X - o, z.Y - o, z.Width + 2 * o, thick);
        yield return new(z.X - o, z.Bottom + gap, z.Width + 2 * o, thick);
        yield return new(z.X - o, z.Y - o, thick, z.Height + 2 * o);
        yield return new(z.Right + gap, z.Y - o, thick, z.Height + 2 * o);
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
