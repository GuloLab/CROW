using Crow.Capture;
using Crow.Overlay;
using Xunit;

namespace Crow.Tests;

public class SelectionTests
{
    [Theory]
    [InlineData(-200, 300, 199, 499, -200, 300, 400, 200)] // à cheval sur l'écran de gauche
    [InlineData(199, 499, -200, 300, -200, 300, 400, 200)] // tracée dans l'autre sens
    [InlineData(5, 5, 5, 5, 5, 5, 1, 1)]
    public void Both_corner_pixels_are_included(int ax, int ay, int bx, int by, int x, int y, int w, int h) =>
        Assert.Equal(new PixelRect(x, y, w, h), SelectionSession.Between((ax, ay), (bx, by)));
}
