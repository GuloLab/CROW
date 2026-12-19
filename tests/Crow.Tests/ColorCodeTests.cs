using System.Windows.Media;
using Crow.Write;
using Xunit;

namespace Crow.Tests;

public class ColorCodeTests
{
    [Theory]
    [InlineData("#1E73E8", "#1E73E8")]
    [InlineData(" 1e73e8 ", "#1E73E8")]
    [InlineData("#1E73E", null)] // en cours de frappe
    [InlineData("#1E73E8FF", null)]
    [InlineData("#+1E73E", null)]
    [InlineData("rouge!", null)]
    [InlineData("", null)]
    public void Code_is_read_or_refused(string text, string? expected) => Assert.Equal(expected, ColorCode.Parse(text) is { } c ? ColorCode.Of(c) : null);

    [Theory]
    [InlineData(0, 0.5, "#FF0000")]
    [InlineData(1 / 3.0, 0.5, "#00FF00")]
    [InlineData(2 / 3.0, 0.5, "#0000FF")]
    [InlineData(0.5, 0.25, "#80FFFF")]
    [InlineData(0.5, 0.75, "#008080")]
    [InlineData(0.3, -5, "#FFFFFF")] // la souris est sortie du nuancier
    [InlineData(9, 9, "#000000")]
    public void Spectrum_gives_the_shown_color(double x, double y, string expected) => Assert.Equal(expected, ColorCode.Of(ColorCode.At(x, y)));
}
