using System.Globalization;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace System.Windows.Media;

public sealed class FontFamily(string source) { public string Source { get; } = source; }
public static class Fonts { public static ICollection<FontFamily> SystemFontFamilies { get; } = [.. SKFontManager.Default.FontFamilies.Select(f => new FontFamily(f))]; }
public sealed record Typeface(FontFamily Family, FontStyle Style, FontWeight Weight, FontStretch Stretch)
{
    public Typeface(string family) : this(new(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal) { }
}

/// <summary>Texte mis en lignes, rendu comme des formes. Mêmes avances et même interligne que WPF, aux arrondis près.</summary>
public sealed class FormattedText
{
    readonly (SKPath Ink, double Width, double Trailing)[] lines;
    readonly double ascent, step;
    internal Brush Brush { get; }

    public FormattedText(string text, CultureInfo culture, FlowDirection flow, Typeface typeface, double size, Brush brush, double pixelsPerDip)
    {
        Brush = brush;
        var style = new SKFontStyle(typeface.Weight.Value, (int)SKFontStyleWidth.Normal, typeface.Style.Slanted ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        // Police absente de ce système : celle que le système propose à la place. Le document, lui, garde le nom d'origine.
        var face = SKFontManager.Default.MatchFamily(typeface.Family.Source, style) ?? (typeface.Family.Source == "Segoe UI" ? own[typeface.Weight.Value switch { >= 700 => 2, >= 600 => 1, _ => 0 }].Value : null) ?? SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
        using var font = Font(face, size);
        font.GetFontMetrics(out var m);
        (ascent, step) = own.Any(o => o.IsValueCreated && o.Value == face) ? (size * 1.0791, size * 1.3301) : (-m.Ascent, m.Descent - m.Ascent + m.Leading); // celles de Segoe UI
        lines = text.Length == 0 ? [] : [.. text.ReplaceLineEndings("\n").Split('\n').Select(l => Line(l, face, style, size))];
    }

    // Selawik a les largeurs de Segoe UI : les textes d'un projet venu de Windows gardent leur place.
    static readonly Lazy<SKTypeface>[] own = [new(() => Own("Selawik")), new(() => Own("Selawik-Semibold")), new(() => Own("Selawik-Bold"))];
    static SKTypeface Own(string name) { using var file = typeof(FormattedText).Assembly.GetManifestResourceStream(name + ".ttf")!; return SKTypeface.FromStream(file); }

    static SKFont Font(SKTypeface face, double size, bool slanted = false) => new(face, (float)size) { Hinting = SKFontHinting.None, Subpixel = true, LinearMetrics = true, SkewX = slanted && !face.IsItalic ? -0.2f : 0 }; // penchée à la main si la police n'a pas d'italique

    /// <summary>Une ligne, découpée en morceaux quand un caractère manque à la police.</summary>
    static (SKPath, double, double) Line(string text, SKTypeface main, SKFontStyle style, double size)
    {
        var ink = new SKPathBuilder();
        double x = 0;
        foreach (var (part, face) in Parts(text, main, style))
        {
            using var font = Font(face, size, style.Slant != SKFontStyleSlant.Upright);
            using var shaper = new SKShaper(face);
            var shaped = shaper.Shape(part, font); // crénage et liaisons
            for (int i = 0; i < shaped.Codepoints.Length; i++)
            {
                if (font.GetGlyphPath((ushort)shaped.Codepoints[i]) is not { } glyph) continue; // une espace
                glyph.Transform(SKMatrix.CreateTranslation((float)x + shaped.Points[i].X, shaped.Points[i].Y));
                ink.AddPath(glyph);
            }
            x += shaped.Width;
        }
        double trailing = text.Length == text.TrimEnd().Length ? 0 : Measure(text[text.TrimEnd().Length..], main, size);
        return (ink.Detach(), x, trailing);
    }

    static double Measure(string text, SKTypeface face, double size) { using var font = Font(face, size); return font.MeasureText(text); }

    static IEnumerable<(string Text, SKTypeface Face)> Parts(string text, SKTypeface main, SKFontStyle style)
    {
        using var all = new SKFont(main);
        int start = 0;
        SKTypeface? current = null;
        for (int i = 0; i < text.Length;)
        {
            int rune = char.IsSurrogatePair(text, i) ? char.ConvertToUtf32(text, i) : text[i];
            // Accents et marques invisibles restent avec la lettre qu'ils suivent.
            bool joined = current is not null && CharUnicodeInfo.GetUnicodeCategory(text, i) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format or UnicodeCategory.EnclosingMark;
            var face = joined ? current! : all.ContainsGlyph(rune) ? main : SKFontManager.Default.MatchCharacter(null, style, null, rune) ?? main;
            if (current is not null && face != current && face.FamilyName != current.FamilyName) { yield return (text[start..i], current); start = i; current = face; }
            current ??= face;
            i += rune > 0xFFFF ? 2 : 1;
        }
        if (current is not null) yield return (text[start..], current);
    }

    public TextAlignment TextAlignment { get; set; }
    public double WidthIncludingTrailingWhitespace => lines.Select(l => l.Width).DefaultIfEmpty().Max();
    public double Width => lines.Select(l => l.Width - l.Trailing).DefaultIfEmpty().Max();
    public double Height => step * lines.Length;

    /// <summary>Tracé des lettres. Centré ou à droite : autour de ce point.</summary>
    public Geometry BuildGeometry(Point at)
    {
        var all = new SKPathBuilder { FillType = SKPathFillType.Winding };
        foreach (var (i, l) in lines.Index())
        {
            using var moved = new SKPath(l.Ink);
            double x = at.X - (TextAlignment == TextAlignment.Center ? (l.Width - l.Trailing) / 2 : TextAlignment == TextAlignment.Right ? l.Width - l.Trailing : 0);
            moved.Transform(SKMatrix.CreateTranslation((float)x, (float)(at.Y + ascent + i * step)));
            all.AddPath(moved);
        }
        return new PathGeometry(all.Detach());
    }
}
