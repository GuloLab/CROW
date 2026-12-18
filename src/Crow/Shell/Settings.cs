using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using Crow.Trigger;

namespace Crow.Shell;

public enum SettingsState { Ok, Reset, Locked }

/// <summary>Réglages de l'utilisateur. Chaque tâche ajoute ici les siens, avec leur valeur par défaut.</summary>
public sealed record Settings
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // « + » lisible
        Converters = { new JsonStringEnumConverter() },
    };

    public int FormatVersion { get; init; } = 1;
    public AppTheme Theme { get; init; }
    public Hotkey? CaptureHotkey { get; init; } = new(ModifierKeys.None, Key.Snapshot);
    public Hotkey? LastRegionHotkey { get; init; } = new(ModifierKeys.Shift, Key.Snapshot);

    public Hotkey? HotkeyOf(HotkeyAction action) => action == HotkeyAction.Capture ? CaptureHotkey : LastRegionHotkey;
    public Settings With(HotkeyAction action, Hotkey? hotkey) => action == HotkeyAction.Capture ? this with { CaptureHotkey = hotkey } : this with { LastRegionHotkey = hotkey };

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
