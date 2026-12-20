using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Capture;

/// <summary>Capture d'un bureau X11 : lecture seule, sur sa propre connexion. Les erreurs de X sont avalées par le gestionnaire d'Avalonia ; sans lui, une fenêtre fermée au mauvais moment arrêterait le programme.</summary>
sealed unsafe partial class X11 : IDisposable
{
    readonly nint display;
    readonly nuint root;

    public X11()
    {
        display = XOpenDisplay(null);
        if (display == 0) throw new InvalidOperationException("Aucun bureau X11.");
        root = XDefaultRootWindow(display);
    }

    public void Dispose() => XCloseDisplay(display);

    /// <summary>Le bureau dont voici l'image : X11 n'en connaît que les écrans.</summary>
    public Desk Around(BitmapSource image) => Desk.Of(image, Monitors(), Mouse());

    /// <summary>Ce que montre le bureau à cet instant.</summary>
    public Desk Freeze()
    {
        Window w;
        XGetWindowAttributes(display, root, &w);
        var bounds = new PixelRect(0, 0, w.Width, w.Height);
        var pointer = Pointer(); // avant l'image : la lire prend quelques millisecondes
        var windows = Windows();
        return new(Read(bounds), bounds, Monitors() is { Count: > 0 } all ? all : [bounds], [.. windows.Select(w => w.Place)], pointer, Mouse()) { Handles = [.. windows.Select(w => w.Id)], ElementAt = Accessible.Around([.. windows.Select(w => (w.Place, ProcessOf(w.Id)))]) };
    }

    /// <summary>Les écrans, celui de la souris, et si le bureau sait montrer une fenêtre transparente.</summary>
    public (IReadOnlyList<PixelRect> Screens, PixelRect Here, bool Clear) Layout()
    {
        var (all, at) = (Monitors(), Mouse());
        bool tiled = new[] { "SWAYSOCK", "I3SOCK", "HYPRLAND_INSTANCE_SIGNATURE" }.Any(v => Environment.GetEnvironmentVariable(v) is { Length: > 0 }); // ces bureaux cachent tout ce qui est sous une fenêtre plein écran
        return (all, all.FirstOrDefault(s => s.Contains(at.X, at.Y), all.FirstOrDefault()), !tiled && XGetSelectionOwner(display, Atom($"_NET_WM_CM_S{XDefaultScreen(display)}")) != 0);
    }

    /// <summary>La souris traverse cette fenêtre, ou non.</summary>
    public void Pass(nuint window, bool on)
    {
        const int Input = 2;
        nuint nothing = on ? XFixesCreateRegion(display, 0, 0) : 0; // une forme vide ; sans forme, toute la fenêtre
        XFixesSetWindowShapeRegion(display, window, Input, 0, 0, nothing);
        if (on) XFixesDestroyRegion(display, nothing);
        XSync(display, 0);
    }

    /// <summary>Fenêtre qui a le clavier ; 0 si le bureau ne le dit pas.</summary>
    public nuint Active() => Values(root, "_NET_ACTIVE_WINDOW") is [var window, ..] ? window : 0;

    public void Activate(nuint window)
    {
        var e = stackalloc nuint[24]; // XClientMessageEvent
        new Span<nuint>(e, 24).Clear();
        (*(int*)e, e[4], e[5], *(int*)(e + 6), e[7]) = (33, window, Atom("_NET_ACTIVE_WINDOW"), 32, 2); // 2 : demande de l'utilisateur
        XSendEvent(display, root, 0, 0x180000, e);
        XSync(display, 0);
    }

    BitmapSource Read(PixelRect part)
    {
        var image = (Image*)XGetImage(display, root, part.X, part.Y, (uint)part.Width, (uint)part.Height, nuint.MaxValue, ZPixmap);
        if (image == null) throw new InvalidOperationException("X11 refuse l'image de l'écran.");
        try
        {
            if (image->BitsPerPixel != 32 || image->ByteOrder != 0) throw new NotSupportedException($"Écran de {image->BitsPerPixel} bits par pixel.");
            var (red, green, blue) = ((uint)image->Red, (uint)image->Green, (uint)image->Blue);
            var pixels = new uint[part.Width * part.Height];
            for (int y = 0; y < part.Height; y++)
            {
                var row = new ReadOnlySpan<uint>(image->Data + y * image->BytesPerLine, part.Width);
                var to = pixels.AsSpan(y * part.Width, part.Width);
                if ((red, green, blue) == (0xFF0000, 0xFF00, 0xFF)) for (int x = 0; x < to.Length; x++) to[x] = row[x] | 0xFF000000;
                else for (int x = 0; x < to.Length; x++) to[x] = 0xFF000000 | Channel(row[x], red) << 16 | Channel(row[x], green) << 8 | Channel(row[x], blue); // écran à 10 bits par couleur
            }
            return BitmapSource.Create(part.Width, part.Height, 96, 96, PixelFormats.Bgra32, null, pixels, part.Width * 4);
        }
        finally { XDestroyImage((nint)image); }
    }

    internal static uint Channel(uint pixel, uint mask)
    {
        if (mask == 0) return 0;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        return (uint)((ulong)((pixel & mask) >> shift) * 255 / (mask >> shift));
    }

    List<PixelRect> Monitors()
    {
        int count;
        var all = XRRGetMonitors(display, root, 1, &count);
        if (all == null) return [];
        // L'écran principal d'abord ; deux écrans en miroir n'en font qu'un.
        List<PixelRect> found = [.. new ReadOnlySpan<Monitor>(all, count).ToArray().OrderByDescending(m => m.Primary).Select(m => new PixelRect(m.X, m.Y, m.Width, m.Height)).Where(r => !r.IsEmpty).Distinct()];
        XRRFreeMonitors(all);
        return found;
    }

    public (int X, int Y) Mouse()
    {
        nuint a, b;
        int x, y, c, d;
        uint keys;
        return XQueryPointer(display, root, &a, &b, &x, &y, &c, &d, &keys) != 0 ? (x, y) : default;
    }

    public void MoveMouse(int x, int y) { XWarpPointer(display, 0, root, 0, 0, 0, 0, x, y); XFlush(display); }

    /// <summary>Le pointeur et sa place ; null s'il est invisible.</summary>
    (PixelRect, BitmapSource)? Pointer()
    {
        int a, b;
        if (XFixesQueryExtension(display, &a, &b) == 0) return null;
        var shot = XFixesGetCursorImage(display);
        if (shot == null) return null;
        try
        {
            int width = shot->Width, height = shot->Height;
            var pixels = new uint[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (uint)shot->Pixels[i]; // 32 bits utiles dans chaque « long » ; couleurs prémultipliées
            if (pixels.AsSpan().IndexOfAnyExcept(0u) < 0) return null;
            return (new(shot->X - shot->HotX, shot->Y - shot->HotY, width, height), BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4));
        }
        finally { XFree((nint)shot); }
    }

    /// <summary>Cadres des fenêtres à l'écran, de la plus haute à la plus basse.</summary>
    List<(nuint Id, PixelRect Place)> Windows()
    {
        var found = new List<(nuint, PixelRect)>();
        nuint here = Values(root, "_NET_CURRENT_DESKTOP") is [var now, ..] ? now : 0;
        nuint hidden = Atom("_NET_WM_STATE_HIDDEN"), desktop = Atom("_NET_WM_WINDOW_TYPE_DESKTOP");
        foreach (nuint window in Values(root, "_NET_CLIENT_LIST_STACKING").Reverse())
        {
            Window w;
            if (XGetWindowAttributes(display, window, &w) == 0 || w.MapState != Viewable) continue;
            if (Values(window, "_NET_WM_STATE").Contains(hidden) || Values(window, "_NET_WM_WINDOW_TYPE").Contains(desktop)) continue;
            if (Values(window, "_NET_WM_DESKTOP") is [var on, ..] && on != here && (uint)on != uint.MaxValue) continue; // autre bureau virtuel
            if (Bounds(window, w) is { } place) found.Add((window, place));
        }
        return found;
    }

    /// <summary>Cadre d'une fenêtre, tel qu'on le voit ; null si elle vient de disparaître.</summary>
    PixelRect? Bounds(nuint window, Window w)
    {
        int x, y;
        nuint child;
        if (XTranslateCoordinates(display, window, root, 0, 0, &x, &y, &child) == 0) return null;
        var r = new PixelRect(x, y, w.Width, w.Height);
        // Barre de titre dessinée par le bureau, en plus ; ombre dessinée par l'application, en moins.
        if (Values(window, "_GTK_FRAME_EXTENTS") is [var l, var o, var t, var b]) r = PixelRect.FromEdges(r.X + (int)l, r.Y + (int)t, r.Right - (int)o, r.Bottom - (int)b);
        else if (Values(window, "_NET_FRAME_EXTENTS") is [var l2, var r2, var t2, var b2]) r = PixelRect.FromEdges(r.X - (int)l2, r.Y - (int)t2, r.Right + (int)r2, r.Bottom + (int)b2);
        return r.IsEmpty ? null : r;
    }

    nuint Atom(string name) => XInternAtom(display, name, 0);

    nuint[] Values(nuint window, string property)
    {
        nuint type, count, left;
        int format;
        nuint* data;
        if (XGetWindowProperty(display, window, Atom(property), 0, 4096, 0, 0, &type, &format, &count, &left, &data) != 0 || data == null) return [];
        nuint[] values = format == 32 ? new ReadOnlySpan<nuint>(data, (int)count).ToArray() : []; // 32 bits, rangés chacun dans un « long »
        XFree((nint)data);
        return values;
    }

    const int ZPixmap = 2, Viewable = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct Image { public int Width, Height, XOffset, Format; public byte* Data; public int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel; public nuint Red, Green, Blue; }
    [StructLayout(LayoutKind.Sequential)]
    struct Window
    {
        public int X, Y, Width, Height, Border, Depth;
        public nint Visual; public nuint Root; public int Class, BitGravity, WinGravity, BackingStore; public nuint BackingPlanes, BackingPixel;
        public int SaveUnder; public nuint Colormap; public int MapInstalled, MapState; public nint AllEvents, YourEvents, DoNotPropagate; public int OverrideRedirect; public nint Screen;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Monitor { public nuint Name; public int Primary, Automatic, Outputs, X, Y, Width, Height, MillimetersWide, MillimetersHigh; public nint Output; }
    [StructLayout(LayoutKind.Sequential)]
    struct CursorImage { public short X, Y; public ushort Width, Height, HotX, HotY; public nuint Serial; public nuint* Pixels; public nuint Atom; public nint Name; }

    const string Lib = "libX11.so.6", Fixes = "libXfixes.so.3", Randr = "libXrandr.so.2";
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] private static partial nint XOpenDisplay(string? name);
    [LibraryImport(Lib)] private static partial int XCloseDisplay(nint display);
    [LibraryImport(Lib)] private static partial nuint XDefaultRootWindow(nint display);
    [LibraryImport(Lib)] private static partial nint XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planes, int format);
    [LibraryImport(Lib)] private static partial int XDestroyImage(nint image);
    [LibraryImport(Lib)] private static partial int XGetWindowAttributes(nint display, nuint window, Window* to);
    [LibraryImport(Lib)] private static partial int XTranslateCoordinates(nint display, nuint from, nuint to, int x, int y, int* toX, int* toY, nuint* child);
    [LibraryImport(Lib)] private static partial int XQueryPointer(nint display, nuint window, nuint* root, nuint* child, int* rootX, int* rootY, int* x, int* y, uint* keys);
    [LibraryImport(Lib)] private static partial int XWarpPointer(nint display, nuint from, nuint to, int fromX, int fromY, uint width, uint height, int x, int y);
    [LibraryImport(Lib)] private static partial int XFlush(nint display);
    [LibraryImport(Lib)] private static partial int XSync(nint display, int discard);
    [LibraryImport(Lib)] private static partial int XDefaultScreen(nint display);
    [LibraryImport(Lib)] private static partial nuint XGetSelectionOwner(nint display, nuint selection);
    [LibraryImport(Lib)] private static partial int XSendEvent(nint display, nuint window, int propagate, nint mask, nuint* message);
    [LibraryImport(Fixes)] private static partial nuint XFixesCreateRegion(nint display, nint rectangles, int count);
    [LibraryImport(Fixes)] private static partial void XFixesDestroyRegion(nint display, nuint region);
    [LibraryImport(Fixes)] private static partial void XFixesSetWindowShapeRegion(nint display, nuint window, int kind, int x, int y, nuint region);
    [LibraryImport(Lib)] private static partial int XFree(nint data);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] private static partial nuint XInternAtom(nint display, string name, int onlyIfExists);
    [LibraryImport(Lib)] private static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint type, nuint* actual, int* format, nuint* count, nuint* left, nuint** data);
    [LibraryImport(Randr)] private static partial Monitor* XRRGetMonitors(nint display, nuint window, int active, int* count);
    [LibraryImport(Randr)] private static partial void XRRFreeMonitors(Monitor* monitors);
    [LibraryImport(Fixes)] private static partial int XFixesQueryExtension(nint display, int* events, int* errors);
    [LibraryImport(Fixes)] private static partial CursorImage* XFixesGetCursorImage(nint display);
}
