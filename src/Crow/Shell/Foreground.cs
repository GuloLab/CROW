using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Crow.Shell;

static class Foreground
{
    /// <summary>
    /// Met une fenêtre de CROW au premier plan, clavier compris. Windows ne l'accorde qu'au programme qui a reçu la dernière saisie ;
    /// or la touche de capture est interceptée avant d'arriver à CROW, d'où le mouvement de souris nul.
    /// </summary>
    public static void Take(System.Windows.Window window)
    {
        var handle = (HWND)new System.Windows.Interop.WindowInteropHelper(window).Handle;
        window.Activate();
        if (PInvoke.GetForegroundWindow() == handle) return;
        PInvoke.mouse_event(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, 0, 0, 0, 0);
        window.Activate();
        if (PInvoke.GetForegroundWindow() != handle) Log.Info($"{window.GetType().Name} : clavier refusé par Windows");
    }
}
