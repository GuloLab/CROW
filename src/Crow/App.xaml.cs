using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Resources;
using Crow.Overlay;
using Crow.Shell;
using Crow.Trigger;
using Crow.Write;
using Microsoft.Win32;
using Windows.Win32;

namespace Crow;

public partial class App : Application
{
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CROW");
    internal static readonly string LogFolder = Path.Combine(Folder, "logs");
    /// <summary>Fichiers glissés vers une autre application, qui peut les lire bien après le dépôt : vidé au démarrage seulement.</summary>
    internal static readonly string TempFolder = Path.Combine(Folder, "temp");
    static readonly string SettingsPath = Path.Combine(Folder, "settings.json");

    EventWaitHandle? showSettings;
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
            showSettings?.Set();
            Shutdown();
            return;
        }

        Log.Start(LogFolder);
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            Log.Error("Exception imprévue", x.Exception);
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
        Palette.Apply(Settings.Theme);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        tray = new TrayIcon(() => Run(HotkeyAction.Capture), ShowSettings, Shutdown);
        selector = new SelectionSession(Edit);
        selector.Prepare();
        ThreadPool.RegisterWaitForSingleObject(showSettings!, (_, _) => Dispatcher.BeginInvoke(() => ShowSettings()), null, Timeout.Infinite, executeOnlyOnce: false);
        hotkeys = new HotkeyService(action => { if (action == HotkeyAction.Capture) firstRun?.Received(); Run(action); });
        foreach (var action in Enum.GetValues<HotkeyAction>())
            if (Settings.HotkeyOf(action) is { } hotkey && hotkeys.Set(action, hotkey) is var result and not HotkeyResult.Ok)
            {
                Log.Info($"Raccourci refusé : {action}, {result}");
                tray.Notify(Strings.HotkeyStartTitle, string.Format(Strings.HotkeyStartText, hotkey.Display()));
            }
        if (state != SettingsState.Ok) tray.Notify(Strings.SettingsResetTitle, state == SettingsState.Reset ? Strings.SettingsResetText : Strings.SettingsLockedText);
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
        var editor = new EditorWindow(image);
        editor.Closed += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, FreeImages);
        editor.Show();
        Foreground.Take(editor);
        if (issue == CaptureIssue.None) return;
        Log.Info($"Capture incomplète : {issue}");
        if (issue == CaptureIssue.ProtectedWindow) tray!.Notify(Strings.ProtectedTitle, Strings.ProtectedWindowText);
        else tray!.Notify(Strings.BlackCenterTitle, Strings.BlackCenterText);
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
        GC.Collect();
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
