using System.Windows.Media.Imaging;
using SkiaSharp;

namespace System.Windows.Media;

public abstract class Brush : Freezable
{
    public double Opacity { get; set; } = 1;
    internal abstract SKColor Skia { get; }
}

public sealed class SolidColorBrush(Color color) : Brush
{
    public Color Color { get; } = color;
    internal override SKColor Skia => new(Color.R, Color.G, Color.B, (byte)Math.Round(Color.A * Math.Clamp(Opacity, 0, 1)));
}

public static class Brushes
{
    public static SolidColorBrush Black { get; } = new(Colors.Black);
    public static SolidColorBrush White { get; } = new(Colors.White);
    public static SolidColorBrush Gray { get; } = new(Colors.Gray);
}

/// <summary>Longueurs de trait et de vide, en épaisseurs de trait.</summary>
public sealed class DoubleCollection(IEnumerable<double> values) : Freezable, IEnumerable<double>
{
    readonly double[] values = [.. values];
    public IEnumerator<double> GetEnumerator() => ((IEnumerable<double>)values).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => values.GetEnumerator();
}

public sealed class DashStyle(IEnumerable<double> dashes, double offset) : Freezable
{
    public double[] Dashes { get; } = [.. dashes];
    public double Offset { get; } = offset;
}
public static class DashStyles { public static DashStyle Solid { get; } = new([], 0); }

public sealed class Pen(Brush? brush, double thickness) : Freezable
{
    public Brush? Brush { get; } = brush;
    public double Thickness { get; } = thickness;
    public PenLineJoin LineJoin { get; init; }
    public PenLineCap StartLineCap { get; init; }
    public PenLineCap EndLineCap { get; init; }
    public PenLineCap DashCap { get; init; } = PenLineCap.Square;
    public DashStyle DashStyle { get; init; } = DashStyles.Solid;

    static SKStrokeCap Cap(PenLineCap cap) => cap switch { PenLineCap.Round => SKStrokeCap.Round, PenLineCap.Square => SKStrokeCap.Square, _ => SKStrokeCap.Butt };

    SKPaint Stroke(SKStrokeCap cap) => new()
    {
        IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)Thickness, StrokeMiter = 10, StrokeCap = cap,
        StrokeJoin = LineJoin switch { PenLineJoin.Round => SKStrokeJoin.Round, PenLineJoin.Bevel => SKStrokeJoin.Bevel, _ => SKStrokeJoin.Miter },
    };

    /// <summary>Trait plein à bouts semblables : Skia le trace seul. Null sinon.</summary>
    internal SKPaint? Simple() => DashStyle.Dashes.Length == 0 && StartLineCap == EndLineCap ? Stroke(Cap(StartLineCap)) : null;

    /// <summary>Contour du trait. Skia n'a qu'une forme de bout, celle des tirets : les bouts de la ligne sont ajoutés.</summary>
    internal SKPath Outline(SKPath path)
    {
        if (Thickness <= 0) return new();
        if (Simple() is { } simple) using (simple) return simple.GetFillPath(path) ?? new();
        var dashes = DashStyle.Dashes;
        float t = (float)Thickness, period = (float)dashes.Sum() * t;
        using var paint = Stroke(Cap(dashes.Length == 0 ? PenLineCap.Flat : DashCap));
        if (dashes.Length > 0) paint.PathEffect = SKPathEffect.CreateDash([.. dashes.Select(d => (float)d * t)], (float)DashStyle.Offset * t);
        var all = new SKPathBuilder(paint.GetFillPath(path) ?? new()) { FillType = SKPathFillType.Winding };
        using var measure = new SKPathMeasure(path);
        do
        {
            if (measure.IsClosed || measure.Length == 0) continue;
            // ponytail: bouts ronds et départ au début d'un tiret seulement, tout ce que CROW emploie.
            if (StartLineCap == PenLineCap.Round && measure.GetPosition(0, out var start)) all.AddCircle(start.X, start.Y, t / 2);
            if (EndLineCap == PenLineCap.Round && (period == 0 || measure.Length % period < dashes[0] * t) && measure.GetPosition(measure.Length, out var end)) all.AddCircle(end.X, end.Y, t / 2);
        } while (measure.NextContour());
        return all.Detach();
    }
}

public enum BitmapScalingMode { Unspecified, LowQuality, HighQuality, NearestNeighbor }

public static class RenderOptions
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> modes = [];
    public static void SetBitmapScalingMode(object target, BitmapScalingMode mode) => modes.AddOrUpdate(target, mode);
    internal static BitmapScalingMode Of(object target) => modes.TryGetValue(target, out var mode) ? (BitmapScalingMode)mode : default;
}

public abstract class Drawing : Freezable { internal abstract void Draw(DrawingContext dc); }
public sealed class ImageDrawing(BitmapSource image, Rect box) : Drawing { internal override void Draw(DrawingContext dc) => dc.DrawImage(image, box); }
public sealed class DrawingGroup : Drawing
{
    public List<Drawing> Children { get; } = [];
    internal override void Draw(DrawingContext dc)
    {
        var before = dc.Scaling;
        if (RenderOptions.Of(this) is not BitmapScalingMode.Unspecified and var mode) dc.Scaling = mode;
        foreach (var child in Children) child.Draw(dc);
        dc.Scaling = before;
    }
}

/// <summary>Dessin enregistré, à rejouer dans une image.</summary>
public sealed class DrawingVisual
{
    internal SKPicture? Picture { get; private set; }
    public DrawingContext RenderOpen()
    {
        var recorder = new SKPictureRecorder();
        return new(recorder.BeginRecording(new(-1e6f, -1e6f, 1e6f, 1e6f)), () => { Picture = recorder.EndRecording(); recorder.Dispose(); }) { Scaling = RenderOptions.Of(this) };
    }
}

/// <summary>Dessin sur une toile de Skia : celle d'une image, ou celle d'une fenêtre.</summary>
public sealed class DrawingContext(SKCanvas canvas, Action? done = null) : IDisposable
{
    public BitmapScalingMode Scaling { get; set; }

    public void PushClip(Geometry shape) { canvas.Save(); canvas.ClipPath(shape.Path, antialias: true); }
    public void PushTransform(Transform transform) { canvas.Save(); canvas.Concat(transform.Value.Skia); }
    public void PushOpacity(double opacity) { using var paint = new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1))) }; canvas.SaveLayer(paint); }
    public void Pop() => canvas.Restore();

    static SKPaint Fill(Brush brush) => new() { IsAntialias = true, Color = brush.Skia };

    public void DrawGeometry(Brush? brush, Pen? pen, Geometry shape)
    {
        if (brush is not null) using (var paint = Fill(brush)) canvas.DrawPath(shape.Path, paint);
        if (pen is not { Brush: { } ink, Thickness: > 0 }) return;
        if (pen.Simple() is { } stroke) using (stroke)
        {
            stroke.Color = ink.Skia;
            canvas.Save();
            if (pen.LineJoin == PenLineJoin.Miter && !shape.Path.IsRect && !shape.Path.IsOval && !shape.Path.IsRoundRect)
            {
                // Pointe trop longue : raccourcie à la limite, comme Windows. Skia seul la supprimerait.
                using var reach = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = stroke.StrokeWidth * stroke.StrokeMiter, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
                using var limit = reach.GetFillPath(shape.Path);
                if (limit is not null) { canvas.ClipPath(limit, antialias: true); stroke.StrokeMiter = 10000; }
            }
            canvas.DrawPath(shape.Path, stroke);
            canvas.Restore();
        }
        else using (var outline = pen.Outline(shape.Path)) using (var paint = Fill(ink)) canvas.DrawPath(outline, paint); // d'un seul tenant : une couleur transparente garde la même teinte
    }

    public void DrawRectangle(Brush? brush, Pen? pen, Rect box) { if (!box.IsEmpty) DrawGeometry(brush, pen, new RectangleGeometry(box)); }
    public void DrawRoundedRectangle(Brush? brush, Pen? pen, Rect box, double radiusX, double radiusY) { if (!box.IsEmpty) DrawGeometry(brush, pen, new RectangleGeometry(box, radiusX, radiusY)); }
    public void DrawEllipse(Brush? brush, Pen? pen, Point center, double radiusX, double radiusY) => DrawGeometry(brush, pen, new EllipseGeometry(center, radiusX, radiusY));
    public void DrawLine(Pen pen, Point from, Point to) => DrawGeometry(null, pen, new LineGeometry(from, to));
    public void DrawText(FormattedText text, Point at) => DrawGeometry(text.Brush, null, text.BuildGeometry(at));
    public void DrawDrawing(Drawing drawing) => drawing.Draw(this);

    public void DrawImage(BitmapSource image, Rect box)
    {
        if (box.IsEmpty || box.Width == 0 || box.Height == 0) return;
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(image.Skia, Geometry.Box(box), Scaling switch
        {
            BitmapScalingMode.NearestNeighbor => new SKSamplingOptions(SKFilterMode.Nearest),
            BitmapScalingMode.HighQuality => new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
            _ => new SKSamplingOptions(SKFilterMode.Linear),
        }, paint);
    }

    public void Dispose() { done?.Invoke(); done = null; }
}
