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
    static readonly string SettingsPath = Path.Combine(Folder, "settings.json");

    EventWaitHandle? showSettings, quit;
    TrayIcon? tray;
    HotkeyService? hotkeys;
    SettingsWindow? settingsWindow;
    FirstRunWindow? firstRun;
    SelectionSession? selector;

    internal static Settings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Un seul objet, propre à la session Windows : son existence désigne l'instance active, son signal lui demande d'ouvrir les réglages.
        bool first;
        try { showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CROW.ShowSettings", out first); }
        catch (UnauthorizedAccessException) { first = false; } // instance existante lancée en administrateur
        if (!first)
        {
            PInvoke.AllowSetForegroundWindow(PInvoke.ASFW_ANY);
            if (e.Args is [{ Length: > 0 } file]) OpenRequests.Send(Path.GetFullPath(file)); // double-clic sur un projet
            else showSettings?.Set();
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
        tray = new TrayIcon(() => Run(HotkeyAction.Capture), LibraryFolder, OpenProject, ShowSettings, Shutdown);
        selector = new SelectionSession(Edit);
        selector.Prepare();
        ThreadPool.RegisterWaitForSingleObject(showSettings!, (_, _) => Dispatcher.BeginInvoke(() => ShowSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, Timeout.Infinite, executeOnlyOnce: true);
        OpenRequests.Listen(path => Dispatcher.BeginInvoke(() => OpenProject(path)));
        hotkeys = new HotkeyService(action => { if (action == HotkeyAction.Capture) firstRun?.Received(); Run(action); });
        foreach (var action in Enum.GetValues<HotkeyAction>())
            if (Settings.HotkeyOf(action) is { } hotkey && hotkeys.Set(action, hotkey) is var result and not HotkeyResult.Ok)
            {
                Log.Info($"Raccourci refusé : {action}, {result}");
                tray.Notify(Strings.HotkeyStartTitle, string.Format(Strings.HotkeyStartText, hotkey.Display()));
            }
        if (state != SettingsState.Ok) tray.Notify(Strings.SettingsResetTitle, state == SettingsState.Reset ? Strings.SettingsResetText : Strings.SettingsLockedText);
        if (RecentCaptures.Interrupted(LibraryFolder) is { Count: > 0 } lost) Dispatcher.BeginInvoke(() => Recover(lost));
        if (e.Args is [{ Length: > 0 } project]) OpenProject(Path.GetFullPath(project));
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

    async void Run(HotkeyAction action)
    {
        try { await selector!.Open(last: action == HotkeyAction.LastRegion); }
        catch (Exception e)
        {
            Log.Error("Capture", e);
            while (!CaptureDiagnostics.DesktopIsShown()) await Task.Delay(500); // le message attend le retour au bureau
            tray!.Notify(Strings.CaptureFailedTitle, Strings.CaptureFailedText);
        }
    }

    void Edit(System.Windows.Media.Imaging.BitmapSource image, CaptureIssue issue)
    {
        if (Settings.CopyAfterCapture) CopyCapture(image);
        var now = DateTime.Now;
        ShowEditor(new EditorWindow(new(CrowDocument.Of(image, now), image, null), RecentCaptures.NewPath(LibraryFolder, now)));
        if (issue == CaptureIssue.None) return;
        Log.Info($"Capture incomplète : {issue}");
        if (issue == CaptureIssue.ProtectedWindow) tray!.Notify(Strings.ProtectedTitle, Strings.ProtectedWindowText);
        else tray!.Notify(Strings.BlackCenterTitle, Strings.BlackCenterText);
    }

    // Rendu accéléré tant qu'un éditeur est ouvert, et seulement alors : au repos, ses tampons graphiques pèseraient environ 250 Mo (NFR-02).
    static void ShowEditor(EditorWindow editor)
    {
        RenderOptions.ProcessRenderMode = RenderMode.Default;
        editor.Closed += (_, _) => Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (!Current.Windows.OfType<EditorWindow>().Any())
            {
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                // WPF ne rend ses tampons qu'à l'affichage suivant : une fenêtre hors de l'écran le provoque.
                var last = new Window { Width = 40, Height = 40, Left = -32000, Top = -32000, WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
                last.Show();
                last.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                last.Close();
            }
            FreeImages();
        });
        editor.Show();
        Foreground.Take(editor);
    }

    internal static EditorWindow? EditorOf(string path) => Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => !w.IsGone && w.ProjectPath.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Raison à donner à l'utilisateur quand <see cref="CrowFile.Read"/> échoue.</summary>
    internal static string? WhyUnreadable(Exception e) => e switch
    {
        NotSupportedException => Strings.OpenNewer,
        InvalidDataException => Strings.OpenDamaged,
        IOException or UnauthorizedAccessException => Strings.OpenUnreachable,
        _ => null,
    };

    /// <summary>Met un projet à la Corbeille. Ouvert, il laisse sa place au suivant. Faux s'il est toujours là.</summary>
    internal static bool Recycle(string path)
    {
        var open = EditorOf(path);
        open?.Rescue(); // attend une écriture en cours, qui recréerait le fichier
        try { FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Suppression d'une capture", e); }
        if (File.Exists(path)) return false;
        open?.Vanish();
        return true;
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
            else if (project is not null) ShowEditor(new EditorWindow(project, path));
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

    void ShowSettings() => ShowSettings(hotkeysPage: false);

    void ShowSettings(bool hotkeysPage)
    {
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(hotkeys!);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
            settingsWindow.Show();
        }
        if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
        if (hotkeysPage) settingsWindow.Tabs.SelectedItem = settingsWindow.HotkeysTab;
        settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (tray is not null) Log.Info("Arrêt");
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        hotkeys?.Dispose();
        selector?.Dispose();
        tray?.Dispose();
        base.OnExit(e);
    }
}
