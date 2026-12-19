using System.Globalization;
using System.Windows.Media;

namespace Crow.Write;

/// <summary>Couleur libre : son code, et sa place dans le nuancier.</summary>
static class ColorCode
{
    public static string Of(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Six chiffres hexadécimaux, avec ou sans « # » ; null tant que le code est incomplet.</summary>
    public static Color? Parse(string text)
    {
        string hex = text.Trim().TrimStart('#');
        return hex.Length == 6 && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, null, out uint c) ? Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c) : null;
    }

    /// <summary>Couleur du nuancier, comme les dégradés affichés : la teinte change de gauche à droite, du blanc en haut au noir en bas.</summary>
    /// <param name="x">De 0 à 1 ; au-delà, le bord.</param>
    public static Color At(double x, double y)
    {
        (x, y) = (Math.Clamp(x, 0, 1) * 6, Math.Clamp(y, 0, 1));
        return Color.FromRgb(Level(Math.Abs(x - 3) - 1), Level(2 - Math.Abs(x - 2)), Level(2 - Math.Abs(x - 4)));

        byte Level(double v)
        {
            v = Math.Clamp(v, 0, 1);
            return (byte)Math.Round(255 * (y < 0.5 ? 1 - (1 - v) * 2 * y : v * 2 * (1 - y)));
        }
    }
}
