using System.Windows;
using System.Windows.Media.Imaging;
using Crow.Record;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Capture;

/// <param name="At">Le clic, en pixels de l'image.</param>
/// <param name="Target">Nom du bouton, du menu ou du champ cliqué ; null s'il n'en donne pas.</param>
/// <param name="Right">Bouton droit.</param>
sealed record StepShot(BitmapSource Image, Point At, string? Target, bool Right);

/// <summary>Une image à chaque clic (CAP-20). Les boutons sont lus comme pour une vidéo, sans hook ; le clavier ne l'est jamais.</summary>
/// <param name="taken">Reçoit chaque étape, hors du fil d'interface.</param>
/// <param name="aim">Ce qui est montré pour un clic à cet endroit ; null : un clic à ne pas retenir.</param>
/// <param name="name">Nom de l'élément à cet endroit.</param>
sealed class StepRecorder(Action<StepShot> taken, Func<PixelRect, BitmapSource> shoot, InputSource? source = null, Func<(int X, int Y), PixelRect?>? aim = null, Func<(int X, int Y), string?>? name = null) : IDisposable
{
    static readonly TimeSpan DoubleClick = TimeSpan.FromMilliseconds(500), NameLimit = TimeSpan.FromMilliseconds(500);
    readonly InputSource source = source ?? InputSource.Windows;
    readonly Func<(int X, int Y), PixelRect?> aim = aim ?? ShownAt;
    readonly Func<(int X, int Y), string?> name = name ?? ElementFinder.NameAt;
    readonly bool[] held = [true, true]; // le clic qui a lancé l'enregistrement ne compte pas
    (TimeSpan Time, (int X, int Y) At) last = (-DoubleClick, default);
    Thread? thread;
    volatile bool stop;

    public void Start()
    {
        thread = new Thread(() =>
        {
            long start = Environment.TickCount64;
            while (!stop)
            {
                try { Look(TimeSpan.FromMilliseconds(Environment.TickCount64 - start)); }
                catch (Exception e) { Log.Error("Étape de guide", e); }
                Thread.Sleep(8);
            }
        }) { IsBackground = true, Name = "Étapes" };
        thread.Start();
    }

    /// <summary>Un relevé des boutons.</summary>
    internal void Look(TimeSpan now)
    {
        bool swapped = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_SWAPBUTTON) != 0; // souris de gaucher
        for (int i = 0; i < 2; i++)
        {
            var (down, pressed) = source.Key(i == 0 ? VIRTUAL_KEY.VK_LBUTTON : VIRTUAL_KEY.VK_RBUTTON);
            bool click = (down || pressed) && !held[i];
            held[i] = down;
            if (!click) continue;
            var at = source.Pointer();
            bool again = now - last.Time < DoubleClick && Math.Abs(at.X - last.At.X) + Math.Abs(at.Y - last.At.Y) < 8; // un double-clic est une seule étape
            last = (now, at);
            if (again || aim(at) is not { IsEmpty: false } zone) continue;
            var target = Task.Run(() => name(at)); // avant que le clic n'ait fermé le menu
            var image = shoot(zone);
            taken(new(image, new(at.X - zone.X, at.Y - zone.Y), target.Wait(NameLimit) ? target.Result : null, Right: (i == 1) != swapped));
        }
    }

    /// <summary>Fenêtre cliquée, avec celle d'où vient un menu ; sur le bureau ou la barre des tâches, l'écran. null pour une fenêtre de CROW.</summary>
    static unsafe PixelRect? ShownAt((int X, int Y) at)
    {
        var window = PInvoke.GetAncestor(PInvoke.WindowFromPoint(new(at.X, at.Y)), GET_ANCESTOR_FLAGS.GA_ROOT);
        uint owner, front;
        if (PInvoke.GetWindowThreadProcessId(window, &owner) == 0 || owner == Environment.ProcessId) return null;
        var screen = Displays.All().First(d => d.Bounds.Contains(at.X, at.Y)).Bounds;
        char* type = stackalloc char[32];
        if (new ReadOnlySpan<char>(type, PInvoke.GetClassName(window, type, 32)) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return screen;
        var zone = WindowSnapshot.Bounds(window);
        var active = PInvoke.GetForegroundWindow();
        if (active != window && PInvoke.GetWindowThreadProcessId(active, &front) != 0 && front == owner) zone = zone.Union(WindowSnapshot.Bounds(active));
        return zone.Intersect(screen);
    }

    /// <summary>Attend l'étape en cours : la capture n'est plus employée ensuite.</summary>
    public void Dispose() { stop = true; thread?.Join(); }
}
