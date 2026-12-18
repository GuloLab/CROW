using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Crow.Capture;

namespace Crow.Write;

/// <summary>Image d'origine, jamais modifiée ni contenue ici. L'empreinte la retrouve dans le projet.</summary>
public sealed record ImageRef(string Sha256, int Width, int Height);

/// <summary>Capture et ses annotations. Immuable : chaque modification donne un nouveau document, qui partage le reste avec l'ancien.</summary>
/// <param name="Crop">Cadre visible, en pixels de l'image d'origine.</param>
/// <param name="Items">De la plus basse à la plus haute. Les étapes sont numérotées dans cet ordre.</param>
public sealed record CrowDocument(ImageRef Source, PixelRect Crop, ImmutableList<Annotation> Items)
{
    public const int CurrentVersion = 1;
    public int FormatVersion { get; init; } = CurrentVersion;

    /// <summary>Cadre de l'image entière.</summary>
    [JsonIgnore] public PixelRect Whole => new(0, 0, Source.Width, Source.Height);

    /// <summary>Rang parmi les étapes, à partir de 1 : supprimer une étape renumérote les suivantes.</summary>
    public int NumberOf(Step step) => Items.OfType<Step>().TakeWhile(s => s.Id != step.Id).Count() + 1;
}
