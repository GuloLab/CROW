using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Shell;

/// <summary>Icône de la zone de notification et son menu.</summary>
sealed class TrayIcon : IDisposable
{
    const uint Callback = PInvoke.WM_APP + 1, BalloonClicked = 0x405; // NIN_BALLOONUSERCLICK
    readonly HwndSource window;
    readonly uint taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    readonly ContextMenu menu;
    readonly Action capture;
    readonly Action<Preset> start;
    readonly MenuItem record, pause, through;
    Action? told; // ce que fait un clic sur la dernière notification
    readonly MenuItem recent = new() { Header = Strings.TrayRecent }, presets = new() { Header = Strings.TrayPresets }, pins = new() { Header = Strings.TrayPins };
    readonly string library;
    readonly Action<string> open;
    HICON icon;

    /// <param name="start">Lance un préréglage.</param>
    /// <param name="library">Dossier des projets.</param>
    /// <param name="open">Ouvre un projet.</param>
    /// <param name="capture">Clic sur l'icône.</param>
    /// <param name="film">Filme, ou arrête la vidéo.</param>
    /// <param name="hold">Met la vidéo en pause, ou la reprend.</param>
    public TrayIcon(Action<Preset> start, Action capture, Action film, Action hold, string library, Action<string> open, Action openMain, Action openSettings, Action quit)
    {
        (this.start, this.capture, this.library, this.open) = (start, capture, library, open);
        menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        // Après la fermeture du menu, pour qu'il ne figure pas dans l'image.
        menu.Items.Add(Item(Strings.TrayCapture, () => menu.Dispatcher.InvokeAsync(async () => { await Task.Delay(250); capture(); })));
        menu.Items.Add(record = Item(Strings.TrayRecord, () => menu.Dispatcher.InvokeAsync(async () => { await Task.Delay(250); film(); })));
        menu.Items.Add(pause = Item(Strings.TrayPause, hold));
        pause.Visibility = Visibility.Collapsed;
        menu.Items.Add(Item(Strings.TrayDraw, App.Draw));
        menu.Items.Add(presets);
        menu.Items.Add(recent);
        menu.Items.Add(pins);
        pins.Items.Add(through = Item(Strings.PinThrough, PinWindow.ToggleThrough));
        pins.Items.Add(Item(Strings.PinCloseAll, PinWindow.CloseAll));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.TrayOpen, openMain));
        menu.Items.Add(Item(Strings.TraySettings, openSettings));
        menu.Items.Add(Item(Strings.TrayQuit, quit));

        // Fenêtre ordinaire jamais affichée : une fenêtre « message seul » ne recevrait pas TaskbarCreated.
        window = new HwndSource(new HwndSourceParameters(Strings.AppName) { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
        window.AddHook(OnMessage);
        Add();
    }

    /// <summary>Icône rouge et menu « Arrêter » pendant une vidéo (REC-07).</summary>
    public bool Recording { get; set { (field, Paused) = (value, false); record.Header = value ? Strings.TrayStop : Strings.TrayRecord; pause.Visibility = value ? Visibility.Visible : Visibility.Collapsed; Refresh(); } }

    /// <summary>Vidéo en pause : icône et menu « Reprendre ».</summary>
    public bool Paused { get; set { field = value; pause.Header = value ? Strings.TrayResume : Strings.TrayPause; Refresh(); } }

    static MenuItem Item(string text, Action? click)
    {
        var item = new MenuItem { Header = text, IsEnabled = click is not null };
        if (click is not null) item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Relu à chaque ouverture du menu : les fichiers ont pu changer, même hors de CROW.</summary>
    void FillRecent()
    {
        recent.Items.Clear();
        foreach (string path in RecentCaptures.List(library))
        {
            string title = RecentCaptures.Title(path);
            var image = new Image { Source = CrowFile.Preview(path), Width = 72, Height = 44, Margin = new(0, 2, 12, 2) };
            var item = new MenuItem { Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { image, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } } } };
            AutomationProperties.SetName(item, title);
            item.Click += (_, _) => open(path);
            recent.Items.Add(item);
        }
        if (recent.Items.Count == 0) { recent.Items.Add(Item(Strings.TrayNoRecent, null)); return; }
        recent.Items.Add(new Separator());
        recent.Items.Add(Item(Strings.TrayOpenFolder, () => { if (!App.OpenFolder(library)) App.Tell(Strings.AppName, Strings.OpenUnreachable); }));
    }

    void FillPresets()
    {
        presets.Items.Clear();
        presets.Visibility = App.Settings.Presets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var p in App.Settings.Presets)
        {
            var item = Item(p.Name.Replace("_", "__"), () => menu.Dispatcher.InvokeAsync(async () => { await Task.Delay(250); start(p); }));
            item.InputGestureText = p.Hotkey?.Display() ?? "";
            presets.Items.Add(item);
        }
    }

    /// <param name="clicked">Action d'un clic sur le message.</param>
    public void Notify(string title, string text, Action? clicked = null)
    {
        told = clicked;
        var data = Data(NOTIFY_ICON_DATA_FLAGS.NIF_INFO);
        data.szInfoTitle = title;
        data.szInfo = text.Length < 256 ? text : text[..254] + "…"; // limite de Windows
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, data);
    }

    void Add()
    {
        LoadIcon();
        var data = Data(NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP);
        // Échec normal si la barre des tâches n'existe pas encore : TaskbarCreated rappellera cette méthode.
        if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, data)) { Log.Info("Icône refusée, en attente de la barre des tâches"); return; }
        data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, data);
    }

    void Refresh()
    {
        LoadIcon();
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, Data(NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP));
    }

    NOTIFYICONDATAW Data(NOTIFY_ICON_DATA_FLAGS flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = (HWND)window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = Callback,
        hIcon = icon,
        szTip = Paused ? Strings.TrayPaused : Recording ? Strings.TrayRecording : Strings.AppName,
    };

    /// <summary>Icône adaptée à la couleur et à l'échelle de la barre des tâches.</summary>
    unsafe void LoadIcon()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        string theme = key?.GetValue("SystemUsesLightTheme") is 1 ? "clair" : "sombre";
        string file = Path.Combine(AppContext.BaseDirectory, "Assets", $"crow-tray-{(Paused ? "pause" : Recording ? "enregistrement" : "repos")}-theme-{theme}.ico");
        uint dpi = PInvoke.GetDpiForWindow(PInvoke.FindWindow("Shell_TrayWnd", null));
        int size = PInvoke.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, dpi == 0 ? 96 : dpi);
        HICON old = icon;
        fixed (char* name = file)
            icon = (HICON)PInvoke.LoadImage(default, name, GDI_IMAGE_TYPE.IMAGE_ICON, size, size, IMAGE_FLAGS.LR_LOADFROMFILE).Value;
        if (icon.IsNull) Log.Error("Icône introuvable", new Win32Exception());
        if (!old.IsNull) PInvoke.DestroyIcon(old);
    }

    nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == taskbarCreated) { Log.Info("Barre des tâches recréée"); Add(); }
        else if (msg == PInvoke.WM_DISPLAYCHANGE || msg == PInvoke.WM_SETTINGCHANGE && lParam != 0 && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet") Refresh();
        else if (msg == Callback)
        {
            handled = true;
            switch ((uint)(lParam & 0xFFFF))
            {
                case PInvoke.NIN_SELECT or PInvoke.NIN_SELECT | PInvoke.NINF_KEY: capture(); break;
                case BalloonClicked: told?.Invoke(); break;
                case PInvoke.WM_CONTEXTMENU:
                    PInvoke.SetForegroundWindow((HWND)window.Handle); // sans cela, le menu resterait ouvert après un clic ailleurs
                    FillRecent();
                    FillPresets();
                    (pins.Visibility, through.IsChecked) = (PinWindow.All.Any() ? Visibility.Visible : Visibility.Collapsed, PinWindow.All.Any(p => p.Through));
                    menu.IsOpen = true;
                    break;
            }
        }
        return 0;
    }

    public void Dispose()
    {
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, Data(0));
        if (!icon.IsNull) PInvoke.DestroyIcon(icon);
        window.Dispose();
    }
}
