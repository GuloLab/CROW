using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Xunit;

namespace Crow.Tests;

public class CaptureDiagnosticsTests
{
    const uint Black = 0xFF000000, AlmostBlack = 0xFF010101, White = 0xFFFFFFFF, Nothing = 0;

    static BitmapSource Image(Func<int, int, uint> color)
    {
        var pixels = new uint[200 * 200];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = color(i % 200, i / 200);
        return BitmapSource.Create(200, 200, 96, 96, PixelFormats.Bgra32, null, pixels, 800);
    }

    static CaptureIssue Check(Func<int, int, uint> color) => CaptureDiagnostics.Check(Image(color), new(0, 0, 200, 200), []);

    [Fact]
    public void Black_center_warns_even_inside_a_bright_window() =>
        Assert.Equal(CaptureIssue.BlackCenter, Check((x, y) => x is >= 50 and < 150 && y is >= 50 and < 150 ? Black : White));

    [Fact]
    public void Dark_image_does_not_warn() => Assert.Equal(CaptureIssue.None, Check((_, _) => AlmostBlack));

    [Theory]
    [InlineData(2, CaptureIssue.BlackCenter)] // 98 % du centre, 100 lignes de haut
    [InlineData(3, CaptureIssue.None)]
    public void Threshold(int brightRows, CaptureIssue expected) => Assert.Equal(expected, Check((_, y) => y >= 50 && y < 50 + brightRows ? White : Black));

    [Fact]
    public void Voids_between_screens_are_not_black()
    {
        Assert.Equal(CaptureIssue.None, Check((_, _) => Nothing));
        Assert.Equal(CaptureIssue.None, Check((x, _) => x < 100 ? Nothing : White));
    }

    [Theory]
    [InlineData(0, 0, 100, 100, CaptureIssue.None)] // sous une autre fenêtre
    [InlineData(0, 0, 150, 100, CaptureIssue.ProtectedWindow)] // en dépasse
    [InlineData(300, 0, 50, 50, CaptureIssue.None)] // hors de la zone
    public void Protected_window_warns_when_it_shows(int x, int y, int width, int height, CaptureIssue expected) =>
        Assert.Equal(expected, CaptureDiagnostics.Check(Image((_, _) => White), new(0, 0, 200, 200), [new(1, new(0, 0, 100, 100)), new(2, new(x, y, width, height), Protected: true)]));
}
