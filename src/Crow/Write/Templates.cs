using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Resources;

namespace Crow.Write;

/// <summary>Même ordre que les choix de la fenêtre des modèles.</summary>
public enum TemplateKind { Row, Column, Grid, BeforeAfter, Steps }

/// <summary>Assemble plusieurs captures sur un canevas (WRT-26). Chacune reste une image à part, à déplacer ou à agrandir dans l'éditeur.</summary>
static class Templates
{
    public const int MaxImages = 12;
    const double Gap = 40, Caption = 64, MaxSide = 1200;

    /// <summary>Place de chaque image, sans jamais l'agrandir, et taille du canevas.</summary>
    internal static (Size Canvas, Rect[] Places) Arrange(IReadOnlyList<Size> sizes, TemplateKind kind)
    {
        double top = kind == TemplateKind.BeforeAfter ? Gap + Caption : Gap;
        if (kind is TemplateKind.Row or TemplateKind.BeforeAfter) // toutes de la même hauteur
        {
            double height = Math.Min(MaxSide, sizes.Min(s => s.Height)), x = Gap;
            var row = sizes.Select(s => { var r = new Rect(Math.Round(x), top, Math.Max(1, Math.Round(s.Width * height / s.Height)), Math.Round(height)); x = r.Right + Gap; return r; }).ToArray();
            return (new(x, top + Math.Round(height) + Gap), row);
        }
        if (kind == TemplateKind.Column) // toutes de la même largeur
        {
            double width = Math.Min(MaxSide, sizes.Min(s => s.Width)), y = Gap;
            var column = sizes.Select(s => { var r = new Rect(Gap, Math.Round(y), Math.Round(width), Math.Max(1, Math.Round(s.Height * width / s.Width))); y = r.Bottom + Gap; return r; }).ToArray();
            return (new(Math.Round(width) + 2 * Gap, y), column);
        }
        // Grille de cases égales, chaque image au milieu de la sienne.
        int columns = (int)Math.Ceiling(Math.Sqrt(sizes.Count)), rows = (sizes.Count + columns - 1) / columns;
        double cell = MaxSide * 2 / 3;
        var small = sizes.Select(s => Math.Min(1, cell / Math.Max(s.Width, s.Height)) is var k ? new Size(Math.Max(1, Math.Round(s.Width * k)), Math.Max(1, Math.Round(s.Height * k))) : default).ToArray();
        double w = small.Max(s => s.Width), h = small.Max(s => s.Height);
        return (new(Gap + columns * (w + Gap), Gap + rows * (h + Gap)), [.. small.Select((s, i) => new Rect(Math.Floor(Gap + i % columns * (w + Gap) + (w - s.Width) / 2), Math.Floor(Gap + i / columns * (h + Gap) + (h - s.Height) / 2), s.Width, s.Height))]);
    }

    /// <param name="images">Dans l'ordre. Deux pour un avant et après.</param>
    public static Library.Project Compose(IReadOnlyList<BitmapSource> images, TemplateKind kind, DateTime now)
    {
        var (size, places) = Arrange([.. images.Select(i => new Size(i.PixelWidth, i.PixelHeight))], kind);
        var canvas = Blank((int)size.Width, (int)size.Height);
        var items = ImmutableList.CreateBuilder<Annotation>();
        foreach (var (image, r) in images.Zip(places)) items.Add(Picture.Of(ImageExporter.Png(Reduced(image, r.Size)), r.TopLeft, r.BottomRight));
        var ink = Color.FromRgb(0x15, 0x18, 0x1E);
        if (kind == TemplateKind.BeforeAfter)
            foreach (var (r, text) in places.Zip([Strings.TemplateBefore, Strings.TemplateAfter])) items.Add(new TextNote(new(r.X, Gap), text, DocumentRenderer.DefaultFont, 32, Bold: true) { Style = new(ink, 0) });
        if (kind == TemplateKind.Steps)
            foreach (var r in places) items.Add(new Step(r.TopLeft + new Vector(8, 8), 48) { Style = new(Color.FromRgb(0xFF, 0xB0, 0x00), 4) });
        return new(CrowDocument.Of(canvas, now) with { Items = items.ToImmutable() }, canvas, null);
    }

    /// <summary>Canevas blanc pour un schéma sans capture (WRT-25).</summary>
    internal static BitmapSource Blank(int width = 1600, int height = 900)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    /// <summary>Une image deux fois trop grande n'apporte rien de plus, et alourdit le projet.</summary>
    static BitmapSource Reduced(BitmapSource image, Size place)
    {
        double scale = 2 * Math.Max(place.Width / image.PixelWidth, place.Height / image.PixelHeight);
        if (scale >= 1) return image;
        var small = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        small.Freeze();
        return small;
    }
}
