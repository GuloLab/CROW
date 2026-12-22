using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;
using Crow.Capture;

namespace Crow.Write;

/// <summary>Géométrie de l'édition : viser, déplacer, redimensionner. Sans interface, donc testable.</summary>
public static class AnnotationEditing
{
    /// <summary>Annotation la plus haute sous ce point.</summary>
    /// <param name="tolerance">Marge autour du trait, en pixels de l'image : une ligne fine reste facile à saisir.</param>
    public static Annotation? Hit(this CrowDocument document, Point at, double tolerance) => document.Stacked().LastOrDefault(a => a.IsFree && Touches(a, at, tolerance));

    public static bool Touches(this Annotation a, Point at, double tolerance)
    {
        if (a is Patch patch) return PatchMask.Covers(patch, at); // ses trous laissent passer
        var outline = DocumentRenderer.Outline(a);
        bool solid = a is Arrow or Step or TextNote or Redaction or Effect or Pointer or Picture or Stamp or Lens; // déjà un contour plein
        double stroke = solid ? 0 : a.Style.Thickness;
        return outline.StrokeContains(DocumentRenderer.Pen(Brushes.Black, stroke + 2 * tolerance, a is Stroke ? PenLineJoin.Round : PenLineJoin.Miter), at) || ((solid || a.Style.Fill is not null) && outline.FillContains(at));
    }

    public static Annotation Move(this Annotation item, Vector by) => item switch
    {
        Span s => s with { From = s.From + by, To = s.To + by },
        TextNote t => t with { At = t.At + by, Balloon = t.Balloon is { } b ? b with { Tail = b.Tail + by } : null },
        Step s => s with { At = s.At + by },
        Stroke s => s with { Points = [.. s.Points.Select(p => p + by)] },
        _ => throw new NotSupportedException(),
    };

    /// <summary>Le reste a un sens, comme une flèche, ou n'en a qu'un, comme un masque.</summary>
    public static bool CanTurn(this Annotation a) => a is Shape { Kind: not ShapeKind.Line } or TextNote { Balloon: null } or Picture or Stamp or Stroke { Points.Length: > 2 };

    /// <summary>Point autour duquel elle tourne.</summary>
    public static Point Center(this Annotation a) => a switch
    {
        Span s => Middle(s.From, s.To),
        TextNote t => DocumentRenderer.BoxOf(t) is var b ? Middle(b.TopLeft, b.BottomRight) : default,
        Step s => s.At,
        Stroke s => Bounds(s) is var b ? Middle(b.From, b.To) : default,
        _ => throw new NotSupportedException(),
    };
    static Point Middle(Point a, Point b) => a + (b - a) / 2;

    static Point Turned(Point p, Point about, double degrees)
    {
        var m = Matrix.Identity;
        m.RotateAt(degrees, about.X, about.Y);
        return m.Transform(p);
    }

    /// <param name="degrees">Depuis la position droite ; un dessin n'en garde pas trace, il repart toujours de 0.</param>
    public static Annotation TurnTo(this Annotation item, double degrees)
    {
        degrees = Math.IEEERemainder(degrees, 360);
        var center = item.Center();
        return item is Stroke s ? s with { Points = [.. s.Points.Select(p => Turned(p, center, degrees))] } : item with { Angle = degrees };
    }

    /// <summary>Poignée de rotation : au-dessus de l'annotation, ou dessous si le cadre la cacherait.</summary>
    public static Point? Knob(this Annotation item, double distance, PixelRect crop)
    {
        if (!item.CanTurn()) return null;
        var center = item.Center();
        var up = new Vector(0, distance + (item is TextNote t ? DocumentRenderer.BoxOf(t).Height / 2 : Math.Abs(Upright(item)[1].Y - center.Y)));
        Point above = Turned(center - up, center, item.Angle), below = Turned(center + up, center, item.Angle);
        return !Inside(above) && Inside(below) ? below : above;

        bool Inside(Point p) => p.X >= crop.X && p.X <= crop.Right && p.Y >= crop.Y && p.Y <= crop.Bottom;
    }

    /// <summary>L'image entière et ce qu'elle porte, retournées ou tournées d'un quart de tour vers la droite. Les textes, les étapes et le pointeur suivent en restant droits, donc lisibles.</summary>
    public static CrowDocument Turned(this CrowDocument d, bool flip)
    {
        int width = d.Source.Width, height = d.Source.Height;
        var c = d.Crop;
        return d with
        {
            Source = (flip ? d.Source with { Turns = (4 - d.Source.Turns) % 4, Mirrored = !d.Source.Mirrored } : d.Source with { Width = height, Height = width, Turns = (d.Source.Turns + 1) % 4 }) with { Cuts = Turned(d.Source, flip) },
            Crop = flip ? c with { X = width - c.Right } : new(height - c.Bottom, c.X, c.Height, c.Width),
            Items = [.. d.Items.Select(Turn)],
        };

        Point Map(Point p) => flip ? new(width - p.X, p.Y) : new(height - p.Y, p.X);
        double Angle(Annotation a) => Math.IEEERemainder(flip ? -a.Angle : a.Angle + 90, 360);
        Annotation Follow(Annotation a) => a.Move(Map(a.Center()) - a.Center());
        // Resté droit, un texte large près d'un bord en sortirait.
        Annotation Kept(Annotation a)
        {
            var (box, w, h) = (DocumentRenderer.Outline(a).Bounds, flip ? width : height, flip ? height : width);
            return a.Move(new(Math.Max(0, Math.Min(box.X, w - box.Width)) - box.X, Math.Max(0, Math.Min(box.Y, h - box.Height)) - box.Y));
        }
        Annotation Turn(Annotation a) => a switch
        {
            Picture p => Follow(p) is Picture now ? now with { Angle = Angle(p), Mirrored = p.Mirrored ^ flip } : p,
            Patch p => p with { From = Map(p.From), To = Map(p.To), Png = PatchMask.Turned(p, flip) },
            TextNote { Balloon: { } b } t => ((TextNote)Kept(Follow(t with { Balloon = b with { Tail = t.Center() } }))) with { Balloon = b with { Tail = Map(b.Tail) } },
            TextNote t => Kept(Follow(t with { Angle = flip ? -t.Angle : t.Angle })),
            Lens l => ((Lens)Follow(l)) with { Focus = Map(l.Focus) },
            Pointer or Step or Stamp => Follow(a),
            // Toutes les formes sont les mêmes vues de droite à gauche ; celles-ci le sont aussi couchées.
            Shape { Angle: 0 } s when !flip && s.Kind is ShapeKind.Triangle or ShapeKind.Hexagon or ShapeKind.Star => Follow(s) with { Angle = 90 },
            Shape { Angle: not 0 } s => Follow(s) with { Angle = Angle(s) },
            Span s => s with { From = Map(s.From), To = Map(s.To) },
            Stroke s => s with { Points = [.. s.Points.Select(Map)] },
            _ => throw new NotSupportedException(),
        };
    }

    /// <summary>Les mêmes annotations sur une nouvelle image (CAP-21). De la même taille, elle garde aussi le cadre et les bandes retirées ; sinon, ce qui tomberait dehors est ramené au bord.</summary>
    /// <param name="pointer">Celui de la nouvelle capture ; l'ancien part avec son image.</param>
    public static CrowDocument On(this CrowDocument d, int width, int height, Pointer? pointer = null)
    {
        bool whole = (width, height) == d.Source.Uncut, same = whole || (width, height) == (d.Source.Width, d.Source.Height);
        var image = new Rect(0, 0, width, height);
        IEnumerable<Annotation> items = d.Items.Where(a => a is not Pointer && (same || a is not Patch p || image.Contains(new Rect(p.From, p.To))));
        if (!same) items = items.Select(Inside);
        return (d with
        {
            Source = same ? new("", d.Source.Width, d.Source.Height) { Cuts = whole ? d.Source.Cuts : null } : new("", width, height),
            Crop = same ? d.Crop : new(0, 0, width, height),
            Items = pointer is null ? [.. items] : [pointer, .. items],
        }).Bounded();

        Annotation Inside(Annotation a)
        {
            var b = a is Stroke s ? new Rect(Bounds(s).From, Bounds(s).To) : DocumentRenderer.Outline(a).Bounds;
            if (b.IsEmpty || b.IntersectsWith(image)) return a;
            static double Back(double from, double to, double size) => from >= size ? Math.Floor(size - Math.Min(to - from, size) - from) : to <= 0 ? Math.Ceiling(-from) : 0;
            return a.Move(new(Back(b.Left, b.Right, width), Back(b.Top, b.Bottom, height)));
        }
    }

    /// <summary>Retire une bande de l'image et rapproche ce qui l'entoure. Ce qui tient tout entier dans la bande part avec elle.</summary>
    public static CrowDocument Without(this CrowDocument d, bool rows, int at, int size)
    {
        int length = rows ? d.Source.Height : d.Source.Width;
        (at, int end) = (Math.Clamp(at, 0, length), Math.Clamp(at + size, 0, length));
        size = end - at;
        if (size <= 0 || size >= length) return d;
        var c = d.Crop;
        var (from, to) = rows ? (c.Y, c.Bottom) : (c.X, c.Right);
        if (from >= at && to <= end) return d; // il ne resterait rien à voir
        (from, to) = ((int)Map(from), (int)Map(to));
        return d with
        {
            Source = d.Source with { Width = d.Source.Width - (rows ? 0 : size), Height = d.Source.Height - (rows ? size : 0), Cuts = (d.Source.Cuts ?? []).Add(new(rows, at, size)) },
            Crop = rows ? c with { Y = from, Height = to - from } : c with { X = from, Width = to - from },
            Items = [.. d.Items.Where(a => !Inside(a)).Select(Close)],
        };

        double Map(double v) => v < at ? v : v < end ? at : v - size;
        Point Near(Point p) => rows ? new(p.X, Map(p.Y)) : new(Map(p.X), p.Y);
        bool Inside(Annotation a) => (a is Stroke s ? new Rect(Bounds(s).From, Bounds(s).To) : DocumentRenderer.Outline(a).Bounds) is { IsEmpty: false } b && (rows ? b.Top >= at && b.Bottom <= end : b.Left >= at && b.Right <= end);
        Annotation Close(Annotation a) => a switch
        {
            Patch p => p with { From = Near(p.From), To = Near(p.To), Png = PatchMask.Without(p, rows, at, size) },
            TextNote { Balloon: { } b } t => ((TextNote)t.Move(Near(t.Center()) - t.Center())) with { Balloon = b with { Tail = Near(b.Tail) } },
            Lens l => ((Lens)l.Move(Near(l.Center()) - l.Center())) with { Focus = Near(l.Focus) },
            Stroke s => s with { Points = [.. s.Points.Select(Near)] },
            { Angle: not 0 } or Picture or Pointer or Stamp or Step or TextNote => a.Move(Near(a.Center()) - a.Center()), // ni coupé, ni écrasé
            Span s => s with { From = Near(s.From), To = Near(s.To) },
            _ => throw new NotSupportedException(),
        };
    }

    /// <summary>Les bandes, dans le sens de l'image retournée ou tournée.</summary>
    static ImmutableList<Cut>? Turned(ImageRef image, bool flip)
    {
        if (image.Cuts is null) return null;
        var (width, height) = image.Uncut;
        var cuts = ImmutableList.CreateBuilder<Cut>();
        foreach (var c in image.Cuts)
        {
            cuts.Add(c.Rows ? flip ? c : new(false, height - c.At - c.Size, c.Size) : flip ? c with { At = width - c.At - c.Size } : c with { Rows = true });
            if (c.Rows) height -= c.Size; else width -= c.Size;
        }
        return cuts.ToImmutable();
    }

    /// <summary>Poignées : les deux extrémités d'un trait, ou les coins et milieux d'un cadre. Pour les deux, la dernière est <see cref="Span.To"/>.</summary>
    public static IReadOnlyList<Point> Handles(this Annotation item) => item.Angle == 0 ? Upright(item) : [.. Upright(item).Select(h => Turned(h, item.Center(), item.Angle))];

    static IReadOnlyList<Point> Upright(Annotation item) => item switch
    {
        Pointer p => [p.To], // si petit que huit poignées le cacheraient
        Span s when s.IsLine() => [s.From, s.To],
        Lens { IsAway: true } l => [.. Around(l.From, l.To), l.Focus],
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

    /// <summary>Côtés que cette poignée d'un cadre déplace.</summary>
    internal static (bool Across, bool Down) Sides(int handle) => handle >= Box.Length ? default : (Box[handle].X != 0, Box[handle].Y != 0);

    // Position de chaque poignée d'un cadre : -1 du côté de From, 1 du côté de To, 0 au milieu.
    static readonly (int X, int Y)[] Box = [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];
    static double At(int side, double from, double to) => side < 0 ? from : side > 0 ? to : (from + to) / 2;

    /// <param name="constrain">Trait tous les 45° ; carré ou cercle pour un cadre tenu par un coin ; proportions gardées pour un dessin. Une image les garde toujours par un coin.</param>
    public static Annotation Resize(this Annotation item, int handle, Point to, bool constrain)
    {
        if (item.Angle != 0)
        {
            // Redressée, agrandie, puis remise : le côté opposé ne bouge pas à l'écran, alors que le centre change.
            var about = item.Center();
            var upright = (item with { Angle = 0 }).Resize(handle, Turned(to, about, -item.Angle), constrain);
            return upright.Move(Turned(upright.Center(), about, item.Angle) - upright.Center()) with { Angle = item.Angle };
        }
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
        if (s.IsLine())
        {
            var other = handle == 0 ? s.To : s.From;
            if (constrain) to = Snap(other, to);
            return handle == 0 ? s with { From = to } : s with { To = to };
        }
        if (s is Lens lens && handle == Box.Length) return lens with { Focus = to };
        var (x, y) = Box[handle];
        if (s is Picture or Stamp or Lens && x != 0 && y != 0)
        {
            var other = new Point(At(-x, s.From.X, s.To.X), At(-y, s.From.Y, s.To.Y));
            var d = new Point(At(x, s.From.X, s.To.X), At(y, s.From.Y, s.To.Y)) - other;
            if (d.Length > 0) to = other + d * Math.Max(SmallestText / d.Length, (to - other) * d / d.LengthSquared);
            to = new(Math.Round(to.X), Math.Round(to.Y));
        }
        else if (constrain && x != 0 && y != 0)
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
        Lens => item.Resize(Box.Length - 1, item.Handles()[Box.Length - 1] + by, constrain: false),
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

    /// <summary>Ce qu'il reste d'un dessin après le passage d'une gomme ronde : des morceaux, ou rien. Null s'il n'est pas touché.</summary>
    /// <param name="radius">De la gomme ; l'épaisseur du trait s'y ajoute, pour que ses bouts ronds s'arrêtent au bord.</param>
    public static List<Stroke>? Erase(this Stroke s, Point at, double radius)
    {
        double r = radius + s.Style.Thickness / 2;
        if (s.Points.Length == 1) return (s.Points[0] - at).Length < r ? [] : null;
        // Frôler un trait large n'y laisserait pas de trou : ses deux bouts ronds se recouvriraient.
        double reach = radius * (radius + s.Style.Thickness);
        if (!s.Points.Zip(s.Points.Skip(1)).Any(p => SquaredDistance(at, p.First, p.Second) < reach)) return null;
        var parts = new List<List<Point>>();
        List<Point>? part = null;
        for (int i = 1; i < s.Points.Length; i++)
        {
            var (a, b) = (s.Points[i - 1], s.Points[i]);
            var (d, f) = (b - a, a - at);
            // Entrée et sortie du cercle, en fraction du segment.
            double qa = d.LengthSquared, qb = f * d, disc = qb * qb - qa * (f.LengthSquared - r * r);
            double enter = 2, leave = 2;
            if (qa == 0) { if (f.Length < r) (enter, leave) = (0, 1); }
            else if (disc > 0) (enter, leave) = ((-qb - Math.Sqrt(disc)) / qa, (-qb + Math.Sqrt(disc)) / qa);
            if (enter >= 1 || leave <= 0) { Add(a, b); continue; } // hors du cercle
            if (enter > 0) Add(a, a + d * enter);
            part = null;
            if (leave < 1) Add(a + d * leave, b);
        }
        return [.. parts.Where(p => p.Zip(p.Skip(1), (a, b) => (b - a).Length).Sum() >= 1).Select((p, i) => s with { Id = i == 0 ? s.Id : Guid.NewGuid(), Points = [.. p] })]; // sans miettes

        void Add(Point a, Point b)
        {
            if (part is null) parts.Add(part = [a]);
            part.Add(b);
        }
    }

    /// <summary>Au segment, pas à la droite : un aller-retour garde sa pointe.</summary>
    static double SquaredDistance(Point p, Point a, Point b)
    {
        var ab = b - a;
        double along = ab.LengthSquared == 0 ? 0 : Math.Clamp((p - a) * ab / ab.LengthSquared, 0, 1);
        return (p - (a + ab * along)).LengthSquared;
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
            double worst = gap * gap;
            int at = -1;
            for (int i = part.First + 1; i < part.Last; i++)
            {
                double d = SquaredDistance(points[i], a, b);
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
