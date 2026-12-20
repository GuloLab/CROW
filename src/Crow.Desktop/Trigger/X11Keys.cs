using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace Crow.Trigger;

/// <summary>Touches prises dans toutes les applications d'un bureau X11. CROW ne reçoit que celles-là, jamais le reste du clavier. Le serveur les rend quand CROW s'arrête, même brutalement.</summary>
sealed unsafe partial class X11Keys
{
    const uint Shift = 1, CapsLock = 2, Control = 4, Alt = 8, NumLock = 0x10, Super = 0x40;
    static readonly uint[] Locks = [0, CapsLock, NumLock, CapsLock | NumLock]; // X11 distingue une touche selon ces voyants

    readonly nint display;
    readonly nuint root;
    readonly Action<Hotkey> pressed;
    readonly Lock gate = new(); // la connexion ne sert qu'à un fil à la fois
    readonly Dictionary<(uint Code, uint State), Hotkey> taken = [];
    uint down; // touche maintenue : sa répétition ne compte pas
    static nint ours;
    static bool refused;
    static delegate* unmanaged[Cdecl]<nint, nint, int> previous;

    /// <param name="pressed">Appelé hors du fil de l'interface.</param>
    public X11Keys(Action<Hotkey> pressed)
    {
        this.pressed = pressed;
        display = XOpenDisplay(null);
        if (display == 0) throw new InvalidOperationException("Aucun bureau X11.");
        root = XDefaultRootWindow(display);
        int known;
        XkbSetDetectableAutoRepeat(display, 1, &known);
        new Thread(Listen) { IsBackground = true, Name = "Raccourcis" }.Start();
    }

    /// <returns>Faux si le bureau ou une autre application tient déjà cette touche, ou si le clavier ne l'a pas.</returns>
    public bool Take(Hotkey hotkey)
    {
        lock (gate)
        {
            if (Place(hotkey) is not { Code: > 0 } at || !taken.TryAdd(at, hotkey)) return false;
            (ours, refused) = (display, false);
            previous = XSetErrorHandler(&OnError);
            foreach (uint l in Locks) XGrabKey(display, (int)at.Code, at.State | l, root, 1, 1, 1);
            XSync(display, 0); // le refus arrive ici
            XSetErrorHandler(previous);
            if (refused) Free(at);
            Read();
            return !refused;
        }
    }

    public void Give(Hotkey hotkey) { lock (gate) { Free(Place(hotkey)); Read(); } }

    void Free((uint Code, uint State) at)
    {
        if (!taken.Remove(at)) return;
        foreach (uint l in Locks) XUngrabKey(display, (int)at.Code, at.State | l, root);
        XSync(display, 0);
    }

    (uint Code, uint State) Place(Hotkey h) => (Symbol(h.Key) is > 0 and var symbol ? XKeysymToKeycode(display, symbol) : 0u,
        (h.Modifiers.HasFlag(ModifierKeys.Shift) ? Shift : 0) | (h.Modifiers.HasFlag(ModifierKeys.Control) ? Control : 0) | (h.Modifiers.HasFlag(ModifierKeys.Alt) ? Alt : 0) | (h.Modifiers.HasFlag(ModifierKeys.Windows) ? Super : 0));

    /// <summary>Nom de la touche pour X11 ; 0 pour celles dont la place dépend du clavier, qu'il vaut mieux refuser que confondre.</summary>
    internal static nuint Symbol(Key key) => key switch
    {
        >= Key.F1 and <= Key.F24 => 0xFFBEu + (uint)(key - Key.F1),
        >= Key.A and <= Key.Z => 'a' + (uint)(key - Key.A),
        >= Key.D0 and <= Key.D9 => '0' + (uint)(key - Key.D0),
        >= Key.NumPad0 and <= Key.NumPad9 => 0xFFB0u + (uint)(key - Key.NumPad0),
        >= Key.Left and <= Key.Down => 0xFF51u + (uint)(key - Key.Left), // gauche, haut, droite, bas : même ordre
        Key.Snapshot => 0xFF61, Key.Insert => 0xFF63, Key.Delete => 0xFFFF, Key.Home => 0xFF50, Key.PageUp => 0xFF55, Key.PageDown => 0xFF56, Key.End => 0xFF57,
        Key.Return => 0xFF0D, Key.Escape => 0xFF1B, Key.Space => 0x20, Key.Back => 0xFF08, Key.Tab => 0xFF09, Key.Pause => 0xFF13,
        Key.Multiply => 0xFFAA, Key.Add => 0xFFAB, Key.Subtract => 0xFFAD, Key.Decimal => 0xFFAE, Key.Divide => 0xFFAF,
        _ => 0,
    };

    void Listen()
    {
        var wait = new Poll { File = XConnectionNumber(display), Events = 1 };
        while (true)
        {
            poll(&wait, 1, -1);
            lock (gate) Read();
        }
    }

    void Read()
    {
        while (XPending(display) > 0)
        {
            Event e;
            XNextEvent(display, &e);
            if (e.Type == 3 && e.Code == down) down = 0; // relâchée
            if (e.Type != 2 || e.Code == down) continue;
            down = e.Code;
            if (taken.TryGetValue((e.Code, e.State & (Shift | Control | Alt | Super)), out var hotkey)) pressed(hotkey);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnError(nint display, nint error)
    {
        if (display == ours) refused = true;
        else if (previous != null) return previous(display, error);
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Poll { public int File; public short Events, Got; }
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    struct Event { [FieldOffset(0)] public int Type; [FieldOffset(80)] public uint State; [FieldOffset(84)] public uint Code; }

    const string Lib = "libX11.so.6";
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] private static partial nint XOpenDisplay(string? name);
    [LibraryImport(Lib)] private static partial nuint XDefaultRootWindow(nint display);
    [LibraryImport(Lib)] private static partial int XConnectionNumber(nint display);
    [LibraryImport(Lib)] private static partial int XkbSetDetectableAutoRepeat(nint display, int on, int* supported);
    [LibraryImport(Lib)] private static partial byte XKeysymToKeycode(nint display, nuint symbol);
    [LibraryImport(Lib)] private static partial int XGrabKey(nint display, int code, uint modifiers, nuint window, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(Lib)] private static partial int XUngrabKey(nint display, int code, uint modifiers, nuint window);
    [LibraryImport(Lib)] private static partial int XSync(nint display, int discard);
    [LibraryImport(Lib)] private static partial int XPending(nint display);
    [LibraryImport(Lib)] private static partial int XNextEvent(nint display, Event* to);
    [LibraryImport(Lib)] private static partial delegate* unmanaged[Cdecl]<nint, nint, int> XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, nint, int> handler);
    [LibraryImport("libc")] private static partial int poll(Poll* files, nuint count, int milliseconds);
}
