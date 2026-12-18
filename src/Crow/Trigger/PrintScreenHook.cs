// Compilé aussi dans le relais administrateur (RELAY), sans WPF : ModifierKeys et Log y sont redéfinis.
#if !RELAY
using System.Windows.Input;
using Crow.Shell;
#endif
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Trigger;

/// <summary>Décide du sort d'un appui sur Impr. écran. Sans appel à Windows, donc testable.</summary>
public sealed class PrintScreenRules
{
    const uint MaxRepeatGap = 1100; // le délai de répétition le plus long réglable dans Windows est d'environ 1 s
    bool held, mine; // touche enfoncée ; appui en cours pris par CROW
    uint lastTime;

    /// <summary>Combinaisons prises par CROW ; null : toutes, pendant la saisie d'un raccourci.</summary>
    public volatile IReadOnlySet<ModifierKeys>? Taken = new HashSet<ModifierKeys>();

    /// <param name="time">Heure de l'événement, en ms.</param>
    /// <returns>Consume : ne pas transmettre à Windows. Trigger : premier appui, à signaler.</returns>
    public (bool Consume, bool Trigger) Decide(bool down, ModifierKeys modifiers, uint time)
    {
        if (!down)
        {
            bool consume = held && mine; // le relâchement suit le sort de l'appui
            held = false;
            return (consume, false);
        }
        // Un relâchement peut se perdre, par exemple sur l'écran d'autorisation de Windows : passé ce délai, c'est un nouvel appui.
        bool repeat = held && time - lastTime < MaxRepeatGap;
        lastTime = time;
        if (repeat) return (mine, false); // même si Alt a été relâché entre-temps
        held = true;
        mine = Taken is not { } taken || taken.Contains(modifiers);
        return (mine, mine);
    }
}

/// <summary>Contrat entre CROW et le relais administrateur (ARCH § 5).</summary>
public static class RelayLink
{
    /// <summary>Fenêtre « message seul » de CROW ; propriété qui y publie les combinaisons prises ; message envoyé par le relais.</summary>
    public const string Window = "CROW raccourcis", Taken = "CROW.Taken", Message = "CROW.Relay";

    /// <summary>Détenu par le relais tant qu'il tourne dans cette session.</summary>
    public const string Mutex = @"Local\CROW.Relay";

    public static bool IsRunning
    {
        get
        {
            try
            {
                if (!System.Threading.Mutex.TryOpenExisting(Mutex, out var mutex)) return false;
                mutex.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; } // cas normal : il existe, mais appartient à un programme administrateur
        }
    }

    /// <summary>Un bit par combinaison de modificateurs ; null (toutes, pendant la saisie d'un raccourci) donne les 16.</summary>
    public static nint Pack(IReadOnlySet<ModifierKeys>? taken) => taken is null ? 0xFFFF : taken.Aggregate(0, (mask, m) => mask | 1 << (int)m);

    public static HashSet<ModifierKeys> Unpack(nint mask) => [.. Enumerable.Range(0, 16).Where(i => (mask >> i & 1) != 0).Select(i => (ModifierKeys)i)];
}

/// <summary>Hook clavier limité à Impr. écran. Les autres touches sont transmises sans être lues ni retenues.</summary>
sealed class PrintScreenHook : IDisposable
{
    const uint Reinstall = PInvoke.WM_APP + 1;
    readonly PrintScreenRules rules;
    readonly Action<ModifierKeys> pressed;
    readonly Action? refresh;
    readonly HOOKPROC callback; // gardé ici : Windows ne retient pas le délégué
    readonly uint thread;

    /// <param name="pressed">Appelé sur le fil du hook : doit rendre la main aussitôt.</param>
    /// <param name="refresh">Appelé avant chaque décision, sur le fil du hook : le relais y relit les combinaisons de CROW.</param>
    public PrintScreenHook(PrintScreenRules rules, Action<ModifierKeys> pressed, Action? refresh = null)
    {
        this.rules = rules;
        this.pressed = pressed;
        this.refresh = refresh;
        callback = OnKey;
        var id = new TaskCompletionSource<uint>();
        // Fil réservé au hook : Windows ignore, puis retire sans prévenir, un hook trop lent.
        new Thread(() => Run(id)) { IsBackground = true, Name = "CROW Impr. écran", Priority = ThreadPriority.Highest }.Start();
        thread = id.Task.Result;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    void Run(TaskCompletionSource<uint> id)
    {
        var hook = Install();
        PInvoke.SetTimer(default, 0, 5 * 60 * 1000, null);
        id.SetResult(PInvoke.GetCurrentThreadId());
        while (PInvoke.GetMessage(out var m, default, 0, 0) > 0)
        {
            if (m.message is not (PInvoke.WM_TIMER or Reinstall)) continue;
            // Un retrait par Windows ne se détecte pas : le hook est reposé. Aucun appui n'est servi entre les deux lignes, le fil étant occupé.
            var old = hook;
            hook = Install();
            old?.Dispose();
        }
        hook?.Dispose();
    }

    UnhookWindowsHookExSafeHandle? Install()
    {
        using var module = PInvoke.GetModuleHandle((string?)null);
        var hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, callback, module, 0);
        if (!hook.IsInvalid) return hook;
        Log.Error("Hook clavier refusé", new System.ComponentModel.Win32Exception());
        return null;
    }

    unsafe LRESULT OnKey(int code, WPARAM w, LPARAM l)
    {
        if (code >= 0 && ((KBDLLHOOKSTRUCT*)l.Value)->vkCode == (uint)VIRTUAL_KEY.VK_SNAPSHOT)
        {
            var modifiers = Pressed();
            refresh?.Invoke();
            var (consume, trigger) = rules.Decide((uint)w.Value is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN, modifiers, ((KBDLLHOOKSTRUCT*)l.Value)->time);
            if (trigger) pressed(modifiers);
            if (consume) return (LRESULT)1;
        }
        return PInvoke.CallNextHookEx(default, code, w, l);
    }

    static ModifierKeys Pressed()
    {
        static bool Down(VIRTUAL_KEY key) => PInvoke.GetAsyncKeyState((int)key) < 0;
        return (Down(VIRTUAL_KEY.VK_CONTROL) ? ModifierKeys.Control : 0) | (Down(VIRTUAL_KEY.VK_SHIFT) ? ModifierKeys.Shift : 0) | (Down(VIRTUAL_KEY.VK_MENU) ? ModifierKeys.Alt : 0)
            | (Down(VIRTUAL_KEY.VK_LWIN) || Down(VIRTUAL_KEY.VK_RWIN) ? ModifierKeys.Windows : 0);
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e) { if (e.Reason == SessionSwitchReason.SessionUnlock) PInvoke.PostThreadMessage(thread, Reinstall, default, default); }
    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) PInvoke.PostThreadMessage(thread, Reinstall, default, default); }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        PInvoke.PostThreadMessage(thread, PInvoke.WM_QUIT, default, default);
    }
}
