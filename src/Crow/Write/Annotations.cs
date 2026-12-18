using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Crow.Write;

/// <param name="Color">Trait, texte, pastille ou masque.</param>
/// <param name="Fill">Intérieur d'une forme ou fond d'un texte ; null : aucun.</param>
public sealed record Style(Color Color, double Thickness, Color? Fill = null);

/// <summary>Élément posé sur l'image. Coordonnées en pixels de l'image d'origine, quel que soit le cadre.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Arrow), "arrow")]
[JsonDerivedType(typeof(Shape), "shape")]
[JsonDerivedType(typeof(TextNote), "text")]
[JsonDerivedType(typeof(Step), "step")]
[JsonDerivedType(typeof(Stroke), "stroke")]
[JsonDerivedType(typeof(Redaction), "redaction")]
[JsonDerivedType(typeof(Effect), "effect")]
public abstract record Annotation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Style Style { get; init; }
}

public enum ShapeKind { Line, Rectangle, Ellipse }
public enum EffectKind { Blur, Pixelate }

/// <param name="To">Pointe.</param>
public sealed record Arrow(Point From, Point To) : Annotation;

/// <summary>Deux extrémités pour une ligne, deux coins opposés sinon, dans n'importe quel ordre.</summary>
public sealed record Shape(ShapeKind Kind, Point From, Point To) : Annotation;

/// <param name="At">Coin haut gauche.</param>
/// <param name="Size">Hauteur de police, en pixels de l'image.</param>
public sealed record TextNote(Point At, string Text, string Font, double Size) : Annotation;

/// <summary>Pastille numérotée. Son numéro vient de l'ordre du document, il n'est jamais stocké.</summary>
/// <param name="At">Centre.</param>
/// <param name="Size">Diamètre.</param>
public sealed record Step(Point At, double Size) : Annotation;

public sealed record Stroke(bool Highlighter, ImmutableArray<Point> Points) : Annotation;

/// <summary>Masque opaque : cache réellement, contrairement à <see cref="Effect"/>.</summary>
public sealed record Redaction(Point From, Point To) : Annotation;

/// <summary>Effet visuel : ne protège pas un secret.</summary>
/// <param name="Strength">Rayon du flou ou côté d'un carreau, en pixels de l'image.</param>
public sealed record Effect(EffectKind Kind, Point From, Point To, double Strength) : Annotation;
