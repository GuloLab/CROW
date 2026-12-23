using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Record;

/// <summary>Revoir une vidéo, en retirer des passages et l'enregistrer en MP4 ou en GIF. L'original n'est jamais modifié.</summary>
sealed partial class VideoWindow : Window
{
    static readonly Geometry PlayShape = Geometry.Parse("M4 2.5 L13 8 L4 13.5 Z"), PauseShape = Geometry.Parse("M4.5 2.5 V13.5 M11.5 2.5 V13.5");
    WriteableBitmap? image;
    static App App => (App)Application.Current;

    public VideoWindow(string path)
    {
        this.path = path;
        InitializeComponent();
        Shell.Foreground.Fit(this);
        Title = $"{Path.GetFileName(path)} – {Strings.AppName}";
        foreach (var size in Enum.GetValues<GifSize>())
        {
            var (width, fps) = VideoExport.Of(size);
            var item = new MenuItem { Header = string.Format(size switch { GifSize.Small => Strings.GifSmall, GifSize.Normal => Strings.GifNormal, _ => Strings.GifLarge }, width, fps) };
            item.Click += (_, _) => SaveGif(size);
            GifMenu.Items.Add(item);
        }
        Describe(PlayButton, Strings.VideoPlay, Strings.KeySpace);
        Describe(BackButton, Strings.VideoBack, "←");
        Describe(NextButton, Strings.VideoNext, "→");
        Describe(RemoveButton, Strings.VideoRemoveTip, Strings.KeyDelete);
        RestoreButton.ToolTip = Strings.VideoRestoreTip;
        Describe(UndoButton, Strings.EditorUndo, "Ctrl+Z");
        Describe(RedoButton, Strings.EditorRedo, "Ctrl+Y");
        Describe(Mp4Button, Strings.VideoSaveCutTip, "Ctrl+S");
        ExportButton.ToolTip = $"{Strings.VideoExportTip} (Ctrl+E)";
        AutomationProperties.SetHelpText(ExportButton, Strings.VideoExportTip);
        AutomationProperties.SetName(Mp4Button, Strings.VideoSaveCut);
        AutomationProperties.SetName(RemoveButton, Strings.VideoRemove);
        AutomationProperties.SetName(GifButton, Strings.VideoSaveGif);
        AutomationProperties.SetName(FolderButton, Strings.VideoReveal);
        Line.Changed += holding => { Halt(); Show(holding); };
        Host.SizeChanged += (_, _) => Resize();
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        Loaded += async (_, _) => await Load();
        Application.Current.Exit += OnExit;
        Closed += (_, _) =>
        {
            closed = true; // un export en cours va à son terme, puis un message le dit
            if (writing is null) Application.Current.Exit -= OnExit;
            player?.Dispose();
            player = null;
        };
        Refresh();
    }

    static void Describe(FrameworkElement on, string name, string key)
    {
        on.ToolTip = $"{name} ({key})";
        AutomationProperties.SetName(on, name);
    }

    async Task Load()
    {
        try
        {
            video = await Task.Run(() => VideoInfo.Read(path));
            if (closed) return;
            player = new(video);
            player.Drawn += Draw;
            player.Ended += () => { playing = false; session!.Follow(video.Frames); Refresh(); };
            player.Failed += () => Say(Strings.VideoUnreadable);
            session = new(video.Frames);
            Line.Session = session;
            Resize();
            await player.Open();
            Line.Focus();
        }
        catch (Exception e)
        {
            Log.Error("Ouverture d'une vidéo", e);
            (video, session) = (null, null);
            Say(Strings.VideoUnreadable);
        }
        Refresh();
    }

    void Resize()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        if (Host.ActualWidth > 0) player?.Resize(Host.ActualWidth * dpi.DpiScaleX, Host.ActualHeight * dpi.DpiScaleY);
    }

    void Draw(uint[] pixels, int width, int height)
    {
        if (image?.PixelWidth != width || image.PixelHeight != height)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Picture.Source = image = new(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Bgr32, null);
        }
        image.WritePixels(new(0, 0, width, height), pixels, width * 4, 0);
        Advance();
    }

    void Refresh(bool holding = false)
    {
        Line.InvalidateVisual();
        bool ready = session is not null, busy = export is not null, cut = ready && session!.Cut.KeptFrames < session.Frames;
        foreach (var b in new Button[] { PlayButton, BackButton, NextButton }) b.IsEnabled = ready;
        GifButton.IsEnabled = ExportButton.IsEnabled = ready && !busy;
        Mp4Button.IsEnabled = cut && !busy;
        Mp4Button.ToolTip = cut ? $"{Strings.VideoSaveCutTip} (Ctrl+S)\n{string.Format(Strings.VideoLastExport, ExportWindow.Describe(Last, video!))}" : Strings.VideoSaveCutFirst;
        RemoveButton.IsEnabled = session?.CanRemove == true;
        RestoreButton.IsEnabled = session?.Restorable is not null;
        UndoButton.IsEnabled = session?.CanUndo == true;
        RedoButton.IsEnabled = session?.CanRedo == true;
        Progress.Visibility = StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PlayIcon.Data = playing ? PauseShape : PlayShape;
        Describe(PlayButton, playing ? Strings.VideoPause : Strings.VideoPlay, Strings.KeySpace);
        if (!ready) return;
        TimeText.Text = Clock(video!.TimeOf(session!.Position));
        LengthText.Text = session.Selection is { } s ? string.Format(Strings.VideoSelected, Clock(video.TimeOf(s.Count)))
            : cut ? string.Format(Strings.VideoKept, Clock(video.TimeOf(session.Cut.KeptFrames)), Clock(video.TimeOf(session.Frames)))
            : string.Format(Strings.VideoLength, Clock(video.TimeOf(session.Frames)));
        if (!holding && !playing) AutomationProperties.SetHelpText(Line, $"{TimeText.Text}, {LengthText.Text}");
    }

    void Say(string text)
    {
        Message.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(Message).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // lecteur d'écran
    }

    Task<VideoExportOptions?> Choose(VideoInfo of, VideoCut cut, VideoExportOptions now)
    {
        var window = new ExportWindow(of, cut, now) { Owner = this };
        return Task.FromResult(window.ShowDialog() == true ? window.Options : null);
    }

    void Later(Action act) => Dispatcher.BeginInvoke(act);

    void Tell(string title, string text, string shown) => App.Tell(title, text, shown);

    void Written()
    {
        if (closed) Application.Current.Exit -= OnExit;
        else _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, App.FreeImages);
    }

    void OnExit(object sender, ExitEventArgs e) => Abandon();

    void OnPlay(object sender, RoutedEventArgs e) => Toggle();
    void OnBack(object sender, RoutedEventArgs e) => Move(-1, extend: false);
    void OnNext(object sender, RoutedEventArgs e) => Move(1, extend: false);
    void OnRemove(object sender, RoutedEventArgs e) => Change(s => s.Remove());
    void OnRestore(object sender, RoutedEventArgs e) => Change(s => s.Restore());
    void OnUndo(object sender, RoutedEventArgs e) => Change(s => s.Undo());
    void OnRedo(object sender, RoutedEventArgs e) => Change(s => s.Redo());
    void OnMp4(object sender, RoutedEventArgs e) => SaveCut();
    void OnExport(object sender, RoutedEventArgs e) => SaveAs();
    void OnStop(object sender, RoutedEventArgs e) => export?.Cancel();
    void OnFolder(object sender, RoutedEventArgs e) => App.Reveal(saved ?? path);

    void OnGif(object sender, RoutedEventArgs e) => (GifMenu.PlacementTarget, GifMenu.Placement, GifMenu.IsOpen) = (GifButton, PlacementMode.Top, true);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || session is null) return;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (e.Key == Key.Space && Keyboard.FocusedElement is ButtonBase || Act(e.Key, shift, control) is not { } act) return;
        act();
        e.Handled = true;
    }
}
