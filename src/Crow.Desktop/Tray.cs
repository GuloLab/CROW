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
    readonly FileSystemWatcher captures; // le bureau ne prévient pas avant de montrer le menu : il est tenu à jour

    public Tray(Application app)
    {
        Fill();
        Directory.CreateDirectory(App.LibraryFolder);
        captures = new(App.LibraryFolder, "*" + RecentCaptures.Extension) { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
        void Later() => Dispatcher.UIThread.Post(Fill, DispatcherPriority.Background);
        captures.Created += (_, _) => Later();
        captures.Deleted += (_, _) => Later();
        captures.Renamed += (_, _) => Later();
        var icon = new TrayIcon { Icon = Ui.Logo(), ToolTipText = Strings.AppName, Menu = menu };
        icon.Clicked += (_, _) => App.Capture(null, new(CaptureKind.Zone));
        TrayIcon.SetIcons(app, [icon]);
    }

    /// <summary>Refait dès que change ce qu'il montre.</summary>
    internal void Fill()
    {
        menu.Items.Clear();
        Add(menu, Strings.TrayCapture, () => App.Capture(null, new(CaptureKind.Zone)));
        Add(menu, Strings.TrayDraw, App.Draw);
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
        Add(menu, Strings.TrayQuit, App.Quit);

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

    public static async void Notify(string title, string text)
    {
        try { using var bus = await Connect(); await bus.CallMethodAsync(Ask(bus)).WaitAsync(TimeSpan.FromSeconds(3)); }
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
            w.WriteArray(Array.Empty<string>());
            w.WriteDictionary(new Dictionary<string, VariantValue>());
            w.WriteInt32(-1);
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
