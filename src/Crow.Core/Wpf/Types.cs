// Remplaçants des types de WPF, sous le même nom et avec le même comportement : les fichiers de src/Crow compilent ici sans être modifiés (ARCH § 18).
// Seul ce que ces fichiers appellent existe.
namespace System.Windows
{
    public struct Vector(double x, double y) : IEquatable<Vector>
    {
        public double X { readonly get; set; } = x;
        public double Y { readonly get; set; } = y;
        public readonly double Length => Math.Sqrt(X * X + Y * Y);
        public readonly double LengthSquared => X * X + Y * Y;
        public void Normalize() => this /= Length;
        public static explicit operator Point(Vector v) => new(v.X, v.Y);
        public static double CrossProduct(Vector a, Vector b) => a.X * b.Y - a.Y * b.X;
        public static Vector operator *(Vector v, double k) => new(v.X * k, v.Y * k);
        public static Vector operator *(double k, Vector v) => v * k;
        public static double operator *(Vector a, Vector b) => a.X * b.X + a.Y * b.Y;
        public static Vector operator /(Vector v, double k) => v * (1 / k);
        public static Vector operator +(Vector a, Vector b) => new(a.X + b.X, a.Y + b.Y);
        public static Vector operator -(Vector a, Vector b) => new(a.X - b.X, a.Y - b.Y);
        public static Vector operator -(Vector v) => new(-v.X, -v.Y);
        public static bool operator ==(Vector a, Vector b) => a.X == b.X && a.Y == b.Y;
        public static bool operator !=(Vector a, Vector b) => !(a == b);
        public readonly bool Equals(Vector o) => X.Equals(o.X) && Y.Equals(o.Y);
        public override readonly bool Equals(object? o) => o is Vector v && Equals(v);
        public override readonly int GetHashCode() => HashCode.Combine(X, Y);
        public override readonly string ToString() => FormattableString.Invariant($"{X},{Y}");
    }

    public struct Point(double x, double y) : IEquatable<Point>
    {
        public double X { readonly get; set; } = x;
        public double Y { readonly get; set; } = y;
        public static Vector operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
        public static Point operator +(Point p, Vector v) => new(p.X + v.X, p.Y + v.Y);
        public static Point operator -(Point p, Vector v) => new(p.X - v.X, p.Y - v.Y);
        public static explicit operator Vector(Point p) => new(p.X, p.Y);
        public static bool operator ==(Point a, Point b) => a.X == b.X && a.Y == b.Y;
        public static bool operator !=(Point a, Point b) => !(a == b);
        public readonly bool Equals(Point o) => X.Equals(o.X) && Y.Equals(o.Y);
        public override readonly bool Equals(object? o) => o is Point p && Equals(p);
        public override readonly int GetHashCode() => HashCode.Combine(X, Y);
        public override readonly string ToString() => FormattableString.Invariant($"{X},{Y}");
    }

    public record struct Size
    {
        public double Width { readonly get; set; }
        public double Height { readonly get; set; }
        public Size(double width, double height)
        {
            if (width < 0 || height < 0) throw new ArgumentException("Taille négative.");
            (Width, Height) = (width, height);
        }
    }

    public record struct Int32Rect(int X, int Y, int Width, int Height)
    {
        public static readonly Int32Rect Empty = default;
        public readonly bool IsEmpty => this == default;
        public readonly bool HasArea => Width > 0 && Height > 0;
    }

    public record struct Rect
    {
        public double X { readonly get; set; }
        public double Y { readonly get; set; }
        public double Width { readonly get; set; }
        public double Height { readonly get; set; }

        public static readonly Rect Empty = new() { X = double.PositiveInfinity, Y = double.PositiveInfinity, Width = double.NegativeInfinity, Height = double.NegativeInfinity };

        public Rect(double x, double y, double width, double height)
        {
            if (width < 0 || height < 0) throw new ArgumentException("Taille négative.");
            (X, Y, Width, Height) = (x, y, width, height);
        }
        public Rect(Point a, Point b) : this(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) { }
        public Rect(Point at, Size size) : this(at.X, at.Y, size.Width, size.Height) { }
        public Rect(Size size) : this(0, 0, size.Width, size.Height) { }

        public readonly bool IsEmpty => Width < 0;
        public readonly double Left => X;
        public readonly double Top => Y;
        public readonly double Right => IsEmpty ? double.NegativeInfinity : X + Width;
        public readonly double Bottom => IsEmpty ? double.NegativeInfinity : Y + Height;
        public readonly Point TopLeft => new(Left, Top);
        public readonly Point TopRight => new(Right, Top);
        public readonly Point BottomLeft => new(Left, Bottom);
        public readonly Point BottomRight => new(Right, Bottom);
        public readonly Point Location => new(X, Y);
        public readonly Size Size => new(Width, Height);

        public readonly bool Contains(Point p) => Contains(p.X, p.Y);
        public readonly bool Contains(double x, double y) => !IsEmpty && x >= X && x - Width <= X && y >= Y && y - Height <= Y;
        public readonly bool Contains(Rect r) => !IsEmpty && !r.IsEmpty && X <= r.X && Y <= r.Y && X + Width >= r.X + r.Width && Y + Height >= r.Y + r.Height;
        public readonly bool IntersectsWith(Rect r) => !IsEmpty && !r.IsEmpty && r.Left <= Right && r.Right >= Left && r.Top <= Bottom && r.Bottom >= Top;

        public void Intersect(Rect r) => this = !IntersectsWith(r) ? Empty
            : new(Math.Max(Left, r.Left), Math.Max(Top, r.Top), Math.Max(Math.Min(Right, r.Right) - Math.Max(Left, r.Left), 0), Math.Max(Math.Min(Bottom, r.Bottom) - Math.Max(Top, r.Top), 0));
        public static Rect Intersect(Rect a, Rect b) { a.Intersect(b); return a; }
        public void Union(Rect r) => this = IsEmpty ? r : r.IsEmpty ? this : new(new Point(Math.Min(Left, r.Left), Math.Min(Top, r.Top)), new Point(Math.Max(Right, r.Right), Math.Max(Bottom, r.Bottom)));
        public static Rect Union(Rect a, Rect b) { a.Union(b); return a; }
        public static Rect Union(Rect a, Point p) { a.Union(new Rect(p, p)); return a; }
        public void Offset(double x, double y) { if (IsEmpty) throw new InvalidOperationException(); (X, Y) = (X + x, Y + y); }
        public void Offset(Vector v) => Offset(v.X, v.Y);
        public static Rect Offset(Rect r, double x, double y) { r.Offset(x, y); return r; }
        public static Rect Offset(Rect r, Vector v) { r.Offset(v); return r; }
        public void Inflate(double width, double height)
        {
            if (IsEmpty) throw new InvalidOperationException();
            (X, Y, Width, Height) = (X - width, Y - height, Width + 2 * width, Height + 2 * height);
            if (!(Width >= 0 && Height >= 0)) this = Empty;
        }
        public static Rect Inflate(Rect r, double width, double height) { r.Inflate(width, height); return r; }
    }

    /// <summary>Figer un objet n'a pas d'effet ici : aucun n'est lié à un fil.</summary>
    public abstract class Freezable
    {
        public bool IsFrozen { get; private set; }
        public void Freeze() => IsFrozen = true;
        public object GetAsFrozen() { Freeze(); return this; }
    }

    public enum FlowDirection { LeftToRight, RightToLeft }
    public enum TextAlignment { Left, Right, Center, Justify }
    public readonly record struct FontWeight(int Value);
    public static class FontWeights { public static readonly FontWeight Normal = new(400), SemiBold = new(600), Bold = new(700); }
    public readonly record struct FontStyle(bool Slanted);
    public static class FontStyles { public static readonly FontStyle Normal = default, Italic = new(true); }
    public readonly record struct FontStretch;
    public static class FontStretches { public static readonly FontStretch Normal = default; }
}

namespace System.Windows.Media
{
    public struct Color : IEquatable<Color>
    {
        public byte A { readonly get; set; }
        public byte R { readonly get; set; }
        public byte G { readonly get; set; }
        public byte B { readonly get; set; }
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new() { A = a, R = r, G = g, B = b };
        public static Color FromRgb(byte r, byte g, byte b) => FromArgb(255, r, g, b);
        public static bool operator ==(Color a, Color b) => a.Equals(b);
        public static bool operator !=(Color a, Color b) => !a.Equals(b);
        public readonly bool Equals(Color o) => (A, R, G, B) == (o.A, o.R, o.G, o.B);
        public override readonly bool Equals(object? o) => o is Color c && Equals(c);
        public override readonly int GetHashCode() => A << 24 | R << 16 | G << 8 | B;
        public override readonly string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
    }

    public static class Colors
    {
        public static Color Black => Color.FromRgb(0, 0, 0);
        public static Color White => Color.FromRgb(255, 255, 255);
        public static Color Transparent => Color.FromArgb(0, 255, 255, 255);
        public static Color Red => Color.FromRgb(255, 0, 0);
        public static Color Lime => Color.FromRgb(0, 255, 0);
        public static Color Green => Color.FromRgb(0, 128, 0);
        public static Color Blue => Color.FromRgb(0, 0, 255);
        public static Color Navy => Color.FromRgb(0, 0, 128);
        public static Color Yellow => Color.FromRgb(255, 255, 0);
        public static Color Firebrick => Color.FromRgb(0xB2, 0x22, 0x22);
        public static Color Orange => Color.FromRgb(255, 165, 0);
        public static Color Gray => Color.FromRgb(128, 128, 128);
    }

    public struct Matrix(double m11, double m12, double m21, double m22, double x, double y)
    {
        public double M11 = m11, M12 = m12, M21 = m21, M22 = m22, OffsetX = x, OffsetY = y;
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);
        public readonly bool IsIdentity => (M11, M12, M21, M22, OffsetX, OffsetY) == (1, 0, 0, 1, 0, 0);
        /// <summary>D'abord <paramref name="a"/>, puis <paramref name="b"/>.</summary>
        public static Matrix operator *(Matrix a, Matrix b) => new(
            a.M11 * b.M11 + a.M12 * b.M21, a.M11 * b.M12 + a.M12 * b.M22, a.M21 * b.M11 + a.M22 * b.M21, a.M21 * b.M12 + a.M22 * b.M22,
            a.OffsetX * b.M11 + a.OffsetY * b.M21 + b.OffsetX, a.OffsetX * b.M12 + a.OffsetY * b.M22 + b.OffsetY);
        public readonly Point Transform(Point p) => new(p.X * M11 + p.Y * M21 + OffsetX, p.X * M12 + p.Y * M22 + OffsetY);
        public void RotateAt(double degrees, double x, double y)
        {
            var (sin, cos) = Math.SinCos(degrees % 360 * (Math.PI / 180));
            this *= new Matrix(cos, sin, -sin, cos, x * (1 - cos) + y * sin, y * (1 - cos) - x * sin);
        }
        public void ScaleAt(double x, double y, double centerX, double centerY) => this *= new Matrix(x, 0, 0, y, centerX - x * centerX, centerY - y * centerY);
        internal readonly SkiaSharp.SKMatrix Skia => new((float)M11, (float)M21, (float)OffsetX, (float)M12, (float)M22, (float)OffsetY, 0, 0, 1);
    }

    public abstract class Transform : Freezable
    {
        public abstract Matrix Value { get; }
        public static Transform Identity { get; } = new MatrixTransform(1, 0, 0, 1, 0, 0);
    }
    public sealed class MatrixTransform(double m11, double m12, double m21, double m22, double x, double y) : Transform { public override Matrix Value => new(m11, m12, m21, m22, x, y); }
    public sealed class TranslateTransform(double x, double y) : Transform { public override Matrix Value => new(1, 0, 0, 1, x, y); }
    public sealed class ScaleTransform(double x, double y, double centerX = 0, double centerY = 0) : Transform { public override Matrix Value { get { var m = Matrix.Identity; m.ScaleAt(x, y, centerX, centerY); return m; } } }
    public sealed class RotateTransform(double angle, double centerX = 0, double centerY = 0) : Transform { public override Matrix Value { get { var m = Matrix.Identity; m.RotateAt(angle, centerX, centerY); return m; } } }
    public sealed class TransformGroup : Transform { public List<Transform> Children { get; } = []; public override Matrix Value => Children.Aggregate(Matrix.Identity, (m, t) => m * t.Value); }
}
