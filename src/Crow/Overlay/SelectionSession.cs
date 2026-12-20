using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Crow.Overlay;

enum CaptureKind { Zone, Screen, AllScreens, LastZone }

/// <summary>Fige les écrans, affiche le sélecteur sur chacun et rend la zone choisie.</summary>
/// <param name="selected">Image prise, et où l'épingler si c'est demandé.</param>
/// <param name="film">Ce qu'il faut filmer est choisi.</param>
/// <param name="delayed">Le rouvrir après ce nombre de secondes.</param>
sealed class SelectionSession(Action<BitmapSource, Pointer?, CaptureIssue, PixelRect?> selected, Action<RecordTarget> film, Action cancelled, Action<int> delayed) : IDisposable
{
    readonly ScreenCapturer capturer = new();
    readonly Dictionary<string, SelectionWindow> windows = []; // par écran, gardées d'une capture à l'autre
    FrozenDesktop? desktop;
    bool busy;
    HWND previous; // rend le clavier à l'application d'avant, à la fermeture
    SelectionCursor? cursor;
    IReadOnlyList<WindowInfo> visible = []; // fenêtres au moment du gel
    (PixelRect Place, BitmapSource Image)? pointer; // celui de la souris, au moment de la demande
    string hint = "";
    readonly HashSet<(int X, int Y)> keyed = []; // positions données au pointeur par le clavier, depuis le dernier vrai mouvement

    public bool IsOpen => busy;

    /// <summary>Choisir ce qu'il faut filmer, et non photographier.</summary>
    public bool Filming { get; private set; }

    /// <summary>Épingler l'image au lieu de l'ouvrir dans l'éditeur.</summary>
    public bool Pinning { get; private set; }

    /// <summary>Fenêtres créées et périphérique préparé, sans aucune capture.</summary>
    public void Prepare()
    {
        foreach (var d in Displays.All()) WindowFor(d.Name);
        Task.Run(capturer.Prepare).ContinueWith(t => Log.Error("Préparation de la capture", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Sans effet si le sélecteur est déjà ouvert.</summary>
    /// <param name="mode">Sauf <see cref="CaptureKind.Zone"/>, la capture se fait sans rien afficher ; le sélecteur ne s'ouvre que si la dernière zone n'est plus visible.</param>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refuse toute capture.</exception>
    public async Task Open(CaptureKind mode, bool filming = false)
    {
        if (busy) { if (filming) Film(true); return; }
        (busy, Filming, Pinning) = (true, filming, false);
        try
        {
            var watch = Stopwatch.StartNew();
            var shot = PointerShot.Take(); // avant tout : le sélecteur le remplacerait par sa croix
            previous = PInvoke.GetForegroundWindow();
            var windowsNow = Task.Run(WindowSnapshot.Take);
            desktop = await Task.Run(() => capturer.Freeze(forDisplay: mode == CaptureKind.Zone));
            visible = await windowsNow;
            pointer = shot is null ? null : (shot.Place, shot.Over(desktop));
            long frozen = watch.ElapsedMilliseconds;
            PInvoke.GetCursorPos(out var mouse);
            PixelRect? direct = mode switch { CaptureKind.Screen => ScreenAt((mouse.X, mouse.Y)), CaptureKind.AllScreens => desktop.Bounds, CaptureKind.LastZone => LastZone, _ => null };
            if (direct is { } zone) { Finish(zone); return; }
            bool last = mode == CaptureKind.LastZone;
            hint = last ? NoLastZone : "";
            if (last) foreach (var screen in desktop.Screens) screen.PrepareImages();
            foreach (var screen in desktop.Screens) WindowFor(screen.Display.Name).Open(screen, pointer);
            PInvoke.GetCursorPos(out mouse);
            cursor = new SelectionCursor([.. desktop.Screens.Select(s => s.Display.Bounds)], (mouse.X, mouse.Y), Under);
            Refresh();
            var under = desktop.Screens.First(s => s.Display.Bounds.Contains(cursor.At.X, cursor.At.Y));
            Foreground.Take(windows[under.Display.Name]);
            Log.Info($"Sélecteur : écrans figés en {frozen} ms, affichés en {watch.ElapsedMilliseconds} ms");
        }
        catch
        {
            Close();
            throw;
        }
    }

    SelectionWindow WindowFor(string display)
    {
        if (!windows.TryGetValue(display, out var w)) windows[display] = w = new SelectionWindow(this);
        return w;
    }

    internal void Press((int X, int Y) at) { cursor?.Press(at); Refresh(); }

    internal void MoveTo((int X, int Y) at)
    {
        // Écho en retard d'un déplacement au clavier : il annulerait les flèches pressées depuis. GetCursorPos a le même retard et ne peut pas trancher.
        if (keyed.Contains(at)) return;
        keyed.Clear();
        cursor?.To(at);
        Refresh();
    }

    internal void Release((int X, int Y) at, bool adjust)
    {
        if (cursor?.Release(at, adjust) == true) FinishSelection(); else Refresh();
    }

    /// <summary>Touches du sélecteur, quel que soit l'écran qui a le clavier.</summary>
    /// <returns>Vrai si la touche a servi.</returns>
    internal bool Press(Key key, int step)
    {
        if (cursor is null) return false;
        var from = cursor.At;
        switch (key)
        {
            case Key.Escape: Close(); return true;
            case Key.Enter: if (cursor.Confirm()) FinishSelection(); else Refresh(); return true;
            case Key.E or Key.T or Key.D or Key.Z or Key.F when cursor.Dragging: return true;
            case Key.E: Finish(ScreenAt(cursor.At)); return true;
            case Key.T: Finish(desktop!.Bounds); return true;
            case Key.D:
                if (LastZone is { } zone) { Finish(zone); return true; }
                hint = NoLastZone;
                Refresh();
                return true;
            case Key.Z or Key.F:
                cursor.WindowsOnly = key == Key.F;
                hint = "";
                Refresh();
                return true;
            case Key.V: Film(!Filming); return true;
            case Key.A: Film(false, pin: !Pinning); return true;
            case Key.W when Filming:
                App.Update(App.Settings with { ShowWebcam = !App.Settings.ShowWebcam });
                hint = App.Settings.ShowWebcam && Task.Run(Webcam.All).Result.Count == 0 ? Strings.WebcamNone : "";
                Refresh();
                return true;
            case Key.L when Filming:
                App.Update(App.Settings with { ShowClicks = !App.Settings.ShowClicks });
                hint = "";
                Refresh();
                return true;
            case Key.K when Filming:
                App.Update(App.Settings with { ShowKeys = !App.Settings.ShowKeys });
                hint = "";
                Refresh();
                return true;
            case Key.P when Filming && App.Settings.ShowClicks: // le pointeur va avec ses clics
                hint = Strings.PointerWithClicks;
                Refresh();
                return true;
            case Key.P:
                App.Update(App.Settings with { ShowPointer = !App.Settings.ShowPointer });
                hint = App.Settings.ShowPointer && pointer is null ? Strings.PointerNone : "";
                Refresh();
                return true;
            case Key.S when Filming:
                App.Update(App.Settings with { RecordSound = !App.Settings.RecordSound });
                hint = "";
                Refresh();
                return true;
            case Key.C when Filming:
                App.Update(App.Settings with { RecordMicrophone = !App.Settings.RecordMicrophone });
                hint = App.Settings.RecordMicrophone && !SoundSource.HasMicrophone ? Strings.MicrophoneNone : "";
                Refresh();
                return true;
            case Key.M: App.Update(App.Settings with { ShowMagnifier = !App.Settings.ShowMagnifier }); Refresh(); return true;
            case Key.Left: cursor.Move(-step, 0); break;
            case Key.Right: cursor.Move(step, 0); break;
            case Key.Up: cursor.Move(0, -step); break;
            case Key.Down: cursor.Move(0, step); break;
            case Key.Tab: cursor.SwapCorners(); break;
            default: return false;
        }
        keyed.UnionWith([from, cursor.At]);
        PInvoke.SetCursorPos(cursor.At.X, cursor.At.Y); // le pointeur suit : la souris peut reprendre de là
        Refresh();
        return true;
    }

    /// <summary>Passe de la photo à la vidéo ou à l'épingle, ou l'inverse. Une seule vidéo à la fois.</summary>
    internal void Film(bool on, bool pin = false)
    {
        if (cursor is null || cursor.Dragging || (on && App.IsFilming)) return;
        (Filming, Pinning) = (on, pin);
        hint = "";
        Refresh();
    }

    void Refresh()
    {
        if (cursor is null || desktop is null) return;
        foreach (var w in windows.Values) w.ShowSelection(desktop, cursor.At, cursor.Selection, cursor.Drawing && !cursor.Dragging, cursor.Drawing ? null : hint, LastZone is not null, cursor.WindowsOnly);
    }

    static string NoLastZone => App.Settings.LastRegion is null ? Strings.NoLastRegion : Strings.LastRegionHidden;

    /// <summary>null si aucune zone n'a été prise, ou si elle dépasse des écrans actuels.</summary>
    PixelRect? LastZone => App.Settings.LastRegion is { IsEmpty: false } zone && desktop is not null && desktop.Bounds.Intersect(zone) == zone
        && desktop.Screens.Any(s => !s.Display.Bounds.Intersect(zone).IsEmpty) ? zone : null;

    PixelRect ScreenAt((int X, int Y) at) => desktop!.Screens.First(s => s.Display.Bounds.Contains(at.X, at.Y)).Display.Bounds;

    /// <summary>Fenêtre sous ce point, réduite à sa partie à l'écran ; sur le bureau, l'écran entier.</summary>
    PixelRect Under((int X, int Y) at) => WindowSnapshot.At(visible, at) is { } w ? w.Bounds.Intersect(desktop!.Bounds) : ScreenAt(at);

    void FinishSelection()
    {
        var zone = cursor!.Selection;
        Finish(zone, cursor.Picked is { } at ? WindowSnapshot.At(visible, at) : null);
        if (zone != App.Settings.LastRegion) App.Update(App.Settings with { LastRegion = zone });
    }

    /// <param name="window">Fenêtre choisie d'un clic : une vidéo la suit.</param>
    void Finish(PixelRect zone, WindowInfo? window = null)
    {
        Log.Info($"Zone {zone.Width} × {zone.Height}");
        if (Filming) { Close(chosen: true); film(new(zone, window?.Handle ?? 0)); return; }
        var (image, windows) = (desktop!.Crop(zone), visible);
        var drawn = App.Settings.ShowPointer && pointer is var (p, look) && !p.Intersect(zone).IsEmpty
            ? new Pointer(new(p.X - zone.X, p.Y - zone.Y), new(p.Right - zone.X, p.Bottom - zone.Y), ImageExporter.Png(look)) { Style = new(default, 0) } : null;
        PixelRect? pinAt = Pinning ? zone : null;
        Close(chosen: !Pinning); // l'éditeur prend la suite ; avec une épingle, l'application d'avant retrouve le clavier
        selected(image, drawn, CaptureDiagnostics.Check(image, zone, windows), pinAt);
    }

    /// <param name="chosen">Faux si l'utilisateur renonce : le clavier revient à l'application d'avant.</param>
    /// <param name="delay">Le rouvrir après ce nombre de secondes ; 0 : non.</param>
    internal void Close(bool chosen = false, int delay = 0)
    {
        cursor = null;
        visible = [];
        pointer = null;
        keyed.Clear();
        if (!chosen) // avant de cacher le sélecteur : sinon, Windows choisirait lui-même la fenêtre suivante et la ferait passer devant les autres
        {
            if (desktop is not null && !previous.IsNull) PInvoke.SetForegroundWindow(previous);
            if (delay == 0) cancelled();
        }
        foreach (var w in windows.Values) w.Clear();
        desktop?.Dispose();
        desktop = null;
        busy = false;
        if (delay > 0) delayed(delay);
        // Au repos, la mémoire graphique et les images d'affichage pèseraient environ 170 Mo de plus (NFR-02).
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (busy) return;
            capturer.Release();
            App.FreeImages();
        });
    }

    public void Dispose()
    {
        Close();
        foreach (var w in windows.Values) w.Close();
        capturer.Dispose();
    }
}
