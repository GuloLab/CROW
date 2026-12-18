using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Crow.Capture;
using Crow.Resources;

namespace Crow.Overlay;

/// <summary>Loupe : pixels agrandis sans lissage autour du point visé, coordonnées et dimensions.</summary>
sealed class Magnifier : Border
{
    const int Side = 21, Gap = 24; // pixels montrés, en nombre impair pour avoir un centre ; écart avec le pointeur
    static readonly Color Ink = Color.FromRgb(0x15, 0x18, 0x1E), Plume = Color.FromRgb(0xF6, 0xF7, 0xF9); // charte
    readonly WriteableBitmap bitmap = new(Side, Side, 96, 96, PixelFormats.Bgr32, null);
    readonly uint[] pixels = new uint[Side * Side];
    readonly Image image;
    readonly Rectangle center;
    readonly TextBlock position = Line(), size = Line();

    public Magnifier(Brush accent)
    {
        image = new() { Source = bitmap, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        center = new() { Stroke = accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        (Background, BorderBrush, UseLayoutRounding) = (new SolidColorBrush(Ink), accent, true);
        size.FontWeight = FontWeights.SemiBold;
        Child = new StackPanel { Children = { new Grid { Children = { image, center } }, position, size } };
    }

    static TextBlock Line() => new() { Foreground = new SolidColorBrush(Plume), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 2, 0, 2) };

    public void Show(FrozenDesktop desktop, Display display, (int X, int Y) at, PixelRect selection)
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
        center.Width = center.Height = zoom + 4 / s; // autour du pixel visé, sans le masquer
        center.StrokeThickness = 2 / s;
        BorderThickness = new(1 / s);
        position.Text = string.Format(Strings.SelectorPosition, at.X, at.Y);
        size.Text = string.Format(Strings.SelectorSize, selection.Width, selection.Height);
        size.Visibility = selection.IsEmpty ? Visibility.Collapsed : Visibility.Visible;

        Visibility = Visibility.Visible;
        Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(this, Place((at.X - display.Bounds.X) / s, DesiredSize.Width, display.Bounds.Width / s));
        Canvas.SetTop(this, Place((at.Y - display.Bounds.Y) / s, DesiredSize.Height, display.Bounds.Height / s));
    }

    /// <summary>À droite ou en dessous du pointeur ; de l'autre côté près du bord.</summary>
    static double Place(double at, double length, double limit) => at + Gap + length <= limit ? at + Gap : at - Gap - length;
}
