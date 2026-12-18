using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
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
    const uint Callback = PInvoke.WM_APP + 1;
    readonly HwndSource window;
    readonly uint taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    readonly ContextMenu menu;
    readonly Action capture;
    HICON icon;

    public TrayIcon(Action capture, Action openSettings, Action quit)
    {
        this.capture = capture;
        menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        // Après la fermeture du menu, pour qu'il ne figure pas dans l'image.
        menu.Items.Add(Item(Strings.TrayCapture, () => menu.Dispatcher.InvokeAsync(async () => { await Task.Delay(250); capture(); })));
        menu.Items.Add(new MenuItem { Header = Strings.TrayRecent, Items = { Item(Strings.TrayNoRecent, null) } }); // rempli en T-117
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.TraySettings, openSettings));
        menu.Items.Add(Item(Strings.TrayQuit, quit));

        // Fenêtre ordinaire jamais affichée : une fenêtre « message seul » ne recevrait pas TaskbarCreated.
        window = new HwndSource(new HwndSourceParameters(Strings.AppName) { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
        window.AddHook(OnMessage);
        Add();
    }

    static MenuItem Item(string text, Action? click)
    {
        var item = new MenuItem { Header = text, IsEnabled = click is not null };
        if (click is not null) item.Click += (_, _) => click();
        return item;
    }

    public void Notify(string title, string text)
    {
        var data = Data(NOTIFY_ICON_DATA_FLAGS.NIF_INFO);
        data.szInfoTitle = title;
        data.szInfo = text;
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
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, Data(NOTIFY_ICON_DATA_FLAGS.NIF_ICON));
    }

    NOTIFYICONDATAW Data(NOTIFY_ICON_DATA_FLAGS flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = (HWND)window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = Callback,
        hIcon = icon,
        szTip = Strings.AppName,
    };

    /// <summary>Icône adaptée à la couleur et à l'échelle de la barre des tâches.</summary>
    unsafe void LoadIcon()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        string theme = key?.GetValue("SystemUsesLightTheme") is 1 ? "clair" : "sombre";
        string file = Path.Combine(AppContext.BaseDirectory, "Assets", $"crow-tray-repos-theme-{theme}.ico");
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
                case PInvoke.WM_CONTEXTMENU:
                    PInvoke.SetForegroundWindow((HWND)window.Handle); // sans cela, le menu resterait ouvert après un clic ailleurs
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
