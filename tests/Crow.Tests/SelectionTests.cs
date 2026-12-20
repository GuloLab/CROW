using Crow.Capture;
using Crow.Overlay;
using Xunit;

namespace Crow.Tests;

public class SelectionTests
{
    // Écran de gauche plus bas que le principal : le bureau n'est pas un rectangle.
    static readonly PixelRect Left = new(-2560, 200, 2560, 1000), Main = new(0, 0, 3440, 1440);
    static readonly PixelRect Window = new(50, 60, 800, 600);
    static SelectionCursor At(int x, int y) => new([Left, Main], (x, y), p => Window.Contains(p.X, p.Y) ? Window : Main);

    [Theory]
    [InlineData(-200, 300, 199, 499, -200, 300, 400, 200)] // à cheval sur l'écran de gauche
    [InlineData(199, 499, -200, 300, -200, 300, 400, 200)] // tracée dans l'autre sens
    [InlineData(5, 5, 5, 5, 5, 5, 1, 1)]
    public void Both_corner_pixels_are_included(int ax, int ay, int bx, int by, int x, int y, int w, int h) =>
        Assert.Equal(new PixelRect(x, y, w, h), SelectionCursor.Between((ax, ay), (bx, by)));

    [Fact]
    public void Keyboard_only_selection()
    {
        var c = At(10, 10);
        c.Move(1, 0);
        Assert.False(c.Confirm()); // premier coin
        c.Move(10, 0); c.Move(0, 10); c.Move(-1, 0);
        Assert.Equal(new PixelRect(11, 10, 10, 11), c.Selection);
        Assert.True(c.Confirm());
    }

    [Theory]
    [InlineData(3435, 1438, 10, 10, 3439, 1439)] // coin bas droit du bureau
    [InlineData(5, 700, -10, 0, -5, 700)] // passe sur l'écran voisin
    [InlineData(5, 100, -10, 0, 0, 100)] // pas d'écran à cette hauteur
    [InlineData(-5, 205, 0, -10, -5, 200)]
    public void Moves_stay_on_a_screen(int x, int y, int dx, int dy, int toX, int toY)
    {
        var c = At(x, y);
        c.Move(dx, dy);
        Assert.Equal((toX, toY), c.At);
    }

    [Fact]
    public void Click_takes_the_window_even_with_a_shaky_hand()
    {
        var c = At(0, 0);
        Assert.Equal(Main, c.Selection); // survol du bureau : l'écran
        c.To((100, 100));
        Assert.Equal(Window, c.Selection);
        c.Press((100, 100)); c.To((102, 101));
        Assert.True(c.Release((103, 102), adjust: false));
        Assert.Equal(Window, c.Selection);
    }

    /// <summary>Une vidéo suit la fenêtre cliquée, mais garde en place une zone tracée, même par-dessus elle.</summary>
    [Fact]
    public void Only_a_click_picks_the_window()
    {
        var c = At(100, 100);
        c.Press((100, 100));
        c.Release((100, 100), adjust: false);
        Assert.Equal((100, 100), c.Picked);
        var drawn = At(100, 100);
        drawn.Press((100, 100));
        drawn.Release((400, 300), adjust: false);
        Assert.Null(drawn.Picked);
        var changed = At(100, 100); // cliquée avec Alt, puis ajustée à la souris : ce n'est plus la fenêtre
        changed.Press((100, 100));
        changed.Release((100, 100), adjust: true);
        changed.Press((840, 650));
        changed.Release((700, 500), adjust: false);
        Assert.Null(changed.Picked);
        var arrows = At(100, 100); // ajustée aux flèches : pas davantage
        arrows.Press((100, 100));
        arrows.Release((100, 100), adjust: true);
        arrows.Move(-10, 0);
        Assert.True(arrows.Confirm());
        Assert.Null(arrows.Picked);
    }

    [Fact]
    public void Window_mode_never_draws_a_zone()
    {
        var c = At(100, 100);
        c.Confirm(); // un coin posé en mode Zone
        c.WindowsOnly = true;
        Assert.False(c.Drawing);
        c.Press((10, 10)); c.To((100, 100));
        Assert.False(c.Drawing);
        Assert.True(c.Release((700, 500), adjust: false)); // la fenêtre sous le relâchement
        Assert.Equal(Window, c.Selection);

        var keyboard = At(100, 100);
        keyboard.WindowsOnly = true;
        Assert.True(keyboard.Confirm()); // une seule fois Entrée
        Assert.Equal(Window, keyboard.Selection);
    }

    [Fact]
    public void Enter_twice_takes_the_window()
    {
        var c = At(100, 100);
        Assert.False(c.Confirm());
        Assert.True(c.Confirm());
        Assert.Equal(Window, c.Selection);
    }

    [Fact]
    public void Window_can_be_adjusted()
    {
        var c = At(100, 100);
        c.Press((100, 100));
        Assert.False(c.Release((100, 100), adjust: true));
        c.Move(-10, 0);
        Assert.Equal(new PixelRect(50, 60, 790, 600), c.Selection);
        Assert.True(c.Confirm());
    }

    [Fact]
    public void Drag_validates()
    {
        var c = At(0, 0);
        c.Press((100, 100)); c.To((150, 140));
        Assert.True(c.Release((199, 149), adjust: false));
        Assert.Equal(new PixelRect(100, 100, 100, 50), c.Selection);
    }

    [Fact]
    public void Adjusting_moves_either_corner()
    {
        var c = At(0, 0);
        c.Press((100, 100));
        Assert.False(c.Release((199, 149), adjust: true));
        c.To((500, 500)); // souris sans bouton : la zone reste
        c.Move(1, 0);
        Assert.Equal(new PixelRect(100, 100, 101, 50), c.Selection);
        c.SwapCorners(); c.Move(0, -10);
        Assert.Equal(new PixelRect(100, 90, 101, 60), c.Selection);
        c.Press((205, 85)); // coin haut droit, le plus proche
        Assert.Equal(new PixelRect(100, 85, 106, 65), c.Selection);
        Assert.True(c.Release((205, 85), adjust: false));
    }

    [Fact]
    public void Corner_fixed_with_the_keyboard_then_mouse()
    {
        var c = At(10, 10);
        c.Confirm();
        c.To((30, 30));
        c.Press((40, 50));
        Assert.True(c.Release((40, 50), adjust: false));
        Assert.Equal(new PixelRect(10, 10, 31, 41), c.Selection);
    }

#if WINDOWS
    [Theory]
    [InlineData(1, 300, 200)]
    [InlineData(1.5, 300, 200)]
    [InlineData(2, 7, 3)] // plus petite que ses crochets
    public void Frame_never_covers_the_zone(double scale, int width, int height)
    {
        var zone = new System.Windows.Rect(100 / scale, 80 / scale, width / scale, height / scale);
        var lines = SelectionFrame.Lines(zone, 1 / scale).ToList();
        Assert.Contains(lines, l => l.Brush == Mark.Amber);
        foreach (var (_, r) in lines)
        {
            var over = System.Windows.Rect.Intersect(zone, r);
            Assert.True(over.IsEmpty || over.Width < 1e-6 || over.Height < 1e-6, $"{r} couvre {over}");
            foreach (double v in new[] { r.X, r.Y, r.Right, r.Bottom }) if (width > 60) Assert.Equal(Math.Round(v * scale), v * scale, 6); // pixels entiers : traits nets
        }
    }

    [Theory]
    [InlineData(300, 200, 12)] // huit traits de crochets et un repère par côté
    [InlineData(300, 60, 10)] // côtés courts : sans repère, il toucherait les crochets
    public void Sides_are_marked_in_the_middle(int width, int height, int expected)
    {
        var amber = SelectionFrame.Lines(new(100, 80, width, height), 1).Where(l => l.Brush == Mark.Amber).Select(l => l.Rect).ToList();
        Assert.Equal(expected, amber.Count);
        Assert.Equal(2, amber.Count(r => r.X + r.Width / 2 == 100 + width / 2));
        Assert.Equal(expected - 10, amber.Count(r => r.Y + r.Height / 2 == 80 + height / 2));
    }

    [Theory]
    [InlineData(100, 100, 400, 300, 100, 72)] // au-dessus
    [InlineData(100, 5, 400, 300, 100, 313)] // en dessous
    [InlineData(0, 0, 1920, 1080, 0, 8)] // plein écran : dedans
    [InlineData(1900, 100, 20, 300, 1840, 72)] // bord droit
    public void Size_stays_on_screen(double x, double y, double w, double h, double atX, double atY) =>
        Assert.Equal(new(atX, atY), SelectionWindow.PlaceSize(new(x, y, w, h), new(80, 20), new(1920, 1080)));
#endif
}
