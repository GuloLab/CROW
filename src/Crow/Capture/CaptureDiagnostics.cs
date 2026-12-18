using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Win32;
using Windows.Win32.System.StationsAndDesktops;

namespace Crow.Capture;

public enum CaptureIssue
{
    None,
    /// <summary>Une fenêtre visible dans la zone interdit sa capture : Windows la rend noire ou l'efface.</summary>
    ProtectedWindow,
    /// <summary>Centre noir : sans doute une vidéo protégée, que Windows ne signale pas.</summary>
    BlackCenter,
}

/// <summary>Explique une image noire ou incomplète.</summary>
public static class CaptureDiagnostics
{
    const double BlackShare = 0.98; // Netflix dans Edge : 99 à 100 % (P-04)
    const int Samples = 16;

    /// <param name="area">Zone capturée, en pixels du bureau.</param>
    /// <param name="windows">Fenêtres au moment du gel, de la plus haute à la plus basse.</param>
    public static CaptureIssue Check(BitmapSource image, PixelRect area, IReadOnlyList<WindowInfo> windows) =>
        windows.Any(w => w.Protected && Shows(w, area, windows)) ? CaptureIssue.ProtectedWindow
        : HasBlackCenter(image) ? CaptureIssue.BlackCenter
        : CaptureIssue.None;

    /// <summary>Faux si une demande d'autorisation ou l'écran de verrouillage cache le bureau.</summary>
    public static bool DesktopIsShown()
    {
        using var desktop = PInvoke.OpenInputDesktop_SafeHandle(0, false, DESKTOP_ACCESS_FLAGS.DESKTOP_READOBJECTS);
        return !desktop.IsInvalid;
    }

    // ponytail: grille de points ; une fenêtre dont il ne dépasse qu'un filet peut être manquée.
    static bool Shows(WindowInfo window, PixelRect area, IReadOnlyList<WindowInfo> windows)
    {
        var part = window.Bounds.Intersect(area);
        if (part.IsEmpty) return false;
        for (int j = 0; j < Samples; j++)
            for (int i = 0; i < Samples; i++)
                if (WindowSnapshot.At(windows, (part.X + (2 * i + 1) * part.Width / (2 * Samples), part.Y + (2 * j + 1) * part.Height / (2 * Samples))) == window) return true;
        return false;
    }

    /// <summary>Moitié centrale, en largeur et en hauteur. Les vides entre les écrans, transparents, ne comptent pas.</summary>
    static bool HasBlackCenter(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32) throw new ArgumentException("Bgra32 attendu.", nameof(image));
        int width = Math.Max(1, image.PixelWidth / 2), height = Math.Max(1, image.PixelHeight / 2), black = 0, opaque = 0;
        var pixels = new uint[width * height];
        image.CopyPixels(new Int32Rect((image.PixelWidth - width) / 2, (image.PixelHeight - height) / 2, width, height), pixels, width * 4, 0);
        foreach (uint p in pixels)
        {
            if (p >> 24 == 0) continue;
            opaque++;
            if (p == 0xFF000000) black++;
        }
        return opaque > 0 && black >= opaque * BlackShare;
    }
}
