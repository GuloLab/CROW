using Crow.Capture;
using Crow.Overlay;
using Xunit;

namespace Crow.Tests;

public class SelectionTests
{
    // Écran de gauche plus bas que le principal : le bureau n'est pas un rectangle.
    static readonly PixelRect Left = new(-2560, 200, 2560, 1000), Main = new(0, 0, 3440, 1440);
    static SelectionCursor At(int x, int y) => new([Left, Main], (x, y));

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
        Assert.False(c.Confirm()); // un seul pixel : rien à valider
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
    public void Drag_validates_and_click_does_not()
    {
        var c = At(0, 0);
        c.Press((100, 100));
        Assert.False(c.Release((100, 100), adjust: false));
        Assert.True(c.Selection.IsEmpty);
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
}
