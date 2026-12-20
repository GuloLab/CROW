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
    static readonly string SettingsPath = Path.Combine(Folder, "settings.json");

    EventWaitHandle? showMain, quit;
    TrayIcon? tray;
    HotkeyService? hotkeys;
    MainWindow? main;
    SettingsWindow? settingsWindow;
    FirstRunWindow? firstRun;
    SelectionSession? selector;
    (Window From, IReadOnlyCollection<Window> Windows)? hidden; // fenêtres de CROW retirées de l'écran le temps d'une capture
    const int FilmDelay = 3; // secondes avant de filmer
    Countdown? countdown;
    CaptureKind planned; // à la fin du compte à rebours
    bool filmNext; // une vidéo commence à la fin du compte à rebours
    Recorder? recorder;
    RecordingBar? recordingBar;

    internal static bool IsFilming => Current is App { recorder: not null };

    internal static Settings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Un seul objet, propre à la session Windows : son existence désigne l'instance active, son signal lui demande d'ouvrir sa fenêtre. Son nom date d'avant cette fenêtre : le changer laisserait deux versions tourner ensemble.
        bool first;
        bool atStartup = e.Args is [Shell.Startup.Argument];
        string? file = !atStartup && e.Args is [{ Length: > 0 } given] ? Path.GetFullPath(given) : null; // double-clic sur un projet
        Environment.CurrentDirectory = AppContext.BaseDirectory; // c'était celui du projet ouvert : Windows y chercherait des programmes
        try { showMain = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CROW.ShowSettings", out first); }
        catch (UnauthorizedAccessException) { first = false; } // instance existante lancée en administrateur
        if (!first)
        {
            PInvoke.AllowSetForegroundWindow(PInvoke.ASFW_ANY);
            if (file is not null) OpenRequests.Send(file);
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
            foreach (var editor in Windows.OfType<EditorWindow>()) // proposés au prochain démarrage
                try { editor.Rescue(); }
                catch (Exception e) { Log.Error("Sauvegarde avant l'arrêt", e); }
            tray?.Dispose();
            MessageBox.Show(Strings.UnexpectedError, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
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
        tray = new TrayIcon(() => { if (IsFilming) recorder!.Stop(); else Run(CaptureKind.Zone); }, Record, () => Pause(recorder?.IsPaused == false), LibraryFolder, OpenProject, () => ShowMain(), ShowSettings, Shutdown);
        selector = new SelectionSession(Edit, Film, () => ShowHidden(activate: true), Later);
        selector.Prepare();
        ThreadPool.RegisterWaitForSingleObject(showMain!, (_, _) => Dispatcher.BeginInvoke(() => ShowMain()), null, Timeout.Infinite, executeOnlyOnce: false);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, Timeout.Infinite, executeOnlyOnce: true);
        OpenRequests.Listen(path => Dispatcher.BeginInvoke(() => OpenProject(path)));
        hotkeys = new HotkeyService(action =>
        {
            if (action == HotkeyAction.Record) { Record(); return; }
            if (action == HotkeyAction.Draw) { Draw(); return; }
            if (action == HotkeyAction.Pins) { PinWindow.ToggleThrough(); return; }
            if (action == HotkeyAction.Capture) firstRun?.Received();
            Run(action == HotkeyAction.Capture ? CaptureKind.Zone : CaptureKind.LastZone);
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
        if (file is not null) OpenProject(file);
        else if (!atStartup && Settings.FirstRunDone) ShowMain();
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
    /// <param name="filming">Choisir ce qu'il faut filmer.</param>
    internal async void Capture(Window from, CaptureKind mode, int delay = 0, bool filming = false)
    {
        if (hidden is not null || countdown is not null) return;
        Window[] windows = [.. Windows.Cast<Window>().Where(w => w.IsVisible && w is not (SelectionWindow or PinWindow or DrawWindow or DrawBar))];
        hidden = (from, windows);
        Foreground.Hide(windows, yield: delay > 0);
        if (delay == 0) Run(mode, filming); else if (await Wait(mode, delay)) Run(planned, filming);
    }

    /// <summary>Attente demandée dans le sélecteur, qui se rouvre ensuite.</summary>
    async void Later(int delay) { bool filming = selector!.Filming; if (await Wait(CaptureKind.Zone, delay)) Run(planned, filming); }

    /// <returns>Faux si l'utilisateur renonce.</returns>
    async Task<bool> Wait(CaptureKind mode, int delay)
    {
        planned = mode;
        countdown = Countdown.Start(delay);
        bool capture = await countdown.Done;
        countdown = null;
        if (!capture) ShowHidden(activate: true);
        return capture;
    }

    void ShowHidden(bool activate)
    {
        if (hidden is not { } h) return;
        hidden = null;
        Foreground.Show(h.Windows);
        if (activate) Foreground.Take(h.From);
    }

    /// <summary>Filme, ou arrête la vidéo en cours (REC-01).</summary>
    internal void Record() { if (recorder is not null) recorder.Stop(); else Run(CaptureKind.Zone, filming: true); }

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
        bool go = await Wait(CaptureKind.Zone, FilmDelay);
        filmNext = false;
        if (!go) return;
        var now = DateTime.Now;
        recorder = new Recorder(target, Path.Combine(VideoFolder, ImageExporter.FileName(now) + ".mp4"), Settings.VideoFps, Settings.VideoQuality, Settings.ShowPointer || Settings.ShowClicks, marks: Settings.ShowClicks || Settings.ShowKeys ? new(Settings.ShowClicks, Settings.ShowKeys) : null, camera: camera, look: Settings.Webcam, inputs: [.. Settings.RecordSound ? [new SoundInput(false)] : Array.Empty<SoundInput>(), .. Settings.RecordMicrophone ? [new SoundInput(true)] : Array.Empty<SoundInput>()]);
        string? made = null;
        tray!.Recording = true;
        recordingBar = RecordingBar.Show(recorder, target.Zone, frame, () => Pause(recorder?.IsPaused == false), camera);
        main?.Follow();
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
        main?.Follow();
        foreach (Window w in Windows) (w is EditorWindow e ? e.Captures : (w as MainWindow)?.Captures)?.Read(); // le dossier des vidéos vient peut-être d'être créé
        ShowHidden(activate: made is null);
        if (made is not null) OpenVideo(made);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeImages);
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

    /// <summary>Images perdues, en pour cent.</summary>
    static double Lost(Recording video) => 100.0 * video.Dropped / Math.Max(1, video.Frames + video.Dropped);

    /// <summary>Message de fin, le plus important d'abord : Windows n'en montre que 255 caractères.</summary>
    internal static string About(Recording video)
    {
        string text = string.Format(Strings.VideoSavedText, Path.GetFileName(video.Path), RecordingBar.Clock(video.Length));
        if (video.End != RecordingEnd.Normal) text = $"{(video.End == RecordingEnd.DiskFull ? Strings.VideoFullStopText : Strings.VideoCutText)} {text}";
        if (video.Path.EndsWith(LostVideos.Part)) text += " " + Strings.VideoUnsettledText;
        if (Lost(video) > 1) text += " " + string.Format(Strings.VideoLostText, Math.Ceiling(Lost(video)));
        if (video.SoundLost) text += " " + Strings.VideoSoundLostText;
        return text;
    }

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

    internal static (string Title, string Text, string Shown) About(List<(LostVideos.Outcome Outcome, string Path, TimeSpan Length)> all)
    {
        var saved = all.FindAll(v => v.Outcome == LostVideos.Outcome.Recovered);
        var (title, text) = (Strings.VideoRecoveredTitle, "");
        if (saved.Count == 1) text = string.Format(Strings.VideoSavedText, Path.GetFileName(saved[0].Path), RecordingBar.Clock(saved[0].Length));
        else if (saved.Count > 1) text = string.Format(Strings.VideoRecoveredMany, saved.Count);
        else title = Strings.VideoLostTitle;
        if (all.Find(v => v.Outcome != LostVideos.Outcome.Recovered) is { Path: not null } lost)
            text += (text == "" ? "" : "\n") + string.Format(lost.Outcome == LostVideos.Outcome.Damaged ? Strings.VideoDamagedText : Strings.VideoWaitingText, Path.GetFileName(lost.Path));
        return (title, text, (saved.Count > 0 ? saved : all)[^1].Path);
    }

    /// <summary>Avec son dossier : sans lui, un faux explorer.exe posé à côté d'un projet passerait avant le vrai.</summary>
    internal static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    internal static void Reveal(string path) => System.Diagnostics.Process.Start(Explorer, $"/select,\"{path}\"")?.Dispose();

    async void Run(CaptureKind mode, bool filming = false)
    {
        if (countdown is not null) { planned = mode; countdown.End(capture: true); return; } // un raccourci n'attend pas
        foreach (var w in DrawWindow.All) w.LetThrough(yield: false); // les traits seront dans l'image, la souris est au sélecteur
        try { await selector!.Open(mode, filming); }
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

    internal static string PinsHotkey => (Current as App)?.hotkeys?[HotkeyAction.Pins]?.Display() ?? "";

    /// <param name="path">Projet à ouvrir pour l'éditer.</param>
    /// <param name="place">Où l'image a été prise ; null : au centre.</param>
    internal static void Pin(System.Windows.Media.Imaging.BitmapSource flat, string path, PixelRect? place = null)
    {
        var pin = new PinWindow(flat, path, place);
        pin.Closed += (_, _) => Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeWindow);
    }

    /// <summary>Une épingle n'a pas d'éditeur pour enregistrer sa capture.</summary>
    async void Keep(CrowDocument document, System.Windows.Media.Imaging.BitmapSource image, string path)
    {
        try { await Task.Run(() => { Directory.CreateDirectory(LibraryFolder); CrowFile.Write(path, document, image, ImageExporter.Png(image)); }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Capture épinglée", e); tray!.Notify(Strings.PinName, Strings.PinSaveFailed); }
    }

    /// <param name="pinAt">Épingler à cet endroit au lieu d'ouvrir l'éditeur.</param>
    void Edit(System.Windows.Media.Imaging.BitmapSource image, Pointer? pointer, CaptureIssue issue, PixelRect? pinAt)
    {
        var editor = hidden?.From as EditorWindow;
        ShowHidden(activate: false);
        var now = DateTime.Now;
        var document = CrowDocument.Of(image, now, pointer);
        var flat = pointer is null ? image : DocumentRenderer.Flatten(document, image);
        if (Settings.CopyAfterCapture) CopyCapture(flat);
        var (project, path) = (new Project(document, image, null), RecentCaptures.NewPath(LibraryFolder, now));
        if (pinAt is not null) { Pin(flat, path, pinAt); Keep(document, image, path); }
        else if (editor?.TryReplace(project, path) == true) Foreground.Take(editor); // « Capturer » dans l'éditeur : la même fenêtre sert à la suite
        else ShowAccelerated(new EditorWindow(project, path));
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

    internal static EditorWindow? EditorOf(string path) => Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => !w.IsGone && w.ProjectPath.Equals(path, StringComparison.OrdinalIgnoreCase));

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
            var film = VideoOf(path);
            if (film?.IsExporting == true) return false; // l'export la lit encore
            film?.Close();
            if (!IsFree(path)) return false;
        }
        var open = EditorOf(path);
        open?.Rescue(); // attend une écriture en cours, qui recréerait le fichier
        try { FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Suppression d'une capture", e); }
        if (File.Exists(path)) return false;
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
            MessageBox.Show($"{problem}\n\n{Path.GetFileName(path)}", Strings.OpenFailedTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (into is { IsGone: true }) into.Close(); // rien n'a remplacé la capture supprimée
    }

    void Recover(IReadOnlyList<string> lost)
    {
        Log.Info($"Arrêt brutal, captures ouvertes : {lost.Count}");
        string question = lost.Count == 1 ? Strings.RecoverOne : string.Format(Strings.RecoverMany, lost.Count);
        if (MessageBox.Show(question, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (string path in lost) OpenProject(path);
    }

    async void CopyCapture(System.Windows.Media.Imaging.BitmapSource image)
    {
        if (!await ClipboardWriter.Copy(image)) tray!.Notify(Strings.CopyFailedTitle, Strings.ClipboardBusyText);
    }

    /// <summary>Les images WPF ne rendent leur mémoire native qu'à leur finalisation, que rien ne presse au repos (NFR-02).</summary>
    internal static void FreeImages()
    {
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
        if (history) main.ShowHistory(true);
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
