using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

/// <summary>NFR-06 : 4,5:1 pour le texte, 3:1 pour les icônes. NFR-10 : aucun texte d'interface hors des ressources.</summary>
public class ContrastTests
{
    public static IEnumerable<TheoryDataRow<AppTheme>> Themes => Enum.GetValues<AppTheme>().Where(t => t != AppTheme.Auto).Select(t => new TheoryDataRow<AppTheme>(t));

    [Theory, MemberData(nameof(Themes))]
    public void Theme_is_readable(AppTheme theme)
    {
        var p = Palette.Of(theme)!;
        var d = p.Overrides();
        Color Of(string key) => ((SolidColorBrush)d[key]).Color;
        foreach (var back in new[] { p.Background, p.Surface })
        {
            foreach (string text in new[] { "TextFillColorPrimaryBrush", "WindowForeground", "ContextMenuForeground", "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed", "ComboBoxForeground", "TabViewForeground" })
                Assert.True(Contrast(Of(text), back) >= 4.5, $"{text} : {Contrast(Of(text), back):0.0}");
            Assert.True(Contrast(Of(Palette.MarkKey), back) >= 3, $"Capture ouverte dans l'historique : {Contrast(Of(Palette.MarkKey), back):0.0}");
            // Bouton principal et outil choisi, translucides au survol et à l'appui.
            foreach (var (fill, text) in new[] { ("AccentFillColorDefaultBrush", "TextOnAccentFillColorPrimaryBrush"), ("AccentButtonBackground", "AccentButtonForeground"), ("CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckGlyphForeground"), ("AccentButtonBackgroundPointerOver", "AccentButtonForegroundPointerOver"), ("AccentButtonBackgroundPressed", "AccentButtonForegroundPressed") })
                Assert.True(Contrast(Of(text), Over(Of(fill), back)) >= 4.5, $"{text} sur {fill} : {Contrast(Of(text), Over(Of(fill), back)):0.0}");
        }
    }

    /// <summary>Le sélecteur garde ses propres couleurs : il est posé sur l'image figée.</summary>
    [Fact]
    public void Selector_toolbar_is_readable()
    {
        string xaml = File.ReadAllText(Path.Combine(Sources(), "Overlay", "SelectionToolbar.xaml")) + File.ReadAllText(Path.Combine(Sources(), "App.xaml")); // les styles des barres sont communs
        Color[] Colors(string property) => [.. Regex.Matches(xaml, $"""(?:{property}="|Property="{property}" Value=")(#[0-9A-F]+)""").Select(m => (Color)ColorConverter.ConvertFromString(m.Groups[1].Value)).Distinct()];
        var (texts, backs) = (Colors("Foreground"), Colors("Background"));
        var (ink, amber) = (Crow.Overlay.Mark.InkColor, Crow.Overlay.Mark.AmberColor);
        Assert.Equal((1, 2), (texts.Length, backs.Length));
        Assert.Contains("x:Key=\"Chosen\" Color=\"#FFB000\"", xaml); // choix actif : encre sur ambre, ou blanc sur rouge en vidéo
        Assert.Contains("x:Key=\"OnChosen\" Color=\"#15181E\"", xaml);
        Assert.True(Contrast(ink, amber) >= 4.5);
        Assert.True(Contrast(System.Windows.Media.Colors.White, ((SolidColorBrush)Crow.Overlay.Mark.Red).Color) >= 4.5);
        foreach (var text in texts) foreach (var back in backs)
            Assert.True(Contrast(text, back) >= 4.5, $"{text} sur {back}");
    }

    /// <summary>Cœur clair, bord d'encre : quel que soit le fond, l'un des deux s'en détache.</summary>
    [Fact]
    public void Selector_marks_show_on_any_background()
    {
        for (int v = 0; v < 256; v++)
        {
            var back = Color.FromRgb((byte)v, (byte)v, (byte)v);
            foreach (var core in new[] { Crow.Overlay.Mark.PlumeColor, Crow.Overlay.Mark.AmberColor })
                Assert.True(Math.Max(Contrast(core, back), Contrast(Crow.Overlay.Mark.InkColor, back)) >= 3, $"{core} sur {back}");
        }
    }

    static readonly Regex XamlText = new(@"\b(?:Text|Content|Header|Title|ToolTip|AutomationProperties\.\w+)=""(?!\{)(?!Ctrl\+)(?!Assertive|Polite|Level)[^""]*\p{L}");
    static readonly Regex CodeText = new(@"(?:\b(?:Text|Content|Header|Title|ToolTip)\s*=|MessageBox\.Show\([^""]*|Notify\(|\bSay\([^""]*|SetName\([^""]*|SetHelpText\([^""]*)\s*\$?""[^""{]*\p{L}");

    [Fact]
    public void Interface_texts_are_in_resources()
    {
        Assert.Matches(XamlText, "<Button Content=\"Copier\" />");
        Assert.Matches(CodeText, "Say(document, \"Image copiée.\");");
        var found = Directory.EnumerateFiles(Sources(), "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && Path.GetExtension(f) is ".xaml" or ".cs")
            .SelectMany(f => File.ReadLines(f).Where(l => (Path.GetExtension(f) == ".cs" ? CodeText : XamlText).IsMatch(l)).Select(l => $"{Path.GetFileName(f)} : {l.Trim()}")).ToList();
        Assert.Empty(found);
    }

    static string Sources([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Crow"));

    static Color Over(Color c, Color back)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round((a * c.A + b * (255 - c.A)) / 255.0);
        return Color.FromRgb(Mix(c.R, back.R), Mix(c.G, back.G), Mix(c.B, back.B));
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
