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

/// <summary>Barre de la vidéo en cours : durée, pause et arrêt. Linux ne sait pas la retirer de l'image : elle se tient hors de ce qui est filmé, et reste cachée s'il n'y a pas de place.</summary>
sealed partial class RecordingBar : Window
{
    const int Wide = 222, High = 48;
    readonly Action refresh;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    RecordingBar(Recorder recorder, RecordingFrame? frame, Action pause, Webcam? camera, PlacementMode tips)
    {
        (Title, Width, Height, WindowDecorations, CanResize, ShowInTaskbar, ShowActivated, Topmost, WindowStartupLocation) = (Strings.RecordingTitle, Wide, High, WindowDecorations.None, false, false, false, true, WindowStartupLocation.Manual);
        (Background, Foreground) = (Mark.Ink.Screen(), Mark.Plume.Screen()); // couleurs de la charte quel que soit le thème, comme le sélecteur
        X11Properties.SetNetWmWindowType(this, X11NetWmWindowType.Utility);
        // Que des icônes et la durée : les mots sont dans les infobulles.
        var time = new TextBlock { Text = Clock(TimeSpan.Zero), FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        var light = new Ellipse { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        var warning = new Border { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0), Child = new Path { Data = Geometry.Parse("M8 2L15 14H1ZM8 6.5V10M8 11.8V12.2"), Stroke = Mark.Amber.Screen(), StrokeThickness = 1.5, Width = 16, Height = 16 } };
        var (filming, paused) = (new SolidColorBrush(Color.FromRgb(0xE5, 0x38, 0x3B)), Mark.Amber.Screen());
        var (bars, play) = (Geometry.Parse("M3 1H5V11H3ZM7 1H9V11H7Z"), Geometry.Parse("M3 1L11 6L3 11Z"));
        var symbol = new Path { Width = 12, Height = 12, Fill = Foreground };
        var hold = Button(symbol, Mark.Hover.Screen(), pause);
        var stop = Button(new Rectangle { Width = 12, Height = 12, Fill = Brushes.White }, Mark.Red.Screen(), recorder.Stop);
        Label(stop, Strings.RecordingStop);
        var buttons = Ui.Row(6, hold, stop);
        DockPanel.SetDock(buttons, Dock.Right);
        var back = new Border { BorderBrush = Mark.Edge.Screen(), BorderThickness = new(1), Padding = new(13, 5, 5, 5), Child = new DockPanel { Children = { buttons, Ui.Row(0, light, time, warning) } } };
        Content = back;
        Ui.Movable(this, back);
        refresh = () =>
        {
            bool still = recorder.IsPaused;
            light.Fill = still ? paused : filming;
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

        void Label(Control on, string name) { if (Equals(ToolTip.GetTip(on), name)) return; ToolTip.SetTip(on, name); ToolTip.SetPlacement(on, tips); AutomationProperties.SetName(on, name); }
        static Border Button(Control symbol, IBrush back, Action click)
        {
            var b = new Border { Background = back, CornerRadius = new(5), Padding = new(14, 10), Cursor = new(StandardCursorType.Hand), Child = symbol };
            b.PointerPressed += (_, e) => e.Handled = true; // ne déplace pas la barre
            b.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) click(); };
            return b;
        }
    }

    /// <summary>À rappeler après une pause ou une reprise, pour ne pas attendre le prochain relevé.</summary>
    public void Refresh() => refresh();

    /// <param name="target">À l'échelle où se placent les fenêtres.</param>
    /// <param name="pause">Met en pause, ou reprend.</param>
    public static RecordingBar Show(Recorder recorder, RecordTarget target, RecordingFrame? frame, Action pause, Webcam? camera)
    {
        var screens = App.Layout().Screens;
        var on = screens.OrderByDescending(s => s.Intersect(target.Zone) is var part ? (long)part.Width * part.Height : 0).FirstOrDefault();
        double scale = screens.Count == 0 ? 1 : App.ScaleAt(on);
        var (width, height, gap) = ((int)(Wide * scale), (int)(High * scale), (int)(12 * scale));
        var at = target.Window != 0 ? on.IsEmpty ? null : (on.X + (on.Width - width) / 2, on.Y + gap) : PlaceFor(target.Zone, screens, width, height, gap);
        var bar = new RecordingBar(recorder, frame, pause, camera, at?.Item2 > target.Zone.Y ? PlacementMode.Bottom : PlacementMode.Top);
        bar.refresh();
        bar.timer.Start(); // le cadre suit, même sans barre
        if (at is var (x, y)) bar.Position = new(x, y);
        else if (target.Window == 0 && (App.HasTray || App.Hotkeys[Trigger.HotkeyAction.Record] is not null)) { Log.Info("Barre de la vidéo cachée : elle serait filmée"); return bar; }
        ((Window)bar).Show();
        return bar;
    }

    /// <summary>Où la poser sans qu'elle soit filmée : au-dessus de la zone, en dessous, à côté, sinon sur un autre écran. null : nulle part.</summary>
    internal static (int X, int Y)? PlaceFor(PixelRect zone, IReadOnlyList<PixelRect> screens, int width, int height, int gap)
    {
        foreach (var s in screens.OrderByDescending(s => s.Intersect(zone) is var part ? (long)part.Width * part.Height : 0))
        {
            int x = Math.Clamp(zone.X + (zone.Width - width) / 2, s.X, Math.Max(s.X, s.Right - width)), y = Math.Clamp(zone.Y + (zone.Height - height) / 2, s.Y, Math.Max(s.Y, s.Bottom - height));
            foreach (var (left, top) in new[] { (x, zone.Y - gap - height), (x, zone.Bottom + gap), (zone.Right + gap, y), (zone.X - gap - width, y), (s.X + (s.Width - width) / 2, s.Y + gap) })
                if (new PixelRect(left, top, width, height) is var box && box.Intersect(s) == box && box.Intersect(zone).IsEmpty) return (left, top);
        }
        return null;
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
