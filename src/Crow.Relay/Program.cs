using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Crow.Trigger;

// Lancé élevé par la tâche planifiée. Ne lit ni fichier, ni réglage, ni argument : il pose le hook de CROW et lui transmet les appuis.
static class Relay
{
    static readonly uint Message = PInvoke.RegisterWindowMessage(RelayLink.Message);

    static void Main()
    {
        using var single = new Mutex(true, RelayLink.Mutex, out bool first);
        if (!first) return;
        var rules = new PrintScreenRules();
        // Combinaisons relues à chaque appui : sans fenêtre de CROW, aucune n'est prise et la touche revient à Windows.
        using var hook = new PrintScreenHook(rules, Notify, () => rules.Taken = RelayLink.Unpack(Taken()));
        Thread.Sleep(Timeout.Infinite);
    }

    // Surcharge brute : celle qui prend une chaîne rend un SafeFileHandle, qui fermerait ce nombre comme un handle.
    static unsafe nint Taken() { fixed (char* name = RelayLink.Taken) return PInvoke.GetProp(Crow(), name); }

    static HWND Crow() => PInvoke.FindWindowEx(HWND.HWND_MESSAGE, default, null, RelayLink.Window);

    static unsafe void Notify(ModifierKeys modifiers)
    {
        var crow = Crow();
        uint process;
        PInvoke.GetWindowThreadProcessId(crow, &process);
        // CROW n'a pas reçu la touche : sans cela, Windows lui refuse le premier plan. Seul l'auteur de la dernière saisie peut
        // céder ce droit, d'où le mouvement de souris nul ; envoyé par CROW, il serait bloqué devant un programme administrateur.
        PInvoke.mouse_event(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, 0, 0, 0, 0);
        PInvoke.AllowSetForegroundWindow(process);
        PInvoke.PostMessage(crow, Message, (nuint)modifiers, 0);
    }
}

[Flags] public enum ModifierKeys { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 } // valeurs du contrat avec CROW

static class Log
{
    public static void Error(string message, Exception e) => System.Diagnostics.Debug.WriteLine($"{message} : {e.Message}"); // aucun fichier
}
