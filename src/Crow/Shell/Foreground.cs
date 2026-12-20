using System.Windows;
using System.Windows.Interop;
using Crow.Capture;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Shell;

static class Foreground
{
    /// <summary>
    /// Met une fenêtre de CROW au premier plan, clavier compris. Windows ne l'accorde qu'au programme qui a reçu la dernière saisie ;
    /// or la touche de capture est interceptée avant d'arriver à CROW, d'où le mouvement de souris nul.
    /// </summary>
    public static void Take(Window window)
    {
        var handle = HandleOf(window);
        window.Activate();
        if (PInvoke.GetForegroundWindow() == handle) return;
        PInvoke.mouse_event(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, 0, 0, 0, 0);
        window.Activate();
        if (PInvoke.GetForegroundWindow() != handle) Log.Info($"{window.GetType().Name} : clavier refusé par Windows");
    }

    /// <summary>Réduit une fenêtre trop grande pour son écran : à 200 %, un écran de 1080 lignes n'en offre que 540, barre des tâches comprise. À appeler avant de la montrer.</summary>
    public static void Fit(Window window, Display? on = null)
    {
        var display = on ?? Displays.UnderPointer();
        (window.Width, window.Height) = (Math.Min(window.Width, display.Bounds.Width / display.Scale * 0.95), Math.Min(window.Height, display.Bounds.Height / display.Scale * 0.88));
    }

    /// <summary>Pose une petite fenêtre en haut d'un écran, au centre. Elle ne prend jamais le clavier, même cliquée.</summary>
    /// <param name="top">Distance du haut de l'écran.</param>
    public static void Float(Window window, Display on, double top = 24)
    {
        var handle = HandleOf(window);
        HwndSource.FromHwnd(handle)!.AddHook((nint _, int msg, nint _, nint _, ref bool handled) =>
        {
            if (msg != PInvoke.WM_MOUSEACTIVATE) return 0;
            handled = true;
            return (nint)PInvoke.MA_NOACTIVATE;
        });
        var (b, s) = (on.Bounds, on.Scale);
        for (int i = 0; i < 2; i++) // changer d'écran peut changer l'échelle, et WPF redimensionne alors la fenêtre
            PInvoke.SetWindowPos(handle, default, b.X + (int)(b.Width - window.Width * s) / 2, b.Y + (int)(top * s), (int)(window.Width * s), (int)(window.Height * s), SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
    }

    /// <summary>
    /// Retire des fenêtres de l'écran sans rien changer à leur état. Au retour, il ne les montre plus : les fermer ou les réduire passerait par une animation, qui serait dans l'image.
    /// </summary>
    /// <param name="yield">Rendre le clavier à l'application du dessous, si l'attente est longue. Sinon, elle pourrait le reprendre au sélecteur juste après.</param>
    public static void Hide(IReadOnlyCollection<Window> windows, bool yield = false)
    {
        var mine = windows.Select(w => (nint)HandleOf(w)).ToHashSet();
        nint active = PInvoke.GetForegroundWindow();
        nint next = yield && mine.Contains(active) ? WindowSnapshot.Take().SkipWhile(w => w.Handle != active).FirstOrDefault(w => !mine.Contains(w.Handle))?.Handle ?? PInvoke.GetShellWindow() : 0;
        foreach (var w in windows) Cloak(w, true);
        if (next != 0) PInvoke.SetForegroundWindow((HWND)next);
        for (int i = 0; i < 2; i++) PInvoke.DwmFlush(); // attend l'image suivante de l'écran, puis qu'elle soit affichée
    }

    public static void Show(IEnumerable<Window> windows) { foreach (var w in windows) Cloak(w, false); }

    static unsafe void Cloak(Window window, bool on)
    {
        BOOL value = on;
        PInvoke.DwmSetWindowAttribute(HandleOf(window), DWMWINDOWATTRIBUTE.DWMWA_CLOAK, &value, (uint)sizeof(BOOL)); // échec sans suite si elle a été fermée entre-temps
    }

    /// <summary>Les clics traversent la fenêtre, ou lui reviennent.</summary>
    public static void Pass(Window window, bool through)
    {
        var handle = HandleOf(window);
        var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(through ? style | WINDOW_EX_STYLE.WS_EX_TRANSPARENT : style & ~WINDOW_EX_STYLE.WS_EX_TRANSPARENT));
    }

    /// <summary>Si cette fenêtre a le clavier, le rend à la fenêtre ordinaire la plus haute : ni la barre des tâches, ni une épingle.</summary>
    public static void Yield(Window window)
    {
        var handle = HandleOf(window);
        if (PInvoke.GetForegroundWindow() != handle) return;
        var next = WindowSnapshot.Take().FirstOrDefault(w => w.Handle != handle && !((WINDOW_EX_STYLE)PInvoke.GetWindowLong((HWND)w.Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)).HasFlag(WINDOW_EX_STYLE.WS_EX_TOPMOST));
        PInvoke.SetForegroundWindow(next is null ? PInvoke.GetShellWindow() : (HWND)next.Handle);
    }

    static HWND HandleOf(Window window) => (HWND)new WindowInteropHelper(window).Handle;
}
