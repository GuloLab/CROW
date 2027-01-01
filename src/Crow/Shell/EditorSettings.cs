using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Crow.Capture;
using Crow.Write;

namespace Crow.Shell;

public enum SettingsState { Ok, Reset, Locked }

/// <summary>Liste comparée par son contenu : sans cela, deux réglages identiques sembleraient différents.</summary>
public sealed class ValueList<T> : List<T>
{
    public override bool Equals(object? other) => other is ValueList<T> list && this.SequenceEqual(list);
    public override int GetHashCode() => Count;
}

/// <summary>Réglages de la capture d'image, de l'éditeur et de l'historique, communs à Windows et à Avalonia, avec la lecture et l'écriture du fichier.</summary>
public sealed partial record Settings
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // « + » lisible
        Converters = { new JsonStringEnumConverter(), new DocumentJson.HexColor() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { KeepDefaults } },
    };

    /// <summary>« null » là où il n'a pas de sens, dans un fichier retouché à la main : la valeur par défaut reste, au lieu d'arrêter CROW plus tard.</summary>
    static void KeepDefaults(JsonTypeInfo type)
    {
        if (type.Type == typeof(Settings))
            foreach (var p in type.Properties)
                if (!p.IsSetNullable && p.Set is { } set) p.Set = (on, value) => { if (value is not null) set(on, value); };
    }

    /// <summary>De même à l'intérieur : un thème ou un préréglage sans nom disparaît, un texte sans police prend celle de CROW.</summary>
    Settings Whole()
    {
        Themes.RemoveAll(t => t is not { Name: not null, Font: not null });
        Presets.RemoveAll(p => p is not { Name: not null });
        return TextLook.Font is null ? this with { TextLook = TextLook with { Font = DocumentRenderer.DefaultFont } } : this;
    }

    public int FormatVersion { get; init; } = 1;

    /// <summary>Dernière zone ou fenêtre capturée, en pixels du bureau.</summary>
    public PixelRect? LastRegion { get; init; }

    /// <summary>Loupe du sélecteur ; la touche M change ce choix.</summary>
    public bool ShowMagnifier { get; init; } = true;

    /// <summary>Mettre le pointeur de la souris dans l'image ; la touche P du sélecteur change ce choix.</summary>
    public bool ShowPointer { get; init; }

    /// <summary>Page qui défile : l'utilisateur la fait défiler lui-même. Dernier choix fait, proposé la fois suivante.</summary>
    public bool ScrollByHand { get; init; }

    /// <summary>Copier l'image dès la capture, avant toute annotation.</summary>
    public bool CopyAfterCapture { get; init; } = true;

    /// <summary>Thèmes enregistrés dans l'éditeur, dix au plus.</summary>
    public ValueList<StyleTheme> Themes { get; init; } = [];

    /// <summary>Historique affiché dans l'éditeur ; Ctrl+H change ce choix.</summary>
    public bool ShowHistory { get; init; } = true;

    /// <summary>Historique par jour affiché dans la fenêtre de CROW.</summary>
    public bool ShowDays { get; init; } = true;

    /// <summary>Lire le texte des captures, sur ce poste, pour les retrouver par un mot.</summary>
    public bool ReadCaptures { get; init; } = true;

    /// <summary>De 1 à 100.</summary>
    public int JpegQuality { get; init; } = 90;

    /// <summary>Dernier style choisi dans l'éditeur.</summary>
    public TextLook TextLook { get; init; } = new(DocumentRenderer.DefaultFont, 24);
    public Style Style { get; init; } = new(System.Windows.Media.Color.FromRgb(0xE5, 0x39, 0x35), 4);
    public Style Highlighter { get; init; } = new(System.Windows.Media.Color.FromRgb(0xFF, 0xB0, 0x00), 24);
    public Style Mask { get; init; } = new(System.Windows.Media.Color.FromRgb(0x15, 0x18, 0x1E), 4);
    public Style Bubble { get; init; } = new(System.Windows.Media.Color.FromRgb(0xE5, 0x39, 0x35), 4, System.Windows.Media.Colors.White);
    public Style Fill { get; init; } = new(System.Windows.Media.Color.FromRgb(0xFF, 0xB0, 0x00), 4);
    public EffectLook EffectLook { get; init; } = new(EffectKind.Blur, 12);
    public StampKind Stamp { get; init; }

    /// <summary>Liste des calques affichée dans l'éditeur.</summary>
    public bool ShowLayers { get; init; }

    /// <summary>Valeurs par défaut prises faute d'avoir pu lire le fichier : elles ne valent que pour la session, et ne le remplacent pas.</summary>
    bool unread;

    /// <summary>Ne lève jamais : un fichier illisible est gardé en .bak et les valeurs par défaut sont rendues.</summary>
    public static (Settings Settings, SettingsState State) Load(string path)
    {
        try
        {
            return ((JsonSerializer.Deserialize<Settings>(Bytes(path), Json) ?? throw new JsonException()).Whole(), SettingsState.Ok);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (new(), SettingsState.Ok); }
        catch (JsonException e)
        {
            Log.Error("Réglages illisibles", e);
            try { File.Move(path, path + ".bak", overwrite: true); return (new(), SettingsState.Reset); }
            catch (Exception m) when (m is IOException or UnauthorizedAccessException) { Log.Error("Réglages illisibles, copie impossible", m); return (new() { unread = true }, SettingsState.Locked); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Réglages inaccessibles", e);
            return (new() { unread = true }, SettingsState.Locked);
        }
    }

    static byte[] Bytes(string path)
    {
        for (int tries = 0; ; tries++)
            try { return File.ReadAllBytes(path); }
            catch (IOException e) when (e is not (FileNotFoundException or DirectoryNotFoundException) && tries < 10) { Thread.Sleep(100); } // tenu un instant par une sauvegarde ou un antivirus
    }

    /// <summary>Écrit à côté puis remplace : une coupure laisse l'ancien fichier ou le nouveau, jamais un fichier tronqué.</summary>
    /// <exception cref="IOException">Écriture impossible, ou fichier que cette session n'a pas pu lire : il est gardé tel quel.</exception>
    public void Save(string path)
    {
        if (unread) throw new IOException("Réglages non lus au démarrage : fichier gardé.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var f = new FileStream(temp, FileMode.Create))
        {
            JsonSerializer.Serialize(f, this, Json);
            f.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
