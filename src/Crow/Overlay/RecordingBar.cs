using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Barre de la vidéo en cours : durée et arrêt. Absente de la vidéo (OVL-08), elle se déplace à la souris et ne prend jamais le clavier.</summary>
sealed class RecordingBar : Window
{
    readonly TextBlock time = new() { Text = Clock(TimeSpan.Zero), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    RecordingBar(Recorder recorder, Display on)
    {
        (Width, Height, WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (440, 56, WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Title = Strings.RecordingTitle;
        Background = Brushes.Transparent;
        Foreground = Mark.Plume; // couleurs de la charte quel que soit le thème, comme le sélecteur
        // Que des icônes et la durée : les mots sont dans les infobulles.
        var warning = new Path { Data = Geometry.Parse("M8 2L15 14H1ZM8 6.5V10M8 11.8V12.2"), Stroke = Mark.Amber, StrokeThickness = 1.5, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0), Visibility = Visibility.Collapsed, ToolTip = Tip("") };
        var stop = new Border
        {
            Background = Mark.Red, CornerRadius = new(5), Padding = new(14, 10, 14, 10), Margin = new(14, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = Tip(Strings.RecordingStop),
            Child = new Rectangle { Width = 12, Height = 12, Fill = Brushes.White },
        };
        AutomationProperties.SetName(stop, Strings.RecordingStop);
        stop.MouseLeftButtonDown += (_, e) => e.Handled = true; // ne déplace pas la barre
        stop.MouseLeftButtonUp += (_, _) => recorder.Stop();
        Content = new Border
        {
            Background = Mark.Ink, BorderBrush = Mark.Edge, BorderThickness = new(1), CornerRadius = new(8), Padding = new(14, 6, 6, 6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x38, 0x3B)), VerticalAlignment = VerticalAlignment.Center }, time, warning, stop } },
        };
        MouseLeftButtonDown += (_, _) => DragMove();
        timer.Tick += (_, _) =>
        {
            string problems = string.Join("\n", new[] { recorder.IsMissing(microphone: true) ? Strings.RecordingMicrophoneTip : recorder.IsMicrophoneMute ? Strings.RecordingMuteTip : null, recorder.IsMissing(microphone: false) ? Strings.RecordingSoundTip : null, recorder.Hardware == false ? Strings.RecordingSoftwareTip : null }.OfType<string>());
            warning.Visibility = problems == "" ? Visibility.Collapsed : Visibility.Visible;
            ((ToolTip)warning.ToolTip).Content = problems;
            AutomationProperties.SetName(warning, problems);
            if (recorder.IsStopping)
            {
                (time.Text, stop.Visibility) = ("…", Visibility.Collapsed);
                AutomationProperties.SetName(time, Strings.RecordingSaving);
            }
            else if (recorder.Elapsed is var e && e > TimeSpan.Zero) time.Text = Clock(e);
        };
        SourceInitialized += (_, _) => Shell.Foreground.Float(this, on);
        Closed += (_, _) => timer.Stop();
    }

    /// <summary>Infobulle absente de la vidéo, elle aussi : c'est une fenêtre à part, exclue avant d'être montrée.</summary>
    static ToolTip Tip(string text)
    {
        var tip = new ToolTip { Content = text };
        PresentationSource.AddSourceChangedHandler(tip, (_, e) =>
        {
            if (e.NewSource is HwndSource source) PInvoke.SetWindowDisplayAffinity((HWND)source.Handle, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE);
        });
        return tip;
    }

    /// <summary>Sur l'écran filmé. Si Windows refuse de l'exclure de la vidéo, elle n'est pas montrée : l'icône rouge et le raccourci restent.</summary>
    public static RecordingBar Show(Recorder recorder, PixelRect zone)
    {
        var bar = new RecordingBar(recorder, Displays.All().MaxBy(d => d.Bounds.Intersect(zone) is var part ? (long)part.Width * part.Height : 0)!);
        if (!PInvoke.SetWindowDisplayAffinity((HWND)new WindowInteropHelper(bar).EnsureHandle(), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) { Log.Info("Barre de la vidéo refusée : elle serait filmée"); return bar; }
        bar.Show();
        bar.timer.Start();
        return bar;
    }

    /// <summary>1:05, ou 1:02:05 au-delà d'une heure.</summary>
    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
