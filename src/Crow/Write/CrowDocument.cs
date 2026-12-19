using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using Crow.Capture;

namespace Crow.Write;

/// <summary>Image d'origine, jamais modifiée ni contenue ici. L'empreinte la retrouve dans le projet.</summary>
/// <param name="Width">Une fois l'image tournée, comme toutes les coordonnées du document.</param>
/// <param name="Turns">Quarts de tour vers la droite, de 0 à 3, après le retournement.</param>
/// <param name="Mirrored">Gauche et droite échangées.</param>
public sealed record ImageRef(string Sha256, int Width, int Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Turns = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Mirrored = false);

/// <summary>Capture et ses annotations. Immuable : chaque modification donne un nouveau document, qui partage le reste avec l'ancien.</summary>
/// <param name="Crop">Cadre visible, en pixels de l'image d'origine.</param>
/// <param name="Items">De la plus basse à la plus haute. Les étapes sont numérotées dans cet ordre.</param>
public sealed record CrowDocument(ImageRef Source, PixelRect Crop, ImmutableList<Annotation> Items)
{
    public const int CurrentVersion = 6;
    /// <summary>La plus ancienne qui sache lire ce document : 2 pour un <see cref="Pointer"/>, 3 pour des tirets, 4 pour une ombre, une forme récente, une bulle ou un texte mis en forme, 5 pour un <see cref="Patch"/>, 6 pour une image ajoutée ou tournée, une annotation tournée ou un groupe. Un CROW plus ancien dit alors « trop récent » et non « abîmé ».</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] // en lecture seule, elle ne serait pas écrite
    public int FormatVersion => Items.Select(VersionOf).Append(Source is { Turns: 0, Mirrored: false } ? 1 : 6).Max();
    static int VersionOf(Annotation a) => a is Picture or { Angle: not 0 } or { Group: not null } ? 6 : a is Patch ? 5 : a is { Style.Shadow: true } or Arrow { Both: true } or Shape { Kind: > ShapeKind.Ellipse } or TextNote { Bold: true } or TextNote { Italic: true } or TextNote { Align: not TextAlign.Left } or TextNote { Balloon: not null } ? 4
        : a.Style.Dash != Dash.Solid ? 3 : a is Pointer ? 2 : 1;
    /// <summary>Date de la capture.</summary>
    public DateTime Captured { get; init; }

    /// <summary>Document pour cette image, sans annotation autre que le pointeur.</summary>
    public static CrowDocument Of(BitmapSource image, DateTime captured, Pointer? pointer = null) =>
        new(new("", image.PixelWidth, image.PixelHeight), new(0, 0, image.PixelWidth, image.PixelHeight), pointer is null ? [] : [pointer]) { Captured = captured };

    /// <summary>Cadre de l'image entière.</summary>
    [JsonIgnore] public PixelRect Whole => new(0, 0, Source.Width, Source.Height);

    /// <summary>Rang parmi les étapes, à partir de 1 : supprimer une étape renumérote les suivantes.</summary>
    public int NumberOf(Step step) => Items.OfType<Step>().TakeWhile(s => s.Id != step.Id).Count() + 1;
}
