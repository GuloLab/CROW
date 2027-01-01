using System.Windows;
using System.Windows.Media;

namespace Crow.Write;

/// <summary>Flèches et lignes reliées à des formes : un bout relié vise le centre de sa forme et s'arrête à son contour.</summary>
public static class Connectors
{
    public static bool IsLine(this Annotation a) => a is Arrow or Shape { Kind: ShapeKind.Line };
    public static bool CanLink(this Annotation a) => a is Shape { Kind: not ShapeKind.Line } or TextNote or Step or Picture or Stamp;

    /// <summary>Forme à laquelle un bout lâché ici se relie. Une forme sans fond ne l'attire que par son contour : une flèche peut désigner ce qu'elle entoure.</summary>
    public static Annotation? LinkAt(this CrowDocument document, Point at, double tolerance)
    {
        var near = document.Stacked().Where(a => !a.Hidden && a.CanLink() && Near(a)).ToList();
        return near.FindLast(a => a is not TextNote { Balloon: null }) ?? near.LastOrDefault(); // le texte posé dans une forme est à elle

        bool Near(Annotation a) => a is Picture ? DocumentRenderer.Outline(a).StrokeContains(DocumentRenderer.Pen(Brushes.Black, 2 * tolerance), at) : a.Touches(at, tolerance);
    }

    /// <summary>Le document où chaque bout relié a rejoint sa forme ; celui d'une forme disparue reste où il est, libre.</summary>
    public static CrowDocument Relinked(this CrowDocument document)
    {
        if (!document.Items.Exists(a => a is Span { Start: not null } or Span { End: not null })) return document;
        var items = document.Items;
        foreach (var (i, item) in document.Items.Index())
            if (item is Span line && (line.Start ?? line.End) is not null && Follow(line, document) is var now && now != line) items = items.SetItem(i, now);
        return ReferenceEquals(items, document.Items) ? document : document with { Items = items };
    }

    static Span Follow(Span line, CrowDocument document)
    {
        Annotation? start = Find(line.Start), end = Find(line.End);
        line = line with { Start = start?.Id, End = end?.Id };
        Point a = start?.Center() ?? line.From, b = end?.Center() ?? line.To;
        return a == b ? line with { From = a, To = b } : line with { From = start is null ? a : Edge(start, a, b), To = end is null ? b : Edge(end, b, a) };

        Annotation? Find(Guid? id) => id is null ? null : document.Items.Find(i => i.Id == id);
    }

    /// <summary>Où le trait qui part du centre quitte la forme, bord compris. Le centre si l'autre bout est dedans.</summary>
    static Point Edge(Annotation item, Point center, Point toward)
    {
        var along = toward - center;
        double far = 0, border = item is Shape ? item.Style.Thickness / 2 : 0;
        foreach (var figure in DocumentRenderer.Outline(item).GetFlattenedPathGeometry(0.25, ToleranceType.Absolute).Figures)
        {
            List<Point> points = [figure.StartPoint, .. figure.Segments.SelectMany(s => s switch { PolyLineSegment p => p.Points, LineSegment l => [l.Point], _ => Enumerable.Empty<Point>() }), figure.StartPoint];
            foreach (var (p, q) in points.Zip(points.Skip(1)))
            {
                var side = q - p;
                double cross = Vector.CrossProduct(along, side);
                if (Math.Abs(cross) < 1e-9) continue;
                double t = Vector.CrossProduct(p - center, side) / cross, u = Vector.CrossProduct(p - center, along) / cross;
                if (t is < 0 or > 1 || u is < -1e-9 or > 1 + 1e-9) continue;
                far = Math.Max(far, t + Math.Min(border * side.Length / Math.Abs(cross), 3 * border / along.Length)); // le bord a une épaisseur, plus longue à traverser de biais
            }
        }
        var edge = center + along * Math.Min(1, far);
        return far == 0 ? center : new(Math.Round(edge.X), Math.Round(edge.Y));
    }
}

/// <summary>Aimantation : ce qui bouge s'aligne sur les bords et les milieux de ses voisins.</summary>
static class Magnet
{
    /// <param name="reach">Distance d'attraction, en pixels de l'image.</param>
    /// <param name="across">Attire de gauche à droite ; <paramref name="down"/>, de haut en bas.</param>
    /// <returns>Ce qu'il faut ajouter au déplacement, en pixels entiers, et les repères à montrer.</returns>
    public static (Vector By, List<(Point From, Point To)> Guides) Pull(Rect box, IReadOnlyList<Rect> others, double reach, bool across = true, bool down = true)
    {
        var by = new Vector(across ? Nearest(Xs(box), others.SelectMany(Xs)) : 0, down ? Nearest(Ys(box), others.SelectMany(Ys)) : 0);
        box.Offset(by);
        var guides = new List<(Point From, Point To)>();
        foreach (var o in others)
        {
            var all = Rect.Union(o, box);
            if (across) guides.AddRange(Xs(o).Where(x => Xs(box).Any(m => Math.Abs(m - x) <= 0.5)).Select(x => (new Point(x, all.Top), new Point(x, all.Bottom))));
            if (down) guides.AddRange(Ys(o).Where(y => Ys(box).Any(m => Math.Abs(m - y) <= 0.5)).Select(y => (new Point(all.Left, y), new Point(all.Right, y))));
        }
        return (by, guides);

        double Nearest(double[] mine, IEnumerable<double> theirs) => theirs.SelectMany(t => mine.Select(m => Math.Round(t - m))).Where(d => Math.Abs(d) <= reach).DefaultIfEmpty(0).MinBy(Math.Abs);
        static double[] Xs(Rect r) => r.Width == 0 ? [r.Left] : [r.Left, (r.Left + r.Right) / 2, r.Right];
        static double[] Ys(Rect r) => r.Height == 0 ? [r.Top] : [r.Top, (r.Top + r.Bottom) / 2, r.Bottom];
    }
}
