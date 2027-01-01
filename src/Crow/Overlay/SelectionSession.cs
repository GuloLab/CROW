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

/// <summary>Ce que propose un clic : la zone à tracer, une fenêtre, un élément d'interface ou une zone de taille fixe.</summary>
enum Aim { Zone, Window, Element, Fixed }

/// <summary>Fige les écrans, affiche le sélecteur sur chacun et rend la zone choisie.</summary>
/// <param name="film">Ce qu'il faut filmer est choisi.</param>
/// <param name="delayed">Le rouvrir après ce nombre de secondes.</param>
sealed class SelectionSession(Action<Shot> selected, Action<RecordTarget> film, Action cancelled, Action<int> delayed) : IDisposable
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
    CaptureRequest request = new(CaptureKind.Zone);
    (PixelRect Place, (int X, int Y) At, nint Window)? element; // dernier élément trouvé
    bool searching;
    readonly HashSet<(int X, int Y)> keyed = []; // positions données au pointeur par le clavier, depuis le dernier vrai mouvement

    public bool IsOpen => busy;

    public CaptureUse Use { get; private set; }
    public Aim Aim { get; private set; }
    /// <summary>Mettre le pointeur dans l'image.</summary>
    public bool ShowPointer { get; private set; }
    /// <summary>Proportions ou taille imposées ; null : zone libre.</summary>
    public ZoneShape? Shape { get; private set; }
    public bool Filming => Use == CaptureUse.Video;

    /// <summary>Fenêtres créées et périphérique préparé, sans aucune capture.</summary>
    public void Prepare()
    {
        foreach (var d in Displays.All()) WindowFor(d.Name);
        Task.Run(capturer.Prepare).ContinueWith(t => Log.Error("Préparation de la capture", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Sans effet si le sélecteur est déjà ouvert.</summary>
    /// <param name="wanted">Zone et fenêtre se choisissent dans le sélecteur ; le reste se capture sans rien afficher, sauf si la dernière zone n'est plus visible.</param>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refuse toute capture.</exception>
    public async Task Open(CaptureRequest wanted)
    {
        if (busy) { if (wanted.Use != CaptureUse.Photo) UseFor(wanted.Use); return; }
        var mode = wanted.Kind;
        bool choose = mode is CaptureKind.Zone or CaptureKind.Window;
        (busy, request, Use, Shape, ShowPointer, element) = (true, wanted, wanted.Use, wanted.Shape, wanted.Pointer ?? App.Settings.ShowPointer, null);
        Aim = mode == CaptureKind.Window ? Aim.Window : Shape is { Fixed: true } ? Aim.Fixed : Aim.Zone;
        try
        {
            var watch = Stopwatch.StartNew();
            var shot = PointerShot.Take(); // avant tout : le sélecteur le remplacerait par sa croix
            previous = PInvoke.GetForegroundWindow();
            var windowsNow = Task.Run(WindowSnapshot.Take);
            desktop = await Task.Run(() => capturer.Freeze(forDisplay: choose));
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
            Follow();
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
        LookForElement();
        Refresh();
    }

    /// <summary>Après un changement de visée ou de proportions.</summary>
    void Follow()
    {
        if (cursor is null) return;
        (cursor.WindowsOnly, cursor.Ratio) = (Aim != Aim.Zone, Aim == Aim.Zone && Shape is { } s ? (double)s.Width / s.Height : null);
        LookForElement();
    }

    /// <summary>Cherche l'élément sous le point visé, une recherche à la fois ; d'ici là, la fenêtre est proposée.</summary>
    async void LookForElement()
    {
        if (Aim != Aim.Element || searching || cursor is null) return;
        searching = true;
        while (cursor is { } c && Aim == Aim.Element && WindowSnapshot.At(visible, c.At) is { } window && element?.At != c.At)
        {
            var at = c.At;
            element = (await Task.Run(() => ElementFinder.Find(window, at)), at, window.Handle);
            Refresh();
        }
        searching = false;
    }

    internal void Release((int X, int Y) at, bool adjust)
    {
        if (cursor?.Release(at, adjust || Use == CaptureUse.Measure) == true) FinishSelection(); else Refresh();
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
            case Key.E or Key.T or Key.D or Key.Z or Key.F or Key.I when cursor.Dragging: return true;
            case Key.E: Finish(ScreenAt(cursor.At)); return true;
            case Key.T: Finish(desktop!.Bounds); return true;
            case Key.D:
                if (LastZone is { } zone) { Finish(zone); return true; }
                hint = NoLastZone;
                Refresh();
                return true;
            case Key.Z or Key.F or Key.I:
                Aim = key switch { Key.F => Aim.Window, Key.I => Aim.Element, _ => Aim.Zone };
                if (Shape is { Fixed: true }) Shape = null;
                hint = "";
                Follow();
                Refresh();
                return true;
            case Key.V: Toggle(CaptureUse.Video); return true;
            case Key.A: Toggle(CaptureUse.Pin); return true;
            case Key.R: Toggle(CaptureUse.Scroll); return true;
            case Key.X: Toggle(CaptureUse.Text); return true;
            case Key.G: Toggle(CaptureUse.Measure); return true;
            case Key.W when Filming:
                App.Update(App.Settings with { ShowWebcam = !App.Settings.ShowWebcam });
                LookForWebcam();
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
                ShowPointer = !ShowPointer;
                if (request.Pointer is null) App.Update(App.Settings with { ShowPointer = ShowPointer }); // un préréglage garde son choix
                hint = ShowPointer && pointer is null ? Strings.PointerNone : "";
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
        LookForElement();
        Refresh();
        return true;
    }

    /// <summary>Prévient s'il n'y en a pas. Windows peut mettre un moment à répondre : le sélecteur a pu être fermé, ou l'utilisateur changer d'avis.</summary>
    async void LookForWebcam()
    {
        var asked = cursor;
        hint = "";
        Refresh();
        if (!App.Settings.ShowWebcam || (await Task.Run(Webcam.All)).Count > 0 || cursor != asked || !Filming || !App.Settings.ShowWebcam) return;
        hint = Strings.WebcamNone;
        Refresh();
    }

    /// <param name="shape">null : zone libre.</param>
    internal void Constrain(ZoneShape? shape)
    {
        if (cursor is null || cursor.Dragging) return;
        (Shape, Aim, hint) = (shape, shape is { Fixed: true } ? Aim.Fixed : Aim.Zone, "");
        Follow();
        Refresh();
    }

    void Toggle(CaptureUse use) => UseFor(Use == use ? CaptureUse.Photo : use);

    /// <summary>Change ce que deviendra la zone. Une seule vidéo à la fois.</summary>
    internal void UseFor(CaptureUse use)
    {
        if (cursor is null || cursor.Dragging || (use == CaptureUse.Video && App.IsFilming)) return;
        Use = use;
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
    PixelRect Under((int X, int Y) at)
    {
        if (Aim == Aim.Fixed && Shape is { } s)
        {
            var b = ScreenAt(at);
            return new PixelRect(Math.Clamp(at.X - s.Width / 2, b.X, Math.Max(b.X, b.Right - s.Width)), Math.Clamp(at.Y - s.Height / 2, b.Y, Math.Max(b.Y, b.Bottom - s.Height)), s.Width, s.Height).Intersect(b);
        }
        if (WindowSnapshot.At(visible, at) is not { } w) return ScreenAt(at);
        return (Aim == Aim.Element && element is { } e && e.Window == w.Handle && e.Place.Contains(at.X, at.Y) ? e.Place : w.Bounds).Intersect(desktop!.Bounds);
    }

    void FinishSelection()
    {
        var zone = cursor!.Selection;
        bool measured = Use == CaptureUse.Measure;
        Finish(zone, Aim is Aim.Zone or Aim.Window && cursor.Picked is { } at ? WindowSnapshot.At(visible, at) : null);
        if (!measured && zone != App.Settings.LastRegion) App.Update(App.Settings with { LastRegion = zone });
    }

    /// <param name="window">Fenêtre choisie d'un clic : une vidéo la suit.</param>
    void Finish(PixelRect zone, WindowInfo? window = null)
    {
        if (Use == CaptureUse.Measure) { Close(); return; }
        Log.Info($"Zone {zone.Width} × {zone.Height}");
        if (Filming) { Close(chosen: true); film(new(zone, window?.Handle ?? 0)); return; }
        var (image, windows, at) = (desktop!.Crop(zone), visible, cursor?.Picked ?? (zone.X + zone.Width / 2, zone.Y + zone.Height / 2));
        if (Aim == Aim.Window && window is not null && Use is CaptureUse.Photo or CaptureUse.Pin)
            try { (image, zone) = (Task.Run(() => capturer.Shoot(window.Handle)).Result, window.Bounds); } // en entier, même recouverte ; ses coins arrondis sont transparents
            catch (Exception e) { Log.Error("Fenêtre seule, partie visible gardée", e); }
        var drawn = ShowPointer && pointer is var (p, look) && !p.Intersect(zone).IsEmpty
            ? new Pointer(new(p.X - zone.X, p.Y - zone.Y), new(p.Right - zone.X, p.Bottom - zone.Y), ImageExporter.Png(look)) { Style = new(default, 0) } : null;
        var shot = new Shot(image, drawn, CaptureDiagnostics.Check(image, zone, windows), zone, at, request with { Use = Use });
        Close(chosen: Use == CaptureUse.Scroll || Use == CaptureUse.Photo && request.Target == CaptureTarget.Editor); // l'éditeur prend la suite ; sinon, l'application d'avant retrouve le clavier
        selected(shot);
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
