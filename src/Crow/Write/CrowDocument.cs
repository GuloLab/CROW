using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;

namespace Crow.Write;

/// <summary>Image d'origine, jamais modifiée ni contenue ici. L'empreinte la retrouve dans le projet.</summary>
/// <param name="Width">Une fois l'image tournée, comme toutes les coordonnées du document.</param>
/// <param name="Turns">Quarts de tour vers la droite, de 0 à 3, après le retournement.</param>
/// <param name="Mirrored">Gauche et droite échangées.</param>
public sealed record ImageRef(string Sha256, int Width, int Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Turns = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Mirrored = false)
{
    /// <summary>Bandes retirées, dans l'ordre, une fois l'image tournée. Elles restent dans le fichier d'origine.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public ImmutableList<Cut>? Cuts { get; init; }
    /// <summary>Taille avant le retrait des bandes.</summary>
    [JsonIgnore] public (int Width, int Height) Uncut => (Width + (Cuts?.Where(c => !c.Rows).Sum(c => c.Size) ?? 0), Height + (Cuts?.Where(c => c.Rows).Sum(c => c.Size) ?? 0));
}

/// <summary>Bande retirée de l'image, d'un bord à l'autre.</summary>
/// <param name="Rows">Des lignes ; sinon des colonnes.</param>
/// <param name="At">Première retirée, au moment du retrait.</param>
public sealed record Cut(bool Rows, int At, int Size);

/// <summary>Ce qui est ajouté à l'image en sortant de CROW.</summary>
/// <param name="Border">Épaisseur du cadre, en pixels de l'image ; 0 : aucun.</param>
/// <param name="Scale">Taille de sortie, cadre et ombre compris ; 1 : un pixel pour un pixel.</param>
public sealed record Finish(int Border, Color Color, bool Shadow, double Scale)
{
    public static readonly Finish None = new(0, Color.FromRgb(0x15, 0x18, 0x1E), false, 1);
    public const int MaxBorder = 200;
    public const double MinScale = 0.05, MaxScale = 4;
    const int ShadowReach = 24;
    /// <summary>Place prise autour du cadre visible, de chaque côté, en pixels de l'image.</summary>
    [JsonIgnore] public int Margin => Border + (Shadow ? ShadowReach : 0);
}

/// <summary>Étape d'un guide (CAP-20). Un guide n'a pas de fichier : ce sont les captures qui portent le même identifiant.</summary>
/// <param name="Title">Celui du guide.</param>
/// <param name="Text">Ce qu'il faut faire à cette étape.</param>
public sealed record GuideStep(Guid Id, string Title, int Number, string Text)
{
    public const int MaxTitle = 200, MaxText = 4000, MaxSteps = 200;
}

/// <summary>Capture et ses annotations. Immuable : chaque modification donne un nouveau document, qui partage le reste avec l'ancien.</summary>
/// <param name="Crop">Cadre visible, en pixels de l'image d'origine.</param>
/// <param name="Items">De la plus basse à la plus haute. Les étapes sont numérotées dans cet ordre.</param>
public sealed record CrowDocument(ImageRef Source, PixelRect Crop, ImmutableList<Annotation> Items)
{
    public const int CurrentVersion = 7;
    /// <summary>La plus ancienne qui sache lire ce document : 2 pour un <see cref="Pointer"/>, 3 pour des tirets, 4 pour une ombre, une forme récente, une bulle ou un texte mis en forme, 5 pour un <see cref="Patch"/>, 6 pour une image ajoutée ou tournée, une annotation tournée ou un groupe, 7 pour un trait relié, un tampon, une loupe, un projecteur, une annotation masquée ou verrouillée, une bande retirée, un cadre autour de l'image ou des étiquettes. Un CROW plus ancien dit alors « trop récent » et non « abîmé ».</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] // en lecture seule, elle ne serait pas écrite
    public int FormatVersion => Items.Select(VersionOf).Append(Source.Cuts is not null || Finish is not null || Tags is not null || Guide is not null ? 7 : Source is { Turns: 0, Mirrored: false } ? 1 : 6).Max();
    static int VersionOf(Annotation a) => a is Span { Start: not null } or Span { End: not null } or Stamp or Lens or Effect { Kind: EffectKind.Spotlight } or { Hidden: true } or { Locked: true } ? 7 : a is Picture or { Angle: not 0 } or { Group: not null } ? 6 : a is Patch ? 5 : a is { Style.Shadow: true } or Arrow { Both: true } or Shape { Kind: > ShapeKind.Ellipse } or TextNote { Bold: true } or TextNote { Italic: true } or TextNote { Align: not TextAlign.Left } or TextNote { Balloon: not null } ? 4
        : a.Style.Dash != Dash.Solid ? 3 : a is Pointer ? 2 : 1;
    /// <summary>Date de la capture.</summary>
    public DateTime Captured { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public Finish? Finish { get; init; }
    internal const int MaxTags = 30, MaxTag = 40;
    /// <summary>Étiquettes données par l'utilisateur. Jamais une liste vide.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public ImmutableList<string>? Tags { get; init; }

    /// <summary>Avec ces étiquettes, nettoyées et sans double.</summary>
    public CrowDocument Tagged(IEnumerable<string> tags)
    {
        var list = tags.Select(t => t.Trim()).Where(t => t.Length > 0).Select(t => t.Length > MaxTag ? t[..MaxTag] : t).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(MaxTags).ToImmutableList();
        return list.SequenceEqual(Tags ?? []) ? this : this with { Tags = list.Count == 0 ? null : list };
    }

    /// <summary>Place de cette capture dans un guide, si elle en est une étape.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public GuideStep? Guide { get; init; }

    /// <summary>Document pour cette image, sans annotation autre que le pointeur.</summary>
    public static CrowDocument Of(BitmapSource image, DateTime captured, Pointer? pointer = null) =>
        new(new("", image.PixelWidth, image.PixelHeight), new(0, 0, image.PixelWidth, image.PixelHeight), pointer is null ? [] : [pointer]) { Captured = captured };

    /// <summary>Le même, dont l'image de sortie tient dans ce que CROW sait relire : un cadre agrandi garderait sinon l'échelle choisie pour un petit.</summary>
    internal CrowDocument Bounded()
    {
        const int most = Library.CrowFile.MaxPixels;
        if (Finish is not { } f || DocumentRenderer.SizeOf(this) is var (w, h) && (long)w * h <= most) return this;
        double pixels = (Crop.Width + 2.0 * f.Margin) * (Crop.Height + 2.0 * f.Margin);
        return this with { Finish = f with { Scale = pixels > most ? 0.999 * Math.Sqrt(most / pixels) : Math.Max(1, Math.Sqrt(most / 2 / pixels)) } }; // 0,999 : les côtés sont arrondis
    }

    /// <summary>Cadre de l'image entière.</summary>
    [JsonIgnore] public PixelRect Whole => new(0, 0, Source.Width, Source.Height);

    /// <summary>Rang parmi les étapes, à partir de 1 : supprimer une étape renumérote les suivantes.</summary>
    public int NumberOf(Step step) => Items.OfType<Step>().TakeWhile(s => s.Id != step.Id).Count() + 1;
}
