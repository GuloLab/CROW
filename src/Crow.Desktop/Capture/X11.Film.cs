using System.Runtime.InteropServices;
using Crow.Record;
using Crow.Trigger;
using SkiaSharp;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Crow.Capture;

// Ce que demande la vidéo d'un bureau X11. Rien n'y est injecté : l'image, le pointeur et l'état des touches sont seulement lus.
sealed unsafe partial class X11
{
    /// <summary>Ce que le bureau montre de cette zone, ou une fenêtre seule : son image vient alors du bureau, même déplacée ou recouverte. Ne sert qu'à un fil.</summary>
    public sealed class Film : IScene
    {
        readonly X11 x = new();
        readonly nuint window, frame; // frame : la fenêtre, avec la barre de titre que le bureau lui ajoute
        readonly bool pointer;
        nuint pixmap;
        (int Width, int Height) whole;
        (int X, int Y) inside; // place de la fenêtre dans son cadre, lue avec elle : elle ne change pas quand on les déplace
        Image* image;
        readonly Shared* shared = (Shared*)NativeMemory.AllocZeroed((nuint)sizeof(Shared));
        SKImage? arrow;
        nuint serial;

        /// <param name="window">0 : la zone.</param>
        public Film(PixelRect zone, nuint window, bool pointer, double scale)
        {
            (Content, this.window, this.pointer, Scale) = (zone, window, pointer, scale);
            if (XShmQueryExtension(x.display) == 0) throw new NotSupportedException("Ce serveur X11 ne partage pas sa mémoire."); // ponytail: un écran distant ; passer par XGetImage si quelqu'un en filme un
            if (window == 0) return;
            frame = x.FrameOf(window);
            XCompositeRedirectWindow(x.display, frame, 0);
            Name();
            Follow();
        }

        public PixelRect Content { get; private set; }
        public double Scale { get; }
        public bool Ready => true;
        public bool Gone { get; private set; }

        /// <summary>L'image de la fenêtre change d'adresse avec sa taille.</summary>
        void Name()
        {
            Window w;
            if (XGetWindowAttributes(x.display, frame, &w) == 0 || w.MapState != Viewable || pixmap != 0 && whole == (w.Width, w.Height)) return; // réduite : sa dernière image reste
            if (pixmap != 0) XFreePixmap(x.display, pixmap);
            (pixmap, whole) = (XCompositeNameWindowPixmap(x.display, frame), (w.Width, w.Height));
        }

        void Follow()
        {
            Window w;
            if (XGetWindowAttributes(x.display, window, &w) == 0) { Gone = true; return; }
            if (w.MapState != Viewable) return;
            Name();
            Window f;
            if (x.Bounds(window, w) is { } at && XGetWindowAttributes(x.display, frame, &f) != 0) (Content, inside) = (at, (at.X - f.X, at.Y - f.Y));
        }

        public void Draw(SKCanvas canvas, SKSamplingOptions smooth)
        {
            var at = Content;
            var (source, left, top) = (x.root, at.X, at.Y);
            if (window != 0)
            {
                (source, left, top) = (pixmap, inside.X, inside.Y);
                var kept = new PixelRect(left, top, at.Width, at.Height).Intersect(new(0, 0, whole.Width, whole.Height));
                (left, top, at) = (kept.X, kept.Y, at with { Width = kept.Width, Height = kept.Height });
            }
            if (!at.IsEmpty && Read(source, left, top, at.Width, at.Height))
            {
                var deep = image->Red == 0x3FF00000; // écran à 10 bits par couleur
                using var shot = SKImage.FromPixels(new SKImageInfo(at.Width, at.Height, deep ? SKColorType.Bgra1010102 : SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)image->Data, image->BytesPerLine);
                canvas.DrawImage(shot, 0, 0, smooth);
            }
            else if (window == 0) { Gone = true; return; } // l'écran a changé de taille, et la zone n'y est plus
            if (pointer) DrawArrow(canvas, smooth);
            if (window != 0) Follow();
        }

        bool Read(nuint source, int left, int top, int width, int height)
        {
            if (image == null || (image->Width, image->Height) != (width, height))
            {
                Free();
                Window w;
                XGetWindowAttributes(x.display, window == 0 ? x.root : frame, &w);
                image = (Image*)XShmCreateImage(x.display, w.Visual, (uint)w.Depth, ZPixmap, null, shared, (uint)width, (uint)height);
                if (image == null || image->BitsPerPixel != 32 || image->ByteOrder != 0) throw new NotSupportedException("Écran qui n'est pas en 32 bits par pixel.");
                shared->Id = shmget(0, (nuint)(image->BytesPerLine * height), 0x200 | 0x180); // à créer, pour cet utilisateur seul
                if (shared->Id < 0) throw new OutOfMemoryException("Mémoire partagée refusée.");
                shared->Data = image->Data = (byte*)shmat(shared->Id, 0, 0);
                XShmAttach(x.display, shared);
                XSync(x.display, 0);
                shmctl(shared->Id, 0, 0); // rendue dès que plus personne ne la lit, même si CROW est tué
            }
            return XShmGetImage(x.display, source, image, left, top, nuint.MaxValue) != 0;
        }

        void Free()
        {
            if (image == null) return;
            XShmDetach(x.display, shared);
            XSync(x.display, 0);
            shmdt((nint)image->Data);
            XDestroyImage((nint)image);
            image = null;
        }

        void DrawArrow(SKCanvas canvas, SKSamplingOptions smooth)
        {
            var shot = XFixesGetCursorImage(x.display);
            if (shot == null) return;
            try
            {
                if (arrow is null || serial != shot->Serial)
                {
                    var pixels = new uint[shot->Width * shot->Height];
                    for (int i = 0; i < pixels.Length; i++) pixels[i] = (uint)shot->Pixels[i];
                    arrow?.Dispose();
                    (arrow, serial) = (SKImage.FromPixelCopy(new SKImageInfo(shot->Width, shot->Height, SKColorType.Bgra8888, SKAlphaType.Premul), MemoryMarshal.AsBytes(pixels.AsSpan())), shot->Serial);
                }
                if (window == 0 || Aims(shot->X, shot->Y).Inside) canvas.DrawImage(arrow, shot->X - shot->HotX - Content.X, shot->Y - shot->HotY - Content.Y, smooth);
            }
            finally { XFree((nint)shot); }
        }

        public (bool Inside, bool Typing) Aims(int px, int py)
        {
            if (!Content.Contains(px, py)) return (false, window == 0 || x.Active() == window);
            return window == 0 ? (true, true) : (x.Over() == frame, x.Active() == window);
        }

        public void Dispose()
        {
            Free();
            if (pixmap != 0) XFreePixmap(x.display, pixmap);
            arrow?.Dispose();
            NativeMemory.Free(shared);
            x.Dispose();
        }
    }

    /// <summary>La fenêtre de premier niveau qui porte celle-ci.</summary>
    nuint FrameOf(nuint window)
    {
        while (true)
        {
            nuint top, parent;
            nuint* children;
            uint count;
            if (XQueryTree(display, window, &top, &parent, &children, &count) == 0) return window;
            if (children != null) XFree((nint)children);
            if (parent == root || parent == 0) return window;
            window = parent;
        }
    }

    /// <summary>Fenêtre de premier niveau sous la souris.</summary>
    nuint Over()
    {
        nuint top, child;
        int a, b, c, d;
        uint keys;
        return XQueryPointer(display, root, &top, &child, &a, &b, &c, &d, &keys) != 0 ? child : 0;
    }

    // ponytail: un appui plus court qu'une image n'est pas vu ; les événements bruts de XInput le donneraient, mais avec toute la frappe.
    /// <summary>Souris et touches, pour les marques de la vidéo (OVL-06, OVL-07). Lues une fois par image, au moment où l'on demande le pointeur.</summary>
    public InputSource Inputs()
    {
        var codes = new Dictionary<VIRTUAL_KEY, byte>();
        var down = new byte[32];
        uint held = 0;
        return new(key => (IsDown(key), false), () =>
        {
            nuint a, b;
            int px, py, c, d;
            uint keys;
            if (XQueryPointer(display, root, &a, &b, &px, &py, &c, &d, &keys) == 0) return default;
            held = keys;
            fixed (byte* p = down) XQueryKeymap(display, p);
            return (px, py);
        });

        bool IsDown(VIRTUAL_KEY key)
        {
            uint mask = key switch
            {
                VIRTUAL_KEY.VK_LBUTTON => 0x100, VIRTUAL_KEY.VK_MBUTTON => 0x200, VIRTUAL_KEY.VK_RBUTTON => 0x400,
                VIRTUAL_KEY.VK_SHIFT => 1, VIRTUAL_KEY.VK_CONTROL => 4, VIRTUAL_KEY.VK_LMENU => 8, VIRTUAL_KEY.VK_LWIN => 0x40, VIRTUAL_KEY.VK_RMENU => 0x80, // AltGr
                _ => 0,
            };
            if (mask != 0) return (held & mask) != 0;
            if (!codes.TryGetValue(key, out byte code)) codes[key] = code = X11Keys.Symbol(System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)key)) is > 0 and var symbol ? XKeysymToKeycode(display, symbol) : (byte)0;
            return code != 0 && (down[code >> 3] >> (code & 7) & 1) != 0;
        }
    }

    /// <summary>Bandes du cadre de la vidéo, au-dessus de tout : le bureau ne les place ni ne les compte, et la souris passe au travers.</summary>
    public sealed class Bands : IDisposable
    {
        readonly X11 x = new();
        readonly List<nuint> all = [], cores = [];

        public Bands(IEnumerable<PixelRect> places)
        {
            var set = stackalloc nuint[14]; // XSetWindowAttributes
            new Span<nuint>(set, 14).Clear();
            (set[1], *(int*)(set + 11)) = (0x15181E, 1); // fond d'encre ; hors du gestionnaire de fenêtres
            foreach (var r in places)
            {
                nuint band = XCreateWindow(x.display, x.root, r.X, r.Y, (uint)r.Width, (uint)r.Height, 0, 0, 1, 0, 2 | 0x200, set);
                cores.Add(XCreateWindow(x.display, band, 1, 1, (uint)Math.Max(1, r.Width - 2), (uint)Math.Max(1, r.Height - 2), 0, 0, 1, 0, 2, set));
                all.Add(band);
                XMapWindow(x.display, cores[^1]);
                x.Pass(band, true);
                XMapRaised(x.display, band);
            }
            Paint(0xFFB000);
        }

        public void Paint(uint color)
        {
            foreach (nuint core in cores) { XSetWindowBackground(x.display, core, color); XClearWindow(x.display, core); }
            XSync(x.display, 0);
        }

        public void Dispose()
        {
            if (all.Count == 0) return;
            foreach (nuint band in all) XDestroyWindow(x.display, band);
            all.Clear();
            cores.Clear();
            x.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Shared { public nuint Segment; public int Id; public byte* Data; public int ReadOnly; }

    const string Shm = "libXext.so.6", Composite = "libXcomposite.so.1";
    [LibraryImport(Shm)] private static partial int XShmQueryExtension(nint display);
    [LibraryImport(Shm)] private static partial nint XShmCreateImage(nint display, nint visual, uint depth, int format, byte* data, Shared* info, uint width, uint height);
    [LibraryImport(Shm)] private static partial int XShmAttach(nint display, Shared* info);
    [LibraryImport(Shm)] private static partial int XShmDetach(nint display, Shared* info);
    [LibraryImport(Shm)] private static partial int XShmGetImage(nint display, nuint drawable, Image* image, int x, int y, nuint planes);
    [LibraryImport("libc")] private static partial int shmget(int key, nuint size, int flags);
    [LibraryImport("libc")] private static partial nint shmat(int id, nint at, int flags);
    [LibraryImport("libc")] private static partial int shmdt(nint at);
    [LibraryImport("libc")] private static partial int shmctl(int id, int command, nint to);
    [LibraryImport(Composite)] private static partial void XCompositeRedirectWindow(nint display, nuint window, int update);
    [LibraryImport(Composite)] private static partial nuint XCompositeNameWindowPixmap(nint display, nuint window);
    [LibraryImport(Lib)] private static partial int XFreePixmap(nint display, nuint pixmap);
    [LibraryImport(Lib)] private static partial int XQueryTree(nint display, nuint window, nuint* root, nuint* parent, nuint** children, uint* count);
    [LibraryImport(Lib)] private static partial int XQueryKeymap(nint display, byte* keys);
    [LibraryImport(Lib)] private static partial byte XKeysymToKeycode(nint display, nuint symbol);
    [LibraryImport(Lib)] private static partial nuint XCreateWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint border, int depth, uint kind, nint visual, nuint mask, nuint* attributes);
    [LibraryImport(Lib)] private static partial int XDestroyWindow(nint display, nuint window);
    [LibraryImport(Lib)] private static partial int XMapWindow(nint display, nuint window);
    [LibraryImport(Lib)] private static partial int XMapRaised(nint display, nuint window);
    [LibraryImport(Lib)] private static partial int XSetWindowBackground(nint display, nuint window, nuint pixel);
    [LibraryImport(Lib)] private static partial int XClearWindow(nint display, nuint window);
}
