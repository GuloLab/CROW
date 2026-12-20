// Les cinq types de WPF dont le modèle a besoin, sous le même nom : ses fichiers compilent sans être modifiés.
namespace System.Windows
{
    public record struct Vector(double X, double Y)
    {
        public readonly double Length => Math.Sqrt(X * X + Y * Y);
        public static Vector operator *(Vector v, double k) => new(v.X * k, v.Y * k);
        public static Vector operator /(Vector v, double k) => new(v.X / k, v.Y / k);
        public static Vector operator +(Vector a, Vector b) => new(a.X + b.X, a.Y + b.Y);
        public static Vector operator -(Vector v) => new(-v.X, -v.Y);
    }

    public record struct Point(double X, double Y)
    {
        public static Vector operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
        public static Point operator +(Point p, Vector v) => new(p.X + v.X, p.Y + v.Y);
        public static Point operator -(Point p, Vector v) => new(p.X - v.X, p.Y - v.Y);
    }
}

namespace System.Windows.Media
{
    public record struct Color(byte A, byte R, byte G, byte B)
    {
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
        public static Color FromRgb(byte r, byte g, byte b) => new(255, r, g, b);
    }
}

namespace System.Windows.Media.Imaging
{
    public sealed record BitmapSource(int PixelWidth, int PixelHeight);
}

// Ce que la lecture d'un document demande au reste de CROW.
namespace Crow.Library
{
    static class CrowFile { internal const int MaxPixels = 200_000_000, MaxSide = 32768; }
}

namespace Crow.Write
{
    static class AnnotationEditing
    {
        public static bool CanTurn(this Annotation a) => a is Shape { Kind: not ShapeKind.Line } or TextNote { Balloon: null } or Picture or Stamp or Stroke { Points.Length: > 2 };
        public static bool IsLine(this Annotation a) => a is Arrow or Shape { Kind: ShapeKind.Line };
    }

    static class Connectors { }
    static class PixelEffects { }

    sealed record PatchMask(int Width, int Height)
    {
        public static PatchMask Of(Patch patch, int maxWidth, int maxHeight) => SkiaSharp.SKBitmap.DecodeBounds(patch.Png) is var i && i.Width > 0 && i.Width <= maxWidth && i.Height <= maxHeight ? new(i.Width, i.Height) : throw new InvalidDataException("Zone illisible.");
    }
}
