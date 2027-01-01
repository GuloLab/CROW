using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;
using Crow.Trigger;
using Crow.Write;
using SkiaSharp;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Image = System.Windows.Media.Imaging.BitmapSource;
using PixelRect = Crow.Capture.PixelRect;

namespace Crow;

/// <summary>De quoi regarder une zone à répétition, pour la page qui défile.</summary>
/// <param name="See">L'image de la zone, sans la fenêtre de CROW dont l'identifiant est donné. Sur un seul fil.</param>
/// <param name="Wheel">Tourne la molette ; faux si l'utilisateur a repris la souris, ou si le système ne le permet pas.</param>
/// <param name="Ended">Entrée ou Échap est enfoncée.</param>
sealed record View(Func<nuint, Image> See, Func<int, bool> Wheel, Func<bool> Ended) : IDisposable
{
    public IReadOnlyList<IDisposable> Hold { get; init; } = [];
    /// <summary>La barre peut être posée sur la zone : elle est retirée de ses images.</summary>
    public bool Erases { get; init; }
    public void Dispose() { foreach (var held in Hold) held.Dispose(); }
}

// Page qui défile, texte d'une image, guides, reprise d'une image et préréglages. Même déroulé que sous Windows (src/Crow/App.xaml.cs).
partial class App
{
    static ScrollCapture? scroll;
    static X11Keys? keys;
    static readonly Hotkey Enter = new(default, System.Windows.Input.Key.Return); // réservée le temps du défilement : la page suivrait un lien
    static Action? endSteps;
    static StepBar? stepBar;

    /// <summary>Ouvre la zone à faire défiler ; les essais donnent une page fabriquée.</summary>
    internal static Func<PixelRect, double, Task<View>> Watch { get; set; } = OpenView;

    static async Task<View> OpenView(PixelRect zone, double scale)
    {
        if (!Portal.Needed)
        {
            var (x, typed) = (new X11(), new X11()); // l'image et la molette sur un fil, les touches sur celui de l'interface
            x.KeepAll();
            var inputs = typed.Inputs();
            (int X, int Y) at = (zone.X + zone.Width / 2, zone.Y + zone.Height / 3); // assez haut pour qu'un survol ne marque que ce qui est déjà pris
            x.MoveMouse(at.X, at.Y);
            var frame = new RecordingFrame(zone, Layout().Screens, ScaleAt(zone)); // X11 : pixels de l'image et des fenêtres sont les mêmes
            bool released = false; // la touche Entrée qui a validé la zone ou la question ne compte pas
            bool Ended()
            {
                inputs.Pointer();
                bool enter = inputs.Key(VIRTUAL_KEY.VK_RETURN).Item1;
                if (!released && !enter)
                {
                    released = true;
                    if (keys?.Take(Enter) != true) Log.Info("Défilement : Entrée reste aussi à la page");
                }
                return enter && released || inputs.Key(VIRTUAL_KEY.VK_ESCAPE).Item1;
            }
            return new(ours => x.Shoot(zone, ours), notches => x.Wheel(notches, at), Ended) { Hold = [frame, x, typed], Erases = true };
        }
        var cast = await Cast(false, false, zone, scale); // Wayland ne laisse pas tourner la molette d'une autre application : l'utilisateur fait défiler
        try
        {
            var film = await Task.Run(() => new Portal.Film(cast, zone, scale));
            return new(_ => Picture(film), _ => false, () => false) { Hold = [film, cast] };
        }
        catch { cast.Dispose(); throw; }
    }

    /// <summary>Ce que montre une scène, comme une image du cœur.</summary>
    static Image Picture(Record.IScene scene)
    {
        var content = scene.Content;
        using var bitmap = new SKBitmap(new SKImageInfo(content.Width, content.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap)) scene.Draw(canvas, new SKSamplingOptions(SKFilterMode.Linear));
        return Image.Create(content.Width, content.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, bitmap.GetPixelSpan().ToArray(), content.Width * 4);
    }

    /// <summary>Assemble une page qui défile (CAP-12).</summary>
    /// <param name="zone">En pixels de l'image du bureau.</param>
    /// <returns>Null si l'utilisateur abandonne.</returns>
    static async Task<Image?> Scroll(Image first, PixelRect zone, double scale)
    {
        int At(int v) => (int)Math.Round(v / scale);
        var place = PixelRect.FromEdges(At(zone.X), At(zone.Y), At(zone.Right), At(zone.Bottom));
        if (Portal.Needed && !ScrollBar.HasRoom(place)) { Tell(Strings.ModeScroll, Strings.DeskScrollRoom); return null; } // avant que le bureau demande l'accord
        bool byHand = true;
        if (!Portal.Needed) // Wayland ne laisse que la main : rien à demander
        {
            if (await ScrollChoice.Ask(Settings.ScrollByHand) is not { } hand) return null;
            if ((byHand = hand) != Settings.ScrollByHand) Update(Settings with { ScrollByHand = hand });
            await Task.Delay(250); // la question quitte l'écran
        }
        View view;
        try { view = await Watch(zone, scale); }
        catch (OperationCanceledException) { return null; } // refusée au bureau par l'utilisateur
        catch (Exception e) { Log.Error("Défilement", e); Tell(Strings.CaptureFailedTitle, Strings.CaptureRefused); return null; }
        using var held = view;
        bool dropped = false;
        nuint ours = 0;
        var capture = new ScrollCapture(first, () => view.See(ours), view.Wheel) { Auto = !byHand };
        var bar = new ScrollBar(capture, view.Ended, () => { dropped = true; capture.Stop(); });
        if (!bar.Place(place, over: view.Erases)) { Tell(Strings.ModeScroll, Strings.DeskScrollRoom); return null; } // sous Wayland, elle serait dans l'image
        scroll = capture;
        bar.Show();
        ours = bar.Handle;
        (Image Image, ScrollEnd End) result = (first, ScrollEnd.Lost);
        try { result = await Task.Run(capture.Run); }
        catch (Exception e) { Log.Error("Défilement", e); }
        scroll = null;
        bar.Close();
        keys?.Give(Enter);
        if (dropped) return null;
        Log.Info($"Défilement : {result.Image.PixelHeight} lignes, {result.End}");
        if (result.End == ScrollEnd.Lost) Tell(Strings.ScrollLostTitle, Strings.ScrollLostText);
        else if (result.End == ScrollEnd.Full) Tell(Strings.ScrollFullTitle, Strings.ScrollFullText);
        return result.Image;
    }

    /// <summary>Écrans à filmer, que le bureau fait choisir ; l'accord gardé ne vaut que s'il montre toute la zone.</summary>
    /// <param name="window">Une fenêtre, que le bureau fait choisir.</param>
    static async Task<Portal.Cast> Cast(bool window, bool pointer, PixelRect zone, double scale)
    {
        var cast = await Portal.Cast.Open(window, pointer, window ? null : Settings.ScreenCastToken);
        if (window) return cast;
        var screens = Layout().Screens;
        if (Settings.ScreenCastToken is not null && !Portal.Shows(zone, screens, cast.Streams, scale))
        {
            cast.Dispose(); // il manque un écran à l'accord gardé
            cast = await Portal.Cast.Open(false, pointer, null);
        }
        if (!Portal.Shows(zone, screens, cast.Streams, scale)) Tell(Strings.DeskScreenMissingTitle, Strings.DeskScreenMissing);
        if (cast.Token != Settings.ScreenCastToken) Update(Settings with { ScreenCastToken = cast.Token });
        return cast;
    }

    /// <summary>Copie le texte d'une image, lu sur ce poste (CAP-19).</summary>
    static async Task ReadText(Window? from, Image image)
    {
        string? text = null;
        try { text = await ScreenText.Read(image); }
        catch (Exception e) { Log.Error("Lecture du texte", e); }
        if (text is null) Tell(Strings.TextFailedTitle, ScreenText.Missing);
        else if (text == "") Tell(Strings.TextNoneTitle, Strings.TextNoneText);
        else if (await CopyText(from ?? new Window(), text)) Tell(Strings.TextCopied, string.Format(Strings.TextCopiedText, text.Length)); // pas le texte : le bureau garde ses messages
        else Tell(Strings.CopyFailedTitle, Strings.ClipboardBusyText);
    }

    static async Task<bool> CopyText(Window from, string text)
    {
        try { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(from.Clipboard!, text); await from.Clipboard!.FlushAsync(); return true; }
        catch (Exception e) { Log.Error("Presse-papiers", e); return false; }
    }

    /// <summary>Reprend l'image d'une capture ouverte, en gardant ses annotations (CAP-21).</summary>
    internal static void Renew(EditorWindow editor) => Capture(editor, new(CaptureKind.Zone), renew: true);

    /// <summary>Enregistreur des étapes, et ce qu'il faut rendre ensuite ; les essais le remplacent.</summary>
    /// <param name="ours">La barre des étapes : elle n'est pas dans les images.</param>
    internal static Func<Action<StepShot>, nuint, (StepRecorder Steps, IDisposable? Hold)> Steps { get; set; } = X11Steps;

    static (StepRecorder, IDisposable?) X11Steps(Action<StepShot> taken, nuint ours)
    {
        var x = new X11();
        x.KeepAll();
        (PixelRect? Zone, int Process, PixelRect Window, bool Menu) seen = default;
        return (new StepRecorder(taken, zone => x.Shoot(zone, ours), x.Inputs(), at => (seen = x.ShownAt(at)).Zone,
            at => seen is var s && Accessible.At(at, s.Process, s.Window, s.Menu).GetAwaiter().GetResult() is var (_, name) ? name : null), x);
    }

    /// <summary>Enregistre un guide : une capture à chaque clic, jusqu'à ce que l'utilisateur termine (CAP-20). Wayland ne dit pas où sont les clics.</summary>
    /// <param name="from">Fenêtre de CROW qui le demande ; elles quittent toutes l'écran.</param>
    /// <param name="last">Dernière étape d'un guide à continuer ; null : un nouveau.</param>
    internal static async void RecordSteps(Window from, GuideStep? last = null)
    {
        if (capturing || Freeze is null || Portal.Needed) return;
        capturing = true;
        var guide = last ?? new(Guid.NewGuid(), string.Format(Strings.GuideName, DateTime.Now.ToString("g")), 0, "");
        var show = Hide(from);
        var done = new TaskCompletionSource();
        var paths = new Stack<string>();
        int number = guide.Number;
        var writing = Task.CompletedTask; // une étape après l'autre, sans retarder le clic suivant
        void Then(Action act) => writing = writing.ContinueWith(_ => act(), TaskScheduler.Default);
        stepBar = new StepBar(undo: () => Then(() => Dispatcher.UIThread.Invoke(() =>
        {
            if (!paths.TryPop(out string? path)) return;
            Recycle(path);
            stepBar!.Count = --number - guide.Number;
        })), done: () => done.TrySetResult());
        stepBar.Show();
        endSteps = () => done.TrySetResult();
        try
        {
            var (steps, hold) = Steps(shot => Dispatcher.UIThread.Post(() => Then(() => Keep(shot))), stepBar.Handle);
            using (hold)
            using (steps)
            {
                steps.Start();
                await done.Task;
            }
        }
        catch (Exception e) { Log.Error("Guide", e); Tell(Strings.CaptureFailedTitle, Strings.CaptureRefused); }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); // une dernière étape est peut-être en chemin
        await writing;
        stepBar.Close();
        (stepBar, endSteps, capturing) = (null, null, false);
        Log.Info($"Guide : {paths.Count} étapes");
        show();
        if (paths.Count > 0) OpenGuide(guide.Id);
        else Leave();

        void Keep(StepShot shot)
        {
            if (number >= GuideStep.MaxSteps) { done.TrySetResult(); return; }
            try
            {
                var now = DateTime.Now;
                string path = RecentCaptures.NewPath(LibraryFolder, now);
                Directory.CreateDirectory(LibraryFolder);
                CrowFile.Write(path, Guides.Document(shot, now, guide with { Number = number + 1 }), shot.Image, ImageExporter.Png(shot.Image));
                Dispatcher.UIThread.Invoke(() => { paths.Push(path); stepBar!.Count = ++number - guide.Number; });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error("Étape non enregistrée", e);
                Dispatcher.UIThread.Invoke(() => Tell(Strings.Guide, Strings.PinSaveFailed));
                done.TrySetResult();
            }
        }
    }

    /// <summary>Montre un guide, relu dans les captures.</summary>
    internal static async void OpenGuide(Guid id)
    {
        if (windows.OfType<GuideWindow>().FirstOrDefault(w => w.Id == id) is { } open)
        {
            var closed = new TaskCompletionSource(); // elle enregistre, et laisse place à sa version à jour
            open.Closed += (_, _) => closed.TrySetResult();
            open.Close();
            await closed.Task;
        }
        var steps = await Task.Run(() => Guides.Find(LibraryFolder, id));
        if (steps.Count > 0 && !windows.OfType<GuideWindow>().Any(w => w.Id == id)) Show(new GuideWindow(id, steps)); // demandé deux fois de suite, il ne s'ouvre qu'une
    }

    /// <summary>Actions des raccourcis, préréglages compris.</summary>
    static IEnumerable<HotkeyAction> Bound => HotkeyActions.Concat(Enumerable.Range(0, Settings.Presets.Count).Select(i => HotkeyAction.Preset1 + i));

    /// <summary>Lance une capture préparée (CAP-16). Une vidéo en cours s'arrête, comme avec son raccourci.</summary>
    internal static void Start(Preset preset) { if (preset.Use == CaptureUse.Video && recorder is not null) recorder.Stop(); else Capture(null, preset.Request); }

    /// <summary>Préréglage nommé, ou donné par son rang.</summary>
    static Preset? PresetNamed(string name) => Settings.Presets.Find(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) ?? (int.TryParse(name, out int rank) ? Settings.Presets.ElementAtOrDefault(rank - 1) : null);

    /// <summary>Retire un préréglage ; les raccourcis des suivants changent de place avec eux.</summary>
    internal static void RemovePreset(int index)
    {
        for (int i = index; i < Settings.Presets.Count; i++) Hotkeys.Set(HotkeyAction.Preset1 + i, null);
        Update(Settings with { Presets = [.. Settings.Presets.Where((_, i) => i != index)] });
        for (int i = index; i < Settings.Presets.Count; i++) Hotkeys.Set(HotkeyAction.Preset1 + i, Settings.Presets[i].Hotkey);
    }

    /// <summary>Image du presse-papiers : un fichier copié, ou l'image elle-même ; null s'il n'y en a pas.</summary>
    internal static async Task<Image?> Pasted(Window from)
    {
        if (await from.Clipboard!.TryGetFilesAsync() is { } files && files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault(PictureImport.IsPicture) is { } path)
            return await Task.Run(() => PictureImport.Open(path, PictureImport.Whole));
        if (await from.Clipboard!.TryGetBitmapAsync() is not { } bitmap) return null;
        var png = new MemoryStream();
        bitmap.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;
        return PictureImport.Read(png);
    }
}
