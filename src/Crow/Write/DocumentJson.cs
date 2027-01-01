using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Crow.Write;

/// <summary>Document ↔ JSON (ARCH § 9.1). Un projet peut venir d'ailleurs : tout ce qui n'est pas prévu est refusé.</summary>
public static class DocumentJson
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IgnoreReadOnlyProperties = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // ignoré, un champ inconnu serait perdu à l'enregistrement
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // accents lisibles
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false), new HexColor(), new FiniteNumber() },
    };

    public static byte[] Write(CrowDocument document) => JsonSerializer.SerializeToUtf8Bytes(document, Json);

    /// <exception cref="NotSupportedException">Écrit par une version plus récente de CROW.</exception>
    /// <exception cref="InvalidDataException">Contenu illisible ou incohérent.</exception>
    public static CrowDocument Read(ReadOnlyMemory<byte> utf8)
    {
        try
        {
            using var json = JsonDocument.Parse(utf8);
            // Version lue d'abord : un format plus récent n'est pas un fichier abîmé.
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("formatVersion", out var v)
                || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version < 1) throw new JsonException("Version absente.");
            if (version <= CrowDocument.CurrentVersion)
                try { return Checked(json.Deserialize<CrowDocument>(Json)); }
                catch (NotSupportedException e) { throw new JsonException("Annotation sans type.", e); }
        }
        catch (JsonException e) { throw new InvalidDataException("Document illisible.", e); }
        throw new NotSupportedException("Document d'une version plus récente.");
    }

    /// <summary>Valeurs que le rendu ou la sélection ne supporteraient pas.</summary>
    static CrowDocument Checked(CrowDocument? d)
    {
        if (d is null || d.Source.Width <= 0 || d.Source.Height <= 0 || d.Source.Turns is < 0 or > 3 || d.Crop.IsEmpty || d.Crop.X < 0 || d.Crop.Y < 0 || d.Crop.Width > d.Source.Width - d.Crop.X || d.Crop.Height > d.Source.Height - d.Crop.Y) throw new JsonException("Image ou cadre invalide.");
        long w = d.Source.Width, h = d.Source.Height;
        foreach (var c in (d.Source.Cuts ?? []).Reverse()) // de la dernière à la première : la taille grandit
        {
            if (c is null || c.Size is <= 0 or > 100_000 || c.At < 0 || c.At > (c.Rows ? h : w) || (w += c.Rows ? 0 : c.Size) > 1_000_000 || (h += c.Rows ? c.Size : 0) > 1_000_000) throw new JsonException("Bande invalide.");
        }
        if (Math.Max(w, h) > Library.CrowFile.MaxSide || w * h > Library.CrowFile.MaxPixels) throw new JsonException("Image trop grande."); // les zones remplies, décodées plus bas, se mesurent à elle
        if (d.Finish is { } f && (f.Border is < 0 or > Finish.MaxBorder || f.Scale is < Finish.MinScale or > Finish.MaxScale)) throw new JsonException("Cadre invalide.");
        d = d.Bounded(); // jusqu'à la version 0.5.7, CROW enregistrait parfois une sortie trop grande
        if (d.Tags is { } tags && (tags.Count is 0 or > CrowDocument.MaxTags || tags.Exists(t => string.IsNullOrWhiteSpace(t) || t.Length > CrowDocument.MaxTag))) throw new JsonException("Étiquette invalide.");
        if (d.Guide is { } step && (step.Title is null || step.Text is null || step.Title.Length > GuideStep.MaxTitle || step.Text.Length > GuideStep.MaxText || step.Number is < 1 or > GuideStep.MaxSteps)) throw new JsonException("Étape de guide invalide.");
        foreach (var item in d.Items)
            if (item is null || item.Style.Thickness < 0 || Math.Abs(item.Angle) > 360 || (item.Angle != 0 && (!item.CanTurn() || item is Stroke)) || (item is Span { Start: not null } or Span { End: not null } && !item.IsLine()) || item is TextNote { Size: <= 0 or > 10_000 } or Step { Size: <= 0 } or Effect { Strength: <= 0 } or Lens { Zoom: < 1 or > 20 } or Stroke { Points.IsEmpty: true }
                || item is Lens l && new[] { l.From.X, l.From.Y, l.To.X, l.To.Y, l.Focus.X, l.Focus.Y }.Any(v => Math.Abs(v) > 1e6)
                || item is TextNote { Balloon: { } b } t && new[] { t.At.X, t.At.Y, b.Tail.X, b.Tail.Y }.Any(v => Math.Abs(v) > 1e6)) throw new JsonException("Annotation invalide.");
        if (d.Items.OfType<Pointer>().Count() > 1000) throw new JsonException("Trop de pointeurs."); // chacun peut occuper 1 Mo une fois décodé
        foreach (var pointer in d.Items.OfType<Pointer>()) DocumentRenderer.ImageOf(pointer);
        long covered = 0;
        foreach (var patch in d.Items.OfType<Patch>())
        {
            var mask = PatchMask.Of(patch, d.Source.Width, d.Source.Height);
            if ((covered += (long)mask.Width * mask.Height) > 4_000_000_000) throw new JsonException("Trop de zones."); // un bit par pixel : 500 Mo
        }
        return d.Items.DistinctBy(i => i.Id).Count() == d.Items.Count ? d : throw new JsonException("Identifiant en double.");
    }

    /// <summary>#AARRGGBB. Le convertisseur de WPF accepte aussi l'adresse d'un profil de couleur, qu'il irait lire.</summary>
    internal sealed class HexColor : JsonConverter<Color>
    {
        public override Color Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.GetString() is ['#', .. { Length: 8 } hex] && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, null, out uint c)
                ? Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c) : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, Color c, JsonSerializerOptions options) => writer.WriteStringValue($"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
    }

    /// <summary>Un nombre démesuré, comme 1e999, est lu comme infini.</summary>
    sealed class FiniteNumber : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number && reader.GetDouble() is var n && double.IsFinite(n) ? n : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }
}
