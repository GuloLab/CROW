using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Crow.Trigger;
using Crow.Write;
using Avalonia.Threading;
using Key = System.Windows.Input.Key;
using ModifierKeys = System.Windows.Input.ModifierKeys;
using PixelRect = Crow.Capture.PixelRect;
using Image = System.Windows.Media.Imaging.BitmapSource;

namespace Crow;

/// <summary>CROW sous Linux. Les noms sont ceux de l'application Windows : les fichiers communs aux deux les appellent.</summary>
sealed partial class App : Application
{
    // Sous Windows, ce programme ne sert qu'à la mise au point : il ne touche pas aux captures ni aux réglages du vrai CROW.
    static readonly string Place = OperatingSystem.IsWindows() ? "CROW Desktop" : "CROW";

    /// <summary>Dossier des réglages et des captures ; les essais en donnent un autre.</summary>
    internal static string Folder { get; set { (field, index) = (value, null); } } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), Place); // sur un compte neuf, ~/.local/share n'existe pas encore : sans DoNotVerify, le chemin serait relatif
    internal static string LibraryFolder => Path.Combine(Folder, "Library");
    internal static string VideoFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify), Place);
    internal static string TempFolder => Path.Combine(Folder, "temp");
    static string SettingsPath => Path.Combine(Folder, "settings.json");

    static CaptureIndex? index;
    internal static CaptureIndex Index => index ??= new(LibraryFolder, Path.Combine(Folder, "index.json"));
    internal static Settings Settings { get; set; } = new();

    static readonly List<Window> windows = [];
    internal static IReadOnlyList<Window> Windows => windows;
    static HomeWindow? home;

    public override void Initialize() { Name = Strings.AppName; Ui.Dress(this); }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Log.Start(Path.Combine(Folder, "logs"));
            Dispatcher.UIThread.UnhandledException += (_, x) => { x.Handled = true; Crash(x.Exception); };
            AppDomain.CurrentDomain.UnhandledException += (_, x) => Log.Error("Exception imprévue hors du fil d'interface", (Exception)x.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (_, x) => { Log.Error("Tâche en échec", x.Exception); x.SetObserved(); };
            (Settings, var state) = Settings.Load(SettingsPath);
            try { Directory.Delete(TempFolder, recursive: true); } // images glissées la dernière fois
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; // l'icône de notification et les raccourcis survivent à la dernière fenêtre
            if (OperatingSystem.IsLinux())
            {
                tray = new(this);
                if (!Portal.Needed) { keys = new(h => Dispatcher.UIThread.Post(() => { if (h == Enter) scroll?.Stop(); else Hotkeys.Press(h); })); Hotkeys = new(Run, keys.Take, keys.Give); }
                string refused = Portal.Needed ? "" : string.Join(", ", Bound.Where(a => Settings.HotkeyOf(a) is { } h && Hotkeys.Set(a, h) == HotkeyResult.UsedElsewhere).Select(a => Settings.HotkeyOf(a)!.Value.Display()));
                if (refused != "") Tell(Strings.HotkeyStartTitle, string.Format(Strings.HotkeyStartText, refused));
                if (state != SettingsState.Ok) Tell(Strings.SettingsResetTitle, state == SettingsState.Reset ? Strings.SettingsResetText : Strings.SettingsLockedText);
            }
            if (OperatingSystem.IsLinux()) { DesktopBus.WatchLock(() => Dispatcher.UIThread.Post(Locked)); RecoverVideos(); }
            OpenRequests.Listen(message => Dispatcher.UIThread.Post(() => Receive(message)), Channel);
            Start(desktop.Args ?? []);
            _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => Dispatcher.UIThread.Post(LookForUpdate), TaskScheduler.Default); // une fois la session ouverte
        }
        base.OnFrameworkInitializationCompleted();
    }

    static bool crashed;

    /// <summary>Après une exception imprévue : les captures ouvertes sont enregistrées, et proposées au prochain démarrage.</summary>
    static async void Crash(Exception e)
    {
        Log.Error("Exception imprévue", e);
        if (crashed) return; // l'arrêt est en cours
        crashed = true;
        foreach (var editor in windows.OfType<EditorWindow>())
            try { editor.Rescue(); }
            catch (Exception x) { Log.Error("Sauvegarde avant l'arrêt", x); }
        Tell(Strings.AppName, Strings.UnexpectedError);
        await Task.Delay(1000); // le temps que le message parte
        Environment.Exit(1);
    }

    /// <summary>Ce que le bureau peut déclencher, dans l'ordre des réglages.</summary>
    internal static readonly HotkeyAction[] HotkeyActions = [HotkeyAction.Capture, HotkeyAction.LastRegion, HotkeyAction.Record, HotkeyAction.Pause, HotkeyAction.Draw, HotkeyAction.Pins];
    internal static HotkeyService Hotkeys { get; set; } = new(Run, _ => false, _ => { });
    static Tray? tray;
    /// <summary>Le bureau montre l'icône de notification.</summary>
    internal static bool HasTray { get; private set; }
    internal static string? PinsKeys => Hotkeys[HotkeyAction.Pins]?.Display();

    static void Run(HotkeyAction action)
    {
        if (action == HotkeyAction.Draw) Draw();
        else if (action == HotkeyAction.Pins) PinWindow.ToggleThrough();
        else if (action == HotkeyAction.Record) Record();
        else if (action == HotkeyAction.Pause) Pause(!IsPaused);
        else if (action >= HotkeyAction.Preset1) { if (Settings.Presets.ElementAtOrDefault(action - HotkeyAction.Preset1) is { } preset) Start(preset); }
        else Capture(null, new(action == HotkeyAction.Capture ? CaptureKind.Zone : CaptureKind.LastZone));
    }

    /// <summary>Ce que ce lancement demande ; sans demande, la fenêtre de CROW.</summary>
    static async void Start(string[] args)
    {
        var lost = RecentCaptures.Interrupted(LibraryFolder);
        bool quiet = args is [Startup.Argument] && lost.Count == 0;
        for (int i = 0; i < (quiet ? 10 : 1) && !(HasTray = OperatingSystem.IsLinux() && await DesktopBus.ShowsIcons()); i++) if (quiet) await Task.Delay(1000); // à l'ouverture de la session, la barre du bureau peut venir après CROW
        if (quiet && HasTray) return;
        if (Program.Order(args) is { } order) { Receive(order); return; }
        string[] files = [.. args.Where(File.Exists).Select(Path.GetFullPath)];
        foreach (string file in files) OpenFile(file, null);
        if (files.Length > 0) return;
        ShowMain();
        if (lost.Count > 0 && await Ui.Ask(home!, Strings.AppName, lost.Count == 1 ? Strings.RecoverOne : string.Format(Strings.RecoverMany, lost.Count))) foreach (string path in lost) OpenProject(path, home);
        else if (!Settings.FirstRunDone && OperatingSystem.IsLinux() && !Portal.Needed) await AskKeys(home!);
    }

    /// <summary>Impr. écran n'est jamais prise sans accord. Fermer la question vaut non.</summary>
    internal static async Task AskKeys(Window from)
    {
        Hotkey other = new(ModifierKeys.Control | ModifierKeys.Shift, Key.F11);
        bool yes = await Ui.Ask(from, Strings.FirstRunWelcome, string.Format(Strings.DeskFirstRun, other.Display()));
        (HotkeyAction, Hotkey)[] wanted = yes
            ? [(HotkeyAction.Capture, new(ModifierKeys.None, Key.Snapshot)), (HotkeyAction.LastRegion, new(ModifierKeys.Shift, Key.Snapshot)), (HotkeyAction.Record, Settings.DefaultRecord), (HotkeyAction.Pause, Settings.DefaultPause), (HotkeyAction.Draw, Settings.DefaultDraw), (HotkeyAction.Pins, Settings.DefaultPins)]
            : [(HotkeyAction.Capture, other)];
        var refused = wanted.Where(w => Hotkeys.Set(w.Item1, w.Item2) != HotkeyResult.Ok).Select(w => w.Item2.Display()).ToList();
        bool instead = Hotkeys[HotkeyAction.Capture] is null && Hotkeys.Set(HotkeyAction.Capture, other) == HotkeyResult.Ok; // GNOME, par exemple, garde toujours Impr. écran
        Update(Settings with { FirstRunDone = true, CaptureHotkey = Hotkeys[HotkeyAction.Capture], LastRegionHotkey = Hotkeys[HotkeyAction.LastRegion], RecordHotkey = Hotkeys[HotkeyAction.Record], PauseHotkey = Hotkeys[HotkeyAction.Pause], DrawHotkey = Hotkeys[HotkeyAction.Draw], PinsHotkey = Hotkeys[HotkeyAction.Pins] });
        if (refused.Count > 0) await Ui.Ask(from, Strings.HotkeyStartTitle, string.Format(instead ? Strings.DeskKeyInstead : Strings.HotkeyStartText, string.Join(", ", refused), other.Display()), question: false);
    }

    /// <summary>Par où un second lancement transmet sa demande ; le dossier n'est ouvert qu'à l'utilisateur.</summary>
    internal static string Channel => OperatingSystem.IsWindows() ? "CROW.Desktop" : Path.Combine(Folder, "open");

    /// <summary>Demande d'un autre lancement : rien n'y est cru sur parole.</summary>
    internal static async void Receive(string message)
    {
        switch (message)
        {
            case "--show": ShowMain(); return;
            case "--draw": Draw(); return;
            case "--pins": PinWindow.ToggleThrough(); return;
            case "--record": Record(); return;
            case "--pause": Pause(!IsPaused); return;
        }
        if (!CommandLine.Is(message)) { OpenFile(message, null); return; }
        try
        {
            var command = CommandLine.Unpack(message);
            if (command.Request is { } request) Capture(null, request, command.Delay);
            else if (PresetNamed(command.Preset!) is { } preset) Start(preset);
            else Tell(Strings.CommandFailed, string.Format(Strings.CommandNoPreset, command.Preset));
        }
        catch (FormatException e) { Log.Error("Ligne de commande", e); Tell(Strings.CommandFailed, e.Message); }
    }

    /// <summary>Message du bureau. Les essais le retiennent.</summary>
    internal static Action<string, string, string?> Notify { get; set; } = DesktopBus.Notify;
    /// <param name="path">Fichier que montre un clic sur le message.</param>
    internal static void Tell(string title, string text, string? path = null) => Notify(title, text, path);
    static Task Say(Window? from, string title, string text) { if (from is not null) return Ui.Ask(from, title, text, question: false); Tell(title, text); return Task.CompletedTask; }

    /// <summary>Sans icône de notification, CROW ne reste pas allumé sans que rien ne le montre.</summary>
    static async void Leave()
    {
        bool Idle() => windows.Count + PinWindow.All.Count + DrawWindow.All.Count == 0 && !capturing && recorder is null;
        if (Idle() && !(HasTray = OperatingSystem.IsLinux() && await DesktopBus.ShowsIcons()) && Idle()) Quit();
    }

    /// <summary>Retient une fenêtre tant qu'elle est ouverte, et la montre.</summary>
    static void Show(Window window)
    {
        windows.Add(window);
        window.Closed += (_, _) => { windows.Remove(window); Leave(); };
        window.Show();
    }

    internal static void ShowMain()
    {
        if (home is null) { Show(home = new()); home.Closed += (_, _) => home = null; }
        else { home.Show(); /* cachée pendant une vidéo */ if (home.WindowState == WindowState.Minimized) home.WindowState = WindowState.Normal; home.Activate(); }
    }

    static SettingsWindow? options;
    internal static void ShowSettings()
    {
        if (options is not null) { options.Activate(); return; }
        Show(options = new());
        options.Closed += (_, _) => options = null;
    }

    internal static bool Update(Settings settings)
    {
        Settings = settings;
        tray?.Fill(); // ses préréglages
        try { settings.Save(SettingsPath); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Réglages non enregistrés", e); return false; }
    }

    /// <summary>Relève en arrière-plan les étiquettes et le texte des captures nouvelles ou modifiées. Sans Tesseract, le texte attend qu'il soit installé.</summary>
    internal static async void ReadCaptures()
    {
        var (index, wanted) = (Index, Settings.ReadCaptures);
        string[] open = [.. windows.OfType<EditorWindow>().Where(w => !w.IsGone).Select(w => w.ProjectPath)];
        try { await Task.Run(() => index.Refresh(() => capturing || recorder is not null, wanted && ScreenText.Engine() is not null, open)); }
        catch (Exception e) { Log.Error("Lecture des captures", e); }
    }

    /// <summary>Fige le bureau ; null où la capture n'existe pas encore. Les essais donnent un bureau fabriqué.</summary>
    internal static Func<Task<Desk>>? Freeze { get; set; } = OperatingSystem.IsLinux() ? Linux : null;
    static bool capturing;

    static Task<Desk> Linux() => Portal.Needed ? Task.Run(async () => { var image = await Portal.Shoot(); using var x = new X11(); return x.Around(image) with { Asks = true }; })
        : Task.Run(() => { using var x = new X11(); return x.Freeze() with { MoveMouse = MoveMouse }; });
    static void MoveMouse(int x, int y) { using var screen = new X11(); screen.MoveMouse(x, y); }

    /// <summary>Les écrans, celui de la souris, et si le bureau sait montrer une fenêtre transparente. Comme les trois suivantes, les essais la remplacent.</summary>
    internal static Func<(IReadOnlyList<PixelRect> Screens, PixelRect Here, bool Clear)> Layout { get; set; } = () => { using var x = new X11(); return x.Layout(); };
    /// <summary>La souris traverse cette fenêtre, ou non.</summary>
    internal static Action<Window, bool> Pass { get; set; } = (window, on) => { if (window.TryGetPlatformHandle() is { } handle) { using var x = new X11(); x.Pass((nuint)handle.Handle, on); } };
    /// <summary>L'application qui a le clavier, puis le lui rendre.</summary>
    internal static Func<nuint> Active { get; set; } = () => { using var x = new X11(); return x.Active(); };
    internal static Action<nuint> Activate { get; set; } = window => { if (window == 0) return; using var x = new X11(); x.Activate(window); };

    /// <summary>La zone se choisit, puis son image va où la demande le dit.</summary>
    /// <param name="from">Fenêtre de CROW qui le demande : elles quittent toutes l'écran, et l'image s'ouvre dans celle-ci si c'est un éditeur, sinon dans le dernier utilisé. null : un raccourci, qui peut aussi les capturer.</param>
    /// <param name="renew">L'image remplace celle de l'éditeur <paramref name="from"/>, sous ses annotations.</param>
    internal static async void Capture(Window? from, CaptureRequest request, int delay = 0, bool renew = false)
    {
        if (endSteps is not null) { endSteps(); return; } // elle termine aussi un guide
        if (scroll is not null) { scroll.Stop(); return; } // et le défilement
        if (capturing || Freeze is null) return;
        capturing = true;
        var show = Hide(from);
        foreach (var w in DrawWindow.All) { w.LetThrough(); w.Bar.Hide(); } // les traits seront dans l'image, la souris est au sélecteur
        (Image Image, Pointer? Pointer, PixelRect Place)? shot = null;
        bool failed = false;
        (RecordTarget Target, double Scale)? film = null;
        (PixelRect Zone, double Scale)? page = null;
        try
        {
            do
            {
                if (delay > 0 && !await Countdown.Run(delay)) break;
                await Task.Delay(250); // ponytail: durée fixe, celle des fondus de GNOME et de KDE ; aucun signal ne dit que l'écran est redessiné
                var desk = await Freeze();
                (var zone, bool pointer, delay, var use, nuint chosen) = await Selector.Choose(desk, request);
                request = request with { Use = use }; // gardé si le sélecteur se rouvre après une attente
                if (use == CaptureUse.Video) { if (zone is { } filmed) film = (new(filmed, (nint)chosen), desk.Scale); continue; }
                int At(int v) => (int)Math.Round(v / desk.Scale);
                if (zone is not { } z) continue;
                shot = (desk.Crop(z), pointer && use is CaptureUse.Photo or CaptureUse.Pin ? desk.PointerIn(z) : null, PixelRect.FromEdges(At(z.X), At(z.Y), At(z.Right), At(z.Bottom)));
                if (use == CaptureUse.Scroll) page = (z, desk.Scale);
            } while (delay > 0);
        }
        catch (OperationCanceledException) { } // refusée au bureau par l'utilisateur
        catch (Exception e) { Log.Error("Capture", e); failed = true; }
        foreach (var w in DrawWindow.All) w.Bar.Show(w);
        string? made = film is var (target, scale) ? await Film(target, scale) : null; // les fenêtres de CROW restent cachées tant que l'on filme
        if (page is var (where, size) && shot is var (first, _, place))
        {
            await Task.Delay(250); // le sélecteur quitte l'écran
            shot = await Scroll(first, where, size) is { } whole ? (whole, null, place) : null;
        }
        show();
        if (film is null) capturing = false;
        if (made is not null) OpenVideo(made);
        if (failed) await Say(from, Strings.CaptureFailedTitle, Strings.CaptureRefused);
        else if (shot is var (image, drawn, at)) { if (request.Use == CaptureUse.Text) await ReadText(from, image); else await Use(from, request, image, drawn, at, renew); }
        if (request.Target != CaptureTarget.Clipboard && request.Use != CaptureUse.Text) Leave(); // sous X11, ce qui est copié disparaît avec le programme qui le tient
    }

    /// <summary>Les fenêtres de CROW quittent l'écran, si l'une d'elles le demande ; rend de quoi les remettre.</summary>
    static Action Hide(Window? from)
    {
        (Window Window, PixelPoint Place)[] hidden = from is null ? [] : [.. windows.Where(w => w.IsVisible).Select(w => (w, w.Position))];
        foreach (var (window, _) in hidden) window.Hide();
        return () =>
        {
            foreach (var (window, place) in hidden) { window.Show(); window.Position = place; }
            from?.Activate();
        };
    }

    static async Task Use(Window? from, CaptureRequest request, Image image, Pointer? drawn, PixelRect at, bool renew = false)
    {
        if (renew && from is EditorWindow { IsGone: false } again && request.Use != CaptureUse.Pin) { again.Renew(image, drawn); again.Activate(); return; }
        var document = CrowDocument.Of(image, DateTime.Now, drawn);
        string path = RecentCaptures.NewPath(LibraryFolder, document.Captured);
        var flat = DocumentRenderer.Final(document, image);
        if (request.Use == CaptureUse.Pin) { Pin(flat, path, at); await Keep(); }
        else if (request.Target == CaptureTarget.Editor)
        {
            var project = new Project(document, image, null);
            var editor = from as EditorWindow ?? windows.OfType<EditorWindow>().Where(w => !w.IsGone && w.OwnedWindows.Count == 0).MaxBy(w => w.Used); // le dernier utilisé, sauf s'il attend une réponse
            if (editor is { WindowState: WindowState.Minimized }) editor.WindowState = WindowState.Normal;
            if (editor is { IsGone: false } && await editor.TryReplace(project, path)) editor.Activate(); // la même fenêtre sert aux captures qui s'enchaînent ; la précédente reste dans l'historique
            else Show(editor = new EditorWindow(project, path));
            from = editor;
        }
        else await Keep();
        if (request.Target == CaptureTarget.File)
        {
            string file = request.Output ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify), Place, Path.GetFileNameWithoutExtension(path) + ".png");
            int quality = Settings.JpegQuality;
            try { await Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(file)!); ImageExporter.Write(file, ImageExporter.For(file, flat, quality)); }); Tell(Strings.PresetFiled, Path.GetFileName(file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { Log.Error("Image enregistrée", e); Tell(Strings.CommandFailed, Strings.EditorSaveFailed); }
        }
        else if (request.Target == CaptureTarget.Clipboard || Settings.CopyAfterCapture)
        {
            if (!await Copy(from ?? new Window(), flat)) await Say(from, Strings.CaptureFailedTitle, Strings.ClipboardBusyText); // jamais montrée : elle ne sert qu'à atteindre le presse-papiers
            else if (request.Target == CaptureTarget.Clipboard) Tell(Strings.PresetCopied, string.Format(Strings.PresetCopiedText, image.PixelWidth, image.PixelHeight));
        }

        async Task Keep() // aucun éditeur n'enregistrera cette capture
        {
            try { await Task.Run(() => { Directory.CreateDirectory(LibraryFolder); CrowFile.Write(path, document, image, ImageExporter.Png(image)); }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Capture épinglée", e); Tell(Strings.PinName, Strings.PinSaveFailed); }
        }
    }

    /// <param name="path">Projet à ouvrir pour l'éditer.</param>
    /// <param name="place">Où l'image a été prise ; null : au centre.</param>
    internal static void Pin(Image flat, string path, PixelRect? place = null)
    {
        var pin = new PinWindow(flat, path, place);
        pin.Closed += (_, _) => { tray?.Fill(); Leave(); };
        pin.Show();
        tray?.Fill();
    }

    /// <summary>Dessine sur l'écran du pointeur (OVL-03) ; sinon rend la souris aux applications en gardant les traits.</summary>
    internal static async void Draw()
    {
        if (capturing || Freeze is null) return;
        var all = DrawWindow.All.ToList();
        if (all.Exists(w => !w.Through))
        {
            foreach (var w in all) if (w.IsBlank || w.Frozen) w.Close(); else w.LetThrough();
            return;
        }
        var (_, here, clear) = Layout();
        if (all.Find(w => w.Screen == here) is { } open) { open.Resume(); return; }
        Image? behind = null;
        if (!clear)
        {
            capturing = true;
            try { behind = (await Freeze()).Crop(here); }
            catch (Exception e) { Log.Error("Dessin", e); Tell(Strings.DrawName, Strings.CaptureRefused); return; }
            finally { capturing = false; }
        }
        var window = new DrawWindow(here, behind);
        window.Closed += (_, _) => Leave();
        window.Show();
    }

    internal static EditorWindow? EditorOf(string path) => windows.OfType<EditorWindow>().FirstOrDefault(w => !w.IsGone && w.ProjectPath == path);

    /// <summary>Faux si cette capture est ouverte et que ses dernières annotations, masques compris, n'ont pas pu être enregistrées : rien ne doit sortir de son fichier.</summary>
    internal static bool UpToDate(string path) => EditorOf(path)?.Rescue() ?? true;

    /// <summary>Document d'une capture, tel qu'il est dans l'éditeur s'il y est ouvert.</summary>
    internal static async Task<CrowDocument> Document(string path) => EditorOf(path)?.Document ?? await Task.Run(() => CrowFile.Document(path));

    /// <summary>Change ce qui accompagne une capture, ouverte ou non.</summary>
    internal static async Task Note(string path, Func<CrowDocument, CrowDocument> change)
    {
        if (EditorOf(path) is { } editor) { editor.Note(change); return; }
        await Task.Run(() =>
        {
            var project = CrowFile.Read(path);
            if (change(project.Document) is var next && next != project.Document) CrowFile.Write(path, next, project.Image, project.Png!);
        });
    }

    /// <summary>Raison à donner à l'utilisateur quand <see cref="CrowFile.Read(string)"/> échoue.</summary>
    internal static string? WhyUnreadable(Exception e) => e switch
    {
        NotSupportedException => Strings.OpenNewer,
        InvalidDataException => Strings.OpenDamaged,
        IOException or UnauthorizedAccessException => Strings.OpenUnreachable,
        _ => null,
    };

    /// <param name="into">Éditeur où la montrer, à la place de la sienne. Une autre fenêtre : dans un nouvel éditeur.</param>
    internal static async void OpenProject(string path, Window? into)
    {
        try
        {
            var project = EditorOf(path) is null ? await Task.Run(() => CrowFile.Read(path)) : null;
            if (EditorOf(path) is { } open) open.Activate(); // aussi s'il a été demandé deux fois
            else if (project is not null && into is EditorWindow editor) editor.Replace(project, path);
            else if (project is not null) Show(new EditorWindow(project, path));
        }
        catch (Exception e) when (WhyUnreadable(e) is { } problem)
        {
            Log.Error("Projet non ouvert", e);
            await Say(into, Strings.OpenFailedTitle, $"{problem}\n\n{Path.GetFileName(path)}");
        }
        if (into is EditorWindow { IsGone: true }) into.Close(); // rien n'a remplacé la capture supprimée
        Leave();
    }

    /// <summary>Une capture de CROW, ou une image dont elle fait une nouvelle capture.</summary>
    internal static async void OpenFile(string path, Window? from)
    {
        if (path.EndsWith(RecentCaptures.Extension, StringComparison.OrdinalIgnoreCase)) { OpenProject(path, from is EditorWindow ? from : home ?? from); return; }
        try { New(await Task.Run(() => PictureImport.Open(path, PictureImport.Whole))); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Error("Image non ouverte", e); await Say(from, Strings.OpenFailedTitle, Strings.PictureFailed); Leave(); }
    }

    internal static void New(Image image) => New(new Project(CrowDocument.Of(image, DateTime.Now), image, null));
    internal static void New(Project project) => Show(new EditorWindow(project, RecentCaptures.NewPath(LibraryFolder, project.Document.Captured)));

    internal static async Task PickFile(Window from)
    {
        var found = await from.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [new(Strings.OpenFileFilter) { Patterns = [.. PictureImport.Extensions.Append(RecentCaptures.Extension).Select(x => "*" + x)] }] });
        foreach (var file in found) if (file.TryGetLocalPath() is { } path) OpenFile(path, from);
    }

    /// <summary>Met un fichier à la Corbeille. Ouvert, un projet laisse sa place au suivant ; la fenêtre d'une vidéo se ferme. Faux s'il est toujours là.</summary>
    internal static bool Recycle(string path)
    {
        var film = VideoOf(path);
        if (film?.IsExporting == true) return false; // l'export la lit encore
        film?.Close();
        var open = EditorOf(path);
        open?.Rescue(); // attend une écriture en cours, qui recréerait le fichier
        try { Trash.Take(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { Log.Error("Suppression d'une capture", e); }
        if (File.Exists(path)) return false;
        ReadCaptures(); // son texte sort de l'index
        open?.Vanish();
        return true;
    }

    /// <summary>Montre le fichier dans son dossier ; sous Linux, le dossier seul, faute de commande commune à tous les bureaux.</summary>
    internal static void Reveal(string path)
    {
        try { (OperatingSystem.IsLinux() ? System.Diagnostics.Process.Start("xdg-open", [Path.GetDirectoryName(path)!]) : null)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { Log.Error("Dossier non ouvert", e); }
    }

    /// <summary>Copie une image. Faux si le presse-papiers est indisponible.</summary>
    internal static async Task<bool> Copy(Window from, Image image)
    {
        try { var bitmap = Ui.Bitmap(image); /* sans la libérer : Linux ne la demande qu'au collage */ await from.Clipboard!.SetBitmapAsync(bitmap); await from.Clipboard!.FlushAsync(); return true; }
        catch (Exception e) { Log.Error("Presse-papiers", e); return false; }
    }

    /// <summary>Image à glisser vers une autre application, comme fichier.</summary>
    internal static async Task Drag(Avalonia.Input.PointerPressedEventArgs press, Window from, Image image, DateTime captured)
    {
        string path = Path.Combine(TempFolder, ImageExporter.FileName(captured) + ".png");
        await Task.Run(() => { Directory.CreateDirectory(TempFolder); ImageExporter.Write(path, ImageExporter.Png(image)); });
        await Drag(press, from, path);
    }

    /// <summary>Glisse un fichier vers une autre application.</summary>
    internal static async Task Drag(Avalonia.Input.PointerPressedEventArgs press, Window from, string path)
    {
        if (await from.StorageProvider.TryGetFileFromPathAsync(path) is not { } file) return;
        var data = new Avalonia.Input.DataTransfer();
        data.Add(Avalonia.Input.DataTransferItem.CreateFile(file));
        await Avalonia.Input.DragDrop.DoDragDropAsync(press, data, Avalonia.Input.DragDropEffects.Copy);
    }
}

static class Program
{
    static FileStream? alone; // tenu ouvert jusqu'à l'arrêt

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--help"]) { CommandLine.Tell(Strings.DeskCommandHelp); return 0; }
        string? order = Order(args);
        try { if (order is not null && !IsOwn(order)) CommandLine.Unpack(order); }
        catch (FormatException e) { CommandLine.Tell($"{e.Message}\n\n{Strings.DeskCommandHelp}"); return 2; }
        string[] files = order is not null ? [order] : [.. args.Where(File.Exists).Select(Path.GetFullPath)];
        if (IsFirst())
        {
            if (OperatingSystem.IsLinux()) Environment.CurrentDirectory = "/"; // c'était celui du projet ouvert : .NET y chercherait des programmes avant ceux du système
            return Build().StartWithClassicDesktopLifetime(files.Length > 0 ? files : args);
        }
        if (files.Length == 0) files = args is [Startup.Argument] ? [] : ["--show"];
        foreach (string message in files) OpenRequests.Send(message, App.Channel);
        return 0;
    }

    static bool IsOwn(string order) => order is "--show" or "--draw" or "--pins" or "--record" or "--pause";
    /// <summary>L'ordre de cette ligne de commande ; null si elle n'en donne pas.</summary>
    internal static string? Order(string[] args) => args is [var only] && IsOwn(only) ? only : CommandLine.Is(args) ? CommandLine.Pack(args, Environment.CurrentDirectory) : null;

    /// <summary>Faux si CROW tourne déjà. Le système rend ce fichier à la fin du programme, même brutale.</summary>
    static bool IsFirst()
    {
        try { Directory.CreateDirectory(App.Folder); alone = new(Path.Combine(App.Folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
    }

    static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect();
}
