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
    public static void Draw(DrawingContext dc, CrowDocument document, BitmapSource source) => DrawOriented(dc, document, Oriented(source, document.Source));

    static void DrawOriented(DrawingContext dc, CrowDocument document, BitmapSource source)
    {
        var crop = document.Crop;
        dc.PushClip(Frozen(new RectangleGeometry(new(0, 0, crop.Width, crop.Height))));
        dc.PushTransform(Frozen(new TranslateTransform(-crop.X, -crop.Y)));
        dc.DrawImage(source, new(0, 0, document.Source.Width, document.Source.Height)); // en pixels, quels que soient les ppp du fichier
        var image = new Rect(0, 0, document.Source.Width, document.Source.Height);
        bool lit = false;
        foreach (var item in document.Stacked())
            if (item.Hidden) continue;
            else if (item is Effect { Kind: EffectKind.Spotlight } s) { if (!lit) DrawSpotlights(dc, document, s, image); lit = true; }
            else if (item is Lens l) DrawLens(dc, document, l, source);
            else if (item is Redaction r) dc.DrawRectangle(Brush(Opaque(r.Style.Color)), null, Rect.Intersect(PixelBox(r), image));
            else if (item is Effect e) PixelEffects.Draw(dc, e, document, source);
            else if (item is Patch p) dc.DrawImage(PatchMask.ImageOf(p), new(p.From, p.To));
            else Draw(dc, document, item);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>Document dont le dessin prendrait des minutes ou des gigaoctets. L'utilisateur peut l'ouvrir ; CROW ne le dessine pas de lui-même.</summary>
    internal static bool IsHeavy(CrowDocument document)
    {
        var image = new Rect(0, 0, document.Source.Width, document.Source.Height);
        return document.Items.Count > 20_000 || document.Items.Count(i => i is Lens or Effect { Kind: EffectKind.Spotlight }) > 100
            || document.Items.OfType<Stroke>().Sum(s => (long)s.Points.Length) > 1_000_000 || document.Items.OfType<TextNote>().Sum(t => (long)t.Text.Length) > 200_000
            || document.Items.OfType<Effect>().Where(e => e.Kind != EffectKind.Spotlight).Sum(e => Rect.Intersect(PixelBox(e), image) is { IsEmpty: false } r ? r.Width * r.Height : 0) > 500_000_000;
    }

    /// <summary>Annotations de bas en haut : les effets et les zones recouvertes ne touchent que l'image, et rien ne passe au-dessus d'un masque.</summary>
    public static IEnumerable<Annotation> Stacked(this CrowDocument document) => document.Items.OrderBy(a => a switch { Effect { Kind: EffectKind.Spotlight } => 1, Effect or Patch => 0, Redaction => 3, _ => 2 });

    /// <summary>Assombrit l'image partout sauf dans les projecteurs, réunis.</summary>
    static void DrawSpotlights(DrawingContext dc, CrowDocument document, Effect first, Rect image)
    {
        Geometry dark = new RectangleGeometry(image);
        foreach (var s in document.Items.OfType<Effect>().Where(e => e is { Kind: EffectKind.Spotlight, Hidden: false }))
        {
            var box = PixelBox(s);
            double corner = Math.Min(12, Math.Min(box.Width, box.Height) / 4);
            dark = Geometry.Combine(dark, new RectangleGeometry(box, corner, corner), GeometryCombineMode.Exclude, null, 0.1, ToleranceType.Absolute);
        }
        dc.DrawGeometry(Brush(Color.FromArgb((byte)Math.Round(Math.Clamp(first.Strength, 0, 100) * 2.55), 0, 0, 0)), null, Frozen(dark));
    }

    static readonly ConditionalWeakTable<Lens, Tuple<CrowDocument, BitmapSource, Int32Rect, BitmapSource>> seen = new();

    /// <summary>Ce que la loupe montre est d'abord fondu pixel par pixel, masques compris : l'agrandir ne laisse rien filtrer à leur bord.</summary>
    static void DrawLens(DrawingContext dc, CrowDocument document, Lens l, BitmapSource source)
    {
        var box = new Rect(l.From, l.To);
        if (box.Width < 1 || box.Height < 1) return;
        var center = l.Center();
        Vector half = new(box.Width / 2 / l.Zoom, box.Height / 2 / l.Zoom);
        var edge = Pen(Brush(l.Style.Color), l.Style.Thickness);
        var small = new EllipseGeometry(l.Focus, half.X, half.Y);
        DrawShadow(dc, l);
        if (l.IsAway)
        {
            var along = center - l.Focus;
            dc.DrawLine(edge, l.Focus + along * Reach(along, half), center - along * Reach(along, half * l.Zoom));
            dc.DrawGeometry(null, edge, Frozen(small));
        }
        var lens = Frozen(new EllipseGeometry(box));
        dc.PushClip(lens);
        dc.DrawRectangle(Brushes.White, null, box);
        var bare = document with { Items = document.Items.RemoveAll(a => a is Lens), Crop = document.Whole, Finish = null };
        var part = Rect.Intersect(new(l.Focus - half - new Vector(2, 2), l.Focus + half + new Vector(2, 2)), new(0, 0, document.Source.Width, document.Source.Height));
        if (!part.IsEmpty && part.Width >= 1 && part.Height >= 1)
        {
            var r = new Int32Rect((int)part.X, (int)part.Y, (int)Math.Ceiling(part.Right) - (int)part.X, (int)Math.Ceiling(part.Bottom) - (int)part.Y);
            if (!seen.TryGetValue(l, out var known) || known.Item3 != r || known.Item4 != source || known.Item1.Source != bare.Source || !known.Item1.Items.SequenceEqual(bare.Items))
                seen.AddOrUpdate(l, known = new(bare, Render(bare with { Crop = new(r.X, r.Y, r.Width, r.Height) }, source), r, source));
            var group = new DrawingGroup { Children = { new ImageDrawing(known.Item2, new(center + (new Point(r.X, r.Y) - l.Focus) * l.Zoom, new Size(r.Width * l.Zoom, r.Height * l.Zoom))) } };
            RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
            dc.DrawDrawing(Frozen(group));
        }
        dc.Pop();
        dc.DrawGeometry(null, edge, lens);

        // Part du trajet passée dans l'ellipse.
        static double Reach(Vector v, Vector radius) => 1 / Math.Sqrt(v.X * v.X / (radius.X * radius.X) + v.Y * v.Y / (radius.Y * radius.Y));
    }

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
    public static BitmapSource Flatten(CrowDocument document, BitmapSource source) => Render(document, Oriented(source, document.Source));

    /// <param name="source">Déjà dans le sens du document.</param>
    static BitmapSource Render(CrowDocument document, BitmapSource source)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen()) DrawOriented(dc, document, source);
        var image = new RenderTargetBitmap(document.Crop.Width, document.Crop.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    /// <summary>Image qui sort de CROW : aplatie, puis encadrée et mise à la taille voulue.</summary>
    public static BitmapSource Final(CrowDocument document, BitmapSource source)
    {
        var flat = Flatten(document, source);
        if (document.Finish is not { } f) return flat;
        var (width, height) = SizeOf(document);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, f.Scale == 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(Frozen(new ScaleTransform(width / (document.Crop.Width + 2.0 * f.Margin), height / (document.Crop.Height + 2.0 * f.Margin))));
            dc.PushTransform(Frozen(new TranslateTransform(f.Margin, f.Margin)));
            DrawFinish(dc, document);
            dc.DrawImage(flat, new(0, 0, document.Crop.Width, document.Crop.Height));
        }
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    /// <summary>Taille de l'image qui sort de CROW.</summary>
    public static (int Width, int Height) SizeOf(CrowDocument document)
    {
        var f = document.Finish ?? Finish.None;
        return (Side(document.Crop.Width), Side(document.Crop.Height));
        int Side(int length) => (int)Math.Clamp(Math.Round((length + 2 * f.Margin) * f.Scale), 1, 32768);
    }

    /// <summary>Cadre et ombre autour de l'image visible, dont le coin est en (0, 0).</summary>
    internal static void DrawFinish(DrawingContext dc, CrowDocument document)
    {
        if (document.Finish is not { } f) return;
        var box = new Rect(-f.Border, -f.Border, document.Crop.Width + 2 * f.Border, document.Crop.Height + 2 * f.Border);
        if (f.Shadow)
            for (int i = 0; i < 9; i++) // de plus en plus large et toujours aussi pâle, comme l'ombre d'une annotation
                dc.DrawRoundedRectangle(Brush(Color.FromArgb(13, 0, 0, 0)), null, Rect.Inflate(Rect.Offset(box, 0, 4), 2 * i, 2 * i), 2 * i, 2 * i);
        if (f.Border > 0) dc.DrawRectangle(Brush(f.Color), null, box);
    }

    /// <summary>Couleur montrée à cet endroit, annotations et masques compris : jamais celle qu'un masque cache. Null hors du cadre.</summary>
    public static Color? ColorAt(CrowDocument document, BitmapSource source, Point at)
    {
        int x = (int)Math.Floor(Math.Clamp(at.X, -1, 1e6)), y = (int)Math.Floor(Math.Clamp(at.Y, -1, 1e6));
        if (!document.Crop.Contains(x, y)) return null;
        var pixel = new byte[4];
        Flatten(document with { Crop = new(x, y, 1, 1) }, source).CopyPixels(pixel, 4, 0);
        return pixel[3] == 0 ? null : Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    /// <summary>Une annotation seule, sauf un masque, un effet ou une zone recouverte, qui ont besoin de l'image.</summary>
    internal static void Draw(DrawingContext dc, CrowDocument document, Annotation item)
    {
        DrawShadow(dc, item);
        dc.PushTransform(TurnOf(item));
        var color = Brush(item.Style.Color);
        var fill = item.Style.Fill is { } f ? Brush(f) : null;
        switch (item)
        {
            case Stamp s:
                dc.DrawGeometry(color, null, Upright(s));
                if (Sign(s.Kind).Glyph is { } glyph)
                {
                    dc.PushTransform(InBox(s));
                    dc.DrawGeometry(null, Pen(Brush(Readable(s.Style.Color)), 2, PenLineJoin.Round), glyph);
                    dc.Pop();
                }
                break;
            case Arrow a:
                DrawArrow(dc, a, color, 0);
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
            case Picture p:
                var (image, box) = (ImageOf(p), new Rect(p.From, p.To));
                if (p.Mirrored) dc.PushTransform(Frozen(new ScaleTransform(-1, 1, box.X + box.Width / 2, 0)));
                if (p.Angle == 0 && (box.Width, box.Height) == (image.PixelWidth, image.PixelHeight)) dc.DrawImage(image, box); // pixels intacts
                else
                {
                    var smooth = new DrawingGroup { Children = { new ImageDrawing(image, box) } };
                    RenderOptions.SetBitmapScalingMode(smooth, BitmapScalingMode.HighQuality); // celui de l'image d'origine ne garderait qu'un pixel sur plusieurs
                    dc.DrawDrawing(Frozen(smooth));
                }
                if (p.Mirrored) dc.Pop();
                break;
            case TextNote t:
                if (fill is not null || t.Balloon is not null) dc.DrawGeometry(fill, t.Balloon is null ? null : Pen(color, BorderOf(t)), Upright(t));
                dc.DrawGeometry(Brush(InkOf(t.Style)), null, Layout(t).Ink);
                break;
            case Stroke { Highlighter: true } s:
                dc.DrawGeometry(null, Pen(Frozen(new SolidColorBrush(s.Style.Color) { Opacity = 0.4 }), s.Style.Thickness, PenLineJoin.Round), Outline(s)); // un seul tracé : la teinte ne s'accumule pas aux croisements
                break;
            case Stroke s:
                dc.DrawGeometry(null, Pen(color, s.Style.Thickness, PenLineJoin.Round, s.Style.Dash), Outline(s));
                break;
            default:
                dc.DrawGeometry(fill, Pen(color, item.Style.Thickness, dash: item.Style.Dash), Upright(item));
                break;
        }
        dc.Pop();
    }

    static void DrawShadow(DrawingContext dc, Annotation item)
    {
        var turn = TurnOf(item);
        if (item.Style.Shadow && item is not (Pointer or Picture or Stroke { Highlighter: true }))
            foreach (double spread in (double[])[0, 2, 4, 6]) // de plus en plus large et toujours aussi pâle : un bord doux, sans calcul de flou
            {
                dc.PushOpacity(0.09); // pour l'ensemble : pas plus foncé où le trait recouvre le fond
                dc.PushTransform(ShadowOffset); // dehors : l'ombre tombe du même côté quel que soit l'angle
                dc.PushTransform(turn);
                Silhouette(dc, item, spread);
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
    }

    static Transform TurnOf(Annotation item) => item.Angle == 0 ? Transform.Identity : Frozen(new RotateTransform(item.Angle, item.Center().X, item.Center().Y));

    static readonly ConditionalWeakTable<BitmapSource, Tuple<ImageRef, BitmapSource>> oriented = new(); // la dernière orientation montrée

    /// <summary>Image d'origine dans le sens du document.</summary>
    internal static BitmapSource Oriented(BitmapSource source, ImageRef of)
    {
        if (of is { Turns: 0, Mirrored: false, Cuts: null }) return source;
        if (oriented.TryGetValue(source, out var known) && (known.Item1.Turns, known.Item1.Mirrored) == (of.Turns, of.Mirrored) && (known.Item1.Cuts ?? []).SequenceEqual(of.Cuts ?? [])) return known.Item2;
        var image = Shortened(of is { Turns: 0, Mirrored: false } ? source : Turned(source, of.Turns, of.Mirrored), of.Cuts ?? []);
        oriented.AddOrUpdate(source, new(of, image));
        return image;
    }

    /// <summary>Retourne, puis tourne vers la droite, sans perte.</summary>
    internal static BitmapSource Turned(BitmapSource source, int turns, bool mirrored) => Frozen(new CachedBitmap(
        new TransformedBitmap(source, new TransformGroup { Children = { new ScaleTransform(mirrored ? -1 : 1, 1), new RotateTransform(90 * turns) } }), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));

    /// <summary>Sans les bandes retirées.</summary>
    static BitmapSource Shortened(BitmapSource image, IReadOnlyList<Cut> cuts)
    {
        if (cuts.Count == 0) return image;
        if (image.Format.BitsPerPixel < 32) image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int size = image.Format.BitsPerPixel / 8, width = image.PixelWidth, height = image.PixelHeight;
        int[] xs = [.. Enumerable.Range(0, width)], ys = [.. Enumerable.Range(0, height)];
        foreach (var c in cuts) if (c.Rows) ys = [.. ys[..c.At], .. ys[(c.At + c.Size)..]]; else xs = [.. xs[..c.At], .. xs[(c.At + c.Size)..]];
        var row = new byte[width * size];
        var pixels = new byte[xs.Length * size * ys.Length];
        for (int y = 0; y < ys.Length; y++)
        {
            image.CopyPixels(new(0, ys[y], width, 1), row, row.Length, 0);
            for (int x = 0; x < xs.Length; x++) row.AsSpan(xs[x] * size, size).CopyTo(pixels.AsSpan((y * xs.Length + x) * size));
        }
        return Frozen(BitmapSource.Create(xs.Length, ys.Length, 96, 96, image.Format, image.Palette, pixels, xs.Length * size));
    }

    static readonly TranslateTransform ShadowOffset = Frozen(new TranslateTransform(3, 3));

    /// <summary>Forme noire de l'annotation, élargie de <paramref name="spread"/>. Un fond transparent ne fait pas d'ombre : elle le salirait.</summary>
    static void Silhouette(DrawingContext dc, Annotation item, double spread)
    {
        var black = Brushes.Black;
        bool solid = item.Style.Fill?.A == 255;
        switch (item)
        {
            case Arrow a: DrawArrow(dc, a, black, spread); break;
            case Step or Stamp or Lens: dc.DrawGeometry(black, Pen(black, spread), Upright(item)); break;
            case TextNote t:
                if (solid || t.Balloon is not null) dc.DrawGeometry(solid ? black : null, Pen(black, (t.Balloon is null ? 0 : BorderOf(t)) + spread), Upright(t));
                if (!solid) dc.DrawGeometry(black, Pen(black, spread / 2), Layout(t).Ink); // lettres fines : un bord plus serré
                break;
            default: dc.DrawGeometry(solid ? black : null, Pen(black, item.Style.Thickness + spread, item is Stroke ? PenLineJoin.Round : PenLineJoin.Miter, item.Style.Dash), Upright(item)); break;
        }
    }

    static void DrawArrow(DrawingContext dc, Arrow a, Brush color, double spread)
    {
        var edge = spread > 0 ? Pen(color, spread) : null;
        if (a.Style.Dash == Dash.Solid || a.From == a.To) { dc.DrawGeometry(color, edge, Outline(a)); return; }
        var (_, neck, back, _) = Parts(a);
        bool dotted = a.Style.Dash == Dash.Dotted;
        double gap = dotted ? a.Style.Thickness * 1.5 : 0, shaft = (neck - back).Length; // centre du premier point : il ne touche pas la pointe
        // De la pointe vers l'arrière : un tiret coupé se voit moins au bout de la tige.
        if (shaft > (a.Both ? 2 * gap : gap)) dc.DrawLine(Pen(color, a.Style.Thickness + spread, dash: a.Style.Dash, ends: dotted ? PenLineCap.Round : PenLineCap.Flat), neck + (back - neck) * (gap / shaft), a.Both ? back + (neck - back) * (gap / shaft) : back);
        dc.DrawGeometry(color, edge, Outline(a, shaftless: true));
    }

    static readonly ConditionalWeakTable<byte[], BitmapSource> images = new(); // déplacer un pointeur garde le même fichier d'image

    /// <exception cref="InvalidDataException">Illisible, ou plus grande que tout pointeur de Windows.</exception>
    internal static BitmapSource ImageOf(Pointer p) => images.GetValue(p.Png, static png => Library.CrowFile.Decode(png, 512, 512 * 512));
    /// <exception cref="InvalidDataException">Illisible ou démesurée.</exception>
    internal static BitmapSource ImageOf(Picture p) => images.GetValue(p.Png, static png => Library.CrowFile.Decode(png, 32768, Library.CrowFile.MaxPixels));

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

    static FormattedText Format(string text, string font, double size, FontWeight weight, FontStyle style = default) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new(InstalledFonts.GetValueOrDefault(font) ?? new(DefaultFont), style, weight, FontStretches.Normal), size, Brushes.Black, 1);

    // Tracé des lettres plutôt que texte : même dessin à tous les zooms et à l'export. Gardé tant que l'annotation existe.
    static readonly ConditionalWeakTable<TextNote, TextLayout> layouts = new();
    sealed record TextLayout(Geometry Ink, Rect Box, Geometry Outline);
    static TextLayout Layout(TextNote note) => layouts.GetValue(note, static t =>
    {
        var text = Format(t.Text, t.Font, t.Size, t.Bold ? FontWeights.Bold : FontWeights.Normal, t.Italic ? FontStyles.Italic : FontStyles.Normal);
        var size = new Size(text.WidthIncludingTrailingWhitespace, text.Height);
        text.TextAlignment = Alignment(t.Align);
        var ink = Frozen(text.BuildGeometry(t.At + new Vector(size.Width * (int)t.Align / 2, 0))); // aligné autour de ce point
        var box = new Rect(t.At, size);
        double padding = PaddingOf(t);
        if (t.Balloon is not { } balloon)
        {
            box.Inflate(padding, padding);
            return new(ink, box, Frozen(new RectangleGeometry(box, t.Size / 6, t.Size / 6)));
        }
        box.Inflate(padding + Math.Max(0, t.Size - size.Width) / 2, padding); // encore vide, elle a déjà une forme
        if (balloon.Oval) box.Inflate(box.Width * 0.15, box.Height * 0.15);
        return new(ink, box, Around(box, balloon));
    });

    /// <summary>Cadre ou ovale, et sa pointe, d'un seul tenant.</summary>
    static Geometry Around(Rect box, Balloon balloon)
    {
        Geometry body = balloon.Oval ? new EllipseGeometry(box) : new RectangleGeometry(box, Math.Min(box.Width, box.Height) / 5, Math.Min(box.Width, box.Height) / 5);
        double half = Math.Min(box.Width, box.Height) / 5; // demi-largeur de la pointe à sa base
        Point center = box.TopLeft + (box.BottomRight - box.TopLeft) / 2;
        var foot = new Point(Math.Clamp(balloon.Tail.X, box.Left + 2 * half, box.Right - 2 * half), Math.Clamp(balloon.Tail.Y, box.Top + 2 * half, box.Bottom - 2 * half));
        if (balloon.Oval) foot = center + (foot - center) * 0.6;
        var along = balloon.Tail - foot;
        if (along.Length == 0 || box.Contains(balloon.Tail)) return Frozen(body);
        along.Normalize();
        var side = new Vector(-along.Y, along.X) * half;
        return Frozen(Geometry.Combine(body, Polygon([foot + side, balloon.Tail, foot - side]), GeometryCombineMode.Union, null, 0.02, ToleranceType.Absolute)); // courbes lisses jusqu'à 800 %
    }

    static Geometry Polygon(Point[] points)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(points[0], isFilled: true, isClosed: true);
            c.PolyLineTo(points[1..], isStroked: true, isSmoothJoin: false);
        }
        return Frozen(g);
    }

    internal static TextAlignment Alignment(TextAlign align) => align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Left };

    /// <summary>Marge du fond autour du texte.</summary>
    public static double PaddingOf(TextNote t) => Math.Round(t.Size / (t.Balloon is null ? 4 : 2));
    /// <summary>Cadre du texte et de son fond, sans la pointe d'une bulle.</summary>
    internal static Rect BoxOf(TextNote t) => Layout(t).Box;
    /// <summary>Contour d'une bulle : il suit la taille du texte.</summary>
    static double BorderOf(TextNote t) => Math.Max(1, Math.Round(t.Size / 12));

    // Sommets dans un cadre de 1 sur 1.
    static readonly Point[] triangle = [new(0.5, 0), new(1, 1), new(0, 1)], diamond = [new(0.5, 0), new(1, 0.5), new(0.5, 1), new(0, 0.5)], hexagon = [new(0.25, 0), new(0.75, 0), new(1, 0.5), new(0.75, 1), new(0.25, 1), new(0, 0.5)], star = Star();
    static Point[] Star()
    {
        var points = Enumerable.Range(0, 10).Select(i => new Point((i % 2 == 0 ? 1 : 0.382) * Math.Sin(i * Math.PI / 5), -(i % 2 == 0 ? 1 : 0.382) * Math.Cos(i * Math.PI / 5))).ToArray();
        double left = points.Min(p => p.X), top = points.Min(p => p.Y), width = points.Max(p => p.X) - left, height = points.Max(p => p.Y) - top;
        return [.. points.Select(p => new Point((p.X - left) / width, (p.Y - top) / height))];
    }
    // Dans un carré de 16. Un corps, et un signe tracé par-dessus.
    static readonly Geometry disc = Geometry.Parse("M8 0 A8 8 0 1 1 8 16 A8 8 0 1 1 8 0 Z");
    static readonly (Geometry Body, Geometry? Glyph)[] signs = // ordre de StampKind
    [
        (disc, Geometry.Parse("M4.3 8.4 L7 11 L11.8 5.4")), (disc, Geometry.Parse("M5.2 5.2 L10.8 10.8 M10.8 5.2 L5.2 10.8")),
        (Geometry.Parse("M7 1.1 C7.5 0.3 8.5 0.3 9 1.1 L15.7 13.2 C16.2 14.1 15.7 15 14.7 15 H1.3 C0.3 15 -0.2 14.1 0.3 13.2 Z"), Geometry.Parse("M8 5.4 V9.4 M8 12.2 V12.21")),
        (disc, Geometry.Parse("M5.7 6.1 A2.35 2.35 0 1 1 9.1 8.2 C8.3 8.6 8 9 8 9.7 M8 12.3 V12.31")), (disc, Geometry.Parse("M8 7.4 V11.9 M8 4.2 V4.21")),
        (Polygon([.. star.Select(p => new Point(p.X * 16, p.Y * 16))]), null),
        (Geometry.Parse("M8 15 C2 10.6 0.4 7.6 0.4 5 C0.4 2.6 2.2 1 4.3 1 C5.9 1 7.3 1.9 8 3.3 C8.7 1.9 10.1 1 11.7 1 C13.8 1 15.6 2.6 15.6 5 C15.6 7.6 14 10.6 8 15 Z"), null),
        (Geometry.Parse("M9.8 0 L2.5 9.2 H7.2 L6 16 L13.5 6.2 H8.8 Z"), null),
    ];
    internal static (Geometry Body, Geometry? Glyph) Sign(StampKind kind) => signs[(int)kind];
    static Transform InBox(Stamp s) => new Rect(s.From, s.To) is var b ? Frozen(new MatrixTransform(b.Width / 16, 0, 0, b.Height / 16, b.X, b.Y)) : Transform.Identity;

    static Geometry InBox(Point[] points, Shape s)
    {
        var box = new Rect(s.From, s.To);
        return Polygon([.. points.Select(p => new Point(box.X + p.X * box.Width, box.Y + p.Y * box.Height))]);
    }

    /// <summary>Contour exact, tel qu'il est vu : pour viser, aligner, encadrer.</summary>
    public static Geometry Outline(Annotation item)
    {
        var outline = Upright(item);
        if (item.Angle == 0) return outline;
        outline = outline.Clone();
        outline.Transform = TurnOf(item);
        return Frozen(outline);
    }

    /// <summary>Contour avant rotation : le dessin la fait lui-même.</summary>
    static Geometry Upright(Annotation item) => item switch
    {
        Arrow a => Outline(a),
        Shape { Kind: ShapeKind.Line } s => Frozen(new LineGeometry(s.From, s.To)),
        Shape { Kind: ShapeKind.Rectangle } s => Frozen(new RectangleGeometry(new(s.From, s.To))),
        Shape { Kind: ShapeKind.Ellipse } s => Frozen(new EllipseGeometry(new(s.From, s.To))),
        Shape { Kind: ShapeKind.RoundedRectangle } s => Frozen(new RectangleGeometry(new(s.From, s.To), Corner(s), Corner(s))),
        Shape { Kind: ShapeKind.Triangle } s => InBox(triangle, s),
        Shape { Kind: ShapeKind.Diamond } s => InBox(diamond, s),
        Shape { Kind: ShapeKind.Hexagon } s => InBox(hexagon, s),
        Shape { Kind: ShapeKind.Star } s => InBox(star, s),
        Stamp s => Frozen(new GeometryGroup { Children = { Sign(s.Kind).Body }, Transform = InBox(s), FillRule = FillRule.Nonzero }),
        Lens l => Frozen(new EllipseGeometry(new(l.From, l.To))),
        Step s => Frozen(new EllipseGeometry(s.At, s.Size / 2, s.Size / 2)),
        TextNote t => Layout(t).Outline,
        Stroke s => Outline(s),
        Pointer or Patch or Picture => Frozen(new RectangleGeometry(new(((Span)item).From, ((Span)item).To))),
        Redaction or Effect => Frozen(new RectangleGeometry(PixelBox((Span)item))),
        _ => throw new NotSupportedException($"Rendu de {item.GetType().Name}"), // l'omettre livrerait une image fausse, au pire un secret sans son masque
    };

    static double Corner(Shape s) => Math.Min(Math.Abs(s.To.X - s.From.X), Math.Abs(s.To.Y - s.From.Y)) / 6;

    /// <summary>Tige et pointe d'un seul tenant : une couleur transparente garde la même teinte partout.</summary>
    /// <param name="shaftless">La pointe seule : la tige est en tirets.</param>
    static Geometry Outline(Arrow a, bool shaftless = false)
    {
        if (a.From == a.To) return Geometry.Empty;
        var (side, neck, back, head) = Parts(a);
        double shaft = a.Style.Thickness / 2;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            Point[] tail = a.Both ? [back + side * head / 2, a.From, back - side * head / 2] : [];
            c.BeginFigure(a.To, isFilled: true, isClosed: true);
            if (!shaftless) c.PolyLineTo([neck + side * head / 2, neck + side * shaft, back + side * shaft, .. tail, back - side * shaft, neck - side * shaft, neck - side * head / 2], isStroked: true, isSmoothJoin: false);
            else
            {
                c.PolyLineTo([neck + side * head / 2, neck - side * head / 2], isStroked: true, isSmoothJoin: false);
                if (a.Both) c.BeginFigure(tail[0], isFilled: true, isClosed: true);
                if (a.Both) c.PolyLineTo(tail[1..], isStroked: true, isSmoothJoin: false);
            }
        }
        return Frozen(g);
    }

    /// <returns>Direction en travers, les deux bouts de la tige, longueur d'une pointe.</returns>
    static (Vector Side, Point Neck, Point Back, double Head) Parts(Arrow a)
    {
        var along = a.To - a.From;
        double length = along.Length, head = Math.Min(a.Both ? length / 2 : length, 6 + 3.5 * a.Style.Thickness); // tout en pointe si elle est très courte
        along /= length;
        return (new(-along.Y, along.X), a.To - along * head, a.Both ? a.From + along * head : a.From, head);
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
