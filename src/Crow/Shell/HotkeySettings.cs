using System.Windows.Input;
using Crow.Overlay;
using Crow.Trigger;

namespace Crow.Shell;

/// <summary>Raccourcis et préréglages, communs à Windows et à Avalonia.</summary>
public sealed partial record Settings
{
    /// <summary>L'utilisateur a choisi ses raccourcis. Aucun n'existe avant : Impr. écran n'est jamais prise sans accord.</summary>
    public bool FirstRunDone { get; init; }
    public Hotkey? CaptureHotkey { get; init; }
    public Hotkey? LastRegionHotkey { get; init; }
    /// <summary>Filmer, ou arrêter la vidéo.</summary>
    public Hotkey? RecordHotkey { get; init; } = DefaultRecord;
    internal static readonly Hotkey DefaultRecord = new(ModifierKeys.Control, Key.Snapshot);

    /// <summary>Dessiner à l'écran, ou rendre la souris en gardant les traits.</summary>
    public Hotkey? DrawHotkey { get; init; } = DefaultDraw;
    internal static readonly Hotkey DefaultDraw = new(ModifierKeys.Control | ModifierKeys.Shift, Key.Snapshot);

    /// <summary>Laisser passer les clics à travers les captures épinglées, ou les reprendre.</summary>
    public Hotkey? PinsHotkey { get; init; } = DefaultPins;
    internal static readonly Hotkey DefaultPins = new(ModifierKeys.Control | ModifierKeys.Shift, Key.F9);

    /// <summary>Suspendre la vidéo en cours, ou la reprendre.</summary>
    public Hotkey? PauseHotkey { get; init; } = DefaultPause;
    internal static readonly Hotkey DefaultPause = new(ModifierKeys.Control | ModifierKeys.Shift, Key.F8);

    /// <summary>Captures préparées, cinq au plus, avec leur raccourci.</summary>
    public ValueList<Preset> Presets { get; init; } = [];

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
}
