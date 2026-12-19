using System.Windows;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Xunit;

namespace Crow.Tests;

public class CaptureTests
{
    [Fact]
    public void Rectangles_handle_negative_coordinates()
    {
        PixelRect left = new(-2560, 0, 2560, 1440), main = new(0, 0, 3440, 1440);
        Assert.True(left.Contains(-2560, 0));
        Assert.False(left.Contains(0, 0)); // premier pixel de l'écran suivant
        Assert.Equal(new(-2560, 0, 6000, 1440), left.Union(main));
        Assert.Equal(new(-10, 5, 10, 20), left.Intersect(new(-10, 5, 30, 20)));
        Assert.True(left.Intersect(main).IsEmpty);
        Assert.Equal(main, default(PixelRect).Union(main));
        Assert.Equal(new(-5, -7, 8, 9), PixelRect.FromEdges(-5, -7, 3, 2));
    }

    // Écran de gauche plus petit et décalé vers le bas : le coin supérieur gauche du bureau n'est sur aucun écran.
    static FrozenDesktop Desktop() => new([Screen(new(-2560, 100, 2560, 1440), 1.5), Screen(new(0, 0, 3440, 1440), 1)]);

    static FrozenScreen Screen(PixelRect bounds, double scale)
    {
        var screen = new FrozenScreen(new(0, "", bounds, scale, false, 1));
        for (int y = 0; y < bounds.Height; y++)
            for (int x = 0; x < bounds.Width; x++) screen.Row(y)[x] = Color(bounds.X + x, bounds.Y + y); // alpha à 0, comme BitBlt
        return screen;
    }

    static uint Color(int x, int y) => (uint)((x + 4096) << 11 ^ y) & 0xFFFFFF;

    static uint[] Pixels(BitmapSource image)
    {
        var px = new uint[image.PixelWidth * image.PixelHeight];
        image.CopyPixels(px, image.PixelWidth * 4, 0);
        return px;
    }

    [Theory]
    [InlineData(-2560, 100, 200, 100)] // coin de l'écran de gauche
    [InlineData(-100, 60, 200, 100)]   // à cheval, avec un vide au-dessus de l'écran de gauche
    [InlineData(3340, 1340, 100, 100)]
    [InlineData(-1, 1439, 2, 2)]
    public void Crop_is_exact_and_gaps_are_transparent(int x, int y, int w, int h)
    {
        using var desktop = Desktop();
        var image = desktop.Crop(new(x, y, w, h));
        Assert.True(image.IsFrozen);
        Assert.Equal((w, h), (image.PixelWidth, image.PixelHeight));
        var expected = new uint[w * h];
        for (int i = 0; i < expected.Length; i++)
        {
            var (px, py) = (x + i % w, y + i / w);
            expected[i] = desktop.Screens.Any(s => s.Display.Bounds.Contains(px, py)) ? Color(px, py) | 0xFF000000 : 0;
        }
        Assert.Equal(expected, Pixels(image));
    }

    [Fact]
    public void Crop_is_limited_to_the_desktop_and_survives_it()
    {
        var desktop = Desktop();
        Assert.Equal(new(-2560, 0, 6000, 1540), desktop.Bounds);
        var image = desktop.Crop(new(-2600, 0, 50, 200));
        Assert.Equal((10, 200), (image.PixelWidth, image.PixelHeight));
        Assert.Throws<ArgumentException>(() => desktop.Crop(new(3440, 0, 10, 10)));
        desktop.Dispose();
        desktop.Dispose();
        Assert.Equal(Color(-2560, 150) | 0xFF000000, Pixels(image)[1500]);
        Assert.Throws<ObjectDisposedException>(() => desktop.Screens[0].Pixels);
    }

    static (int R, int G, int B) Sdr(float white, float r, float g, float b)
    {
        var px = new uint[1];
        new HdrToSdr(white).Convert([(Half)r, (Half)g, (Half)b, Half.One], px);
        Assert.Equal(0xFFu, px[0] >> 24);
        return ((int)(px[0] >> 16 & 255), (int)(px[0] >> 8 & 255), (int)(px[0] & 255));
    }

    /// <summary>CAP-10 : un contenu SDR ressort à l'identique, quelle que soit la luminosité réglée.</summary>
    [Theory, InlineData(1f), InlineData(1.8f), InlineData(2.75f), InlineData(6f)]
    public void Sdr_content_is_unchanged_on_an_hdr_display(float white)
    {
        for (int v = 0; v < 256; v++)
        {
            float s = v / 255f, linear = white * (s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f));
            Assert.Equal((v, v, v), Sdr(white, linear, linear, linear));
        }
    }

    [Fact]
    public void Hdr_content_keeps_its_hue()
    {
        Assert.Equal((255, 188, 89), Sdr(5, 15, 7.5f, 1.5f)); // mesuré sur écran réel en P-03
        Assert.Equal((63, 137, 255), Sdr(1, 0.2f, 1, 4));
        Assert.Equal((255, 255, 255), Sdr(2, 8, 8, 8));
    }

    [Fact]
    public void Odd_hdr_values_do_not_break_the_conversion()
    {
        Assert.Equal((0, 255, 0), Sdr(1, -0.5f, 1, -0.1f)); // hors de l'espace sRGB
        Assert.Equal((255, 255, 255), Sdr(1, float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity));
        Assert.Equal((0, 255, 0), Sdr(1, float.NaN, 2, float.NegativeInfinity));
    }

    [Fact]
    public void Veil_is_half_ink_on_every_pixel()
    {
        uint[] from = [.. Enumerable.Range(0, 37).Select(i => (uint)(i * 0x070503 + i * 0x01000000))], to = new uint[37]; // plus long qu'un vecteur, et pas un multiple
        FrozenScreen.Veil(from, to);
        for (int i = 0; i < 37; i++)
            for (int s = 0; s < 24; s += 8) Assert.InRange((int)(to[i] >> s & 255) - ((from[i] >> s & 255) + (0x15181Eu >> s & 255)) / 2.0, -1, 0);
    }
}
