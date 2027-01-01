using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Barre du défilement en cours : hauteur assemblée, terminer, abandonner. Absente de l'image.</summary>
sealed class ScrollBar : Window
{
    const int Enter = 1; // Entrée, réservée à CROW le temps du défilement : la page suivrait un lien
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    bool released; // la touche Entrée qui a validé la zone ou la question ne compte pas

    internal ScrollBar(ScrollCapture capture, Display on, Action cancel)
    {
        (Width, Height, WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (440, 56, WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Title = Strings.ScrollTitle;
        Background = Brushes.Transparent;
        var arrow = new Path { Data = Geometry.Parse("M8 2V14M3.5 9.5L8 14L12.5 9.5"), StrokeThickness = 2, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, ToolTip = RecordingBar.Tip("") };
        var height = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        var done = RecordingBar.Done(new(14, 0, 0, 0), capture.Stop);
        RecordingBar.Label(done, Strings.ScrollDone);
        var drop = RecordingBar.Button(RecordingBar.Sign("M2 2L10 10M10 2L2 10"), Mark.Hover, new(6, 0, 0, 0), cancel);
        RecordingBar.Label(drop, Strings.ScrollCancel);
        Content = RecordingBar.Back(arrow, height, done, drop);
        MouseLeftButtonDown += (_, _) => DragMove();
        timer.Tick += (_, _) => Refresh();
        Refresh();
        SourceInitialized += (_, _) =>
        {
            Shell.Foreground.Float(this, on);
            HwndSource.FromHwnd(Handle)!.AddHook((nint _, int msg, nint id, nint _, ref bool handled) =>
            {
                if (msg == PInvoke.WM_HOTKEY && id == Enter) { handled = true; capture.Stop(); }
                return 0;
            });
        };
        Closing += (_, _) => { timer.Stop(); PInvoke.UnregisterHotKey(Handle, Enter); };

        void Refresh()
        {
            height.Text = string.Format(Strings.ScrollHeight, capture.Height);
            string state = capture.Auto ? Strings.ScrollAuto : capture.Astray ? Strings.ScrollAstray : Strings.ScrollManual;
            arrow.Stroke = capture.Auto ? RecordingBar.Color(this, Palette.MarkKey) : capture.Astray ? Mark.Red : RecordingBar.Color(this, RecordingBar.Ink);
            arrow.RenderTransform = new RotateTransform(capture.Astray && !capture.Auto ? 180 : 0, 8, 8); // il faut remonter
            ((ToolTip)arrow.ToolTip).Content = state;
            AutomationProperties.SetName(arrow, state);
            if (Down(VIRTUAL_KEY.VK_ESCAPE) || released && Down(VIRTUAL_KEY.VK_RETURN)) capture.Stop(); // le clavier reste à la page : les touches sont lues au vol
            if (released || Handle.IsNull || Down(VIRTUAL_KEY.VK_RETURN)) return;
            released = true;
            if (!PInvoke.RegisterHotKey(Handle, Enter, HOT_KEY_MODIFIERS.MOD_NOREPEAT, (uint)VIRTUAL_KEY.VK_RETURN)) Log.Info("Défilement : Entrée reste aussi à la page");
        }
    }

    HWND Handle => (HWND)new WindowInteropHelper(this).Handle;
    static bool Down(VIRTUAL_KEY key) => (PInvoke.GetAsyncKeyState((int)key) & 0x8000) != 0;

    /// <summary>Si Windows refuse de l'exclure des images, elle n'est pas montrée : Entrée, Échap et le raccourci de capture restent.</summary>
    public static ScrollBar Show(ScrollCapture capture, PixelRect zone, Action cancel)
    {
        var bar = new ScrollBar(capture, Displays.All().MaxBy(d => d.Bounds.Intersect(zone) is var part ? (long)part.Width * part.Height : 0)!, cancel);
        bar.timer.Start();
        if (!PInvoke.SetWindowDisplayAffinity((HWND)new WindowInteropHelper(bar).EnsureHandle(), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) Log.Info("Barre du défilement refusée : elle serait dans l'image");
        else bar.Show();
        return bar;
    }
}
