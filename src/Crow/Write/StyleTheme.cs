using System.Windows.Media;
using Crow.Resources;

namespace Crow.Write;

/// <summary>Couleurs, trait et police appliqués d'un coup à un schéma (WRT-22).</summary>
/// <param name="Line">Contours, flèches et dessins.</param>
/// <param name="Fill">Intérieur des formes qui en ont un.</param>
/// <param name="Ink">Textes et bulles.</param>
/// <param name="Accent">Étapes et surligneur.</param>
public sealed record StyleTheme(string Name, Color Line, Color Fill, Color Ink, Color Accent, double Thickness, bool Shadow, string Font)
{
    /// <summary>Nombre de thèmes gardés par l'utilisateur.</summary>
    public const int Max = 10;

    static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    public static readonly IReadOnlyList<StyleTheme> BuiltIn =
    [
        new(Strings.ThemeCrow, C(0x15181E), Colors.White, C(0x15181E), C(0xFFB000), 4, false, DocumentRenderer.DefaultFont),
        new(Strings.ThemeRed, C(0xE53935), C(0xFDECEC), C(0xB3261E), C(0xE53935), 4, false, DocumentRenderer.DefaultFont),
        new(Strings.ThemeBlue, C(0x1E73E8), C(0xE8F1FD), C(0x0B4DA8), C(0x1E73E8), 4, false, DocumentRenderer.DefaultFont),
        new(Strings.ThemeGreen, C(0x2E9E44), C(0xE7F6EA), C(0x1B6B2D), C(0x2E9E44), 4, false, DocumentRenderer.DefaultFont),
        new(Strings.ThemeNight, C(0xF6F7F9), C(0x2A303B), C(0xF6F7F9), C(0xFFB000), 4, true, DocumentRenderer.DefaultFont),
    ];

    public Style OnShapes(Style s) => s with { Color = Line, Thickness = Thickness, Shadow = Shadow, Fill = s.Fill is null ? null : Fill };
    public Style OnBubbles(Style s) => s with { Color = Ink, Fill = Fill, Shadow = Shadow };

    /// <summary>L'annotation aux couleurs du thème. Ce qui porte un sens propre garde le sien : masque, effet, tampon, image.</summary>
    public Annotation On(Annotation a)
    {
        var s = a.Style;
        Color Faded(Color c, Color old) => Color.FromArgb(old.A, c.R, c.G, c.B); // chacun garde son opacité
        Color? Back() => s.Fill is { } f ? Faded(Fill, f) : null;
        return a switch
        {
            Shape or Arrow or Stroke { Highlighter: false } or Lens => a with { Style = s with { Color = Faded(Line, s.Color), Fill = Back(), Thickness = Thickness, Shadow = Shadow } },
            TextNote t => t with { Font = Font, Style = s with { Color = Faded(Ink, s.Color), Fill = Back(), Shadow = Shadow } },
            Step => a with { Style = s with { Color = Faded(Accent, s.Color), Shadow = Shadow } },
            Stroke => a with { Style = s with { Color = Faded(Accent, s.Color) } },
            _ => a,
        };
    }
}
