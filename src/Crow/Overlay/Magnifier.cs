using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Resources;

namespace Crow.Overlay;

/// <summary>Loupe : pixels agrandis sans lissage autour du point visé, et ses coordonnées.</summary>
sealed class Magnifier : Border
{
    const int Side = 21, Gap = 24; // pixels montrés, en nombre impair pour avoir un centre ; écart avec le pointeur
    readonly WriteableBitmap bitmap = new(Side, Side, 96, 96, PixelFormats.Bgr32, null);
    readonly uint[] pixels = new uint[Side * Side];
    readonly Image image;
    readonly Lens lens = new();
    readonly TextBlock position = new() { Foreground = Mark.Plume, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 4, 0, 5) };

    public Magnifier()
    {
        image = new() { Source = bitmap, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        (Background, BorderBrush, UseLayoutRounding, IsHitTestVisible) = (Mark.Ink, Mark.Edge, true, false);
        Child = new StackPanel { Children = { new Grid { Children = { image, lens } }, position } };
    }

    public void Show(FrozenDesktop desktop, Display display, (int X, int Y) at)
    {
        var area = new PixelRect(at.X - Side / 2, at.Y - Side / 2, Side, Side);
        Array.Fill(pixels, 0x15181Eu); // hors des écrans
        foreach (var screen in desktop.Screens)
        {
            var from = screen.Display.Bounds;
            var part = area.Intersect(from);
            for (int y = part.Y; y < part.Bottom; y++)
                screen.Row(y - from.Y).Slice(part.X - from.X, part.Width).CopyTo(pixels.AsSpan((y - area.Y) * Side + part.X - area.X));
        }
        bitmap.WritePixels(new(0, 0, Side, Side), pixels, Side * 4, 0);

        double s = display.Scale, zoom = Math.Round(8 * s) / s; // multiple entier de pixels physiques
        image.Width = image.Height = Side * zoom;
        lens.Show(zoom, 1 / s);
        BorderThickness = new(1 / s);
        position.Text = string.Format(Strings.SelectorPosition, at.X, at.Y);

        Visibility = Visibility.Visible;
        Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(this, Place((at.X - display.Bounds.X) / s, DesiredSize.Width, display.Bounds.Width / s));
        Canvas.SetTop(this, Place((at.Y - display.Bounds.Y) / s, DesiredSize.Height, display.Bounds.Height / s));
    }

    /// <summary>À droite ou en dessous du pointeur ; de l'autre côté près du bord.</summary>
    static double Place(double at, double length, double limit) => at + Gap + length <= limit ? at + Gap : at - Gap - length;

    /// <summary>Grille, axes et contour du pixel visé, sans le masquer. Redessinés seulement quand l'échelle change.</summary>
    sealed class Lens : FrameworkElement
    {
        static readonly Brush Line = Mark.Solid(Color.FromArgb(0x2E, 0x15, 0x18, 0x1E)), Axis = Mark.Solid(Color.FromArgb(0x66, 0xFF, 0xB0, 0x00));
        (double Zoom, double Pixel) shown;

        public Lens() => RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);

        public void Show(double zoom, double pixel)
        {
            if (shown == (zoom, pixel)) return;
            shown = (zoom, pixel);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var (z, p) = shown;
            double all = Side * z, middle = Side / 2 * z;
            for (int i = 1; i < Side; i++)
            {
                dc.DrawRectangle(Line, null, new(i * z, 0, p, all));
                dc.DrawRectangle(Line, null, new(0, i * z, all, p));
            }
            foreach (double start in new[] { 0, middle + z })
            {
                dc.DrawRectangle(Axis, null, new(start, middle, middle, z));
                dc.DrawRectangle(Axis, null, new(middle, start, z, middle));
            }
            foreach (var (brush, o) in new[] { (Mark.Ink, 2 * p), (Mark.Amber, p) })
            {
                double side = z + 2 * o;
                dc.DrawRectangle(brush, null, new(middle - o, middle - o, side, p));
                dc.DrawRectangle(brush, null, new(middle - o, middle + z + o - p, side, p));
                dc.DrawRectangle(brush, null, new(middle - o, middle - o, p, side));
                dc.DrawRectangle(brush, null, new(middle + z + o - p, middle - o, p, side));
            }
        }
    }
}
