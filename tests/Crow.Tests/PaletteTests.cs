using System.Windows.Media;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

public class PaletteTests
{
    public static IEnumerable<TheoryDataRow<AppTheme>> Themes => Enum.GetValues<AppTheme>().Where(t => t != AppTheme.Auto).Select(t => new TheoryDataRow<AppTheme>(t));

    /// <summary>NFR-06 : 4,5:1 pour le texte.</summary>
    [Theory, MemberData(nameof(Themes))]
    public void Text_is_readable(AppTheme theme)
    {
        var p = Palette.Of(theme)!;
        Assert.True(Contrast(p.Text, p.Background) >= 4.5);
        Assert.True(Contrast(p.Text, p.Surface) >= 4.5);
        Assert.True(Contrast(p.OnAccent, p.Accent) >= 4.5);
    }

    static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static double Luminance(Color c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }
}
