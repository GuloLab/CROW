using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Crow.Trigger;

public enum HotkeyResult { Ok, Unusable, ReservedByWindows, UsedByCrow, UsedElsewhere }

/// <summary>Associe des raccourcis aux actions. Impr. écran passe par le hook, le reste par RegisterHotKey.</summary>
public sealed class HotkeyService : IDisposable
{
    readonly Dictionary<HotkeyAction, (Hotkey Hotkey, int Id)> active = [];
    readonly PrintScreenRules rules = new();
    // -3 : fenêtre « message seul ». Elle sert aussi au relais administrateur, qui la trouve par son nom (ARCH § 5).
    readonly HwndSource window = new(new HwndSourceParameters(RelayLink.Window) { ParentWindow = -3, WindowStyle = 0, Width = 0, Height = 0 }); // sans style : celui de WPF, « visible », prendrait le clavier au lancement
    readonly uint relayMessage = PInvoke.RegisterWindowMessage(RelayLink.Message);
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly Action<HotkeyAction> run;
    PrintScreenHook? hook;
    Action<Hotkey>? recorder;
    int lastId;

    public HotkeyService(Action<HotkeyAction> run)
    {
        this.run = run;
        window.AddHook((nint _, int msg, nint w, nint _, ref bool handled) =>
        {
            if (msg == PInvoke.WM_HOTKEY)
            {
                handled = true;
                foreach (var (action, a) in active) if (a.Id == w) { Dispatch(action, a.Hotkey); break; }
            }
            else if ((uint)msg == relayMessage)
            {
                handled = true;
                Log.Info("Impr. écran reçue du relais");
                OnPrintScreen((ModifierKeys)(w & 15));
            }
            return 0;
        });
    }

    /// <summary>Pendant la saisie d'un raccourci, ceux de CROW sont rendus ici au lieu d'agir. null pour revenir à la normale.</summary>
    public Action<Hotkey>? Recorder { get => recorder; set { recorder = value; UpdateHook(); } }

    public Hotkey? this[HotkeyAction action] => active.TryGetValue(action, out var a) ? a.Hotkey : null;

    public HotkeyAction? Owner(Hotkey hotkey) => active.Where(a => a.Value.Hotkey == hotkey).Select(a => (HotkeyAction?)a.Key).FirstOrDefault();

    /// <summary>Le nouveau raccourci est pris avant de rendre l'ancien : en cas de refus, rien n'a changé.</summary>
    public HotkeyResult Set(HotkeyAction action, Hotkey? wanted)
    {
        int id = 0;
        if (wanted is { } hotkey)
        {
            if (!hotkey.IsUsable) return HotkeyResult.Unusable;
            if (hotkey.IsReserved) return HotkeyResult.ReservedByWindows;
            if (Owner(hotkey) is { } owner) return owner == action ? HotkeyResult.Ok : HotkeyResult.UsedByCrow;
            if (!hotkey.IsPrintScreen && !Register(id = ++lastId, hotkey)) return HotkeyResult.UsedElsewhere;
        }
        Release(action);
        if (wanted is { } h) active[action] = (h, id);
        UpdateHook();
        return HotkeyResult.Ok;
    }

    bool Register(int id, Hotkey h)
    {
        var modifiers = HOT_KEY_MODIFIERS.MOD_NOREPEAT
            | (h.Modifiers.HasFlag(ModifierKeys.Control) ? HOT_KEY_MODIFIERS.MOD_CONTROL : 0) | (h.Modifiers.HasFlag(ModifierKeys.Shift) ? HOT_KEY_MODIFIERS.MOD_SHIFT : 0)
            | (h.Modifiers.HasFlag(ModifierKeys.Alt) ? HOT_KEY_MODIFIERS.MOD_ALT : 0) | (h.Modifiers.HasFlag(ModifierKeys.Windows) ? HOT_KEY_MODIFIERS.MOD_WIN : 0);
        return PInvoke.RegisterHotKey((HWND)window.Handle, id, modifiers, (uint)KeyInterop.VirtualKeyFromKey(h.Key));
    }

    void Release(HotkeyAction action)
    {
        if (active.Remove(action, out var old) && old.Id != 0) PInvoke.UnregisterHotKey((HWND)window.Handle, old.Id);
    }

    void UpdateHook()
    {
        var taken = active.Values.Where(a => a.Hotkey.IsPrintScreen).Select(a => a.Hotkey.Modifiers).ToHashSet();
        rules.Taken = recorder is null ? taken : null;
        unsafe { fixed (char* name = RelayLink.Taken) PInvoke.SetProp((HWND)window.Handle, name, (HANDLE)RelayLink.Pack(rules.Taken)); }
        if (taken.Count == 0 && recorder is null) { hook?.Dispose(); hook = null; }
        else hook ??= new PrintScreenHook(rules, m => dispatcher.BeginInvoke(DispatcherPriority.Send, () => OnPrintScreen(m)));
    }

    void OnPrintScreen(ModifierKeys modifiers)
    {
        var hotkey = new Hotkey(modifiers, Key.Snapshot);
        if (recorder is not null) recorder(hotkey);
        else if (Owner(hotkey) is { } action) run(action);
    }

    void Dispatch(HotkeyAction action, Hotkey hotkey) { if (recorder is not null) recorder(hotkey); else run(action); }

    public void Dispose()
    {
        foreach (var action in active.Keys.ToList()) Release(action);
        hook?.Dispose();
        unsafe { fixed (char* name = RelayLink.Taken) PInvoke.RemoveProp((HWND)window.Handle, name); } // surcharge brute : l'autre rend un SafeFileHandle, qui fermerait ce nombre
        window.Dispose();
    }
}
