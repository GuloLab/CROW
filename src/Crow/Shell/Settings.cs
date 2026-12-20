using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Crow.Capture;
using Crow.Overlay;
using Crow.Record;
using Crow.Trigger;
using Crow.Write;

namespace Crow.Shell;

public enum SettingsState { Ok, Reset, Locked }

/// <summary>Liste comparée par son contenu : sans cela, deux réglages identiques sembleraient différents.</summary>
public sealed class ValueList<T> : List<T>
{
    public override bool Equals(object? other) => other is ValueList<T> list && this.SequenceEqual(list);
    public override int GetHashCode() => Count;
}

/// <summary>Réglages de l'utilisateur. Chaque tâche ajoute ici les siens, avec leur valeur par défaut.</summary>
public sealed record Settings
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // « + » lisible
        Converters = { new JsonStringEnumConverter(), new DocumentJson.HexColor() },
    };

    public int FormatVersion { get; init; } = 1;
    public AppTheme Theme { get; init; }
    /// <summary>L'utilisateur a choisi ses raccourcis. Aucun n'existe avant : Impr. écran n'est jamais prise sans accord.</summary>
    public bool FirstRunDone { get; init; }
    public Hotkey? CaptureHotkey { get; init; }
    public Hotkey? LastRegionHotkey { get; init; }
    /// <summary>Filmer, ou arrêter la vidéo.</summary>
    public Hotkey? RecordHotkey { get; init; } = DefaultRecord;
    internal static readonly Hotkey DefaultRecord = new(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.Snapshot);

    /// <summary>Dessiner à l'écran, ou rendre la souris en gardant les traits.</summary>
    public Hotkey? DrawHotkey { get; init; } = DefaultDraw;
    internal static readonly Hotkey DefaultDraw = new(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.Snapshot);

    /// <summary>Laisser passer les clics à travers les captures épinglées, ou les reprendre.</summary>
    public Hotkey? PinsHotkey { get; init; } = DefaultPins;
    internal static readonly Hotkey DefaultPins = new(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.F9);

    /// <summary>Suspendre la vidéo en cours, ou la reprendre.</summary>
    public Hotkey? PauseHotkey { get; init; } = DefaultPause;
    internal static readonly Hotkey DefaultPause = new(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.F8);

    /// <summary>Captures préparées, cinq au plus, avec leur raccourci.</summary>
    public ValueList<Preset> Presets { get; init; } = [];

    /// <summary>Thèmes enregistrés dans l'éditeur, dix au plus.</summary>
    public ValueList<StyleTheme> Themes { get; init; } = [];

    /// <summary>Dernière zone ou fenêtre capturée, en pixels du bureau.</summary>
    public PixelRect? LastRegion { get; init; }

    /// <summary>Loupe du sélecteur ; la touche M change ce choix.</summary>
    public bool ShowMagnifier { get; init; } = true;

    /// <summary>Mettre le pointeur de la souris dans l'image ; la touche P du sélecteur change ce choix.</summary>
    public bool ShowPointer { get; init; }

    /// <summary>Copier l'image dès la capture, avant toute annotation.</summary>
    public bool CopyAfterCapture { get; init; } = true;

    /// <summary>Historique affiché dans l'éditeur ; Ctrl+H change ce choix.</summary>
    public bool ShowHistory { get; init; } = true;

    /// <summary>Historique par jour affiché dans la fenêtre de CROW.</summary>
    public bool ShowDays { get; init; } = true;

    /// <summary>Dernier onglet ouvert dans la fenêtre de CROW.</summary>
    public bool VideoTab { get; init; }

    /// <summary>Lire le texte des captures, sur ce poste, pour les retrouver par un mot.</summary>
    public bool ReadCaptures { get; init; } = true;

    /// <summary>30 ou 60 images par seconde.</summary>
    public int VideoFps { get; init; } = 60;
    public VideoQuality VideoQuality { get; init; } = VideoQuality.Normal;

    /// <summary>Son de l'ordinateur dans la vidéo ; la touche S du sélecteur change ce choix.</summary>
    public bool RecordSound { get; init; } = true;

    /// <summary>Micro dans la vidéo : jamais sans que l'utilisateur l'ait demandé. Touche C du sélecteur.</summary>
    public bool RecordMicrophone { get; init; }

    /// <summary>Marquer les clics et entourer le pointeur dans la vidéo. Touche L du sélecteur.</summary>
    public bool ShowClicks { get; init; }

    /// <summary>Afficher les raccourcis dans la vidéo. Touche K du sélecteur.</summary>
    public bool ShowKeys { get; init; }

    /// <summary>Webcam dans la vidéo : jamais sans que l'utilisateur l'ait demandé. Touche W du sélecteur.</summary>
    public bool ShowWebcam { get; init; }

    /// <summary>Webcam choisie ; null, ou absente : la première trouvée.</summary>
    public string? WebcamId { get; init; }
    public WebcamLook Webcam { get; init; } = new();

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

    public Hotkey? HotkeyOf(HotkeyAction action) => action switch
    {
        HotkeyAction.Capture => CaptureHotkey,
        HotkeyAction.LastRegion => LastRegionHotkey,
        HotkeyAction.Draw => FirstRunDone ? DrawHotkey : null,
        HotkeyAction.Pins => FirstRunDone ? PinsHotkey : null,
        HotkeyAction.Pause => FirstRunDone ? PauseHotkey : null,
        >= HotkeyAction.Preset1 => action - HotkeyAction.Preset1 is var i && i < Presets.Count ? Presets[i].Hotkey : null,
        _ => FirstRunDone ? RecordHotkey : null, // pas avant l'accord donné au premier lancement
    };
    public Settings With(HotkeyAction action, Hotkey? hotkey) => action switch
    {
        HotkeyAction.Capture => this with { FirstRunDone = true, CaptureHotkey = hotkey },
        HotkeyAction.LastRegion => this with { FirstRunDone = true, LastRegionHotkey = hotkey },
        HotkeyAction.Draw => this with { FirstRunDone = true, DrawHotkey = hotkey },
        HotkeyAction.Pins => this with { FirstRunDone = true, PinsHotkey = hotkey },
        HotkeyAction.Pause => this with { FirstRunDone = true, PauseHotkey = hotkey },
        >= HotkeyAction.Preset1 => this with { Presets = [.. Presets.Select((p, i) => i == action - HotkeyAction.Preset1 ? p with { Hotkey = hotkey } : p)] },
        _ => this with { FirstRunDone = true, RecordHotkey = hotkey },
    };

    /// <summary>Ne lève jamais : un fichier illisible est gardé en .bak et les valeurs par défaut sont rendues.</summary>
    public static (Settings Settings, SettingsState State) Load(string path)
    {
        try
        {
            return (JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(path), Json) ?? throw new JsonException(), SettingsState.Ok);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (new(), SettingsState.Ok); }
        catch (JsonException e)
        {
            Log.Error("Réglages illisibles", e);
            try { File.Move(path, path + ".bak", overwrite: true); return (new(), SettingsState.Reset); }
            catch (Exception m) when (m is IOException or UnauthorizedAccessException) { Log.Error("Réglages illisibles, copie impossible", m); return (new(), SettingsState.Locked); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("Réglages inaccessibles", e);
            return (new(), SettingsState.Locked);
        }
    }

    /// <summary>Écrit à côté puis remplace : une coupure laisse l'ancien fichier ou le nouveau, jamais un fichier tronqué.</summary>
    public void Save(string path)
    {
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
