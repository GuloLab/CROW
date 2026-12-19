using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;

namespace Crow.Write;

/// <summary>Géométrie de l'édition : viser, déplacer, redimensionner. Sans interface, donc testable.</summary>
public static class AnnotationEditing
{
    /// <summary>Annotation la plus haute sous ce point.</summary>
    /// <param name="tolerance">Marge autour du trait, en pixels de l'image : une ligne fine reste facile à saisir.</param>
    public static Annotation? Hit(this CrowDocument document, Point at, double tolerance) => document.Stacked().LastOrDefault(a => Touches(a, at, tolerance));

    public static bool Touches(this Annotation a, Point at, double tolerance)
    {
        var outline = DocumentRenderer.Outline(a);
        bool solid = a is Arrow or Step or TextNote or Redaction or Effect or Pointer; // déjà un contour plein
        double stroke = solid ? 0 : a.Style.Thickness;
        return outline.StrokeContains(DocumentRenderer.Pen(Brushes.Black, stroke + 2 * tolerance, a is Stroke ? PenLineJoin.Round : PenLineJoin.Miter), at) || ((solid || a.Style.Fill is not null) && outline.FillContains(at));
    }

    static bool IsLine(Annotation a) => a is Arrow or Shape { Kind: ShapeKind.Line };

    public static Annotation Move(this Annotation item, Vector by) => item switch
    {
        Span s => s with { From = s.From + by, To = s.To + by },
        TextNote t => t with { At = t.At + by, Balloon = t.Balloon is { } b ? b with { Tail = b.Tail + by } : null },
        Step s => s with { At = s.At + by },
        Stroke s => s with { Points = [.. s.Points.Select(p => p + by)] },
        _ => throw new NotSupportedException(),
    };

    /// <summary>Poignées : les deux extrémités d'un trait, ou les coins et milieux d'un cadre. Pour les deux, la dernière est <see cref="Span.To"/>.</summary>
    public static IReadOnlyList<Point> Handles(this Annotation item) => item switch
    {
        Pointer p => [p.To], // si petit que huit poignées le cacheraient
        Span s when IsLine(s) => [s.From, s.To],
        Span s => Around(s.From, s.To),
        TextNote { Balloon: { } b } t => [DocumentRenderer.BoxOf(t).BottomRight, b.Tail],
        TextNote t => [DocumentRenderer.BoxOf(t).BottomRight],
        Step s => [s.At + Diagonal * s.Size / 2],
        Stroke { Points.Length: <= 2 } s => s.Points, // trait droit : ses extrémités
        Stroke s => Around(Bounds(s)),
        _ => throw new NotSupportedException(),
    };

    static Point[] Around((Point From, Point To) box) => Around(box.From, box.To);
    static Point[] Around(Point from, Point to) => [.. Box.Select(h => new Point(At(h.X, from.X, to.X), At(h.Y, from.Y, to.Y)))];
    static (Point From, Point To) Bounds(Stroke s) => (new(s.Points.Min(p => p.X), s.Points.Min(p => p.Y)), new(s.Points.Max(p => p.X), s.Points.Max(p => p.Y)));

    static readonly Vector Diagonal = new(Math.Sqrt(0.5), Math.Sqrt(0.5));
    const double SmallestStep = 16, SmallestText = 8;

    // Position de chaque poignée d'un cadre : -1 du côté de From, 1 du côté de To, 0 au milieu.
    static readonly (int X, int Y)[] Box = [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];
    static double At(int side, double from, double to) => side < 0 ? from : side > 0 ? to : (from + to) / 2;

    /// <param name="constrain">Trait tous les 45° ; carré ou cercle pour un cadre tenu par un coin ; proportions gardées pour un dessin.</param>
    public static Annotation Resize(this Annotation item, int handle, Point to, bool constrain)
    {
        if (item is Step step) return step with { Size = Math.Max(SmallestStep, Math.Round((to - step.At).Length * 2)) };
        if (item is TextNote { Balloon: { } b } bubble && handle == 1) return bubble with { Balloon = b with { Tail = to } };
        if (item is TextNote t)
        {
            var v = t.Handles()[0] - t.At; // la taille de police suit la diagonale ; le coin haut gauche ne bouge pas
            return t with { Size = Math.Max(SmallestText, Math.Round(t.Size * ((to - t.At) * v / v.LengthSquared))) };
        }
        if (item is Pointer p)
        {
            var d = p.To - p.From; // comme un texte : il garde ses proportions
            return d.Length == 0 ? p : p with { To = p.From + d * Math.Max(SmallestText / d.Length, (to - p.From) * d / d.LengthSquared) };
        }
        if (item is Stroke stroke) return Stretch(stroke, handle, to, constrain);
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

    /// <summary>Redimensionnement au clavier : la dernière poignée se déplace ; un texte ou une étape grandit vers la droite et le bas.</summary>
    public static Annotation Grow(this Annotation item, Vector by) => item switch
    {
        TextNote t => t with { Size = Math.Clamp(t.Size + by.X + by.Y, SmallestText, 1000) },
        Step s => s with { Size = Math.Clamp(s.Size + by.X + by.Y, SmallestStep, 1000) },
        _ => item.Resize(item.Handles().Count - 1, item.Handles()[^1] + by, constrain: false),
    };

    static Stroke Stretch(Stroke s, int handle, Point to, bool constrain)
    {
        if (s.Points.Length <= 2) return s with { Points = s.Points.SetItem(handle, constrain && s.Points.Length == 2 ? Snap(s.Points[1 - handle], to) : to) };
        var (from, end) = Bounds(s);
        var (x, y) = Box[handle];
        var still = new Point(At(-x, from.X, end.X), At(-y, from.Y, end.Y)); // côté opposé
        double fx = Factor(x, to.X - still.X, end.X - from.X), fy = Factor(y, to.Y - still.Y, end.Y - from.Y);
        if (constrain && x != 0 && y != 0) fx = fy = Math.Max(fx, fy);
        return s with { Points = [.. s.Points.Select(p => still + new Vector((p.X - still.X) * fx, (p.Y - still.Y) * fy))] };

        static double Factor(int side, double length, double size) => side == 0 || size == 0 ? 1 : side * length / size;
    }

    /// <summary>Retire les points qui n'apportent rien : le tracé ne s'écarte jamais de plus de <paramref name="gap"/> (Ramer, Douglas et Peucker).</summary>
    public static ImmutableArray<Point> Simplify(ImmutableArray<Point> points, double gap)
    {
        if (points.Length < 2) return points;
        var keep = new bool[points.Length];
        keep[0] = keep[^1] = true;
        var parts = new Stack<(int First, int Last)>([(0, points.Length - 1)]); // pile plutôt que récursion : un tracé peut être très long
        while (parts.TryPop(out var part))
        {
            var (a, b) = (points[part.First], points[part.Last]);
            var ab = b - a;
            double worst = gap * gap;
            int at = -1;
            for (int i = part.First + 1; i < part.Last; i++)
            {
                double along = ab.LengthSquared == 0 ? 0 : Math.Clamp((points[i] - a) * ab / ab.LengthSquared, 0, 1); // distance au segment : un aller-retour garde sa pointe
                double d = (points[i] - (a + ab * along)).LengthSquared;
                if (d > worst) (worst, at) = (d, i);
            }
            if (at < 0) continue;
            keep[at] = true;
            parts.Push((part.First, at));
            parts.Push((at, part.Last));
        }
        return [.. points.Where((_, i) => keep[i])];
    }

    internal static Point Snap(Point from, Point to)
    {
        var v = to - from;
        double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * Math.PI / 4;
        var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
        var p = from + direction * (v * direction);
        return new(Math.Round(p.X, 6), Math.Round(p.Y, 6)); // sans le bruit du cosinus
    }
}
