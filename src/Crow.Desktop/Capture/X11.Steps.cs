using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Capture;

// Ce que demandent la page qui défile et les guides : une zone regardée à répétition, la molette, et la fenêtre que l'on clique.
sealed unsafe partial class X11
{
    /// <summary>Fait garder au serveur l'image entière de chaque fenêtre : il la faut pour retirer d'une image la barre de CROW.</summary>
    public void KeepAll() => XCompositeRedirectSubwindows(display, root, 0);

    /// <summary>Ce que montre cette zone à cet instant, sans la fenêtre <paramref name="ours"/> : X11 ne sait pas la cacher aux captures, ce qu'elle couvre est donc redessiné d'après les fenêtres du dessous.</summary>
    public BitmapSource Shoot(PixelRect zone, nuint ours)
    {
        var seen = Read(zone);
        Window w;
        nuint mine = ours == 0 ? 0 : FrameOf(ours);
        if (mine == 0 || XGetWindowAttributes(display, mine, &w) == 0 || w.MapState != Viewable) return seen;
        var hole = new PixelRect(w.X, w.Y, w.Width, w.Height).Intersect(zone);
        if (hole.IsEmpty) return seen;
        var pixels = new uint[zone.Width * zone.Height];
        seen.CopyPixels(pixels, zone.Width * 4, 0);
        Span<uint> Row(PixelRect part, int y) => pixels.AsSpan((part.Y - zone.Y + y) * zone.Width + part.X - zone.X, part.Width);
        uint near = pixels[(hole.Y - zone.Y) * zone.Width + (hole.X > zone.X ? hole.X - zone.X - 1 : hole.Right < zone.Right ? hole.Right - zone.X : 0)];
        for (int y = 0; y < hole.Height; y++) Row(hole, y).Fill(near); // le fond du bureau, si aucune fenêtre n'est dessous
        nuint top, parent;
        nuint* children;
        uint count;
        if (XQueryTree(display, root, &top, &parent, &children, &count) == 0 || children == null) return seen;
        for (uint i = 0; i < count; i++) // de la plus basse à la plus haute
        {
            if (children[i] == mine || XGetWindowAttributes(display, children[i], &w) == 0 || w.MapState != Viewable || w.Class != 1) continue;
            var part = new PixelRect(w.X, w.Y, w.Width, w.Height).Intersect(hole);
            if (part.IsEmpty) continue;
            nuint whole = XCompositeNameWindowPixmap(display, children[i]);
            var image = (Image*)XGetImage(display, whole, part.X - w.X, part.Y - w.Y, (uint)part.Width, (uint)part.Height, nuint.MaxValue, ZPixmap);
            if (image != null)
            {
                if (image->BitsPerPixel == 32)
                    for (int y = 0; y < part.Height; y++)
                    {
                        var from = new ReadOnlySpan<uint>(image->Data + y * image->BytesPerLine, part.Width);
                        var to = Row(part, y);
                        for (int x = 0; x < to.Length; x++) to[x] = w.Depth == 32 ? Over(from[x], to[x]) : from[x] | 0xFF000000;
                    }
                XDestroyImage((nint)image);
            }
            XFreePixmap(display, whole);
        }
        XFree((nint)children);
        return BitmapSource.Create(zone.Width, zone.Height, 96, 96, PixelFormats.Bgra32, null, pixels, zone.Width * 4);
    }

    /// <summary>Une couleur prémultipliée posée sur une couleur opaque.</summary>
    internal static uint Over(uint front, uint back)
    {
        uint left = 255 - (front >> 24), result = 0xFF000000;
        for (int shift = 0; shift < 24; shift += 8) result |= Math.Min(255, (front >> shift & 255) + (back >> shift & 255) * left / 255) << shift;
        return result;
    }

    /// <summary>Tourne la molette à cet endroit, vers le bas, ou vers le haut. Faux si l'utilisateur a repris la souris, ou si le système ne le permet pas.</summary>
    public bool Wheel(int notches, (int X, int Y) at)
    {
        var mouse = Mouse();
        if (Math.Abs(mouse.X - at.X) + Math.Abs(mouse.Y - at.Y) > 60) return false; // la main tremble ; au-delà, elle reprend la souris
        MoveMouse(at.X, at.Y);
        try
        {
            for (int i = Math.Abs(notches); i > 0; i--)
                foreach (int down in new[] { 1, 0 }) XTestFakeButtonEvent(display, notches > 0 ? 5u : 4u, down, 0);
        }
        catch (DllNotFoundException) { return false; }
        XSync(display, 0);
        return true;
    }

    /// <summary>Fenêtre cliquée, avec celle d'où vient un menu ; sur le bureau ou l'une de ses barres, l'écran. Zone null pour une fenêtre de CROW.</summary>
    /// <returns>Aussi l'application, la fenêtre seule, et s'il s'agit d'un menu.</returns>
    public (PixelRect? Zone, int Process, PixelRect Window, bool Menu) ShownAt((int X, int Y) at)
    {
        var screen = Monitors().FirstOrDefault(m => m.Contains(at.X, at.Y));
        nuint top = Over();
        if (top == 0) return (screen, 0, screen, false);
        nuint client = Values(root, "_NET_CLIENT_LIST_STACKING").FirstOrDefault(c => FrameOf(c) == top), window = client == 0 ? top : client;
        int process = ProcessOf(window);
        if (process == Environment.ProcessId) return (null, process, default, false);
        Window w;
        if (XGetWindowAttributes(display, window, &w) == 0 || Bounds(window, w) is not { } place) return (screen, process, screen, false);
        if (Values(window, "_NET_WM_WINDOW_TYPE").Intersect([Atom("_NET_WM_WINDOW_TYPE_DESKTOP"), Atom("_NET_WM_WINDOW_TYPE_DOCK")]).Any()) return (screen, process, place, false);
        var zone = place;
        nuint active = Active();
        if (active != 0 && active != window && process != 0 && ProcessOf(active) == process && XGetWindowAttributes(display, active, &w) != 0 && Bounds(active, w) is { } from) zone = zone.Union(from);
        return (zone.Intersect(screen), process, place, client == 0);
    }

    /// <summary>Programme à qui est cette fenêtre ; 0 s'il ne le dit pas.</summary>
    int ProcessOf(nuint window) => Values(window, "_NET_WM_PID") is [var id, ..] ? (int)id : 0;

    [LibraryImport("libXtst.so.6")] private static partial int XTestFakeButtonEvent(nint display, uint button, int down, nuint delay);
    [LibraryImport(Composite)] private static partial void XCompositeRedirectSubwindows(nint display, nuint window, int update);
}
