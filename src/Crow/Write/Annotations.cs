using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Crow.Write;

public enum Dash { Solid, Dashed, Dotted }

/// <param name="Color">Trait, texte, pastille ou masque. Son opacité ne concerne que lui.</param>
/// <param name="Fill">Intérieur d'une forme ou fond d'un texte, avec sa propre opacité ; null : aucun.</param>
/// <param name="Dash">Comme tout ce qui porte <c>WhenWritingDefault</c> dans ce fichier, absent du projet s'il ne sert pas : celui-ci reste lisible par une version plus ancienne.</param>
public sealed record Style(Color Color, double Thickness, Color? Fill = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Dash Dash = Dash.Solid, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Shadow = false);

/// <summary>Élément posé sur l'image. Coordonnées en pixels de l'image d'origine, quel que soit le cadre.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Arrow), "arrow")]
[JsonDerivedType(typeof(Shape), "shape")]
[JsonDerivedType(typeof(TextNote), "text")]
[JsonDerivedType(typeof(Step), "step")]
[JsonDerivedType(typeof(Stroke), "stroke")]
[JsonDerivedType(typeof(Redaction), "redaction")]
[JsonDerivedType(typeof(Effect), "effect")]
[JsonDerivedType(typeof(Pointer), "pointer")]
[JsonDerivedType(typeof(Patch), "patch")]
[JsonDerivedType(typeof(Picture), "picture")]
public abstract record Annotation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Style Style { get; init; }
    /// <summary>Degrés, dans le sens des aiguilles d'une montre, autour du centre. Toujours 0 si <see cref="AnnotationEditing.CanTurn"/> est faux ou pour un dessin, dont les points tournent.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Angle { get; init; }
    /// <summary>Commun aux annotations qui se choisissent et se déplacent ensemble.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public Guid? Group { get; init; }
}

/// <summary>Annotation définie par deux points : extrémités d'un trait, ou coins opposés d'un cadre, dans n'importe quel ordre.</summary>
public abstract record Span(Point From, Point To) : Annotation;

public enum ShapeKind { Line, Rectangle, Ellipse, RoundedRectangle, Triangle, Diamond, Hexagon, Star }
public enum EffectKind { Blur, Pixelate }

/// <param name="To">Pointe.</param>
/// <param name="Both">Une pointe à chaque bout.</param>
public sealed record Arrow(Point From, Point To, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Both = false) : Span(From, To);

public sealed record Shape(ShapeKind Kind, Point From, Point To) : Span(From, To);

public enum TextAlign { Left, Center, Right }

/// <summary>Bulle autour d'un texte. Elle suit sa taille.</summary>
/// <param name="Tail">Ce que la bulle désigne.</param>
public sealed record Balloon(Point Tail, bool Oval);

/// <param name="At">Coin haut gauche.</param>
/// <param name="Size">Hauteur de police, en pixels de l'image.</param>
/// <param name="Align">Des lignes entre elles.</param>
public sealed record TextNote(Point At, string Text, string Font, double Size,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Bold = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Italic = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] TextAlign Align = TextAlign.Left,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Balloon? Balloon = null) : Annotation;

/// <summary>Pastille numérotée. Son numéro vient de l'ordre du document, il n'est jamais stocké.</summary>
/// <param name="At">Centre.</param>
/// <param name="Size">Diamètre.</param>
public sealed record Step(Point At, double Size) : Annotation;

/// <param name="Highlighter">Surligneur : laisse voir l'image dessous.</param>
public sealed record Stroke(bool Highlighter, ImmutableArray<Point> Points) : Annotation;

/// <summary>Masque opaque, au-dessus de tout : cache réellement, contrairement à <see cref="Effect"/>.</summary>
public sealed record Redaction(Point From, Point To) : Span(From, To);

/// <summary>Pointeur de la souris relevé à la capture, posé par-dessus l'image : il se déplace et se supprime.</summary>
public sealed record Pointer(Point From, Point To, byte[] Png) : Span(From, To);

/// <summary>Zone de l'image recouverte d'une couleur, sous les annotations. L'image elle-même n'est pas modifiée.</summary>
/// <param name="Png">Noir et blanc : les pixels blancs sont recouverts.</param>
public sealed record Patch(Point From, Point To, byte[] Png) : Span(From, To);

/// <summary>Image ajoutée. Ses pixels sont un fichier à part dans le projet, désigné par son empreinte.</summary>
/// <param name="Mirrored">Gauche et droite échangées, avant la rotation.</param>
public sealed record Picture(Point From, Point To, string Sha256, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Mirrored = false) : Span(From, To)
{
    [JsonIgnore] public byte[] Png { get; init; } = [];
    public static Picture Of(byte[] png, Point from, Point to) => new(from, to, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(png))) { Png = png, Style = new(default, 0) };
}

/// <summary>Effet visuel, sous les annotations : ne protège pas un secret.</summary>
/// <param name="Strength">Rayon du flou ou côté d'un carreau, en pixels de l'image.</param>
public sealed record Effect(EffectKind Kind, Point From, Point To, double Strength) : Span(From, To);
