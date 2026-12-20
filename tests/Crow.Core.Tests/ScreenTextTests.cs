using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Write;
using Xunit;

namespace Crow.Tests;

/// <summary>Lecture du texte par Tesseract, hors Windows (CAP-19).</summary>
public sealed class ScreenTextTests
{
    [Theory]
    [InlineData("List of available languages in \"/usr/share/tesseract-ocr/5/tessdata/\" (3):\neng\nfra\nosd\n", "fra", "fra+eng")]
    [InlineData("List of available languages (2):\neng\nosd\n", "deu", "eng")]
    [InlineData("List of available languages (2):\nosd\nspa\n", "fra", "spa")]
    [InlineData("List of available languages (1):\nosd\n", "fra", null)]
    public void Languages_are_those_installed(string listed, string mine, string? expected) => Assert.Equal(expected, ScreenText.Pick(listed, mine));

    [Fact]
    public void Words_come_line_by_line_without_icons()
    {
        const string Table = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n"
            + "5\t1\t1\t1\t1\t1\t10\t20\t60\t14\t96.5\tBonjour\n"
            + "5\t1\t1\t1\t1\t2\t80\t20\t40\t14\t91\tCROW\n"
            + "5\t1\t1\t1\t1\t3\t130\t20\t14\t14\t8\t@\n" // une icône
            + "4\t1\t1\t1\t2\t0\t10\t40\t90\t14\t-1\t\n"
            + "5\t1\t1\t1\t2\t1\t10\t40\t90\t14\t88\tsuite\n";
        var lines = ScreenText.Words(Table);
        Assert.Equal([["Bonjour", "CROW"], ["suite"]], lines.Select(l => l.Select(w => w.Text).ToArray()));
        Assert.Equal(new Rect(80, 20, 40, 14), lines[0][1].Place);
    }

    /// <summary>Avec le Tesseract de ce poste ; sans lui, rien à vérifier.</summary>
    [Fact]
    public async Task Text_is_read_in_order_with_its_place()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || ScreenText.Engine() is null, "Tesseract n'est pas installé.");
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new(0, 0, 700, 200));
            dc.DrawText(new("Courriel : jean.dupont@exemple.fr", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new(new FontFamily("Inter"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 14, Brushes.Black, 1), new(20, 30));
            dc.DrawText(new("Serveur 192.168.1.20", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new(new FontFamily("Inter"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 14, Brushes.Black, 1), new(20, 120));
        }
        var page = new RenderTargetBitmap(700, 200, 96, 96, PixelFormats.Pbgra32);
        page.Render(v);
        var lines = (await ScreenText.Lines(page))!;
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines[0], w => w.Text == "jean.dupont@exemple.fr");
        Assert.InRange(lines[1][0].Place.Y, 115, 135); // à la taille de l'image, et non de ce qui a été lu
        Assert.Contains(SensitiveText.Find(lines), f => f.Kind == SensitiveKind.Email);
    }
}
