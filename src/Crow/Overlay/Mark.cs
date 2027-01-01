using System.Windows;
using System.Windows.Media;

namespace Crow.Overlay;

/// <summary>Traits du sélecteur. Toujours un cœur clair et un bord d'encre : l'un des deux se voit sur n'importe quel fond (NFR-06).</summary>
static class Mark
{
    public static readonly Color InkColor = Color.FromRgb(0x15, 0x18, 0x1E), PlumeColor = Color.FromRgb(0xF6, 0xF7, 0xF9), AmberColor = Color.FromRgb(0xFF, 0xB0, 0x00); // charte
    public static readonly Brush Ink = Solid(InkColor), Plume = Solid(PlumeColor), Amber = Solid(AmberColor),
        Red = Solid(Color.FromRgb(0xD3, 0x2F, 0x33)), // rouge de l'enregistrement, à peine assombri : un texte blanc y fait 5:1
        Hover = Solid(Color.FromArgb(0x38, 0x80, 0x88, 0x94)), // fond d'un bouton d'une barre, sur un thème clair comme sur un sombre
        Edge = Solid(Color.FromRgb(0x5A, 0x62, 0x70)); // contour des étiquettes, celui de la barre de modes

    public static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Épaisseur d'un trait en pixels physiques : impaire, pour qu'il soit centré sur le pixel visé.</summary>
    public static int Core(double scale) => scale < 2 ? 1 : 3;

    /// <summary>Cadre, crochets d'angle et repères du milieu, à l'extérieur de la zone.</summary>
    /// <param name="pixel">Taille d'un pixel physique.</param>
    internal static IEnumerable<(Brush Brush, Rect Rect)> Frame(Rect z, double pixel)
    {
        double t = Math.Max(1, Math.Round(1 / pixel)) * pixel;
        foreach (var r in Around(z, 0, 2 * t)) yield return (Ink, r);
        foreach (var r in Around(z, 0, t)) yield return (Plume, r);

        double w = Math.Min(20 * t, z.Width / 3), h = Math.Min(20 * t, z.Height / 3);
        // Repères du milieu : absents d'un petit côté, où ils toucheraient les crochets.
        double length = 20 * t, midX = Middle(z.X, z.Width), midY = Middle(z.Y, z.Height);
        double Middle(double from, double side) => Math.Round((from + (side - length) / 2) / pixel) * pixel;
        foreach (var (brush, thick, edge) in new[] { (Ink, 4 * t, t), (Amber, 3 * t, 0.0) })
        {
            if (z.Width >= 4 * length)
                foreach (double y in new[] { z.Y - thick, z.Bottom }) yield return (brush, new(midX - edge, y, length + 2 * edge, thick));
            if (z.Height >= 4 * length)
                foreach (double x in new[] { z.X - thick, z.Right }) yield return (brush, new(x, midY - edge, thick, length + 2 * edge));
            foreach (bool right in new[] { false, true })
                foreach (bool bottom in new[] { false, true })
                {
                    double x = right ? z.Right : z.X - thick, y = bottom ? z.Bottom : z.Y - thick;
                    yield return (brush, new Rect(right ? z.Right - w - edge : z.X - thick, y, w + thick + edge, thick));
                    yield return (brush, new Rect(x, bottom ? z.Bottom - h - edge : z.Y - thick, thick, h + thick + edge));
                }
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
