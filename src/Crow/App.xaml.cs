using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Library;
using Crow.Resources;
using Crow.Overlay;
using Crow.Record;
using Crow.Shell;
using Crow.Trigger;
using Crow.Write;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Windows.Win32;

namespace Crow;

public partial class App : Application
{
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CROW");
    internal static readonly string LogFolder = Path.Combine(Folder, "logs");
    /// <summary>Fichiers glissés vers une autre application, qui peut les lire bien après le dépôt : vidé au démarrage seulement.</summary>
    internal static readonly string TempFolder = Path.Combine(Folder, "temp");
    internal static readonly string LibraryFolder = Path.Combine(Folder, "Library");
    internal static readonly string VideoFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify), "CROW");
    internal static readonly string ImageFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify), "CROW");
    static readonly string SettingsPath = Path.Combine(Folder, "settings.json");

    EventWaitHandle? showMain, quit;
    TrayIcon? tray;
    HotkeyService? hotkeys;
    MainWindow? main;
    SettingsWindow? settingsWindow;
    FirstRunWindow? firstRun;
    SelectionSession? selector;
    (Window From, IReadOnlyCollection<Window> Windows)? hidden; // fenêtres de CROW retirées de l'écran le temps d'une capture
    EditorWindow? renewed; // son image sera remplacée par la capture en cours
    const int FilmDelay = 3; // secondes avant de filmer
    Countdown? countdown;
    ScrollCapture? scroll; // page en cours d'assemblage
    ScrollChoice? scrollChoice; // avant elle : par CROW ou à la main
    bool crashing;
    StepBar? stepBar; // guide en cours
    Action? endSteps;
    CaptureRequest? planned; // à la fin du compte à rebours
    bool filmNext; // une vidéo commence à la fin du compte à rebours
    Recorder? recorder;
    RecordingBar? recordingBar;

    /// <summary>Ce que contiennent les captures, pour les retrouver.</summary>
    internal static readonly CaptureIndex Index = new(LibraryFolder, Path.Combine(Folder, "index.json"));

    /// <summary>Lit en arrière-plan les captures nouvelles ou modifiées.</summary>
    internal static async void ReadCaptures()
    {
        if (Current is not App app) return;
        string[] open = [.. app.Windows.OfType<EditorWindow>().Where(w => !w.IsGone).Select(w => w.ProjectPath)];
        try { await Task.Run(() => Index.Refresh(() => app.recorder is not null || app.selector?.IsOpen == true || app.scroll is not null, Settings.ReadCaptures, open)); }
        catch (Exception e) { Log.Error("Lecture des captures", e); }
    }

    /// <summary>Document d'une capture, tel qu'il est dans l'éditeur s'il y est ouvert.</summary>
    internal static async Task<CrowDocument> Document(string path) => EditorOf(path)?.Document ?? await Task.Run(() => CrowFile.Document(path));

    /// <summary>Change ce qui accompagne une capture, ouverte ou non.</summary>
    /// <exception cref="IOException">Ou celles de <see cref="CrowFile.Read"/>.</exception>
    internal static async Task Note(string path, Func<CrowDocument, CrowDocument> change)
    {
        if (EditorOf(path) is { } editor) { editor.Note(change); return; }
        await Task.Run(() =>
        {
            var project = CrowFile.Read(path);
            if (change(project.Document) is var next && next != project.Document) CrowFile.Write(path, next, project.Image, project.Png!);
        });
    }

    internal static bool IsFilming => Current is App { recorder: not null };

    internal static Settings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Un seul objet, propre à la session Windows : son existence désigne l'instance active, son signal lui demande d'ouvrir sa fenêtre. Son nom date d'avant cette fenêtre : le changer laisserait deux versions tourner ensemble.
        bool first;
        bool atStartup = e.Args is [Shell.Startup.Argument];
        string? order = CommandLine.Is(e.Args) ? CommandLine.Pack(e.Args, Environment.CurrentDirectory) : null;
        if (e.Args is ["--help"]) { CommandLine.Tell(Strings.CommandHelp); Shutdown(); return; }
        if (order is not null)
            try { CommandLine.Unpack(order); }
            catch (FormatException x) { CommandLine.Tell($"{x.Message}\n\n{Strings.CommandHelp}"); Shutdown(2); return; }
        string? file = order is null && !atStartup && e.Args is [{ Length: > 0 } given] ? Path.GetFullPath(given) : null; // double-clic sur un projet
        Environment.CurrentDirectory = AppContext.BaseDirectory; // c'était celui du projet ouvert : Windows y chercherait des programmes
        try { showMain = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CROW.ShowSettings", out first); }
        catch (UnauthorizedAccessException) { first = false; } // instance existante lancée en administrateur
        if (!first)
        {
            PInvoke.AllowSetForegroundWindow(PInvoke.ASFW_ANY);
            if ((order ?? file) is { } message) OpenRequests.Send(message);
            else if (!atStartup) showMain?.Set();
            Shutdown();
            return;
        }
        quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CROW.Quit"); // signalé par l'installeur, qui remplace ou retire les fichiers

        Log.Start(LogFolder);
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            Log.Error("Exception imprévue", x.Exception);
            if (crashing) return; // la même erreur se répète pendant que le message est à l'écran
            crashing = true;
            foreach (var editor in Windows.OfType<EditorWindow>()) // proposés au prochain démarrage
                try { editor.Rescue(); }
                catch (Exception e) { Log.Error("Sauvegarde avant l'arrêt", e); }
            tray?.Dispose();
            try { Dialog.Tell(null, Strings.AppName, Strings.UnexpectedError); }
            catch (Exception) { MessageBox.Show(Strings.UnexpectedError, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Error); } // WPF ne sait plus montrer de fenêtre
            Environment.Exit(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log.Error("Exception imprévue hors du fil d'interface", (Exception)x.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, x) => { Log.Error("Tâche en échec", x.Exception); x.SetObserved(); };
        Log.Info($"Démarrage {typeof(App).Assembly.GetName().Version?.ToString(3)}, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}");

        try { if (Directory.Exists(TempFolder)) Directory.Delete(TempFolder, recursive: true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Error("Dossier temporaire", x); }

        (Settings, var state) = Settings.Load(SettingsPath);
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Palette.Apply(Settings.Theme);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        tray = new TrayIcon(Start, () => { if (IsFilming) recorder!.Stop(); else Run(new(CaptureKind.Zone)); }, Record, () => Pause(recorder?.IsPaused == false), LibraryFolder, OpenProject, () => ShowMain(), ShowSettings, Quit);
        selector = new SelectionSession(Use, Film, () => ShowHidden(activate: true), Later);
        selector.Prepare();
        ThreadPool.RegisterWaitForSingleObject(showMain!, (_, _) => Dispatcher.BeginInvoke(() => ShowMain()), null, Timeout.Infinite, executeOnlyOnce: false);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, executeOnlyOnce: false); // l'installeur peut redemander après un refus
        OpenRequests.Listen(message => Dispatcher.BeginInvoke(() => { if (CommandLine.Is(message)) Obey(message); else OpenProject(message); }));
        hotkeys = new HotkeyService(action =>
        {
            if (action == HotkeyAction.Record) { Record(); return; }
            if (action == HotkeyAction.Draw) { Draw(); return; }
            if (action == HotkeyAction.Pins) { PinWindow.ToggleThrough(); return; }
            if (action == HotkeyAction.Pause) { Pause(recorder?.IsPaused == false); return; }
            if (action >= HotkeyAction.Preset1) { Start(Settings.Presets[action - HotkeyAction.Preset1]); return; }
            if (action == HotkeyAction.Capture) firstRun?.Received();
            Run(new(action == HotkeyAction.Capture ? CaptureKind.Zone : CaptureKind.LastZone));
        });
        foreach (var action in Enum.GetValues<HotkeyAction>())
            if (Settings.HotkeyOf(action) is { } hotkey && hotkeys.Set(action, hotkey) is var result and not HotkeyResult.Ok)
            {
                Log.Info($"Raccourci refusé : {action}, {result}");
                if (result == HotkeyResult.UsedByCrow) continue; // une action ajoutée depuis : le choix de l'utilisateur passe avant
                tray.Notify(Strings.HotkeyStartTitle, string.Format(Strings.HotkeyStartText, hotkey.Display()));
            }
        if (state != SettingsState.Ok) tray.Notify(Strings.SettingsResetTitle, state == SettingsState.Reset ? Strings.SettingsResetText : Strings.SettingsLockedText);
        if (RecentCaptures.Interrupted(LibraryFolder) is { Count: > 0 } lost) Dispatcher.BeginInvoke(() => Recover(lost));
        RecoverVideos();
        _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => Dispatcher.BeginInvoke(() => { ReadCaptures(); LookForUpdate(); }), TaskScheduler.Default); // une fois Windows démarré
        if (order is not null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Obey(order));
        if (file is not null) OpenProject(file);
        else if (order is null && !atStartup && Settings.FirstRunDone) ShowMain();
        if (Settings.FirstRunDone) return;
        firstRun = new FirstRunWindow(hotkeys, () => ShowSettings(hotkeysPage: true));
        firstRun.Closed += (_, _) => firstRun = null;
        firstRun.Show();
        firstRun.Activate();
    }

    // Mode clair ou sombre, ou contraste élevé, changé dans Windows.
    void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color) Dispatcher.BeginInvoke(() => Palette.Apply(Settings.Theme));
    }

    /// <summary>Capture demandée dans une fenêtre de CROW : elles quittent toutes l'écran d'ici là. Pour les capturer elles-mêmes, il reste le raccourci.</summary>
    internal async void Capture(Window from, CaptureKind mode, int delay = 0, CaptureUse use = CaptureUse.Photo)
    {
        if (hidden is not null || countdown is not null) return;
        Window[] windows = [.. Windows.Cast<Window>().Where(w => w.IsVisible && w is not (SelectionWindow or PinWindow or DrawWindow or DrawBar))];
        hidden = (from, windows);
        Foreground.Hide(windows, yield: delay > 0);
        if (delay == 0) Run(new(mode, use)); else if (await Wait(new(mode, use), delay)) Run(planned!);
    }

    /// <summary>Attente demandée dans le sélecteur, qui se rouvre ensuite.</summary>
    async void Later(int delay) { var use = selector!.Use; if (await Wait(new(CaptureKind.Zone, use), delay)) Run(planned!); }

    /// <returns>Faux si l'utilisateur renonce.</returns>
    async Task<bool> Wait(CaptureRequest request, int delay)
    {
        planned = request;
        countdown = Countdown.Start(delay);
        bool capture = await countdown.Done;
        countdown = null;
        if (!capture) ShowHidden(activate: true);
        return capture;
    }

    void ShowHidden(bool activate)
    {
        if (hidden is not { } h) return;
        (hidden, renewed) = (null, null);
        Foreground.Show(h.Windows);
        if (activate) Foreground.Take(h.From);
    }

    /// <summary>Exécute une ligne de commande (TRG-07).</summary>
    async void Obey(string message)
    {
        try
        {
            var command = CommandLine.Unpack(message);
            if (command.Preset is { } name)
            {
                var preset = Settings.Presets.Find(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) ?? (int.TryParse(name, out int rank) ? Settings.Presets.ElementAtOrDefault(rank - 1) : null);
                if (preset is null) tray!.Notify(Strings.CommandFailed, string.Format(Strings.CommandNoPreset, name)); else Start(preset);
            }
            else if (command.Delay == 0) Run(command.Request!);
            else if (countdown is null && await Wait(command.Request!, command.Delay)) Run(planned!);
        }
        catch (FormatException e) { Log.Error("Ligne de commande", e); tray!.Notify(Strings.CommandFailed, e.Message); }
    }

    /// <summary>Reprend l'image d'une capture ouverte, en gardant ses annotations (CAP-21).</summary>
    internal void Renew(EditorWindow editor)
    {
        if (hidden is not null || countdown is not null) return;
        renewed = editor;
        Capture(editor, CaptureKind.Zone);
    }

    /// <summary>Filme, ou arrête la vidéo en cours (REC-01).</summary>
    internal void Record() { if (recorder is not null) recorder.Stop(); else Run(new(CaptureKind.Zone, CaptureUse.Video)); }

    /// <summary>Lance une capture préparée (CAP-16). Une vidéo en cours s'arrête, comme avec son raccourci.</summary>
    internal void Start(Preset preset) { if (preset.Use == CaptureUse.Video && recorder is not null) recorder.Stop(); else Run(preset.Request); }

    /// <summary>Retire un préréglage ; les raccourcis des suivants changent de place avec eux.</summary>
    internal void RemovePreset(int index)
    {
        for (int i = index; i < Settings.Presets.Count; i++) hotkeys!.Set(HotkeyAction.Preset1 + i, null);
        Update(Settings with { Presets = [.. Settings.Presets.Where((_, i) => i != index)] });
        for (int i = index; i < Settings.Presets.Count; i++) hotkeys!.Set(HotkeyAction.Preset1 + i, Settings.Presets[i].Hotkey);
    }

    void Pause(bool on)
    {
        if (recorder is null || recorder.IsStopping) return;
        if (on) recorder.Pause(); else recorder.Resume();
        tray!.Paused = on;
        recordingBar?.Refresh();
    }

    // Session verrouillée : il n'y a plus rien à filmer, et ce qui s'entend ne regarde personne.
    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) Dispatcher.BeginInvoke(() =>
        {
            if (filmNext) countdown?.End(capture: false);
            Pause(true);
        });
    }

    async void Film(RecordTarget target)
    {
        if (recorder is not null) return;
        using var frame = target.Window == 0 ? new RecordingFrame(target.Zone) : null; // une fenêtre filmée est encadrée par Windows, qui la suit
        using var camera = Settings.ShowWebcam ? new Webcam(Settings.WebcamId) : null; // dès le compte à rebours : elle met une ou deux secondes à s'allumer
        using var preview = camera is null ? null : new WebcamPreview(camera, Settings.Webcam, target);
        filmNext = true;
        bool go = await Wait(new(CaptureKind.Zone), FilmDelay);
        filmNext = false;
        if (!go) return;
        var now = DateTime.Now;
        recorder = new Recorder(target, Path.Combine(VideoFolder, ImageExporter.FileName(now) + ".mp4"), Settings.VideoFps, Settings.VideoQuality, Settings.ShowPointer || Settings.ShowClicks, marks: Settings.ShowClicks || Settings.ShowKeys ? new(Settings.ShowClicks, Settings.ShowKeys, InputSource.Windows, own: Settings.PauseHotkey) : null, camera: camera, look: Settings.Webcam, inputs: [.. Settings.RecordSound ? [new SoundInput(false)] : Array.Empty<SoundInput>(), .. Settings.RecordMicrophone ? [new SoundInput(true)] : Array.Empty<SoundInput>()]);
        string? made = null;
        tray!.Recording = true;
        recordingBar = RecordingBar.Show(recorder, target.Zone, frame, () => Pause(recorder?.IsPaused == false), camera);
        Follow();
        try
        {
            var video = await recorder.Done;
            Log.Info($"Vidéo de {video.Length.TotalSeconds:F1} s, {video.Frames} images, {video.Dropped} perdues, {(video.Hardware ? "carte graphique" : "processeur")}");
            bool usable = !video.Path.EndsWith(LostVideos.Part);
            if (usable) made = video.Path;
            if (!usable || video.End != RecordingEnd.Normal || video.SoundLost || Lost(video) > 1) Tell(Strings.VideoSavedTitle, About(video), video.Path);
        }
        catch (Exception e) when (LostVideos.IsFull(e)) { tray.Notify(Strings.VideoFullTitle, Strings.VideoFullText); }
        catch (Exception) { tray.Notify(Strings.VideoFailedTitle, Strings.VideoFailedText); } // déjà dans le journal
        recorder = null;
        tray.Recording = false;
        recordingBar.Close();
        recordingBar = null;
        Follow();
        foreach (Window w in Windows) (w is EditorWindow e ? e.Captures : (w as MainWindow)?.Captures)?.Read(); // le dossier des vidéos vient peut-être d'être créé
        ShowHidden(activate: made is null);
        if (made is not null) OpenVideo(made);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeImages);
    }

    /// <summary>Filmer, ou arrêter : les boutons suivent.</summary>
    void Follow()
    {
        main?.Follow();
        foreach (var editor in Windows.OfType<EditorWindow>()) editor.FollowFilm();
    }

    /// <summary>Revoir et découper une vidéo, dans sa fenêtre si elle est déjà ouverte.</summary>
    internal void OpenVideo(string path)
    {
        if (VideoOf(path) is not { } open)
        {
            ShowAccelerated(new VideoWindow(path));
            return;
        }
        if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
        Foreground.Take(open);
    }

    internal static void Tell(string title, string text) => (Current as App)?.tray?.Notify(title, text);

    internal void Tell(string title, string text, string path) => tray!.Notify(title, text, () => Reveal(path));

    /// <summary>Remet en état, sans rien demander, les vidéos qu'un arrêt brutal a coupées (REC-06).</summary>
    async void RecoverVideos()
    {
        var all = await Task.Run(() => LostVideos.Find(VideoFolder).Select(p => LostVideos.Recover(p)).Where(v => v.Outcome != LostVideos.Outcome.Empty).ToList());
        if (all.Count == 0) return;
        Log.Info($"Vidéos interrompues : {string.Join(", ", all.Select(v => v.Outcome))}");
        var (title, text, shown) = About(all);
        Tell(title, text, shown);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeImages);
    }

    /// <summary>Avec son dossier : sans lui, un faux explorer.exe posé à côté d'un projet passerait avant le vrai.</summary>
    internal static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>Ouvre un dossier de CROW dans l'Explorateur, créé au besoin. Faux si Windows refuse.</summary>
    internal static bool OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Log.Error("Dossier", e); return false; }
    }

    internal static void Reveal(string path)
    {
        try { System.Diagnostics.Process.Start(Explorer, $"/select,\"{path}\"")?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { Log.Error("Dossier non ouvert", e); }
    }

    async void Run(CaptureRequest request)
    {
        if (endSteps is not null) { endSteps(); return; } // elle termine aussi un guide
        if (scroll is not null) { scroll.Stop(); return; } // la touche de capture termine le défilement
        if (scrollChoice is not null) { Foreground.Take(scrollChoice); return; }
        if (countdown is not null) { planned = request; countdown.End(capture: true); return; } // un raccourci n'attend pas
        foreach (var w in DrawWindow.All) w.LetThrough(yield: false); // les traits seront dans l'image, la souris est au sélecteur
        try { await selector!.Open(request); }
        catch (Exception e)
        {
            Log.Error("Capture", e);
            while (!CaptureDiagnostics.DesktopIsShown()) await Task.Delay(500); // le message attend le retour au bureau
            tray!.Notify(Strings.CaptureFailedTitle, Strings.CaptureFailedText);
        }
    }

    /// <summary>Dessine sur l'écran du pointeur (OVL-03) ; sinon rend la souris aux applications en gardant les traits.</summary>
    internal static void Draw()
    {
        if (Current is App { selector.IsOpen: true }) return; // ses images cacheraient le dessin
        var all = DrawWindow.All.ToList();
        if (all.Exists(w => !w.Through))
        {
            foreach (var w in all) if (w.IsBlank) w.Close(); else w.LetThrough();
            return;
        }
        var here = Displays.UnderPointer();
        if (all.Find(w => w.Display.Name == here.Name) is not { } window)
        {
            window = new DrawWindow(here);
            window.Closed += (_, _) => Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeWindow);
        }
        window.Resume();
    }

    internal static string PauseHotkey => (Current as App)?.hotkeys?[HotkeyAction.Pause]?.Display() ?? "";
    internal static string PinsHotkey => (Current as App)?.hotkeys?[HotkeyAction.Pins]?.Display() ?? "";

    /// <param name="path">Projet à ouvrir pour l'éditer.</param>
    /// <param name="place">Où l'image a été prise ; null : au centre.</param>
    internal static void Pin(System.Windows.Media.Imaging.BitmapSource flat, string path, PixelRect? place = null)
    {
        var pin = new PinWindow(flat, path, place);
        pin.Closed += (_, _) => Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeWindow);
    }

    async void Export(System.Windows.Media.Imaging.BitmapSource flat, string path)
    {
        try { await Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(path)!); ImageExporter.Write(path, ImageExporter.For(path, flat, Settings.JpegQuality)); }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { Log.Error("Image enregistrée", e); tray!.Notify(Strings.PresetFileFailed, Strings.PresetFileFailedText); return; }
        Tell(Strings.PresetFiled, Path.GetFileName(path), path);
    }

    /// <summary>Une épingle n'a pas d'éditeur pour enregistrer sa capture.</summary>
    async void Keep(CrowDocument document, System.Windows.Media.Imaging.BitmapSource image, string path)
    {
        try { await Task.Run(() => { Directory.CreateDirectory(LibraryFolder); CrowFile.Write(path, document, image, ImageExporter.Png(image)); }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Capture épinglée", e); tray!.Notify(Strings.PinName, Strings.PinSaveFailed); }
    }

    /// <summary>Enregistre un guide : une capture à chaque clic, jusqu'à ce que l'utilisateur termine (CAP-20).</summary>
    /// <param name="from">Fenêtre de CROW qui le demande ; elles quittent toutes l'écran.</param>
    /// <param name="last">Dernière étape d'un guide à continuer ; null : un nouveau.</param>
    internal async void RecordSteps(Window from, GuideStep? last = null)
    {
        if (hidden is not null || countdown is not null || stepBar is not null || selector!.IsOpen) return;
        var guide = last ?? new(Guid.NewGuid(), string.Format(Strings.GuideName, DateTime.Now.ToString("g")), 0, "");
        Window[] windows = [.. Windows.Cast<Window>().Where(w => w.IsVisible && w is not (SelectionWindow or PinWindow or DrawWindow or DrawBar))];
        var done = new TaskCompletionSource();
        var paths = new Stack<string>();
        int number = guide.Number;
        var writing = Task.CompletedTask; // une étape après l'autre, sans retarder le clic suivant
        void Then(Action act) => writing = writing.ContinueWith(_ => act(), TaskScheduler.Default);
        stepBar = new StepBar(undo: () => Then(() => Dispatcher.Invoke(() =>
        {
            if (!paths.TryPop(out string? path)) return;
            Recycle(path);
            stepBar!.Count = --number - guide.Number;
        })), done: () => done.TrySetResult());
        hidden = (from, windows);
        Foreground.Hide(windows, yield: true);
        if (!stepBar.Open())
        {
            stepBar = null;
            ShowHidden(activate: true);
            tray!.Notify(Strings.CaptureFailedTitle, Strings.CaptureFailedText);
            return;
        }
        endSteps = () => done.TrySetResult();
        using var capturer = new ScreenCapturer();
        using (var steps = StepRecorder.OfWindows(shot => Dispatcher.BeginInvoke(() => Then(() => Keep(shot))), capturer.Shoot))
        {
            steps.Start();
            await done.Task;
        }
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background); // une dernière étape est peut-être en chemin
        await writing;
        stepBar.Close();
        (stepBar, endSteps) = (null, null);
        Log.Info($"Guide : {paths.Count} étapes");
        ShowHidden(activate: paths.Count == 0);
        if (paths.Count > 0) OpenGuide(guide.Id);

        void Keep(StepShot shot)
        {
            if (number >= GuideStep.MaxSteps) { done.TrySetResult(); return; }
            try
            {
                var now = DateTime.Now;
                string path = RecentCaptures.NewPath(LibraryFolder, now);
                Directory.CreateDirectory(LibraryFolder);
                CrowFile.Write(path, Guides.Document(shot, now, guide with { Number = number + 1 }), shot.Image, ImageExporter.Png(shot.Image));
                Dispatcher.Invoke(() => { paths.Push(path); stepBar!.Count = ++number - guide.Number; });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error("Étape non enregistrée", e);
                Dispatcher.Invoke(() => tray!.Notify(Strings.Guide, Strings.PinSaveFailed));
                done.TrySetResult();
            }
        }
    }

    /// <summary>Montre un guide, relu dans les captures.</summary>
    internal async void OpenGuide(Guid id)
    {
        if (Windows.OfType<GuideWindow>().FirstOrDefault(w => w.Id == id) is { } open)
        {
            var closed = new TaskCompletionSource(); // elle enregistre, et laisse place à sa version à jour
            open.Closed += (_, _) => closed.TrySetResult();
            open.Close();
            await closed.Task;
        }
        var steps = await Task.Run(() => Guides.Find(LibraryFolder, id));
        if (steps.Count == 0 || Windows.OfType<GuideWindow>().Any(w => w.Id == id)) return; // demandé deux fois de suite
        var window = new GuideWindow(id, steps);
        window.Closed += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeWindow);
        window.Show();
        Foreground.Take(window);
    }

    void Use(Shot shot)
    {
        switch (shot.Request.Use)
        {
            case CaptureUse.Scroll: Scroll(shot); break;
            case CaptureUse.Text: ReadText(shot.Image); break;
            default: Edit(shot); break;
        }
    }

    /// <summary>Assemble une page qui défile, puis l'ouvre dans l'éditeur (CAP-12).</summary>
    async void Scroll(Shot shot)
    {
        var zone = shot.Zone;
        using var frame = new RecordingFrame(zone);
        scrollChoice = new(Settings.ScrollByHand);
        bool? answer = await scrollChoice.Ask();
        scrollChoice = null;
        if (answer is not { } byHand) { ShowHidden(activate: true); return; }
        if (byHand != Settings.ScrollByHand) Update(Settings with { ScrollByHand = byHand });
        await Task.Delay(250); // la question quitte l'écran
        (int X, int Y) at = (shot.At.X, zone.Y + zone.Height / 3); // assez haut pour qu'un survol ne marque que ce qui est déjà pris
        PInvoke.SetCursorPos(at.X, at.Y);
        bool Wheel(int notches)
        {
            PInvoke.GetCursorPos(out var mouse);
            if (Math.Abs(mouse.X - at.X) + Math.Abs(mouse.Y - at.Y) > 60) return false; // la main tremble ; au-delà, elle reprend la souris
            PInvoke.SetCursorPos(at.X, at.Y);
            PInvoke.mouse_event(global::Windows.Win32.UI.Input.KeyboardAndMouse.MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, 0, 0, -120 * notches, 0);
            return true;
        }
        using var capturer = new ScreenCapturer();
        bool dropped = false;
        scroll = new ScrollCapture(shot.Image, () => capturer.Shoot(zone), Wheel) { Auto = !byHand };
        var bar = ScrollBar.Show(scroll, zone, () => { dropped = true; scroll?.Stop(); });
        var (image, end) = (shot.Image, ScrollEnd.Lost);
        try { (image, end) = await Task.Run(scroll.Run); }
        catch (Exception e) { Log.Error("Défilement", e); }
        scroll = null;
        bar.Close();
        if (dropped) { ShowHidden(activate: true); return; }
        Log.Info($"Défilement : {image.PixelHeight} lignes, {end}");
        Edit(shot with { Image = image, Pointer = null });
        if (end == ScrollEnd.Lost) tray!.Notify(Strings.ScrollLostTitle, Strings.ScrollLostText);
        else if (end == ScrollEnd.Full) tray!.Notify(Strings.ScrollFullTitle, Strings.ScrollFullText);
    }

    /// <summary>Copie le texte d'une image, lu sur ce poste (CAP-19).</summary>
    async void ReadText(System.Windows.Media.Imaging.BitmapSource image)
    {
        string? text = null;
        try { text = await ScreenText.Read(image); }
        catch (Exception e) { Log.Error("Lecture du texte", e); }
        if (text is null) tray!.Notify(Strings.TextFailedTitle, ScreenText.Missing);
        else if (text == "") tray!.Notify(Strings.TextNoneTitle, Strings.TextNoneText);
        else if (ClipboardWriter.CopyText(text)) tray!.Notify(Strings.TextCopied, string.Format(Strings.TextCopiedText, text.Length)); // pas le texte : Windows garde ses notifications
        else tray!.Notify(Strings.CopyFailedTitle, Strings.ClipboardBusyText);
    }

    /// <summary>Ouvre comme une capture une image venue d'ailleurs.</summary>
    internal void New(System.Windows.Media.Imaging.BitmapSource image) => New(new Project(CrowDocument.Of(image, DateTime.Now), image, null));
    internal void New(Project project) => ShowAccelerated(new EditorWindow(project, RecentCaptures.NewPath(LibraryFolder, project.Document.Captured)));

    /// <summary>Ouvre l'image dans l'éditeur, ou l'envoie où la demande le dit.</summary>
    void Edit(Shot shot)
    {
        var (image, pointer, issue, target, pinned) = (shot.Image, shot.Pointer, shot.Issue, shot.Request.Target, shot.Request.Use == CaptureUse.Pin);
        var (editor, again) = (hidden?.From as EditorWindow ?? LastEditor(), renewed);
        ShowHidden(activate: false);
        if (again is { IsGone: false, IsLoaded: true } && !pinned) { again.Renew(image, pointer); Foreground.Take(again); return; }
        var now = DateTime.Now;
        var document = CrowDocument.Of(image, now, pointer);
        var flat = pointer is null ? image : DocumentRenderer.Flatten(document, image);
        if (Settings.CopyAfterCapture && target != CaptureTarget.File || target == CaptureTarget.Clipboard) CopyCapture(flat);
        var (project, path) = (new Project(document, image, null), RecentCaptures.NewPath(LibraryFolder, now));
        if (pinned) { Pin(flat, path, shot.Zone); Keep(document, image, path); }
        else if (target != CaptureTarget.Editor)
        {
            Keep(document, image, path);
            if (target == CaptureTarget.Clipboard) tray!.Notify(Strings.PresetCopied, string.Format(Strings.PresetCopiedText, image.PixelWidth, image.PixelHeight), () => OpenProject(path));
            else Export(flat, shot.Request.Output ?? Path.Combine(ImageFolder, Path.GetFileNameWithoutExtension(path) + ".png"));
        }
        else
        {
            if (editor is { WindowState: WindowState.Minimized }) editor.WindowState = WindowState.Normal;
            if (editor?.TryReplace(project, path) == true) Foreground.Take(editor); // la même fenêtre sert aux captures qui s'enchaînent ; la précédente reste dans l'historique
            else ShowAccelerated(new EditorWindow(project, path));
        }
        if (issue == CaptureIssue.None) return;
        Log.Info($"Capture incomplète : {issue}");
        if (issue == CaptureIssue.ProtectedWindow) tray!.Notify(Strings.ProtectedTitle, Strings.ProtectedWindowText);
        else tray!.Notify(Strings.BlackCenterTitle, Strings.BlackCenterText);
    }

    // Rendu accéléré tant qu'un éditeur ou une vidéo est ouvert, et seulement alors : au repos, ses tampons graphiques pèseraient environ 250 Mo (NFR-02).
    static void ShowAccelerated(Window editor)
    {
        RenderOptions.ProcessRenderMode = RenderMode.Default;
        editor.Closed += (_, _) => Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (!Current.Windows.Cast<Window>().Any(w => w is EditorWindow or VideoWindow)) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            FreeWindow();
        });
        editor.Show();
        Foreground.Take(editor);
    }

    /// <summary>Après la fermeture d'une fenêtre : WPF ne rend ses tampons qu'à l'affichage suivant, qu'une fenêtre hors de l'écran provoque.</summary>
    static void FreeWindow()
    {
        var last = new Window { Width = 40, Height = 40, Left = -32000, Top = -32000, WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        last.Show();
        last.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        last.Close();
        FreeImages();
    }

    /// <summary>Dernier éditeur utilisé, sauf s'il attend une réponse dans une boîte de dialogue.</summary>
    EditorWindow? LastEditor() => Windows.OfType<EditorWindow>().Where(w => !w.IsGone && PInvoke.IsWindowEnabled(new(new WindowInteropHelper(w).Handle))).MaxBy(w => w.Used);

    internal static EditorWindow? EditorOf(string path) => Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => !w.IsGone && w.ProjectPath.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Faux si cette capture est ouverte et que ses dernières annotations, masques compris, n'ont pas pu être enregistrées : rien ne doit sortir de son fichier.</summary>
    internal static bool UpToDate(string path) => EditorOf(path)?.Rescue() ?? true;

    static VideoWindow? VideoOf(string path) => Current.Windows.OfType<VideoWindow>().FirstOrDefault(w => w.VideoPath.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Raison à donner à l'utilisateur quand <see cref="CrowFile.Read"/> échoue.</summary>
    internal static string? WhyUnreadable(Exception e) => e switch
    {
        NotSupportedException => Strings.OpenNewer,
        InvalidDataException => Strings.OpenDamaged,
        IOException or UnauthorizedAccessException => Strings.OpenUnreachable,
        _ => null,
    };

    /// <summary>Met un projet ou une vidéo à la Corbeille. Ouvert, un projet laisse sa place au suivant ; la fenêtre d'une vidéo se ferme. Faux s'il est toujours là.</summary>
    internal static bool Recycle(string path)
    {
        if (RecentCaptures.IsVideo(path))
        {
            if (VideoWindow.Exports(path)) return false; // l'export la lit encore
            VideoOf(path)?.Close();
            if (!IsFree(path)) return false;
        }
        var open = EditorOf(path);
        open?.Rescue(); // attend une écriture en cours, qui recréerait le fichier
        try { FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Suppression d'une capture", e); }
        if (File.Exists(path)) return false;
        ReadCaptures(); // son texte sort de l'index
        open?.Vanish();
        return true;
    }

    /// <summary>Vrai dès que plus aucun programme ne lit ce fichier : le lecteur de vidéo le rend un instant après sa fermeture, et Windows afficherait sinon sa propre erreur.</summary>
    static bool IsFree(string path)
    {
        for (int tries = 0; ; tries++)
            try { using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries == 20) { Log.Error("Vidéo encore lue", e); return false; }
                Thread.Sleep(50);
            }
    }

    void OpenProject(string path) => OpenProject(path, null);

    /// <param name="into">Éditeur où la montrer, à la place de la sienne. Sinon, une nouvelle fenêtre.</param>
    internal async void OpenProject(string path, EditorWindow? into)
    {
        try
        {
            var project = EditorOf(path) is null ? await Task.Run(() => CrowFile.Read(path)) : null;
            if (EditorOf(path) is { } open) // aussi s'il a été demandé deux fois
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                Foreground.Take(open);
            }
            else if (project is not null && into is not null) into.Replace(project, path);
            else if (project is not null) ShowAccelerated(new EditorWindow(project, path));
        }
        catch (Exception e) when (WhyUnreadable(e) is { } problem)
        {
            Log.Error("Projet non ouvert", e);
            Dialog.Tell(null, Strings.OpenFailedTitle, $"{problem}\n\n{Path.GetFileName(path)}");
        }
        if (into is { IsGone: true }) into.Close(); // rien n'a remplacé la capture supprimée
    }

    void Recover(IReadOnlyList<string> lost)
    {
        Log.Info($"Arrêt brutal, captures ouvertes : {lost.Count}");
        string question = lost.Count == 1 ? Strings.RecoverOne : string.Format(Strings.RecoverMany, lost.Count);
        if (!Dialog.Ask(null, Strings.AppName, question, yes: true)) return;
        foreach (string path in lost) OpenProject(path);
    }

    async void CopyCapture(System.Windows.Media.Imaging.BitmapSource image)
    {
        if (!await ClipboardWriter.Copy(image)) tray!.Notify(Strings.CopyFailedTitle, Strings.ClipboardBusyText);
    }

    /// <summary>Les images WPF ne rendent leur mémoire native qu'à leur finalisation, que rien ne presse au repos (NFR-02).</summary>
    internal static void FreeImages()
    {
        if (IsFilming) return; // tout s'arrête le temps du nettoyage : la vidéo y perdrait des images ; il est fait à sa fin
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true); // rend aussi à Windows la mémoire gardée en réserve
    }

    /// <summary>Enregistre les réglages. Faux si le fichier n'a pas pu être écrit.</summary>
    internal static bool Update(Settings settings)
    {
        Settings = settings;
        try { settings.Save(SettingsPath); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Réglages non enregistrés", e); return false; }
    }

    /// <param name="history">Afficher l'historique, même s'il y était masqué.</param>
    internal void ShowMain(bool history = false)
    {
        countdown?.End(capture: false); // elle est peut-être retirée de l'écran
        ShowHidden(activate: false); // de même, pendant une vidéo
        if (main is null)
        {
            main = new MainWindow();
            main.Closed += (_, _) => { main = null; Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeWindow); };
            main.Show();
        }
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        if (history) { main.ShowHistory(true); main.ShowImages(); }
        Foreground.Take(main);
    }

    internal void ShowSettings() => ShowSettings(hotkeysPage: false);

    void ShowSettings(bool hotkeysPage)
    {
        countdown?.End(capture: false);
        ShowHidden(activate: false);
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(hotkeys!);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
            settingsWindow.Show();
        }
        if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
        if (hotkeysPage) settingsWindow.Tabs.SelectedItem = settingsWindow.HotkeysTab;
        Foreground.Take(settingsWindow);
    }

    bool quitting;

    /// <summary>Quitte CROW, sauf si l'utilisateur garde une capture qui n'a pas pu être enregistrée : un arrêt déjà commencé ne lui laisserait plus ce choix.</summary>
    async void Quit()
    {
        if (quitting) return;
        quitting = true;
        foreach (var guide in Windows.OfType<GuideWindow>()) await guide.Keep();
        foreach (var editor in Windows.OfType<EditorWindow>())
        {
            try { editor.Close(); }
            catch (InvalidOperationException) { } // sa question est déjà à l'écran
            if (Windows.OfType<EditorWindow>().Contains(editor)) { quitting = false; return; }
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (tray is not null) Log.Info("Arrêt");
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        hotkeys?.Dispose();
        if (recorder is not null) // la vidéo en cours est gardée
        {
            recorder.Stop();
            try { recorder.Done.Wait(TimeSpan.FromSeconds(20)); } catch (AggregateException) { }
        }
        selector?.Dispose();
        tray?.Dispose();
        base.OnExit(e);
    }
}
