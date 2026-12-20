using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class RedactionTests
{
    const int W = 120, H = 80;
    static readonly Style Glass = new(Color.FromArgb(0x10, 0x12, 0x34, 0x56), 6); // presque transparent
    const uint Mask = 0xFF123456;

    static uint[] Noise(int seed)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, W * H).Select(_ => 0xFF000000 | (uint)random.Next(0x1000000))];
    }

    static BitmapSource Image(uint[] pixels) => BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, pixels, W * 4);

    static uint[] Flat(uint[] source, params Annotation[] items) => Flat(source, new(0, 0, W, H), items);
    static uint[] Flat(uint[] source, Crow.Capture.PixelRect crop, params Annotation[] items)
    {
        var image = DocumentRenderer.Flatten(new(new("", W, H), crop, [.. items]), Image(source));
        var p = new uint[crop.Width * crop.Height];
        image.CopyPixels(p, crop.Width * 4, 0);
        return p;
    }

    [Theory]
    [InlineData(20, 10, 70, 50)]
    [InlineData(20.5, 10.5, 70.5, 50.5)]
    [InlineData(20.01, 10.99, 69.01, 49.99)]
    [InlineData(70.3, 50.7, 20.2, 10.1)] // tracé à l'envers
    [InlineData(40.2, 30.2, 40.4, 30.4)] // moins d'un pixel : il est couvert en entier
    [InlineData(-30.5, -1e300, 1e300, 12.5)] // sort de l'image
    public void Every_masked_pixel_has_the_mask_color(double x0, double y0, double x1, double y1)
    {
        var source = Noise(1);
        var crop = new Crow.Capture.PixelRect(3, 5, W - 10, H - 9);
        var mask = new Redaction(new(x0, y0), new(x1, y1)) { Style = Glass };
        var arrow = new Arrow(new(0, 40), new(W, 20)) { Style = new(Colors.Red, 8) };
        foreach (var (what, flat) in new[] { ("masque seul", Flat(source, crop, mask)), ("flèche ajoutée après", Flat(source, crop, mask, arrow)) })
            for (int i = 0; i < flat.Length; i++)
            {
                int x = i % crop.Width + crop.X, y = i / crop.Width + crop.Y;
                bool inside = x + 1 > Math.Min(x0, x1) && x < Math.Max(x0, x1) && y + 1 > Math.Min(y0, y1) && y < Math.Max(y0, y1);
                if (inside) Assert.True(flat[i] == Mask, $"{what}, pixel {x},{y} : {flat[i]:X8}");
                else if (what == "masque seul") Assert.True(flat[i] == source[y * W + x], $"pixel {x},{y} hors du masque modifié");
            }
    }

    /// <summary>Deux images qui ne diffèrent que sous le masque donnent le même résultat : rien n'en ressort.</summary>
    [Theory]
    [InlineData(EffectKind.Blur)]
    [InlineData(EffectKind.Pixelate)]
    public void Nothing_under_a_mask_leaks_through_an_effect(EffectKind kind)
    {
        var mask = new Redaction(new(30.5, 20.5), new(60, 40)) { Style = Glass };
        var effect = new Effect(kind, new(10, 10), new(100, 70), 16) { Style = Glass };
        uint[] one = Noise(1), two = [.. one], other = Noise(2);
        for (int y = 20; y < 40; y++) for (int x = 30; x < 60; x++) two[y * W + x] = other[y * W + x];
        Assert.NotEqual(Flat(one, effect), Flat(two, effect));
        Assert.Equal(Flat(one, effect, mask), Flat(two, effect, mask));
        Assert.Equal(Flat(one, mask, effect), Flat(two, mask, effect)); // même effet, masque ajouté ensuite : le cache ne garde pas l'ancien
    }

    [Fact]
    public void Effects_stay_in_their_box_and_under_annotations()
    {
        var source = Noise(3);
        foreach (var kind in new[] { EffectKind.Blur, EffectKind.Pixelate })
        {
            var flat = Flat(source, new Effect(kind, new(-20, 20), new(50, 60.5), 8) { Style = Glass });
            for (int i = 0; i < flat.Length; i++) if (!(i % W < 50 && i / W is >= 20 and < 61)) Assert.Equal(source[i], flat[i]);
            Assert.True(Enumerable.Range(0, W * H).Where(i => i % W < 50 && i / W is >= 20 and < 61).Count(i => source[i] == flat[i]) < 5);
            var plain = Enumerable.Repeat(0xFF336699, W * H).ToArray();
            Assert.Equal(plain, Flat(plain, new Effect(kind, new(5, 5), new(90, 70), 1e9) { Style = Glass })); // un aplat reste un aplat
            var shape = new Shape(ShapeKind.Rectangle, new(10, 25), new(40, 50)) { Style = new(Colors.Red, 2, Colors.Red) };
            Assert.Equal(0xFFFF0000, Flat(source, shape, new Effect(kind, new(0, 20), new(50, 60), 8) { Style = Glass })[40 * W + 25]);
        }
    }

    [Fact]
    public void Pixelation_gives_the_mean_of_each_tile()
    {
        var source = Noise(4);
        var flat = Flat(source, new Effect(EffectKind.Pixelate, new(10, 10), new(35, 30), 10) { Style = Glass });
        foreach (var (left, right) in new[] { (10, 20), (20, 30), (30, 35) }) // le dernier est coupé
        {
            var tile = (from y in Enumerable.Range(10, 10) from x in Enumerable.Range(left, right - left) select y * W + x).ToList();
            uint mean = 0xFF000000;
            for (int c = 0; c < 24; c += 8) mean |= (uint)Math.Round(tile.Average(i => source[i] >> c & 255), MidpointRounding.AwayFromZero) << c;
            Assert.All(tile, i => Assert.Equal(mean, flat[i]));
        }
    }

    [Fact]
    public void Clicking_picks_what_is_visibly_on_top()
    {
        var mask = new Redaction(new(0, 0), new(50, 50)) { Style = Glass };
        var shape = new Shape(ShapeKind.Rectangle, new(0, 0), new(80, 80)) { Style = new(Colors.Red, 2, Colors.Red) };
        var effect = new Effect(EffectKind.Blur, new(0, 0), new(100, 79), 8) { Style = Glass };
        var document = new CrowDocument(new("", W, H), new(0, 0, W, H), [mask, shape, effect]);
        Assert.Equal([mask, shape, effect], new[] { 25, 65, 95 }.Select(x => document.Hit(new(x, 25), 2)));
    }

    [Fact]
    public void Mask_and_effect_keep_their_own_settings()
    {
        Style red = new(Colors.Red, 4), ink = new(Colors.Black, 4);
        var s = new EditorSession(new(new("", W, H), new(0, 0, W, H), []), red, mask: ink, effect: new(EffectKind.Pixelate, 8)) { Tool = Tool.Arrow };
        void Draw(double x) { s.Press(new(x, 5), 2); s.MoveTo(new(x + 20, 30), false); s.Release(); }
        Draw(5);
        s.Tool = Tool.Redact; Draw(30);
        s.Press(new(5, 5), 2); s.Release(); // choisit la flèche sans changer d'outil
        Draw(60); // le masque suivant garde quand même sa couleur
        Assert.Equal([red, ink, ink], s.Document.Items.Select(i => i.Style));
        s.Tool = Tool.Effect; Draw(90);
        s.SetEffect(new(EffectKind.Blur, 16));
        Assert.Equal((EffectKind.Blur, 16.0), s.Document.Items[3] is Effect e ? (e.Kind, e.Strength) : default);
        s.Undo();
        Assert.Equal(new(EffectKind.Pixelate, 8), s.EffectLook);
        s.Tool = Tool.Rectangle;
        Assert.Equal(red, s.Style);
    }
}
