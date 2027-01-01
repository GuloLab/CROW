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

/// <summary>Barre de la vidéo en cours : durée, pause et arrêt. Absente de la vidéo (OVL-08), elle se déplace à la souris et ne prend jamais le clavier.</summary>
sealed partial class RecordingBar : Window
{
    readonly TextBlock time = new() { Text = Clock(TimeSpan.Zero), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
    readonly Action refresh;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    RecordingBar(Recorder recorder, Display on, RecordingFrame? frame, Action pause, Webcam? camera = null)
    {
        (Width, Height, WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (440, 56, WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Title = Strings.RecordingTitle;
        Background = Brushes.Transparent;
        // Que des icônes et la durée : les mots sont dans les infobulles.
        var warning = new Path { Data = Geometry.Parse("M8 2L15 14H1ZM8 6.5V10M8 11.8V12.2"), StrokeThickness = 1.5, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0), Visibility = Visibility.Collapsed, ToolTip = Tip("") };
        warning.SetResourceReference(Shape.StrokeProperty, Palette.MarkKey);
        var light = new Ellipse { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        var filming = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE5, 0x38, 0x3B));
        var (bars, play) = (Geometry.Parse("M3 1H5V11H3ZM7 1H9V11H7Z"), Geometry.Parse("M3 1L11 6L3 11Z"));
        var symbol = new Path { Width = 12, Height = 12 };
        symbol.SetResourceReference(Shape.FillProperty, Ink);
        var hold = Button(symbol, Mark.Hover, new(14, 0, 0, 0), pause);
        var stop = Button(new Rectangle { Width = 12, Height = 12, Fill = Brushes.White }, Mark.Red, new(6, 0, 0, 0), recorder.Stop);
        Label(stop, Strings.RecordingStop);
        Content = Back(light, time, warning, hold, stop);
        MouseLeftButtonDown += (_, _) => DragMove();
        refresh = () =>
        {
            bool still = recorder.IsPaused;
            light.Fill = still ? Color(this, Palette.MarkKey) : filming;
            symbol.Data = still ? play : bars;
            string does = still ? Strings.RecordingResume : Strings.RecordingPause;
            Label(hold, App.PauseHotkey is { Length: > 0 } keys ? $"{does} ({keys})" : does);
            frame?.Paint(filming: !still && recorder.Elapsed > TimeSpan.Zero);
            string problems = Problems(recorder, camera);
            warning.Visibility = problems == "" ? Visibility.Collapsed : Visibility.Visible;
            ((ToolTip)warning.ToolTip).Content = problems;
            AutomationProperties.SetName(warning, problems);
            if (recorder.IsStopping)
            {
                (time.Text, hold.Visibility, stop.Visibility) = ("…", Visibility.Collapsed, Visibility.Collapsed);
                frame?.Dispose();
                AutomationProperties.SetName(time, Strings.RecordingSaving);
            }
            else if (recorder.Elapsed is var e && e > TimeSpan.Zero) time.Text = Clock(e);
        };
        timer.Tick += (_, _) => refresh();
        SourceInitialized += (_, _) => Shell.Foreground.Float(this, on);
        Closed += (_, _) => timer.Stop();
    }

    /// <summary>À rappeler après une pause ou une reprise, pour ne pas attendre le prochain relevé.</summary>
    public void Refresh() => refresh();

    internal const string Ink = "TextFillColorPrimaryBrush";

    /// <summary>Fond des barres flottantes, aux couleurs du thème comme le compte à rebours.</summary>
    internal static Border Back(params UIElement[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var part in parts) row.Children.Add(part);
        var back = new Border { BorderBrush = Mark.Edge, BorderThickness = new(1), CornerRadius = new(8), Padding = new(14, 6, 6, 6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Child = row };
        back.SetResourceReference(Border.BackgroundProperty, Palette.BackgroundKey);
        back.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, Ink);
        return back;
    }

    /// <summary>Couleur du thème à cet instant.</summary>
    internal static Brush Color(FrameworkElement at, string key) => at.TryFindResource(key) as Brush ?? Mark.Amber;

    /// <summary>Tracé d'un bouton.</summary>
    internal static Path Sign(string data, string ink = Ink)
    {
        var sign = new Path { Data = Geometry.Parse(data), StrokeThickness = 2, Width = 12, Height = 12 };
        sign.SetResourceReference(Shape.StrokeProperty, ink);
        return sign;
    }

    /// <summary>Le bouton qui termine, de la couleur d'accentuation.</summary>
    internal static Border Done(Thickness margin, Action click)
    {
        var done = Button(Sign("M1.5 6.5L4.8 10L10.5 2.5", "TextOnAccentFillColorPrimaryBrush"), Mark.Amber, margin, click);
        done.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        return done;
    }

    internal static Border Button(UIElement symbol, Brush back, Thickness margin, Action click)
    {
        var b = new Border { Background = back, CornerRadius = new(5), Padding = new(14, 10, 14, 10), Margin = margin, Cursor = Cursors.Hand, ToolTip = Tip(""), Child = symbol };
        b.MouseLeftButtonDown += (_, e) => e.Handled = true; // ne déplace pas la barre
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    internal static void Label(Border button, string name)
    {
        ((ToolTip)button.ToolTip).Content = name;
        AutomationProperties.SetName(button, name);
    }

    /// <summary>Infobulle absente de la vidéo, elle aussi : c'est une fenêtre à part, exclue avant d'être montrée.</summary>
    internal static ToolTip Tip(string text)
    {
        var tip = new ToolTip { Content = text };
        PresentationSource.AddSourceChangedHandler(tip, (_, e) =>
        {
            if (e.NewSource is HwndSource source) PInvoke.SetWindowDisplayAffinity((HWND)source.Handle, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE);
        });
        return tip;
    }

    /// <summary>Sur l'écran filmé. Si Windows refuse de l'exclure de la vidéo, elle n'est pas montrée : l'icône rouge et le raccourci restent.</summary>
    /// <param name="pause">Met en pause, ou reprend.</param>
    public static RecordingBar Show(Recorder recorder, PixelRect zone, RecordingFrame? frame, Action pause, Webcam? camera = null)
    {
        var bar = new RecordingBar(recorder, Displays.All().MaxBy(d => d.Bounds.Intersect(zone) is var part ? (long)part.Width * part.Height : 0)!, frame, pause, camera);
        if (!PInvoke.SetWindowDisplayAffinity((HWND)new WindowInteropHelper(bar).EnsureHandle(), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) { Log.Info("Barre de la vidéo refusée : elle serait filmée"); return bar; }
        bar.Show();
        bar.refresh();
        bar.timer.Start();
        return bar;
    }
}
