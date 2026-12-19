using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Write;

/// <summary>Le seul rendu du document : l'éditeur et l'export passent par lui (ARCH § 8.3). Une unité vaut un pixel de l'image.</summary>
public static class DocumentRenderer
{
    /// <summary>Image et annotations, réduites au cadre ; le coin du cadre est en (0, 0).</summary>
    public static void Draw(DrawingContext dc, CrowDocument document, BitmapSource source)
    {
        var crop = document.Crop;
        dc.PushClip(Frozen(new RectangleGeometry(new(0, 0, crop.Width, crop.Height))));
        dc.PushTransform(Frozen(new TranslateTransform(-crop.X, -crop.Y)));
        dc.DrawImage(source, new(0, 0, document.Source.Width, document.Source.Height)); // en pixels, quels que soient les ppp du fichier
        var image = new Rect(0, 0, document.Source.Width, document.Source.Height);
        foreach (var item in document.Stacked())
            if (item is Redaction r) dc.DrawRectangle(Brush(Opaque(r.Style.Color)), null, Rect.Intersect(PixelBox(r), image));
            else if (item is Effect e) PixelEffects.Draw(dc, e, document, source);
            else Draw(dc, document, item);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>Annotations de bas en haut : les effets ne touchent que l'image, et rien ne passe au-dessus d'un masque.</summary>
    public static IEnumerable<Annotation> Stacked(this CrowDocument document) => document.Items.OrderBy(a => a switch { Effect => 0, Redaction => 2, _ => 1 });

    /// <summary>Pixels entiers touchés par ce cadre : un masque couvre aussi ceux qu'il n'atteint qu'en partie, sans bord lissé.</summary>
    internal static Rect PixelBox(Span s)
    {
        return new(new Point(Math.Floor(Near(Math.Min(s.From.X, s.To.X))), Math.Floor(Near(Math.Min(s.From.Y, s.To.Y)))),
            new Point(Math.Ceiling(Near(Math.Max(s.From.X, s.To.X))), Math.Ceiling(Near(Math.Max(s.From.Y, s.To.Y)))));

        static double Near(double v) => Math.Clamp(v, -1e6, 1e6); // démesuré, le cadre perdrait sa hauteur dans les arrondis, et le masque ne couvrirait plus rien
    }

    /// <summary>Un masque transparent ne masque rien, même demandé par un projet venu d'ailleurs.</summary>
    internal static Color Opaque(Color c) => Color.FromRgb(c.R, c.G, c.B);

    /// <summary>Image finale, indépendante du document et utilisable sur tout fil.</summary>
    public static BitmapSource Flatten(CrowDocument document, BitmapSource source)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen()) Draw(dc, document, source);
        var image = new RenderTargetBitmap(document.Crop.Width, document.Crop.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    static void Draw(DrawingContext dc, CrowDocument document, Annotation item)
    {
        var color = Brush(item.Style.Color);
        var fill = item.Style.Fill is { } f ? Brush(f) : null;
        switch (item)
        {
            case Arrow { Style.Dash: not Dash.Solid } a when a.From != a.To:
                var neck = Parts(a).Neck;
                double gap = a.Style.Dash == Dash.Dotted ? a.Style.Thickness * 1.5 : 0, shaft = (neck - a.From).Length; // centre du premier point : il ne touche pas la pointe
                // De la pointe vers l'arrière : un tiret coupé se voit moins au bout de la tige.
                if (shaft > gap) dc.DrawLine(Pen(color, a.Style.Thickness, dash: a.Style.Dash, ends: gap > 0 ? PenLineCap.Round : PenLineCap.Flat), neck + (a.From - neck) * (gap / shaft), a.From);
                dc.DrawGeometry(color, null, Outline(a, shaftless: true));
                break;
            case Arrow:
                dc.DrawGeometry(color, null, Outline(item));
                break;
            case Step s:
                dc.DrawGeometry(color, null, Outline(s));
                var digits = Format(document.NumberOf(s).ToString(CultureInfo.InvariantCulture), DefaultFont, s.Size * 0.55, FontWeights.SemiBold);
                double fit = Math.Min(1, s.Size * 0.8 / digits.Width); // trois chiffres tiennent encore dans la pastille
                var ink = digits.BuildGeometry(default);
                var at = s.At - new Vector(digits.Width * fit / 2, digits.Height * fit / 2);
                dc.DrawGeometry(Brush(Readable(s.Style.Color)), null, Frozen(new GeometryGroup { Children = { ink }, Transform = new MatrixTransform(fit, 0, 0, fit, at.X, at.Y) }));
                break;
            case Pointer p:
                dc.DrawImage(ImageOf(p), new(p.From, p.To));
                break;
            case TextNote t:
                if (fill is not null) dc.DrawGeometry(fill, null, Outline(t));
                dc.DrawGeometry(Brush(InkOf(t.Style)), null, Layout(t).Ink);
                break;
            case Stroke { Highlighter: true } s:
                dc.DrawGeometry(null, Pen(Frozen(new SolidColorBrush(s.Style.Color) { Opacity = 0.4 }), s.Style.Thickness, PenLineJoin.Round), Outline(s)); // un seul tracé : la teinte ne s'accumule pas aux croisements
                break;
            case Stroke s:
                dc.DrawGeometry(null, Pen(color, s.Style.Thickness, PenLineJoin.Round, s.Style.Dash), Outline(s));
                break;
            default:
                dc.DrawGeometry(fill, Pen(color, item.Style.Thickness, dash: item.Style.Dash), Outline(item));
                break;
        }
    }

    static readonly ConditionalWeakTable<byte[], BitmapSource> images = new(); // déplacer un pointeur garde le même fichier d'image

    /// <exception cref="InvalidDataException">Illisible, ou plus grande que tout pointeur de Windows.</exception>
    internal static BitmapSource ImageOf(Pointer p) => images.GetValue(p.Png, static png => Library.CrowFile.Decode(png, 512, 512 * 512));

    /// <summary>Couleur du texte : celle du style, sauf sur un fond plein de cette même couleur.</summary>
    public static Color InkOf(Style style) => style.Fill == style.Color ? Readable(style.Color) : style.Color;

    /// <summary>Noir ou blanc, selon le plus lisible sur ce fond : toujours 4,5:1 au moins (NFR-06).</summary>
    public static Color Readable(Color back)
    {
        static double Linear(byte c) => c <= 10 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        double light = 0.2126 * Linear(back.R) + 0.7152 * Linear(back.G) + 0.0722 * Linear(back.B);
        return light > 0.179 ? Colors.Black : Colors.White;
    }

    public const string DefaultFont = "Segoe UI";

    /// <summary>Polices installées. Un projet venu d'ailleurs n'en désigne pas d'autre : pour WPF, un nom de police peut être l'adresse d'un fichier du réseau.</summary>
    public static IReadOnlyDictionary<string, FontFamily> InstalledFonts => fonts.Value;
    static readonly Lazy<IReadOnlyDictionary<string, FontFamily>> fonts = new(() => Fonts.SystemFontFamilies.DistinctBy(f => f.Source, StringComparer.OrdinalIgnoreCase).OrderBy(f => f.Source).ToDictionary(f => f.Source, StringComparer.OrdinalIgnoreCase));

    static FormattedText Format(string text, string font, double size, FontWeight weight) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new(InstalledFonts.GetValueOrDefault(font) ?? new(DefaultFont), FontStyles.Normal, weight, FontStretches.Normal), size, Brushes.Black, 1);

    // Tracé des lettres plutôt que texte : même dessin à tous les zooms et à l'export. Gardé tant que l'annotation existe.
    static readonly ConditionalWeakTable<TextNote, TextLayout> layouts = new();
    sealed record TextLayout(Geometry Ink, Rect Box);
    static TextLayout Layout(TextNote note) => layouts.GetValue(note, static t =>
    {
        var text = Format(t.Text, t.Font, t.Size, FontWeights.Normal);
        return new(Frozen(text.BuildGeometry(t.At)), new(t.At, new Size(text.WidthIncludingTrailingWhitespace, text.Height)));
    });

    /// <summary>Marge du fond autour du texte.</summary>
    public static double PaddingOf(TextNote t) => Math.Round(t.Size / 4);

    static Rect Around(TextNote t)
    {
        var box = Layout(t).Box;
        box.Inflate(PaddingOf(t), PaddingOf(t));
        return box;
    }

    /// <summary>Contour exact, pour dessiner comme pour viser à la souris.</summary>
    public static Geometry Outline(Annotation item) => item switch
    {
        Arrow a => Outline(a),
        Shape { Kind: ShapeKind.Line } s => Frozen(new LineGeometry(s.From, s.To)),
        Shape { Kind: ShapeKind.Rectangle } s => Frozen(new RectangleGeometry(new(s.From, s.To))),
        Shape { Kind: ShapeKind.Ellipse } s => Frozen(new EllipseGeometry(new(s.From, s.To))),
        Step s => Frozen(new EllipseGeometry(s.At, s.Size / 2, s.Size / 2)),
        TextNote t => Frozen(new RectangleGeometry(Around(t), t.Size / 6, t.Size / 6)),
        Stroke s => Outline(s),
        Pointer p => Frozen(new RectangleGeometry(new(p.From, p.To))),
        Redaction or Effect => Frozen(new RectangleGeometry(PixelBox((Span)item))),
        _ => throw new NotSupportedException($"Rendu de {item.GetType().Name}"), // l'omettre livrerait une image fausse, au pire un secret sans son masque
    };

    /// <summary>Tige et pointe d'un seul tenant : une couleur transparente garde la même teinte partout.</summary>
    /// <param name="shaftless">La pointe seule : la tige est en tirets.</param>
    static Geometry Outline(Arrow a, bool shaftless = false)
    {
        if (a.From == a.To) return Geometry.Empty;
        var (side, neck, head) = Parts(a);
        double shaft = a.Style.Thickness / 2;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(a.To, isFilled: true, isClosed: true);
            if (shaftless) c.PolyLineTo([neck + side * head / 2, neck - side * head / 2], isStroked: false, isSmoothJoin: false);
            else c.PolyLineTo([neck + side * head / 2, neck + side * shaft, a.From + side * shaft, a.From - side * shaft, neck - side * shaft, neck - side * head / 2], isStroked: false, isSmoothJoin: false);
        }
        return Frozen(g);
    }

    /// <returns>Direction en travers, point où la tige rejoint la pointe, longueur de la pointe.</returns>
    static (Vector Side, Point Neck, double Head) Parts(Arrow a)
    {
        var along = a.To - a.From;
        double length = along.Length, head = Math.Min(length, 6 + 3.5 * a.Style.Thickness); // tout en pointe si elle est très courte
        along /= length;
        return (new(-along.Y, along.X), a.To - along * head, head);
    }

    static Geometry Outline(Stroke s)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(s.Points[0], isFilled: false, isClosed: false);
            c.PolyLineTo([.. s.Points.Skip(s.Points.Length == 1 ? 0 : 1)], isStroked: true, isSmoothJoin: false); // un seul point : une pastille
        }
        return Frozen(g);
    }

    static SolidColorBrush Brush(Color c) => Frozen(new SolidColorBrush(c));

    /// <summary>Trait puis vide, en épaisseurs de trait.</summary>
    internal static readonly DoubleCollection Dashes = Frozen(new DoubleCollection([3, 2])), Dots = Frozen(new DoubleCollection([0, 2]));
    static readonly DashStyle dashed = Frozen(new DashStyle(Dashes, 0)), dotted = Frozen(new DashStyle(Dots, 0));
    internal static Pen Pen(Brush brush, double thickness, PenLineJoin join = PenLineJoin.Miter, Dash dash = Dash.Solid, PenLineCap ends = PenLineCap.Round) => Frozen(new Pen(brush, thickness)
    {
        LineJoin = join, StartLineCap = ends, EndLineCap = ends,
        DashStyle = dash switch { Dash.Dashed => dashed, Dash.Dotted => dotted, _ => DashStyles.Solid }, DashCap = dash == Dash.Dotted ? PenLineCap.Round : PenLineCap.Flat,
    });

    static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
}
