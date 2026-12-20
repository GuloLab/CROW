using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Capture;

/// <param name="Bounds">Cadre visible, sans l'ombre ni la bordure invisible.</param>
/// <param name="Protected">Son application interdit sa capture.</param>
public sealed record WindowInfo(nint Handle, PixelRect Bounds, bool Protected = false);

/// <summary>Fenêtres visibles à un instant donné, de la plus haute à la plus basse.</summary>
public static unsafe class WindowSnapshot
{
    public static IReadOnlyList<WindowInfo> Take()
    {
        var list = new List<WindowInfo>();
        PInvoke.EnumWindows((window, _) =>
        {
            if (IsCandidate(window) && Bounds(window) is { IsEmpty: false } bounds) list.Add(new((nint)window.Value, bounds, IsProtected(window)));
            return true;
        }, default);
        return list;
    }

    /// <summary>Fenêtre la plus haute sous ce point.</summary>
    public static WindowInfo? At(IReadOnlyList<WindowInfo> windows, (int X, int Y) point) => windows.FirstOrDefault(w => w.Bounds.Contains(point.X, point.Y));

    static bool IsCandidate(HWND window)
    {
        if (!PInvoke.IsWindowVisible(window) || PInvoke.IsIconic(window)) return false;
        int cloaked = 0; // applications suspendues, autres bureaux virtuels
        if (PInvoke.DwmGetWindowAttribute(window, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded && cloaked != 0) return false;
        // Surcouches de jeu, de pilote ou de messagerie : elles couvrent l'écran, mais laissent passer les clics.
        var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        if (style.HasFlag(WINDOW_EX_STYLE.WS_EX_TRANSPARENT)) return false;
        if (style.HasFlag(WINDOW_EX_STYLE.WS_EX_LAYERED))
        {
            byte alpha;
            LAYERED_WINDOW_ATTRIBUTES_FLAGS flags;
            if (PInvoke.GetLayeredWindowAttributes(window, null, &alpha, &flags) && flags.HasFlag(LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA) && alpha == 0) return false;
        }
        // Barres de CROW absentes des captures : les choisir donnerait une image de ce qu'elles cachent.
        uint owner;
        if (PInvoke.GetWindowDisplayAffinity(window, out uint affinity) && affinity == (uint)WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE && PInvoke.GetWindowThreadProcessId(window, &owner) != 0 && owner == Environment.ProcessId) return false;
        // Le bureau couvre tous les écrans : sur lui, c'est l'écran visé qui est proposé.
        char* name = stackalloc char[16];
        int length = PInvoke.GetClassName(window, name, 16);
        return new ReadOnlySpan<char>(name, length) is not ("Progman" or "WorkerW");
    }

    static bool IsProtected(HWND window) => PInvoke.GetWindowDisplayAffinity(window, out uint affinity) && affinity != 0;

    internal static PixelRect Bounds(HWND window)
    {
        RECT r;
        if (PInvoke.DwmGetWindowAttribute(window, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Failed && !PInvoke.GetWindowRect(window, out r)) return default;
        return PixelRect.FromEdges(r.left, r.top, r.right, r.bottom);
    }
}
