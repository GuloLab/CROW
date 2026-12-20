using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using Crow.Resources;
#if WINDOWS
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
#endif

namespace Crow.Trigger;

public enum HotkeyAction { Capture, LastRegion, Record, Draw, Pins, Pause, Preset1, Preset2, Preset3, Preset4, Preset5 }

public enum HotkeyResult { Ok, Unusable, ReservedByWindows, UsedByCrow, UsedElsewhere }

/// <summary>Raccourci clavier. Enregistré sous la forme « Control+Shift+F11 », affiché en français.</summary>
[JsonConverter(typeof(Converter))]
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    public bool IsPrintScreen => Key == Key.Snapshot;

    /// <summary>Alt ou Win avec Impr. écran restent à Windows.</summary>
#if WINDOWS
    public bool IsReserved => IsPrintScreen && (Modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
#else
    public bool IsReserved => false; // le bureau refuse lui-même les touches qu'il garde
#endif

    /// <summary>Faux pour une touche de saisie seule : « A » deviendrait inutilisable dans toutes les applications.</summary>
    public bool IsUsable => Key != Key.None && (IsPrintScreen || Key is >= Key.F1 and <= Key.F24 || (Modifiers & ~ModifierKeys.Shift) != 0);

    /// <summary>Forme enregistrée dans les réglages.</summary>
    public override string ToString() => string.Concat(Parts(Modifiers).Select(m => m + "+")) + (IsPrintScreen ? "PrintScreen" : Key.ToString());

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        string[] parts = (text ?? "").Split('+');
        var modifiers = ModifierKeys.None;
        foreach (string part in parts[..^1])
        {
            if (Parts((ModifierKeys)15).Select(m => (ModifierKeys?)m).FirstOrDefault(m => m.ToString() == part) is not { } m) return false;
            modifiers |= m;
        }
        // Enum.TryParse accepte aussi les nombres, d'où le contrôle du premier caractère.
        if (parts[^1] is not { Length: > 0 } name || !char.IsLetter(name[0]) || !Enum.TryParse(name, out Key key)) return false;
        hotkey = new(modifiers, key);
        return hotkey.IsUsable;
    }

    public unsafe string Display()
    {
#if WINDOWS
        string key = Name ?? "";
        if (key == "")
        {
            uint scan = PInvoke.MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(Key), MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC_EX);
            char* buffer = stackalloc char[64];
            int length = PInvoke.GetKeyNameText((int)((scan & 0xFF) << 16 | (scan > 0xFF ? 1u << 24 : 0)), buffer, 64);
            key = length > 0 ? new string(buffer, 0, length) : Key.ToString();
        }
#else
        string key = Name ?? Key.ToString();
#endif
        return string.Concat(Parts(Modifiers).Select(m => m switch
        {
            ModifierKeys.Control => Strings.KeyControl,
            ModifierKeys.Shift => Strings.KeyShift,
            ModifierKeys.Alt => Strings.KeyAlt,
            _ => Strings.KeyWindows,
        } + "+")) + key;
    }

    /// <summary>Touches que Windows nomme mal : en capitales, sans accent, ou d'après le pavé numérique pour les flèches.</summary>
    string? Name => Key switch
    {
        Key.Snapshot => Strings.KeyPrintScreen,
        Key.Return => Strings.KeyEnter,
        Key.Escape => Strings.KeyEscape,
        Key.Space => Strings.KeySpace,
        Key.Back => Strings.KeyBack,
        Key.Tab => "Tab",
        Key.Delete => Strings.KeyDelete,
        Key.Insert => Strings.KeyInsert,
        Key.Home => Strings.KeyHome,
        Key.End => Strings.KeyEnd,
        Key.PageUp => Strings.KeyPrior,
        Key.PageDown => Strings.KeyNext,
        Key.Left => "←",
        Key.Up => "↑",
        Key.Right => "→",
        Key.Down => "↓",
        >= Key.D0 and <= Key.D9 => $"{Key - Key.D0}", // et non le signe de la même touche, « & » pour 1
        >= Key.NumPad0 and <= Key.NumPad9 => string.Format(Strings.KeyNumpad, Key - Key.NumPad0),
        _ => null,
    };

    static IEnumerable<ModifierKeys> Parts(ModifierKeys all) =>
        new[] { ModifierKeys.Windows, ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift }.Where(m => (all & m) != 0);

    sealed class Converter : JsonConverter<Hotkey>
    {
        public override Hotkey Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && TryParse(reader.GetString(), out var hotkey) ? hotkey : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, Hotkey value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
