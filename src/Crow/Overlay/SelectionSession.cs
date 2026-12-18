using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Crow.Overlay;

/// <summary>Fige les écrans, affiche le sélecteur sur chacun et rend la zone choisie.</summary>
sealed class SelectionSession(Action<BitmapSource> selected) : IDisposable
{
    readonly ScreenCapturer capturer = new();
    readonly Dictionary<string, SelectionWindow> windows = []; // par écran, gardées d'une capture à l'autre
    FrozenDesktop? desktop;
    bool busy;
    HWND previous; // rend le clavier à l'application d'avant, à la fermeture
    (int X, int Y)? anchor;

    public PixelRect Selection { get; private set; }

    /// <summary>Fenêtres créées et périphérique préparé, sans aucune capture.</summary>
    public void Prepare()
    {
        foreach (var d in Displays.All()) WindowFor(d.Name);
        Task.Run(capturer.Prepare).ContinueWith(t => Log.Error("Préparation de la capture", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Sans effet si le sélecteur est déjà ouvert.</summary>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refuse toute capture.</exception>
    public async Task Open()
    {
        if (busy) return;
        busy = true;
        try
        {
            var watch = Stopwatch.StartNew();
            previous = PInvoke.GetForegroundWindow();
            desktop = await Task.Run(capturer.Freeze);
            long frozen = watch.ElapsedMilliseconds;
            Selection = default;
            foreach (var screen in desktop.Screens) WindowFor(screen.Display.Name).Open(screen);
            PInvoke.GetCursorPos(out var cursor);
            var under = desktop.Screens.FirstOrDefault(s => s.Display.Bounds.Contains(cursor.X, cursor.Y)) ?? desktop.Screens[0];
            windows[under.Display.Name].Activate(); // pour Échap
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

    /// <summary>Rectangle entre deux pixels, tous deux compris.</summary>
    public static PixelRect Between((int X, int Y) a, (int X, int Y) b) =>
        PixelRect.FromEdges(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    internal void Press((int X, int Y) at) { anchor = at; Drag(at); }

    internal void Drag((int X, int Y) at)
    {
        if (anchor is not { } a || desktop is null) return;
        Selection = Between(a, at).Intersect(desktop.Bounds);
        foreach (var w in windows.Values) w.ShowSelection(Selection);
    }

    internal void Release((int X, int Y) at)
    {
        if (anchor is null || desktop is null) return;
        Drag(at);
        anchor = null;
        if (Selection.Width < 2 && Selection.Height < 2) { Drag(at); Selection = default; ShowNone(); return; } // simple clic : sélection de fenêtre en T-107
        Log.Info($"Zone {Selection.Width} × {Selection.Height}");
        var image = desktop.Crop(Selection);
        Close();
        selected(image);
    }

    void ShowNone() { foreach (var w in windows.Values) w.ShowSelection(default); }

    internal void Close()
    {
        anchor = null;
        foreach (var w in windows.Values) w.Clear();
        if (desktop is not null && !previous.IsNull) PInvoke.SetForegroundWindow(previous);
        desktop?.Dispose();
        desktop = null;
        busy = false;
        // Au repos, le périphérique graphique et les images d'affichage pèseraient environ 170 Mo de plus (NFR-02) ;
        // recréer le périphérique ne coûte qu'une dizaine de millisecondes à l'appui suivant.
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (busy) return;
            capturer.Release();
            GC.Collect();
            GC.WaitForPendingFinalizers(); // les images WPF ne rendent leur mémoire native qu'à leur finalisation
            GC.Collect();
        });
    }

    public void Dispose()
    {
        Close();
        foreach (var w in windows.Values) w.Close();
        capturer.Dispose();
    }
}
