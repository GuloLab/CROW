using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Crow.Write;

/// <summary>P-07 : le rendu de src/Crow/Write/DocumentRenderer.cs, réécrit en SkiaSharp. Prototype jetable, sans aucun cache.</summary>
static class DocumentRenderer
{
    static readonly SKSamplingOptions Exact = new(SKFilterMode.Nearest), Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    public static (int Width, int Height) SizeOf(CrowDocument d)
    {
        var f = d.Finish ?? Finish.None;
        return (Side(d.Crop.Width), Side(d.Crop.Height));
        int Side(int length) => (int)Math.Clamp(Math.Round((length + 2 * f.Margin) * f.Scale), 1, 32768);
    }

    public static void ImageOf(Pointer p) { if (SKBitmap.DecodeBounds(p.Png).Width is <= 0 or > 512) throw new InvalidDataException("Image illisible."); }

    public static SKBitmap Final(CrowDocument d, SKBitmap source)
    {
        var flat = Render(d, Oriented(source, d.Source));
        if (d.Finish is not { } f) return flat;
        var (width, height) = SizeOf(d);
        var result = Blank(width, height);
        using var c = new SKCanvas(result);
        c.Scale((float)(width / (d.Crop.Width + 2.0 * f.Margin)), (float)(height / (d.Crop.Height + 2.0 * f.Margin)));
        c.Translate(f.Margin, f.Margin);
        var box = new SKRect(-f.Border, -f.Border, d.Crop.Width + f.Border, d.Crop.Height + f.Border);
        if (f.Shadow)
            for (int i = 0; i < 9; i++)
            {
                var r = box; r.Offset(0, 4); r.Inflate(2 * i, 2 * i);
                c.DrawRoundRect(r, 2 * i, 2 * i, Fill(Color.FromArgb(13, 0, 0, 0)));
            }
        if (f.Border > 0) c.DrawRect(box, Fill(f.Color));
        c.DrawImage(SKImage.FromBitmap(flat), new SKRect(0, 0, d.Crop.Width, d.Crop.Height), f.Scale == 1 ? Exact : Smooth, new SKPaint { IsAntialias = true });
        return result;
    }

    static SKBitmap Blank(int width, int height) { var b = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul); b.Erase(SKColors.Transparent); return b; }

    static SKBitmap Render(CrowDocument d, SKBitmap source)
    {
        var result = Blank(d.Crop.Width, d.Crop.Height);
        using var c = new SKCanvas(result);
        c.Translate(-d.Crop.X, -d.Crop.Y);
        c.DrawImage(SKImage.FromBitmap(source), 0, 0, Exact);
        var image = new SKRect(0, 0, d.Source.Width, d.Source.Height);
        bool lit = false;
        foreach (var item in d.Items.OrderBy(a => a switch { Effect { Kind: EffectKind.Spotlight } => 1, Effect or Patch => 0, Redaction => 3, _ => 2 }))
            if (item.Hidden) continue;
            else if (item is Effect { Kind: EffectKind.Spotlight } s) { if (!lit) DrawSpotlights(c, d, s, image); lit = true; }
            else if (item is Lens l) DrawLens(c, d, l, source);
            else if (item is Redaction r) c.DrawRect(SKRect.Intersect(PixelBox(r), image), new SKPaint { Color = Sk(r.Style.Color).WithAlpha(255), IsAntialias = false });
            else if (item is Effect e) DrawEffect(c, d, e, source);
            else if (item is Patch p) DrawPatch(c, p);
            else Draw(c, d, item);
        return result;
    }

    static void DrawSpotlights(SKCanvas c, CrowDocument d, Effect first, SKRect image)
    {
        var dark = Rectangle(image, 0);
        foreach (var s in d.Items.OfType<Effect>().Where(e => e is { Kind: EffectKind.Spotlight, Hidden: false }))
        {
            var box = PixelBox(s);
            dark = dark.Op(Rectangle(box, Math.Min(12, Math.Min(box.Width, box.Height) / 4)), SKPathOp.Difference)!;
        }
        c.DrawPath(dark, Fill(Color.FromArgb((byte)Math.Round(Math.Clamp(first.Strength, 0, 100) * 2.55), 0, 0, 0)));
    }

    static void DrawLens(SKCanvas c, CrowDocument d, Lens l, SKBitmap source)
    {
        var box = Box(l.From, l.To);
        var center = Center(l);
        Vector half = new(box.Width / 2 / l.Zoom, box.Height / 2 / l.Zoom);
        var edge = Pen(l.Style.Color, l.Style.Thickness);
        Shadow(c, l);
        if (l.IsAway)
        {
            var along = center - l.Focus;
            c.DrawLine(P(l.Focus + along * Reach(along, half)), P(center - along * Reach(along, half * l.Zoom)), edge);
            c.DrawOval(P(l.Focus), new((float)half.X, (float)half.Y), edge);
        }
        var lens = Oval(box);
        c.Save();
        c.ClipPath(lens, antialias: true);
        c.DrawRect(box, new SKPaint { Color = SKColors.White });
        var part = SKRect.Intersect(Box(l.Focus - half - new Vector(2, 2), l.Focus + half + new Vector(2, 2)), new(0, 0, d.Source.Width, d.Source.Height));
        if (part.Width >= 1 && part.Height >= 1)
        {
            int x = (int)part.Left, y = (int)part.Top, w = (int)Math.Ceiling(part.Right) - x, h = (int)Math.Ceiling(part.Bottom) - y;
            // Fondu d'abord, masques compris : l'agrandir ne laisse rien filtrer à leur bord.
            var seen = Render(d with { Items = d.Items.RemoveAll(a => a is Lens), Crop = new(x, y, w, h), Finish = null }, source);
            var at = center + (new Point(x, y) - l.Focus) * l.Zoom;
            c.DrawImage(SKImage.FromBitmap(seen), SKRect.Create((float)at.X, (float)at.Y, (float)(w * l.Zoom), (float)(h * l.Zoom)), Smooth, new SKPaint { IsAntialias = true });
        }
        c.Restore();
        c.DrawPath(lens, edge);
        static double Reach(Vector v, Vector r) => 1 / Math.Sqrt(v.X * v.X / (r.X * r.X) + v.Y * v.Y / (r.Y * r.Y));
    }

    static void Draw(SKCanvas c, CrowDocument d, Annotation item)
    {
        Shadow(c, item);
        c.Save();
        Turn(c, item);
        var style = item.Style;
        switch (item)
        {
            case Stamp s:
                c.Concat(InBox(s));
                var (body, glyph) = signs[(int)s.Kind];
                c.DrawPath(body, Fill(style.Color));
                if (glyph is not null) c.DrawPath(glyph, Pen(Readable(style.Color), 2, SKStrokeJoin.Round));
                break;
            case Arrow a: DrawArrow(c, a, style.Color, 0); break;
            case Step s:
                c.DrawCircle(P(s.At), (float)s.Size / 2, Fill(style.Color));
                string digits = (d.Items.OfType<Step>().TakeWhile(i => i.Id != s.Id).Count() + 1).ToString(CultureInfo.InvariantCulture);
                var (ink, size) = Text(digits, DefaultFont, s.Size * 0.55, SKFontStyleWeight.SemiBold, false, TextAlign.Left);
                double fit = Math.Min(1, s.Size * 0.8 / size.X);
                c.Translate((float)(s.At.X - size.X * fit / 2), (float)(s.At.Y - size.Y * fit / 2));
                c.Scale((float)fit);
                c.DrawPath(ink, Fill(Readable(style.Color)));
                break;
            case Pointer p: c.DrawImage(SKImage.FromEncodedData(p.Png), Box(p.From, p.To), Exact); break;
            case Picture p:
                var (image, box) = (SKImage.FromEncodedData(p.Png), Box(p.From, p.To));
                if (p.Mirrored) c.Scale(-1, 1, box.MidX, 0);
                c.DrawImage(image, box, p.Angle == 0 && (box.Width, box.Height) == (image.Width, image.Height) ? Exact : Smooth, new SKPaint { IsAntialias = true });
                break;
            case TextNote t:
                var layout = Layout(t);
                if (style.Fill is { } back) c.DrawPath(layout.Outline, Fill(back));
                if (t.Balloon is not null) c.DrawPath(layout.Outline, Pen(style.Color, BorderOf(t)));
                c.DrawPath(layout.Ink, Fill(style.Fill == style.Color ? Readable(style.Color) : style.Color));
                break;
            case Stroke { Highlighter: true } s:
                var pen = Pen(style.Color, style.Thickness, SKStrokeJoin.Round);
                pen.Color = pen.Color.WithAlpha((byte)Math.Round(style.Color.A * 0.4));
                c.DrawPath(Outline(s), pen);
                break;
            case Stroke s: Line(c, Outline(s), style.Color, style.Thickness, style.Dash, SKStrokeJoin.Round); break;
            default:
                var shape = Upright(item);
                if (style.Fill is { } fill) c.DrawPath(shape, Fill(fill));
                Line(c, shape, style.Color, style.Thickness, style.Dash);
                break;
        }
        c.Restore();
    }

    static void Shadow(SKCanvas c, Annotation item)
    {
        if (!item.Style.Shadow || item is Pointer or Picture or Stroke { Highlighter: true }) return;
        var black = Color.FromRgb(0, 0, 0);
        bool solid = item.Style.Fill?.A == 255;
        foreach (double spread in (double[])[0, 2, 4, 6])
        {
            c.SaveLayer(new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(255 * 0.09)) });
            c.Translate(3, 3);
            Turn(c, item);
            switch (item)
            {
                case Arrow a: DrawArrow(c, a, black, spread); break;
                case Step or Stamp or Lens:
                    var whole = Upright(item);
                    c.DrawPath(whole, Fill(black));
                    if (spread > 0) c.DrawPath(whole, Pen(black, spread));
                    break;
                case TextNote t:
                    var layout = Layout(t);
                    if (solid) c.DrawPath(layout.Outline, Fill(black));
                    if ((solid || t.Balloon is not null) && (t.Balloon is null ? 0 : BorderOf(t)) + spread is > 0 and var width) c.DrawPath(layout.Outline, Pen(black, width));
                    if (solid) break;
                    c.DrawPath(layout.Ink, Fill(black));
                    if (spread > 0) c.DrawPath(layout.Ink, Pen(black, spread / 2));
                    break;
                default:
                    var shape = Upright(item);
                    if (solid) c.DrawPath(shape, Fill(black));
                    Line(c, shape, black, item.Style.Thickness + spread, item.Style.Dash, item is Stroke ? SKStrokeJoin.Round : SKStrokeJoin.Miter);
                    break;
            }
            c.Restore();
        }
    }

    static void Turn(SKCanvas c, Annotation item) { if (item.Angle != 0) c.RotateDegrees((float)item.Angle, P(Center(item)).X, P(Center(item)).Y); }

    static Point Center(Annotation a)
    {
        var b = a switch { Span s => Box(s.From, s.To), TextNote t => Layout(t).Box, Stroke s => Outline(s).Bounds, Step s => SKRect.Create((float)s.At.X, (float)s.At.Y, 0, 0), _ => throw new NotSupportedException() };
        return new(b.MidX, b.MidY);
    }

    static void DrawArrow(SKCanvas c, Arrow a, Color color, double spread)
    {
        if (a.From == a.To) return;
        var along = a.To - a.From;
        double length = along.Length, head = Math.Min(a.Both ? length / 2 : length, 6 + 3.5 * a.Style.Thickness), thick = a.Style.Thickness;
        along /= length;
        Vector side = new(-along.Y, along.X);
        Point neck = a.To - along * head, back = a.Both ? a.From + along * head : a.From;
        var path = new SKPathBuilder();
        if (a.Style.Dash == Dash.Solid)
        {
            Point[] tail = a.Both ? [back + side * (head / 2), a.From, back - side * (head / 2)] : [];
            path.AddPoly([.. new[] { a.To, neck + side * (head / 2), neck + side * (thick / 2), back + side * (thick / 2) }.Concat(tail).Concat([back - side * (thick / 2), neck - side * (thick / 2), neck - side * (head / 2)]).Select(P)], true);
        }
        else
        {
            bool dotted = a.Style.Dash == Dash.Dotted;
            double gap = dotted ? thick * 1.5 : 0, shaft = (neck - back).Length;
            if (shaft > (a.Both ? 2 * gap : gap))
                Line(c, Segment(neck + (back - neck) * (gap / shaft), a.Both ? back + (neck - back) * (gap / shaft) : back), color, thick + spread, a.Style.Dash, ends: false);
            path.AddPoly([P(a.To), P(neck + side * (head / 2)), P(neck - side * (head / 2))], true);
            if (a.Both) path.AddPoly([P(back + side * (head / 2)), P(a.From), P(back - side * (head / 2))], true);
        }
        var outline = path.Detach();
        c.DrawPath(outline, Fill(color));
        if (spread > 0) c.DrawPath(outline, Pen(color, spread));
    }

    /// <summary>Trait de WPF : bouts ronds, tirets à bouts plats. Skia n'a qu'une forme de bout, d'où les deux tracés.</summary>
    static void Line(SKCanvas c, SKPath path, Color color, double thickness, Dash dash, SKStrokeJoin join = SKStrokeJoin.Miter, bool ends = true)
    {
        if (thickness <= 0) return;
        var pen = Pen(color, thickness, join);
        float t = (float)thickness;
        if (dash == Dash.Dotted) pen.PathEffect = SKPathEffect.CreateDash([0, 2 * t], 0);
        if (dash != Dash.Dashed) { c.DrawPath(path, pen); return; }
        (pen.PathEffect, pen.StrokeCap) = (SKPathEffect.CreateDash([3 * t, 2 * t], 0), SKStrokeCap.Butt);
        var all = new SKPathBuilder(pen.GetFillPath(path)!) { FillType = SKPathFillType.Winding };
        using (var measure = new SKPathMeasure(path))
            if (ends && !measure.IsClosed)
            {
                all.AddCircle(path[0].X, path[0].Y, t / 2);
                if (measure.Length % (5 * t) < 3 * t) all.AddCircle(path.LastPoint.X, path.LastPoint.Y, t / 2);
            }
        c.DrawPath(all.Detach(), Fill(color)); // d'un seul tenant : une couleur transparente garde la même teinte
    }

    static Color Readable(Color back)
    {
        static double Linear(byte c) => c <= 10 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(back.R) + 0.7152 * Linear(back.G) + 0.0722 * Linear(back.B) > 0.179 ? Color.FromRgb(0, 0, 0) : Color.FromRgb(255, 255, 255);
    }

    // ---- Texte

    const string DefaultFont = "Segoe UI";

    /// <summary>Tracé des lettres, coin haut gauche en (0, 0), et taille du texte. Comme WPF : avance idéale, interligne de la police.</summary>
    static (SKPath Ink, Vector Size) Text(string text, string family, double size, SKFontStyleWeight weight, bool italic, TextAlign align)
    {
        var face = SKTypeface.FromFamilyName(family, weight, SKFontStyleWidth.Normal, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var font = new SKFont(face, (float)size) { Hinting = SKFontHinting.None, Subpixel = true, LinearMetrics = true };
        font.GetFontMetrics(out var m);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        // Crénage par HarfBuzz : sans lui, « AV » ou « Ty » s'écartent et le fond du texte s'élargit.
        using var shaper = new SKShaper(face);
        var shaped = lines.Select(l => l.Length == 0 ? null : shaper.Shape(l, font)).ToArray();
        double step = m.Descent - m.Ascent + m.Leading, width = shaped.Max(s => s?.Width ?? 0);
        var ink = new SKPathBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            // ponytail: pas de police de secours pour les caractères absents ; à faire dans Crow.Core.
            if (shaped[i] is not { } s) continue;
            double x = (width - s.Width) * (align == TextAlign.Left ? 0 : align == TextAlign.Center ? 0.5 : 1);
            for (int g = 0; g < s.Codepoints.Length; g++)
                if (font.GetGlyphPath((ushort)s.Codepoints[g]) is { } glyph)
                    ink.AddPath(glyph.Transformed(SKMatrix.CreateTranslation((float)x + s.Points[g].X, (float)(i * step - m.Ascent) + s.Points[g].Y)));
        }
        return (ink.Detach(), new(width, step * lines.Length));
    }

    static (SKPath Ink, SKRect Box, SKPath Outline) Layout(TextNote t)
    {
        var (ink, size) = Text(t.Text, t.Font, t.Size, t.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, t.Italic, t.Align);
        ink = ink.Transformed(SKMatrix.CreateTranslation((float)t.At.X, (float)t.At.Y));
        var box = Box(t.At, t.At + size);
        float padding = (float)Math.Round(t.Size / (t.Balloon is null ? 4 : 2));
        if (t.Balloon is not { } balloon)
        {
            box.Inflate(padding, padding);
            return (ink, box, Rectangle(box, t.Size / 6));
        }
        box.Inflate(padding + (float)Math.Max(0, t.Size - size.X) / 2, padding);
        if (balloon.Oval) box.Inflate(box.Width * 0.15f, box.Height * 0.15f);
        return (ink, box, Around(box, balloon));
    }

    static double BorderOf(TextNote t) => Math.Max(1, Math.Round(t.Size / 12));

    static SKPath Around(SKRect box, Balloon balloon)
    {
        double half = Math.Min(box.Width, box.Height) / 5;
        var body = balloon.Oval ? Oval(box) : Rectangle(box, half);
        Point center = new(box.MidX, box.MidY), foot = new(Math.Clamp(balloon.Tail.X, box.Left + 2 * half, box.Right - 2 * half), Math.Clamp(balloon.Tail.Y, box.Top + 2 * half, box.Bottom - 2 * half));
        if (balloon.Oval) foot = center + (foot - center) * 0.6;
        var along = balloon.Tail - foot;
        if (along.Length == 0 || box.Contains(P(balloon.Tail))) return body;
        along /= along.Length;
        var side = new Vector(-along.Y, along.X) * half;
        return body.Op(Polygon([foot + side, balloon.Tail, foot - side]), SKPathOp.Union)!;
    }

    // ---- Formes

    static readonly Point[] triangle = [new(0.5, 0), new(1, 1), new(0, 1)], diamond = [new(0.5, 0), new(1, 0.5), new(0.5, 1), new(0, 0.5)], hexagon = [new(0.25, 0), new(0.75, 0), new(1, 0.5), new(0.75, 1), new(0.25, 1), new(0, 0.5)], star = Star();
    static Point[] Star()
    {
        var p = Enumerable.Range(0, 10).Select(i => new Point((i % 2 == 0 ? 1 : 0.382) * Math.Sin(i * Math.PI / 5), -(i % 2 == 0 ? 1 : 0.382) * Math.Cos(i * Math.PI / 5))).ToArray();
        double left = p.Min(q => q.X), top = p.Min(q => q.Y), width = p.Max(q => q.X) - left, height = p.Max(q => q.Y) - top;
        return [.. p.Select(q => new Point((q.X - left) / width, (q.Y - top) / height))];
    }

    static readonly SKPath disc = Svg("M8 0 A8 8 0 1 1 8 16 A8 8 0 1 1 8 0 Z");
    static readonly (SKPath Body, SKPath? Glyph)[] signs =
    [
        (disc, Svg("M4.3 8.4 L7 11 L11.8 5.4")), (disc, Svg("M5.2 5.2 L10.8 10.8 M10.8 5.2 L5.2 10.8")),
        (Svg("M7 1.1 C7.5 0.3 8.5 0.3 9 1.1 L15.7 13.2 C16.2 14.1 15.7 15 14.7 15 H1.3 C0.3 15 -0.2 14.1 0.3 13.2 Z"), Svg("M8 5.4 V9.4 M8 12.2 V12.21")),
        (disc, Svg("M5.7 6.1 A2.35 2.35 0 1 1 9.1 8.2 C8.3 8.6 8 9 8 9.7 M8 12.3 V12.31")), (disc, Svg("M8 7.4 V11.9 M8 4.2 V4.21")),
        (Polygon([.. star.Select(p => new Point(p.X * 16, p.Y * 16))]), null),
        (Svg("M8 15 C2 10.6 0.4 7.6 0.4 5 C0.4 2.6 2.2 1 4.3 1 C5.9 1 7.3 1.9 8 3.3 C8.7 1.9 10.1 1 11.7 1 C13.8 1 15.6 2.6 15.6 5 C15.6 7.6 14 10.6 8 15 Z"), null),
        (Svg("M9.8 0 L2.5 9.2 H7.2 L6 16 L13.5 6.2 H8.8 Z"), null),
    ];

    static SKPath Upright(Annotation item) => item switch
    {
        Shape { Kind: ShapeKind.Line } s => Segment(s.From, s.To),
        Shape { Kind: ShapeKind.Rectangle } s => Rectangle(Box(s.From, s.To), 0),
        Shape { Kind: ShapeKind.Ellipse } s => Oval(Box(s.From, s.To)),
        Shape { Kind: ShapeKind.RoundedRectangle } s => Rectangle(Box(s.From, s.To), Math.Min(Math.Abs(s.To.X - s.From.X), Math.Abs(s.To.Y - s.From.Y)) / 6),
        Shape s => Scaled(s.Kind switch { ShapeKind.Triangle => triangle, ShapeKind.Diamond => diamond, ShapeKind.Hexagon => hexagon, _ => star }, Box(s.From, s.To)),
        Stamp s => signs[(int)s.Kind].Body.Transformed(InBox(s)),
        Lens l => Oval(Box(l.From, l.To)),
        Step s => Oval(SKRect.Create((float)(s.At.X - s.Size / 2), (float)(s.At.Y - s.Size / 2), (float)s.Size, (float)s.Size)),
        Stroke s => Outline(s),
        _ => throw new NotSupportedException($"Rendu de {item.GetType().Name}"),
    };

    static SKPath Transformed(this SKPath path, SKMatrix by) { var copy = new SKPath(path); copy.Transform(by); return copy; }
    static SKMatrix InBox(Stamp s) => Box(s.From, s.To) is var b ? new(b.Width / 16, 0, b.Left, 0, b.Height / 16, b.Top, 0, 0, 1) : default;
    static SKPath Scaled(Point[] points, SKRect b) => Polygon([.. points.Select(p => new Point(b.Left + p.X * b.Width, b.Top + p.Y * b.Height))]);
    static SKPath Svg(string data) => SKPath.ParseSvgPathData(data)!;
    static SKPath Polygon(Point[] points) { var b = new SKPathBuilder(); b.AddPoly([.. points.Select(P)], true); return b.Detach(); }
    static SKPath Rectangle(SKRect r, double corner)
    {
        var b = new SKPathBuilder();
        if (corner > 0) { using var round = new SKRoundRect(r, (float)corner, (float)corner); b.AddRoundRect(round, SKPathDirection.Clockwise, 7); } // 7 : en haut du côté gauche, comme WPF ; les tirets partent de là
        else b.AddRect(r);
        return b.Detach();
    }
    static SKPath Oval(SKRect r) { var b = new SKPathBuilder(); b.AddOval(r); return b.Detach(); }
    static SKPath Segment(Point from, Point to) { var b = new SKPathBuilder(); b.MoveTo(P(from)); b.LineTo(P(to)); return b.Detach(); }
    static SKPath Outline(Stroke s)
    {
        var b = new SKPathBuilder();
        b.MoveTo(P(s.Points[0]));
        foreach (var p in s.Points.Skip(s.Points.Length == 1 ? 0 : 1)) b.LineTo(P(p));
        return b.Detach();
    }

    static SKPoint P(Point p) => new((float)p.X, (float)p.Y);
    static SKRect Box(Point a, Point b) => new((float)Math.Min(a.X, b.X), (float)Math.Min(a.Y, b.Y), (float)Math.Max(a.X, b.X), (float)Math.Max(a.Y, b.Y));
    static SKRect PixelBox(Span s) => Box(s.From, s.To) is var b ? new((float)Math.Floor(b.Left), (float)Math.Floor(b.Top), (float)Math.Ceiling(b.Right), (float)Math.Ceiling(b.Bottom)) : default;
    static SKColor Sk(Color c) => new(c.R, c.G, c.B, c.A);
    static SKPaint Fill(Color c) => new() { Color = Sk(c), IsAntialias = true };
    static SKPaint Pen(Color c, double thickness, SKStrokeJoin join = SKStrokeJoin.Miter) => new() { Color = Sk(c), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)thickness, StrokeJoin = join, StrokeCap = SKStrokeCap.Round, StrokeMiter = 10 };

    // ---- Pixels

    static SKBitmap Oriented(SKBitmap source, ImageRef of)
    {
        var image = source;
        if (of is not { Turns: 0, Mirrored: false })
        {
            image = of.Turns % 2 == 1 ? Blank(source.Height, source.Width) : Blank(source.Width, source.Height);
            var (from, to) = (source.Pixels, new SKColor[source.Width * source.Height]);
            int w = source.Width, h = source.Height;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = of.Mirrored ? w - 1 - x : x;
                    var (u, v) = of.Turns switch { 1 => (h - 1 - y, i), 2 => (w - 1 - i, h - 1 - y), 3 => (y, w - 1 - i), _ => (i, y) };
                    to[v * image.Width + u] = from[y * w + x];
                }
            image.Pixels = to;
        }
        if (of.Cuts is not { Count: > 0 } cuts) return image;
        int[] xs = [.. Enumerable.Range(0, image.Width)], ys = [.. Enumerable.Range(0, image.Height)];
        foreach (var c in cuts) if (c.Rows) ys = [.. ys[..c.At], .. ys[(c.At + c.Size)..]]; else xs = [.. xs[..c.At], .. xs[(c.At + c.Size)..]];
        var all = image.Pixels;
        int width = image.Width;
        return new SKBitmap(xs.Length, ys.Length) { Pixels = [.. ys.SelectMany(y => xs.Select(x => all[y * width + x]))] };
    }

    static void DrawPatch(SKCanvas c, Patch p)
    {
        using var mask = SKBitmap.Decode(p.Png);
        var colored = Blank(mask.Width, mask.Height);
        colored.Pixels = [.. mask.Pixels.Select(m => m.Red > 127 ? Sk(p.Style.Color) : SKColors.Transparent)];
        c.DrawImage(SKImage.FromBitmap(colored), Box(p.From, p.To), Exact);
    }

    static void DrawEffect(SKCanvas c, CrowDocument d, Effect e, SKBitmap source)
    {
        var box = SKRectI.Round(SKRect.Intersect(PixelBox(e), new(0, 0, d.Source.Width, d.Source.Height)));
        if (box.Width < 1 || box.Height < 1) return;
        var part = Blank(box.Width, box.Height);
        using (var cut = new SKCanvas(part))
        {
            cut.Translate(-box.Left, -box.Top);
            cut.DrawImage(SKImage.FromBitmap(source), 0, 0, Exact);
            foreach (var m in d.Items.OfType<Redaction>().Where(m => !m.Hidden)) cut.DrawRect(PixelBox(m), new SKPaint { Color = Sk(m.Style.Color).WithAlpha(255) }); // masques d'abord : le flou n'étale pas ce qu'ils cachent
        }
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(part.GetPixelSpan()).ToArray();
        int strength = (int)Math.Clamp(Math.Round(e.Strength), 1, Math.Max(box.Width, box.Height));
        if (e.Kind == EffectKind.Pixelate) Pixelate(pixels, box.Width, box.Height, strength); else Blur(ref pixels, box.Width, box.Height, Math.Max(1, strength / 2));
        System.Runtime.InteropServices.Marshal.Copy((int[])(object)pixels, 0, part.GetPixels(), pixels.Length);
        part.NotifyPixelsChanged();
        c.DrawImage(SKImage.FromBitmap(part), box.Left, box.Top, Exact);
    }

    // Repris tels quels de PixelEffects.cs : ils ne dépendent d'aucun système.

    /// <summary>Chaque carreau prend sa couleur moyenne.</summary>
    static void Pixelate(uint[] p, int width, int height, int side) => Parallel.For(0, (height + side - 1) / side, row =>
    {
        int top = row * side, bottom = Math.Min(height, top + side);
        for (int left = 0; left < width; left += side)
        {
            int right = Math.Min(width, left + side);
            long b = 0, g = 0, r = 0, a = 0, n = (long)(bottom - top) * (right - left);
            for (int y = top; y < bottom; y++)
                foreach (uint c in p.AsSpan(y * width + left, right - left)) { b += c & 255; g += c >> 8 & 255; r += c >> 16 & 255; a += c >> 24; }
            uint mean = (uint)((b + n / 2) / n | (g + n / 2) / n << 8 | (r + n / 2) / n << 16 | (a + n / 2) / n << 24);
            for (int y = top; y < bottom; y++) p.AsSpan(y * width + left, right - left).Fill(mean);
        }
    });

    /// <summary>Trois moyennes glissantes dans chaque sens, très proches d'un flou gaussien. Durée indépendante du rayon.</summary>
    static void Blur(ref uint[] p, int width, int height, int radius)
    {
        var other = new uint[p.Length];
        for (int i = 0; i < 2; i++)
        {
            for (int pass = 0; pass < 3; pass++) { Rows(p, other, width, height, radius); (p, other) = (other, p); }
            Turn(p, other, width, height);
            (p, other, width, height) = (other, p, height, width);
        }
    }

    static void Rows(uint[] from, uint[] to, int width, int height, int radius) => Parallel.For(0, height, y =>
    {
        var line = from.AsSpan(y * width, width);
        var result = to.AsSpan(y * width, width);
        uint n = (uint)(2 * radius + 1), b = 0, g = 0, r = 0, a = 0;
        for (int i = -radius; i <= radius; i++) Add(line[Math.Clamp(i, 0, width - 1)]); // au bord, le dernier pixel est répété
        for (int x = 0; x < width; x++)
        {
            result[x] = (b + n / 2) / n | (g + n / 2) / n << 8 | (r + n / 2) / n << 16 | (a + n / 2) / n << 24;
            uint old = line[Math.Max(0, x - radius)];
            b -= old & 255; g -= old >> 8 & 255; r -= old >> 16 & 255; a -= old >> 24;
            Add(line[Math.Min(width - 1, x + radius + 1)]);
        }

        void Add(uint c) { b += c & 255; g += c >> 8 & 255; r += c >> 16 & 255; a += c >> 24; }
    });

    /// <summary>Lignes et colonnes échangées, par blocs pour rester dans le cache du processeur.</summary>
    static void Turn(uint[] from, uint[] to, int width, int height) => Parallel.For(0, (height + 31) / 32, block =>
    {
        int bottom = Math.Min(height, block * 32 + 32);
        for (int left = 0; left < width; left += 32)
            for (int y = block * 32; y < bottom; y++)
                for (int x = left; x < Math.Min(width, left + 32); x++) to[x * height + y] = from[y * width + x];
    });
}
