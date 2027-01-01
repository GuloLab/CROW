using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Tmds.DBus.Protocol;

namespace Crow.Shell;

/// <summary>Icône de la zone de notification et son menu, dessinés par le bureau.</summary>
sealed class Tray
{
    readonly NativeMenu menu = [];
    readonly TrayIcon icon;
    (bool Filming, bool Paused) shown;
    readonly FileSystemWatcher? captures; // le bureau ne prévient pas avant de montrer le menu : il est tenu à jour

    public Tray(Application app)
    {
        icon = new() { Icon = Ui.Logo(), ToolTipText = Strings.AppName, Menu = menu };
        Fill();
        void Later() => Dispatcher.UIThread.Post(Fill, DispatcherPriority.Background);
        try
        {
            Directory.CreateDirectory(App.LibraryFolder);
            captures = new(App.LibraryFolder, "*" + RecentCaptures.Extension) { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
            captures.Created += (_, _) => Later();
            captures.Deleted += (_, _) => Later();
            captures.Renamed += (_, _) => Later();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Suivi des captures récentes", e); } // trop de dossiers suivis sur ce système : le menu n'est plus tenu à jour tout seul
        icon.Clicked += (_, _) => { if (App.IsFilming) App.Record(); else App.Capture(null, new(CaptureKind.Zone)); };
        TrayIcon.SetIcons(app, [icon]);
    }

    /// <summary>Refait dès que change ce qu'il montre.</summary>
    internal void Fill()
    {
        if (shown != (App.IsFilming, App.IsPaused))
        {
            shown = (App.IsFilming, App.IsPaused);
            icon.Icon = !App.IsFilming ? Ui.Logo() : Ui.Logo((App.IsPaused ? Mark.Amber : Mark.Red).Screen());
            icon.ToolTipText = !App.IsFilming ? Strings.AppName : App.IsPaused ? Strings.TrayPaused : Strings.TrayRecording;
        }
        menu.Items.Clear();
        Add(menu, Strings.TrayCapture, () => App.Capture(null, new(CaptureKind.Zone)));
        Add(menu, App.IsFilming ? Strings.TrayStop : Strings.TrayRecord, App.Record);
        if (App.IsFilming) Add(menu, App.IsPaused ? Strings.TrayResume : Strings.TrayPause, () => App.Pause(!App.IsPaused));
        Add(menu, Strings.TrayDraw, App.Draw);
        if (App.Settings.Presets.Count > 0)
        {
            var presets = Sub(Strings.TrayPresets);
            foreach (var preset in App.Settings.Presets) Add(presets, preset.Name.Replace("_", "__"), () => App.Start(preset));
        }
        var recent = Sub(Strings.TrayRecent);
        foreach (string path in RecentCaptures.List(App.LibraryFolder)) Add(recent, RecentCaptures.Title(path).Replace("_", "__"), () => App.OpenProject(path, null));
        if (recent.Items.Count == 0) Add(recent, Strings.TrayNoRecent, null);
        if (PinWindow.All.Count > 0)
        {
            var pins = Sub(Strings.TrayPins);
            Add(pins, Strings.PinThrough, PinWindow.ToggleThrough);
            Add(pins, Strings.PinCloseAll, PinWindow.CloseAll);
        }
        menu.Items.Add(new NativeMenuItemSeparator());
        Add(menu, Strings.TrayOpen, App.ShowMain);
        Add(menu, Strings.TraySettings, App.ShowSettings);
        Add(menu, Strings.TrayQuit, () => App.Quit());

        static void Add(NativeMenu to, string text, Action? act) { var item = new NativeMenuItem(text) { IsEnabled = act is not null }; item.Click += (_, _) => act?.Invoke(); to.Items.Add(item); }
        NativeMenu Sub(string text) { var sub = new NativeMenu(); menu.Items.Add(new NativeMenuItem(text) { Menu = sub }); return sub; }
    }
}

/// <summary>Ce que CROW demande au bureau Linux, par son bus de session : sans réponse, il s'en passe.</summary>
static class DesktopBus
{
    /// <summary>Vrai si le bureau montre les icônes de notification. GNOME ne le fait pas sans extension.</summary>
    public static async Task<bool> ShowsIcons()
    {
        try
        {
            using var bus = await Connect();
            return await bus.CallMethodAsync(Ask(bus), static (Message m, object? _) => m.GetBodyReader().ReadVariantValue().GetBool()).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception e) when (e is DBusExceptionBase or InvalidOperationException or TimeoutException or IOException) { return false; }

        static MessageBuffer Ask(DBusConnection bus)
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader("org.kde.StatusNotifierWatcher", "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", "ss");
            w.WriteString("org.kde.StatusNotifierWatcher");
            w.WriteString("IsStatusNotifierHostRegistered");
            return w.CreateMessage();
        }
    }

    /// <param name="path">Fichier que montre un clic sur le message ; null : le clic ne fait rien.</param>
    public static async void Notify(string title, string text, string? path)
    {
        const string Server = "org.freedesktop.Notifications", At = "/org/freedesktop/Notifications";
        try
        {
            using var bus = await Connect();
            uint mine = 0;
            var clicked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (path is not null)
                foreach (string signal in (string[])["ActionInvoked", "NotificationClosed"])
                    await bus.WatchSignalAsync(Server, At, Server, signal, static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), (Notification<uint> id) => { if (id.HasValue && id.Value == mine) clicked.TrySetResult(signal == "ActionInvoked"); }, ObserverFlags.None, emitOnCapturedContext: false);
            mine = await bus.CallMethodAsync(Ask(bus), static (Message m, object? _) => m.GetBodyReader().ReadUInt32()).WaitAsync(TimeSpan.FromSeconds(3));
            if (path is not null && await clicked.Task.WaitAsync(TimeSpan.FromMinutes(2))) App.Reveal(path);
        }
        catch (TimeoutException) { } // personne n'a cliqué
        catch (Exception e) { Log.Error("Notification", e); }

        MessageBuffer Ask(DBusConnection bus)
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader("org.freedesktop.Notifications", "/org/freedesktop/Notifications", "org.freedesktop.Notifications", "Notify", "susssasa{sv}i");
            w.WriteString(Strings.AppName);
            w.WriteUInt32(0);
            w.WriteString("");
            w.WriteString(title);
            w.WriteString(text.Replace("&", "&amp;").Replace("<", "&lt;")); // certains bureaux y lisent des balises
            w.WriteArray(path is null ? Array.Empty<string>() : ["default", Strings.DeskNoticeOpen]);
            w.WriteDictionary(new Dictionary<string, VariantValue>());
            w.WriteInt32(-1);
            return w.CreateMessage();
        }
    }

    /// <summary>Prévient quand la session se verrouille : GNOME, KDE et les autres émettent le même signal, sous des noms différents.</summary>
    public static async void WatchLock(Action locked)
    {
        try
        {
            var bus = await Connect(); // gardé jusqu'à l'arrêt de CROW
            await bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Member = "ActiveChanged" }, static (Message m, object? _) => m.SignatureAsString == "b" && m.GetBodyReader().ReadBool(), (Notification<bool> on) => { if (on.HasValue && on.Value) locked(); }, false, ObserverFlags.None);
        }
        catch (Exception e) { Log.Error("Verrouillage de la session", e); }
    }

    /// <summary>Empêche la veille et l'extinction de l'écran jusqu'à la fermeture de ce qui est rendu ; null si le bureau ne sait pas faire.</summary>
    public static async Task<IDisposable?> StayAwake()
    {
        const string Server = "org.freedesktop.ScreenSaver";
        DBusConnection? bus = null;
        try
        {
            bus = await Connect(); // le bureau oublie la demande avec la connexion
            await bus.CallMethodAsync(Ask(bus)).WaitAsync(TimeSpan.FromSeconds(3));
            return bus;
        }
        catch (Exception e) { Log.Error("Veille non retenue", e); bus?.Dispose(); return null; }

        static MessageBuffer Ask(DBusConnection bus)
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(Server, "/org/freedesktop/ScreenSaver", Server, "Inhibit", "ss");
            w.WriteString(Strings.AppName);
            w.WriteString(Strings.ModeVideo);
            return w.CreateMessage();
        }
    }

    static async Task<DBusConnection> Connect()
    {
        var bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("Aucun bus de session."));
        await bus.ConnectAsync();
        return bus;
    }
}
