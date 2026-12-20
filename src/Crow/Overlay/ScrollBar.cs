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
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    ScrollBar(ScrollCapture capture, Display on, Action cancel)
    {
        (Width, Height, WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (440, 56, WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Title = Strings.ScrollTitle;
        Background = Brushes.Transparent;
        Foreground = Mark.Plume;
        var arrow = new Path { Data = Geometry.Parse("M8 2V14M3.5 9.5L8 14L12.5 9.5"), StrokeThickness = 2, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, ToolTip = RecordingBar.Tip("") };
        var height = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        var done = RecordingBar.Button(new Path { Data = Geometry.Parse("M1.5 6.5L4.8 10L10.5 2.5"), Stroke = Mark.Ink, StrokeThickness = 2, Width = 12, Height = 12 }, Mark.Amber, new(14, 0, 0, 0), capture.Stop);
        RecordingBar.Label(done, Strings.ScrollDone);
        var drop = RecordingBar.Button(new Path { Data = Geometry.Parse("M2 2L10 10M10 2L2 10"), Stroke = Mark.Plume, StrokeThickness = 2, Width = 12, Height = 12 }, Mark.Hover, new(6, 0, 0, 0), cancel);
        RecordingBar.Label(drop, Strings.ScrollCancel);
        Content = new Border
        {
            Background = Mark.Ink, BorderBrush = Mark.Edge, BorderThickness = new(1), CornerRadius = new(8), Padding = new(14, 6, 6, 6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, height, done, drop } },
        };
        MouseLeftButtonDown += (_, _) => DragMove();
        timer.Tick += (_, _) => Refresh();
        Refresh();
        SourceInitialized += (_, _) => Shell.Foreground.Float(this, on);
        Closed += (_, _) => timer.Stop();

        void Refresh()
        {
            height.Text = string.Format(Strings.ScrollHeight, capture.Height);
            string state = capture.Auto ? Strings.ScrollAuto : capture.Astray ? Strings.ScrollAstray : Strings.ScrollManual;
            arrow.Stroke = capture.Auto ? Mark.Amber : capture.Astray ? Mark.Red : Mark.Plume;
            arrow.RenderTransform = new RotateTransform(capture.Astray && !capture.Auto ? 180 : 0, 8, 8); // il faut remonter
            ((ToolTip)arrow.ToolTip).Content = state;
            AutomationProperties.SetName(arrow, state);
            if ((PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_ESCAPE) & 0x8000) != 0) capture.Stop(); // le clavier reste à la page : la touche est lue au vol
        }
    }

    /// <summary>Si Windows refuse de l'exclure des images, elle n'est pas montrée : Échap et le raccourci de capture restent.</summary>
    public static ScrollBar Show(ScrollCapture capture, PixelRect zone, Action cancel)
    {
        var bar = new ScrollBar(capture, Displays.All().MaxBy(d => d.Bounds.Intersect(zone) is var part ? (long)part.Width * part.Height : 0)!, cancel);
        bar.timer.Start();
        if (!PInvoke.SetWindowDisplayAffinity((HWND)new WindowInteropHelper(bar).EnsureHandle(), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) Log.Info("Barre du défilement refusée : elle serait dans l'image");
        else bar.Show();
        return bar;
    }
}
