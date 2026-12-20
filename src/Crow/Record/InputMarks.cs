using System.Windows.Input;
using Crow.Trigger;
using Windows.Win32.UI.Input.KeyboardAndMouse;
#if WINDOWS
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;
#endif

namespace Crow.Record;

/// <summary>État de la souris et du clavier, lu à chaque image : ni hook, ni suite de frappes. Remplaçable dans les tests.</summary>
/// <param name="Key">Enfoncée maintenant ; enfoncée depuis la lecture précédente, même relâchée entre-temps.</param>
/// <param name="Pointer">En pixels du bureau.</param>
sealed record InputSource(Func<VIRTUAL_KEY, (bool Down, bool Pressed)> Key, Func<(int X, int Y)> Pointer)
{
#if WINDOWS
    public static readonly InputSource Windows = new(
        key => PInvoke.GetAsyncKeyState((int)key) is var s ? (s < 0, (s & 1) != 0) : default,
        () => PInvoke.GetCursorPos(out var p) ? (p.X, p.Y) : default);
#endif
}

/// <param name="Main">Bouton principal : un disque ; les autres, un anneau.</param>
/// <param name="Size">1 tant que le bouton est enfoncé, puis davantage.</param>
readonly record struct ClickMark(bool Main, double X, double Y, double Size, double Opacity);

/// <summary>Clics et raccourcis à montrer dans la vidéo (OVL-06, OVL-07). Le texte tapé n'est jamais retenu : sans Ctrl, Alt ou Win, seules les touches de fonction sont lues.</summary>
/// <param name="own">Raccourci de CROW qui suspend la vidéo : il resterait affiché à la reprise.</param>
sealed class InputMarks(bool clicks, bool keys, InputSource source, Hotkey? own = null)
{
    static readonly TimeSpan ClickEnd = TimeSpan.FromMilliseconds(350), KeysStay = TimeSpan.FromMilliseconds(1300), KeysEnd = TimeSpan.FromMilliseconds(200);
    static readonly VIRTUAL_KEY[] Functions = Range(VIRTUAL_KEY.VK_F1, VIRTUAL_KEY.VK_F24);
    static readonly VIRTUAL_KEY[] Others = [VIRTUAL_KEY.VK_BACK, VIRTUAL_KEY.VK_TAB, VIRTUAL_KEY.VK_RETURN, VIRTUAL_KEY.VK_ESCAPE, .. Range(VIRTUAL_KEY.VK_SPACE, VIRTUAL_KEY.VK_DOWN), VIRTUAL_KEY.VK_INSERT, VIRTUAL_KEY.VK_DELETE,
        .. Range(VIRTUAL_KEY.VK_0, VIRTUAL_KEY.VK_9), .. Range(VIRTUAL_KEY.VK_A, VIRTUAL_KEY.VK_Z), .. Range(VIRTUAL_KEY.VK_NUMPAD0, VIRTUAL_KEY.VK_DIVIDE), .. Range(VIRTUAL_KEY.VK_OEM_1, VIRTUAL_KEY.VK_OEM_3), .. Range(VIRTUAL_KEY.VK_OEM_4, VIRTUAL_KEY.VK_OEM_8), VIRTUAL_KEY.VK_OEM_102];
    static VIRTUAL_KEY[] Range(VIRTUAL_KEY from, VIRTUAL_KEY to) => [.. Enumerable.Range((int)from, to - from + 1).Select(k => (VIRTUAL_KEY)k)];

    sealed class Click { public bool Main; public double X, Y; public TimeSpan? Up; }

    readonly List<(long Time, int X, int Y)> path = []; // où était le pointeur, depuis une seconde
    readonly Click?[] held = new Click?[3];
    readonly List<Click> all = [];
    readonly HashSet<VIRTUAL_KEY> down = [];
    bool read, combined; // à l'image précédente : clavier lu, avec Ctrl, Alt ou Win
    VIRTUAL_KEY last;
    string text = "";
    int count;
    TimeSpan until;

    public bool ShowsClicks => clicks;

    /// <summary>Retient où est le pointeur.</summary>
    public (int X, int Y) Follow(long now)
    {
        var (x, y) = source.Pointer();
        path.RemoveAll(p => p.Time < now - TimeSpan.TicksPerSecond);
        path.Add((now, x, y));
        return (x, y);
    }

    /// <summary>Où était le pointeur à cet instant : l'image d'un écran a toujours un peu de retard, et la marque s'écarterait du pointeur filmé.</summary>
    public (double X, double Y) PointerAt(long time)
    {
        int i = path.FindIndex(p => p.Time >= time);
        if (i <= 0) return i == 0 ? (path[0].X, path[0].Y) : (path[^1].X, path[^1].Y);
        var (a, b) = (path[i - 1], path[i]);
        double t = (double)(time - a.Time) / (b.Time - a.Time);
        return (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    /// <param name="at">Place de l'image dans la vidéo.</param>
    /// <param name="pointer">null s'il est hors de ce qui est filmé.</param>
    /// <param name="typing">Le clavier va à ce qui est filmé.</param>
    /// <param name="resumed">Première image, ou première après une pause : ce qui a été pressé avant ne compte pas.</param>
    public void Read(TimeSpan at, (double X, double Y)? pointer, bool typing, bool resumed)
    {
        if (clicks) ReadClicks(at, pointer, resumed);
        if (keys) ReadKeys(at, typing, resumed);
    }

    void ReadClicks(TimeSpan at, (double X, double Y)? pointer, bool resumed)
    {
        all.RemoveAll(c => c.Up + ClickEnd <= at);
        foreach (var (i, button) in new[] { VIRTUAL_KEY.VK_LBUTTON, VIRTUAL_KEY.VK_RBUTTON, VIRTUAL_KEY.VK_MBUTTON }.Index())
        {
            var (isDown, pressed) = source.Key(button);
            if (held[i] is null && (isDown || pressed) && !resumed && !ignored[i] && pointer is not null) all.Add(held[i] = new Click { Main = i == (Swapped ? 1 : 0) });
            ignored[i] = isDown && held[i] is null; // enfoncé ailleurs, ou avant : entrer dans la zone n'est pas un clic
            if (held[i] is not { } click) continue;
            if (pointer is var (x, y)) (click.X, click.Y) = (x, y);
            if (isDown && pointer is not null) continue;
            click.Up = at;
            held[i] = null;
            ignored[i] = isDown;
        }
    }
    readonly bool[] ignored = new bool[3];

#if WINDOWS
    internal static bool Swapped => PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_SWAPBUTTON) != 0; // souris de gaucher
#else
    internal const bool Swapped = false; // X11 donne les boutons déjà échangés
#endif

    void ReadKeys(TimeSpan at, bool typing, bool resumed)
    {
        bool known = read && !resumed, before = known && combined;
        (read, combined) = (typing, false);
        if (!typing) return;
        bool Down(VIRTUAL_KEY key) => source.Key(key).Down;
        if (Down(VIRTUAL_KEY.VK_RMENU)) return; // AltGr écrit un caractère : @, #, €
        var modifiers = (Down(VIRTUAL_KEY.VK_CONTROL) ? ModifierKeys.Control : 0) | (Down(VIRTUAL_KEY.VK_SHIFT) ? ModifierKeys.Shift : 0) | (Down(VIRTUAL_KEY.VK_LMENU) ? ModifierKeys.Alt : 0)
            | (Down(VIRTUAL_KEY.VK_LWIN) || Down(VIRTUAL_KEY.VK_RWIN) ? ModifierKeys.Windows : 0);
        combined = (modifiers & ~ModifierKeys.Shift) != 0;
        foreach (var key in combined ? [.. Functions, .. Others] : Functions)
        {
            if (!Down(key)) { down.Remove(key); continue; }
            bool function = key is >= VIRTUAL_KEY.VK_F1 and <= VIRTUAL_KEY.VK_F24;
            // Une lettre déjà enfoncée quand Ctrl arrive faisait partie du texte.
            if (down.Add(key) && (function ? known : before) && !IsCharacter(key, modifiers) && new Hotkey(modifiers, KeyInterop.KeyFromVirtualKey((int)key)) is var pressed && pressed != own) Show(key, pressed.Display(), at);
            if (key == last) until = at + KeysStay;
        }
    }

    /// <summary>Alt et le pavé numérique écrivent un caractère par son code ; Ctrl+Alt vaut AltGr sur les chiffres et la ponctuation.</summary>
    static bool IsCharacter(VIRTUAL_KEY key, ModifierKeys modifiers) => (modifiers & ~ModifierKeys.Shift) switch
    {
        ModifierKeys.Alt => key is >= VIRTUAL_KEY.VK_NUMPAD0 and <= VIRTUAL_KEY.VK_DIVIDE,
        ModifierKeys.Alt | ModifierKeys.Control => key is >= VIRTUAL_KEY.VK_0 and <= VIRTUAL_KEY.VK_9 or >= VIRTUAL_KEY.VK_OEM_1,
        _ => false,
    };

    void Show(VIRTUAL_KEY key, string name, TimeSpan at)
    {
        count = name == text && at < until ? count + 1 : 1;
        (last, text, until) = (key, name, at + KeysStay);
    }

    public IEnumerable<ClickMark> Clicks(TimeSpan at) => all.Select(c =>
    {
        double gone = c.Up is { } up ? Math.Clamp((at - up) / ClickEnd, 0, 1) : 0;
        return new ClickMark(c.Main, c.X, c.Y, 1 + 0.6 * gone, 1 - gone);
    });

    /// <summary>Dernier raccourci, ou null s'il n'y a plus rien à montrer.</summary>
    public (string Text, double Opacity)? Keys(TimeSpan at) => count == 0 || at >= until ? null : (count > 1 ? $"{text}  ×{count}" : text, Math.Min(1, (until - at) / KeysEnd));
}
