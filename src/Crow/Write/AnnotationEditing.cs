using System.Windows;
using System.Windows.Media;

namespace Crow.Write;

/// <summary>Géométrie de l'édition : viser, déplacer, redimensionner. Sans interface, donc testable.</summary>
public static class AnnotationEditing
{
    /// <summary>Annotation la plus haute sous ce point.</summary>
    /// <param name="tolerance">Marge autour du trait, en pixels de l'image : une ligne fine reste facile à saisir.</param>
    public static Annotation? Hit(this CrowDocument document, Point at, double tolerance) => document.Items.FindLast(a => Touches(a, at, tolerance));

    public static bool Touches(this Annotation a, Point at, double tolerance)
    {
        var outline = DocumentRenderer.Outline(a);
        bool solid = a is Arrow or Step or TextNote; // déjà un contour plein
        double stroke = solid ? 0 : a.Style.Thickness;
        return outline.StrokeContains(DocumentRenderer.Pen(Brushes.Black, stroke + 2 * tolerance), at) || ((solid || a.Style.Fill is not null) && outline.FillContains(at));
    }

    static bool IsLine(Annotation a) => a is Arrow or Shape { Kind: ShapeKind.Line };

    public static Annotation Move(this Annotation item, Vector by) => item switch
    {
        Span s => s with { From = s.From + by, To = s.To + by },
        TextNote t => t with { At = t.At + by },
        Step s => s with { At = s.At + by },
        _ => throw new NotSupportedException(),
    };

    /// <summary>Poignées : les deux extrémités d'un trait, ou les coins et milieux d'un cadre. Pour les deux, la dernière est <see cref="Span.To"/>.</summary>
    public static IReadOnlyList<Point> Handles(this Annotation item) => item switch
    {
        Span s when IsLine(s) => [s.From, s.To],
        Span s => [.. Box.Select(h => new Point(At(h.X, s.From.X, s.To.X), At(h.Y, s.From.Y, s.To.Y)))],
        TextNote t => [DocumentRenderer.Outline(t).Bounds.BottomRight],
        Step s => [s.At + Diagonal * s.Size / 2],
        _ => throw new NotSupportedException(),
    };

    static readonly Vector Diagonal = new(Math.Sqrt(0.5), Math.Sqrt(0.5));
    const double SmallestStep = 16, SmallestText = 8;

    // Position de chaque poignée d'un cadre : -1 du côté de From, 1 du côté de To, 0 au milieu.
    static readonly (int X, int Y)[] Box = [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];
    static double At(int side, double from, double to) => side < 0 ? from : side > 0 ? to : (from + to) / 2;

    /// <param name="constrain">Trait tous les 45° ; carré ou cercle pour un cadre tenu par un coin.</param>
    public static Annotation Resize(this Annotation item, int handle, Point to, bool constrain)
    {
        if (item is Step step) return step with { Size = Math.Max(SmallestStep, Math.Round((to - step.At).Length * 2)) };
        if (item is TextNote t)
        {
            var v = t.Handles()[0] - t.At; // la taille de police suit la diagonale ; le coin haut gauche ne bouge pas
            return t with { Size = Math.Max(SmallestText, Math.Round(t.Size * ((to - t.At) * v / v.LengthSquared))) };
        }
        if (item is not Span s) throw new NotSupportedException();
        if (IsLine(s))
        {
            var other = handle == 0 ? s.To : s.From;
            if (constrain) to = Snap(other, to);
            return handle == 0 ? s with { From = to } : s with { To = to };
        }
        var (x, y) = Box[handle];
        if (constrain && x != 0 && y != 0)
        {
            var other = new Point(At(-x, s.From.X, s.To.X), At(-y, s.From.Y, s.To.Y));
            double side = Math.Max(Math.Abs(to.X - other.X), Math.Abs(to.Y - other.Y));
            to = other + new Vector(to.X < other.X ? -side : side, to.Y < other.Y ? -side : side);
        }
        return s with
        {
            From = new(x < 0 ? to.X : s.From.X, y < 0 ? to.Y : s.From.Y),
            To = new(x > 0 ? to.X : s.To.X, y > 0 ? to.Y : s.To.Y),
        };
    }

    static Point Snap(Point from, Point to)
    {
        var v = to - from;
        double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * Math.PI / 4;
        var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
        var p = from + direction * (v * direction);
        return new(Math.Round(p.X, 6), Math.Round(p.Y, 6)); // sans le bruit du cosinus
    }
}
