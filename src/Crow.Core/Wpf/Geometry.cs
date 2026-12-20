using SkiaSharp;

namespace System.Windows.Media;

public enum FillRule { EvenOdd, Nonzero }
public enum GeometryCombineMode { Union, Intersect, Xor, Exclude }
public enum ToleranceType { Absolute, Relative }
public enum PenLineJoin { Miter, Bevel, Round }
public enum PenLineCap { Flat, Square, Round, Triangle }

/// <summary>Forme, tenue par un tracé de Skia.</summary>
public abstract class Geometry : Freezable
{
    SKPath? path;
    public Transform Transform { get; set { field = value; path = null; } } = Transform.Identity;
    public static Geometry Empty { get; } = new PathGeometry(new SKPath());

    protected abstract SKPath Build();
    protected void Changed() => path = null;

    internal SKPath Path
    {
        get
        {
            if (path is { } known) return known;
            var built = Build();
            if (!Transform.Value.IsIdentity) { built = new SKPath(built); built.Transform(Transform.Value.Skia); }
            return path = built;
        }
    }

    /// <summary>Cadre exact de la forme, sans son trait.</summary>
    public Rect Bounds
    {
        get
        {
            if (Path.PointCount == 0) return Rect.Empty;
            var b = Path.TightBounds;
            return new(b.Left, b.Top, b.Width, b.Height);
        }
    }

    public bool IsEmpty() => Path.PointCount == 0;
    public bool FillContains(Point p) => Path.Contains((float)p.X, (float)p.Y);
    public bool StrokeContains(Pen pen, Point p) { using var wide = pen.Outline(Path); return wide.Contains((float)p.X, (float)p.Y); }
    public Geometry Clone() => new PathGeometry(new SKPath(Path));

    public static Geometry Parse(string data) => new PathGeometry(SKPath.ParseSvgPathData(data) ?? throw new FormatException("Tracé illisible."));

    public static PathGeometry Combine(Geometry a, Geometry b, GeometryCombineMode mode, Transform? transform, double tolerance, ToleranceType type)
    {
        var result = a.Path.Op(b.Path, mode switch { GeometryCombineMode.Union => SKPathOp.Union, GeometryCombineMode.Intersect => SKPathOp.Intersect, GeometryCombineMode.Xor => SKPathOp.Xor, _ => SKPathOp.Difference }) ?? new SKPath();
        return new(result) { Transform = transform ?? Transform.Identity };
    }

    /// <summary>Le même contour en segments de droite.</summary>
    public PathGeometry GetFlattenedPathGeometry(double tolerance, ToleranceType type)
    {
        var flat = new SKPathBuilder();
        using var measure = new SKPathMeasure(Path, false, 4); // plus précis que l'affichage
        do
        {
            if (measure.Length == 0) continue;
            // ponytail: pas fixe de deux pixels ; un pas lié à la courbure si de très grandes formes ralentissent.
            int steps = (int)Math.Clamp(Math.Ceiling(measure.Length / 2), 8, 20_000);
            for (int i = 0; i <= steps; i++)
            {
                if (!measure.GetPosition(measure.Length * i / steps, out var p)) continue;
                if (i == 0) flat.MoveTo(p); else flat.LineTo(p);
            }
            if (measure.IsClosed) flat.Close();
        } while (measure.NextContour());
        return new(flat.Detach());
    }

    protected static SKPoint At(Point p) => new((float)p.X, (float)p.Y);
    internal static SKRect Box(Rect r) => r.IsEmpty ? SKRect.Empty : new((float)r.Left, (float)r.Top, (float)r.Right, (float)r.Bottom);
}

/// <summary>Suite de points d'une forme aplatie.</summary>
public sealed record PathFigure(Point StartPoint, IReadOnlyList<PathSegment> Segments, bool IsClosed);
public abstract record PathSegment;
public sealed record PolyLineSegment(IReadOnlyList<Point> Points) : PathSegment;
public sealed record LineSegment(Point Point) : PathSegment;

public sealed class PathGeometry(SKPath path) : Geometry
{
    protected override SKPath Build() => path;

    public IReadOnlyList<PathFigure> Figures
    {
        get
        {
            var points = new List<Point>();
            var figures = new List<PathFigure>();
            using var iterator = Path.CreateRawIterator();
            var p = new SKPoint[4];
            for (SKPathVerb verb; (verb = iterator.Next(p)) != SKPathVerb.Done;)
            {
                if (verb == SKPathVerb.Move) { End(false); points.Add(new(p[0].X, p[0].Y)); }
                else if (verb == SKPathVerb.Line) points.Add(new(p[1].X, p[1].Y));
                else if (verb == SKPathVerb.Close) End(true);
                else throw new InvalidOperationException("Forme non aplatie.");
            }
            End(false);
            return figures;

            void End(bool closed)
            {
                if (points.Count > 0) figures.Add(new(points[0], [new PolyLineSegment([.. points.Skip(1)])], closed));
                points.Clear();
            }
        }
    }
}

public sealed class LineGeometry(Point from, Point to) : Geometry
{
    protected override SKPath Build() { var b = new SKPathBuilder(); b.MoveTo(At(from)); b.LineTo(At(to)); return b.Detach(); }
}

public sealed class RectangleGeometry(Rect rect, double radiusX = 0, double radiusY = 0) : Geometry
{
    protected override SKPath Build()
    {
        var b = new SKPathBuilder();
        if (rect.IsEmpty) return b.Detach();
        if (radiusX > 0 && radiusY > 0)
        {
            using var round = new SKRoundRect(Box(rect), (float)radiusX, (float)radiusY);
            b.AddRoundRect(round, SKPathDirection.Clockwise, 7); // en haut du côté gauche, comme WPF : les tirets partent de là
        }
        else b.AddRect(Box(rect));
        return b.Detach();
    }
}

public sealed class EllipseGeometry(Rect rect) : Geometry
{
    public EllipseGeometry(Point center, double radiusX, double radiusY) : this(new Rect(center.X - Math.Abs(radiusX), center.Y - Math.Abs(radiusY), 2 * Math.Abs(radiusX), 2 * Math.Abs(radiusY))) { }
    protected override SKPath Build() { var b = new SKPathBuilder(); b.AddOval(Box(rect)); return b.Detach(); }
}

public sealed class GeometryGroup : Geometry
{
    public List<Geometry> Children { get; } = [];
    public FillRule FillRule { get; set; }
    protected override SKPath Build()
    {
        var b = new SKPathBuilder { FillType = FillRule == FillRule.Nonzero ? SKPathFillType.Winding : SKPathFillType.EvenOdd };
        foreach (var child in Children) b.AddPath(child.Path);
        return b.Detach();
    }
}

public sealed class StreamGeometry : Geometry
{
    SKPath built = new();
    protected override SKPath Build() => built;
    public StreamGeometryContext Open() => new(path => { path.FillType = SKPathFillType.EvenOdd; built = path; Changed(); });
}

public sealed class StreamGeometryContext(Action<SKPath> done) : IDisposable
{
    readonly SKPathBuilder builder = new();
    bool open, close;

    public void BeginFigure(Point start, bool isFilled, bool isClosed)
    {
        End();
        builder.MoveTo((float)start.X, (float)start.Y);
        (open, close) = (true, isClosed);
    }
    public void LineTo(Point p, bool isStroked, bool isSmoothJoin) => builder.LineTo((float)p.X, (float)p.Y);
    public void PolyLineTo(IList<Point> points, bool isStroked, bool isSmoothJoin) { foreach (var p in points) LineTo(p, isStroked, isSmoothJoin); }
    void End() { if (open && close) builder.Close(); open = false; }
    public void Dispose() { End(); done(builder.Detach()); }
}
