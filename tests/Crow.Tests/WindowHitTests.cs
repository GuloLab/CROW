using Crow.Capture;
using Xunit;

namespace Crow.Tests;

public class WindowHitTests
{
    // De la plus haute à la plus basse ; la première dépasse à gauche du bureau.
    static readonly WindowInfo[] Windows = [new(1, new(-50, 0, 200, 100)), new(2, new(100, 50, 400, 300)), new(3, new(0, 0, 1920, 1040))];

    [Theory]
    [InlineData(120, 60, 1)] // recouvrement : la plus haute
    [InlineData(150, 60, 2)] // premier pixel à droite de la première
    [InlineData(-50, 0, 1)]
    [InlineData(1919, 1039, 3)]
    [InlineData(1919, 1040, 0)] // aucune
    public void Topmost_window_under_the_point(int x, int y, int expected) =>
        Assert.Equal(expected, (int)(WindowSnapshot.At(Windows, (x, y))?.Handle ?? 0));
}
