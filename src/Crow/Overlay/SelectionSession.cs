using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Crow.Overlay;

/// <summary>Fige les écrans, affiche le sélecteur sur chacun et rend la zone choisie.</summary>
sealed class SelectionSession(Action<BitmapSource, CaptureIssue> selected) : IDisposable
{
    readonly ScreenCapturer capturer = new();
    readonly Dictionary<string, SelectionWindow> windows = []; // par écran, gardées d'une capture à l'autre
    FrozenDesktop? desktop;
    bool busy;
    HWND previous; // rend le clavier à l'application d'avant, à la fermeture
    SelectionCursor? cursor;
    IReadOnlyList<WindowInfo> visible = []; // fenêtres au moment du gel
    string hint = "";
    readonly HashSet<(int X, int Y)> keyed = []; // positions données au pointeur par le clavier, depuis le dernier vrai mouvement

    /// <summary>Fenêtres créées et périphérique préparé, sans aucune capture.</summary>
    public void Prepare()
    {
        foreach (var d in Displays.All()) WindowFor(d.Name);
        Task.Run(capturer.Prepare).ContinueWith(t => Log.Error("Préparation de la capture", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Sans effet si le sélecteur est déjà ouvert.</summary>
    /// <param name="last">Refaire la dernière zone sans rien afficher ; le sélecteur ne s'ouvre que si elle n'est plus visible.</param>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refuse toute capture.</exception>
    public async Task Open(bool last = false)
    {
        if (busy) return;
        busy = true;
        try
        {
            var watch = Stopwatch.StartNew();
            previous = PInvoke.GetForegroundWindow();
            (visible, desktop) = await Task.Run(() =>
            {
                var (windows, frozen) = (WindowSnapshot.Take(), capturer.Freeze());
                if (!last) Parallel.ForEach(frozen.Screens, s => _ = s.Image); // ici plutôt que sur le fil d'interface, un écran après l'autre
                return (windows, frozen);
            });
            long frozen = watch.ElapsedMilliseconds;
            if (last && LastZone is { } zone) { Finish(zone); return; }
            hint = last ? NoLastZone : Strings.SelectorHint;
            foreach (var screen in desktop.Screens) WindowFor(screen.Display.Name).Open(screen);
            PInvoke.GetCursorPos(out var mouse);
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
            case Key.E or Key.T or Key.D when cursor.Dragging: return true;
            case Key.E: Finish(ScreenAt(cursor.At)); return true;
            case Key.T: Finish(desktop!.Bounds); return true;
            case Key.D:
                if (LastZone is { } zone) { Finish(zone); return true; }
                hint = NoLastZone;
                Refresh();
                return true;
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

    void Refresh()
    {
        if (cursor is null || desktop is null) return;
        foreach (var w in windows.Values) w.ShowSelection(desktop, cursor.At, cursor.Selection, cursor.Drawing ? null : hint, LastZone is not null);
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
        Finish(zone);
        if (zone != App.Settings.LastRegion) App.Update(App.Settings with { LastRegion = zone });
    }

    void Finish(PixelRect zone)
    {
        Log.Info($"Zone {zone.Width} × {zone.Height}");
        var (image, windows) = (desktop!.Crop(zone), visible);
        Close(giveBack: false); // l'éditeur prend la suite
        selected(image, CaptureDiagnostics.Check(image, zone, windows));
    }

    /// <param name="giveBack">Rendre le clavier à l'application d'avant.</param>
    internal void Close(bool giveBack = true)
    {
        cursor = null;
        visible = [];
        keyed.Clear();
        foreach (var w in windows.Values) w.Clear();
        if (giveBack && desktop is not null && !previous.IsNull) PInvoke.SetForegroundWindow(previous);
        desktop?.Dispose();
        desktop = null;
        busy = false;
        // Au repos, le périphérique graphique et les images d'affichage pèseraient environ 170 Mo de plus (NFR-02) ;
        // recréer le périphérique ne coûte qu'une dizaine de millisecondes à l'appui suivant.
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
