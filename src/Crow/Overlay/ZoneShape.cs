using Crow.Resources;

namespace Crow.Overlay;

/// <summary>Contrainte de la zone à tracer (CAP-15).</summary>
/// <param name="Fixed">Taille exacte en pixels ; sinon, seulement le rapport entre largeur et hauteur.</param>
public sealed record ZoneShape(int Width, int Height, bool Fixed)
{
    public static readonly ZoneShape[] Choices = [new(1, 1, false), new(4, 3, false), new(3, 2, false), new(16, 9, false), new(9, 16, false), new(800, 600, true), new(1280, 720, true), new(1920, 1080, true), new(1080, 1080, true)];

    public bool IsValid => Width is > 0 and <= 32000 && Height is > 0 and <= 32000;

    /// <summary>« 16:9 » ou « 1280 × 720 ».</summary>
    public string Display() => Fixed ? string.Format(Strings.SelectorSize, Width, Height) : $"{Width}:{Height}";
}
