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
    const int LongGif = 30; // secondes
    static readonly Geometry PlayShape = Geometry.Parse("M4 2.5 L13 8 L4 13.5 Z"), PauseShape = Geometry.Parse("M4.5 2.5 V13.5 M11.5 2.5 V13.5");
    readonly string path;
    VideoInfo? video;
    VideoSession? session;
    VideoPlayer? player;
    WriteableBitmap? image;
    string? saved; // dernier fichier écrit
    bool playing, closed;
    CancellationTokenSource? export;
    Task? writing;

    static App App => (App)Application.Current;

    public string VideoPath => path;
    public bool IsExporting => writing is not null;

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
        if (!playing || player!.IsSeeking) return;
        int frame = player.Frame;
        if (session!.Cut.NextKept(frame) is not { } next) { Halt(); session.Follow(session.Cut.Span.To); }
        else
        {
            if (next > frame) player.Seek(next); // passage retiré
            session.Follow(next);
        }
        Refresh();
    }

    /// <summary>Montre l'image du repère ; à la fin, la dernière.</summary>
    void Show(bool holding = false)
    {
        if (session is null) return;
        bool end = session.Position == session.Cut.Span.To || session.Position == session.Frames;
        player?.Seek(end ? session.Position - 1 : session.Position);
        Refresh(holding);
    }

    void Halt()
    {
        if (!playing) return;
        playing = false;
        player!.Pause();
    }

    void Toggle()
    {
        if (session is null || player is null) return;
        if (playing)
        {
            Halt();
            session.Follow(player.Frame);
            Show();
            return;
        }
        int from = session.Cut.NextKept(session.Position) ?? session.Cut.Span.From;
        session.Follow(from);
        player.Seek(from);
        player.Play();
        playing = true;
        Refresh();
    }

    void Move(int frames, bool extend)
    {
        if (session is null) return;
        Halt();
        session.MoveTo(session.Position + frames, extend);
        Show();
    }

    void Change(Action<VideoSession> what)
    {
        if (session is null) return;
        Halt();
        what(session);
        Show();
    }

    static string Size(long bytes) => bytes < 1_000_000 ? string.Format(Strings.Kilobytes, Math.Max(1, bytes / 1000)) : string.Format(Strings.Megabytes, (bytes / 1e6).ToString("0.0"));

    static string Clock(TimeSpan t) => $"{RecordingBar.Clock(t)},{t.Milliseconds / 10:00}";

    void Refresh(bool holding = false)
    {
        Line.InvalidateVisual();
        bool ready = session is not null, busy = export is not null, cut = ready && session!.Cut.KeptFrames < session.Frames;
        foreach (var b in new Button[] { PlayButton, BackButton, NextButton }) b.IsEnabled = ready;
        GifButton.IsEnabled = ready && !busy;
        Mp4Button.IsEnabled = cut && !busy;
        Mp4Button.ToolTip = cut ? $"{Strings.VideoSaveCutTip} (Ctrl+S)" : Strings.VideoSaveCutFirst;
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

    void SaveMp4()
    {
        if (Mp4Button.IsEnabled) Export("_coupée", ".mp4", (v, cut, to, progress, stop) => VideoExport.ToMp4(v, cut, to, App.Settings.VideoQuality, progress, stop));
    }

    void SaveGif(GifSize size) => Export("", ".gif", (v, cut, to, progress, stop) => VideoExport.ToGif(v, cut, to, size, progress, stop));

    async void Export(string suffix, string extension, Action<VideoInfo, VideoCut, string, Action<double>, CancellationToken> write)
    {
        if (video is null || session is null || export is not null) return;
        Halt();
        var (v, cut, stop) = (video, session.Cut, export = new());
        string to = LostVideos.Unused(Path.ChangeExtension(path, null) + suffix, extension), name = Path.GetFileName(to);
        int shown = -1;
        Progress.Value = 0;
        bool heavy = extension == ".gif" && v.TimeOf(cut.KeptFrames).TotalSeconds > LongGif;
        Say(heavy ? Strings.VideoSavingLongGif : string.Format(Strings.VideoSaving, name));
        Refresh();
        string told;
        try
        {
            writing = Task.Run(() => write(v, cut, to, p =>
            {
                if ((int)(p * 200) == shown) return;
                shown = (int)(p * 200);
                Dispatcher.BeginInvoke(() => Progress.Value = p);
            }, stop.Token));
            await writing;
            saved = to;
            told = string.Format(Strings.VideoExported, name, Size(new FileInfo(to).Length));
            if (closed) App.Tell(Strings.VideoExportedTitle, told, to);
        }
        catch (OperationCanceledException) { told = Strings.VideoExportStopped; }
        catch (Exception e)
        {
            Log.Error("Export d'une vidéo", e);
            told = LostVideos.IsFull(e) ? Strings.VideoExportFull : Strings.VideoExportFailed;
            if (closed) App.Tell(Strings.VideoExportFailedTitle, told, path);
        }
        (export, writing) = (null, null);
        stop.Dispose();
        if (closed) { Application.Current.Exit -= OnExit; return; }
        Say(told);
        Refresh();
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, App.FreeImages);
    }

    /// <summary>CROW se ferme : l'export s'arrête et efface son fichier de travail.</summary>
    void OnExit(object sender, ExitEventArgs e)
    {
        export?.Cancel();
        try { writing?.Wait(3000); } catch (AggregateException) { }
    }

    void OnPlay(object sender, RoutedEventArgs e) => Toggle();
    void OnBack(object sender, RoutedEventArgs e) => Move(-1, extend: false);
    void OnNext(object sender, RoutedEventArgs e) => Move(1, extend: false);
    void OnRemove(object sender, RoutedEventArgs e) => Change(s => s.Remove());
    void OnRestore(object sender, RoutedEventArgs e) => Change(s => s.Restore());
    void OnUndo(object sender, RoutedEventArgs e) => Change(s => s.Undo());
    void OnRedo(object sender, RoutedEventArgs e) => Change(s => s.Redo());
    void OnMp4(object sender, RoutedEventArgs e) => SaveMp4();
    void OnStop(object sender, RoutedEventArgs e) => export?.Cancel();
    void OnFolder(object sender, RoutedEventArgs e) => App.Reveal(saved ?? path);

    void OnGif(object sender, RoutedEventArgs e) => (GifMenu.PlacementTarget, GifMenu.Placement, GifMenu.IsOpen) = (GifButton, PlacementMode.Top, true);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || session is null) return;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        int step = control ? video!.Fps : 1;
        Action? act = e.Key switch
        {
            Key.Space when Keyboard.FocusedElement is not ButtonBase => Toggle,
            Key.Left => () => Move(-step, shift),
            Key.Right => () => Move(step, shift),
            Key.Home => () => Move(-session.Position, shift),
            Key.End => () => Move(session.Frames - session.Position, shift),
            Key.Delete or Key.Back => () => Change(s => s.Remove()),
            Key.Escape when session.Selection is not null => () => Change(s => s.MoveTo(s.Position)),
            Key.Z when control => () => Change(s => s.Undo()),
            Key.Y when control => () => Change(s => s.Redo()),
            Key.S when control => SaveMp4,
            _ => null,
        };
        if (act is null) return;
        act();
        e.Handled = true;
    }
}
