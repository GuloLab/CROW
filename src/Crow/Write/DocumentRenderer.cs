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
        foreach (var item in document.Items) Draw(dc, item);
        dc.Pop();
        dc.Pop();
    }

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

    static void Draw(DrawingContext dc, Annotation item)
    {
        var (color, fill) = (Brush(item.Style.Color), item.Style.Fill is { } f ? Brush(f) : null);
        switch (item)
        {
            case Arrow a:
                dc.DrawGeometry(color, null, Outline(a));
                break;
            case Shape { Kind: ShapeKind.Line } s:
                dc.DrawLine(Pen(color, item.Style.Thickness), s.From, s.To);
                break;
            case Shape { Kind: ShapeKind.Rectangle } s:
                dc.DrawRectangle(fill, Pen(color, item.Style.Thickness), new(s.From, s.To));
                break;
            case Shape { Kind: ShapeKind.Ellipse } s:
                dc.DrawEllipse(fill, Pen(color, item.Style.Thickness), s.From + (s.To - s.From) / 2, Math.Abs(s.To.X - s.From.X) / 2, Math.Abs(s.To.Y - s.From.Y) / 2);
                break;
            default: throw new NotSupportedException($"Rendu de {item.GetType().Name}"); // l'omettre livrerait une image fausse, au pire un secret sans son masque
        }
    }

    /// <summary>Tige et pointe d'un seul tenant : une couleur transparente garde la même teinte partout.</summary>
    static Geometry Outline(Arrow a)
    {
        var along = a.To - a.From;
        double length = along.Length, shaft = a.Style.Thickness / 2, head = Math.Min(length, 6 + 3.5 * a.Style.Thickness); // tout en pointe si elle est très courte
        if (length == 0) return Geometry.Empty;
        along /= length;
        var side = new Vector(-along.Y, along.X);
        var neck = a.To - along * head;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(a.To, isFilled: true, isClosed: true);
            c.PolyLineTo([neck + side * head / 2, neck + side * shaft, a.From + side * shaft, a.From - side * shaft, neck - side * shaft, neck - side * head / 2], isStroked: false, isSmoothJoin: false);
        }
        return Frozen(g);
    }

    static SolidColorBrush Brush(Color c) => Frozen(new SolidColorBrush(c));
    static Pen Pen(Brush brush, double thickness) => Frozen(new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
}
