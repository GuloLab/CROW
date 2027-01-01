using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Crow.Capture;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Path = Avalonia.Controls.Shapes.Path;
using PixelRect = Crow.Capture.PixelRect;

namespace Crow.Overlay;

/// <summary>Barre de la vidéo en cours : durée, pause et arrêt. Linux ne sait pas la retirer d'une vidéo : elle se tient hors de ce qui est filmé, et reste cachée s'il n'y a pas de place.</summary>
sealed partial class RecordingBar : CaptureBar
{
    readonly Action refresh;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    RecordingBar(Recorder recorder, RecordingFrame? frame, Action pause, Webcam? camera) : base(Strings.RecordingTitle, 222)
    {
        var time = Number();
        time.Text = Clock(TimeSpan.Zero);
        var light = new Ellipse { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        var warning = new Border { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0), Child = new Path { Data = Geometry.Parse("M8 2L15 14H1ZM8 6.5V10M8 11.8V12.2"), StrokeThickness = 1.5, Width = 16, Height = 16 }.Tinted(Shape.StrokeProperty, Ui.Marked) };
        var filming = new SolidColorBrush(Avalonia.Media.Color.FromRgb(0xE5, 0x38, 0x3B));
        var (bars, play) = (Geometry.Parse("M3 1H5V11H3ZM7 1H9V11H7Z"), Geometry.Parse("M3 1L11 6L3 11Z"));
        var symbol = new Path { Width = 12, Height = 12 }.Tinted(Shape.FillProperty, Ui.Text);
        var hold = Button(symbol, Mark.Hover.Screen(), pause);
        var stop = Button(new Rectangle { Width = 12, Height = 12, Fill = Brushes.White }, Mark.Red.Screen(), recorder.Stop, Strings.RecordingStop);
        Fill([light, time, warning], [hold, stop]);
        refresh = () =>
        {
            bool still = recorder.IsPaused;
            light.Fill = still ? Color(Ui.Marked) : filming;
            symbol.Data = still ? play : bars;
            string does = still ? Strings.RecordingResume : Strings.RecordingPause;
            Label(hold, App.PauseKeys is { } keys ? $"{does} ({keys})" : does);
            frame?.Paint(filming: !still && recorder.Elapsed > TimeSpan.Zero);
            string problems = Problems(recorder, camera);
            warning.IsVisible = problems != "";
            Label(warning, problems);
            if (recorder.IsStopping)
            {
                (time.Text, hold.IsVisible, stop.IsVisible) = ("…", false, false);
                frame?.Dispose();
                AutomationProperties.SetName(time, Strings.RecordingSaving);
            }
            else if (recorder.Elapsed is var e && e > TimeSpan.Zero) time.Text = Clock(e);
        };
        timer.Tick += (_, _) => refresh();
        Closed += (_, _) => timer.Stop();
    }

    /// <summary>À rappeler après une pause ou une reprise, pour ne pas attendre le prochain relevé.</summary>
    public void Refresh() => refresh();

    /// <param name="target">À l'échelle où se placent les fenêtres.</param>
    /// <param name="pause">Met en pause, ou reprend.</param>
    public static RecordingBar Show(Recorder recorder, RecordTarget target, RecordingFrame? frame, Action pause, Webcam? camera)
    {
        var bar = new RecordingBar(recorder, frame, pause, camera);
        bar.refresh();
        bar.timer.Start(); // le cadre suit, même sans barre
        if (!bar.Place(target.Zone, over: target.Window != 0) && (App.HasTray || App.Hotkeys[Trigger.HotkeyAction.Record] is not null)) { Log.Info("Barre de la vidéo cachée : elle serait filmée"); return bar; }
        ((Window)bar).Show();
        return bar;
    }
}

/// <summary>Cadre de la zone filmée, seulement sur ses côtés où il reste de la place : à l'intérieur, il serait dans la vidéo.</summary>
sealed partial class RecordingFrame(PixelRect zone, IReadOnlyList<PixelRect> screens, double scale) : IDisposable
{
    readonly X11.Bands bands = new(Sides(zone, [.. screens], (int)Math.Round(4 * scale)).Where(r => r.Intersect(zone).IsEmpty));
    bool? red;

    /// <param name="filming">Rouge pendant que l'on filme ; ambre avant le départ et en pause.</param>
    public void Paint(bool filming) { if (filming == red) return; red = filming; bands.Paint(filming ? 0xD32F33u : 0xFFB000); }

    public void Dispose() => bands.Dispose();
}

/// <summary>Montre la webcam là où elle sera dans la vidéo, pendant le compte à rebours : ensuite, elle serait filmée deux fois.</summary>
sealed class WebcamPreview : Window, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    WriteableBitmap? image;
    int seen;

    public WebcamPreview(Webcam camera, PixelRect place, WebcamLook look)
    {
        double scale = App.ScaleAt(place);
        (Title, WindowDecorations, CanResize, ShowInTaskbar, ShowActivated, Topmost, WindowStartupLocation) = (Strings.Webcam, WindowDecorations.None, false, false, false, true, WindowStartupLocation.Manual);
        (TransparencyLevelHint, Background, Width, Height, Position) = ([WindowTransparencyLevel.Transparent], Brushes.Transparent, place.Width / scale, place.Height / scale, new(place.X, place.Y));
        X11Properties.SetNetWmWindowType(this, X11NetWmWindowType.Utility);
        var face = new ImageBrush { Stretch = Stretch.UniformToFill, Transform = new ScaleTransform(-1, 1), TransformOrigin = RelativePoint.Center }; // comme dans un miroir ; la vidéo, elle, est à l'endroit
        CornerRadius round = new(Height * look.Radius);
        Content = new Border { Background = Mark.Ink.Screen(), CornerRadius = round, Child = new Border { Background = face, CornerRadius = round, BorderBrush = Mark.Plume.Screen(), BorderThickness = new(2) } };
        Opened += (_, _) => { Position = new(place.X, place.Y); App.Pass(this, true); };
        timer.Tick += (_, _) => camera.Read(ref seen, (pixels, w, h) =>
        {
            if (w == 0) { face.Source = image = null; return; }
            if (image?.PixelSize != new PixelSize(w, h)) image = new(new(w, h), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            Ui.Put(image, pixels);
            face.Source = image;
            InvalidateVisual();
        });
        timer.Start();
        Show();
    }

    public void Dispose() { timer.Stop(); Close(); }
}
