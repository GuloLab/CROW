using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Crow.Resources;
using Crow.Shell;
using Path = Avalonia.Controls.Shapes.Path;

namespace Crow.Record;

/// <summary>Revoir une vidéo, en retirer des passages et l'enregistrer en MP4 ou en GIF. L'original n'est jamais modifié.</summary>
sealed partial class VideoWindow : Window
{
    static readonly Geometry PlayShape = Geometry.Parse("M4 2.5 L13 8 L4 13.5 Z"), PauseShape = Geometry.Parse("M4.5 2.5 V13.5 M11.5 2.5 V13.5");
    internal readonly Timeline Line = new() { Margin = new(6, 8, 6, 0) };
    internal readonly Button Mp4Button, ExportButton, GifButton, PlayButton, BackButton, NextButton, RemoveButton, RestoreButton, UndoButton, RedoButton, StopButton;
    readonly ProgressBar Progress = new() { Width = 160, Height = 6, Maximum = 1, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 14, 0) };
    readonly TextBlock message = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 0, 12, 0) };
    readonly TextBlock time = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) }, length = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(14, 0, 0, 0) };
    readonly Image picture = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    WriteableBitmap? image;

    public VideoWindow(string path)
    {
        this.path = path;
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = ($"{System.IO.Path.GetFileName(path)} – {Strings.AppName}", 1000, 680, 820, 440, WindowStartupLocation.CenterScreen);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(Line, Strings.VideoTimeline);
        RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.HighQuality);

        Button Text(string? icon, string name, string tip, Action click)
        {
            var b = icon is null ? new Button { Content = name } : Ui.Labeled(icon, name, () => { });
            b.Click += (_, _) => click();
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            ToolTip.SetShowOnDisabled(b, true);
            return b;
        }
        BackButton = Ui.Flat("M12 3.5 L6 8 L12 12.5 Z M3.5 3.5 V12.5", Strings.VideoBack, () => Move(-1, extend: false), "←");
        PlayButton = new Button { Content = Ui.Icon("M4 2.5 L13 8 L4 13.5 Z"), Padding = new(14, 8) };
        PlayButton.Click += (_, _) => Toggle();
        NextButton = Ui.Flat("M4 3.5 L10 8 L4 12.5 Z M12.5 3.5 V12.5", Strings.VideoNext, () => Move(1, extend: false), "→");
        RemoveButton = Text("M2 4.5 A2 2 0 1 0 6 4.5 A2 2 0 1 0 2 4.5 Z M2 11.5 A2 2 0 1 0 6 11.5 A2 2 0 1 0 2 11.5 Z M5.6 5.7 L14 12 M5.6 10.3 L14 4", Strings.VideoRemove, $"{Strings.VideoRemoveTip} ({Strings.KeyDelete})", () => Change(s => s.Remove()));
        RestoreButton = Text(null, Strings.VideoRestore, Strings.VideoRestoreTip, () => Change(s => s.Restore()));
        UndoButton = Ui.Flat("M5 2 L2 5 L5 8 M2 5 H10 A4 4 0 0 1 10 13 H6", Strings.EditorUndo, () => Change(s => s.Undo()), "Ctrl+Z");
        RedoButton = Ui.Flat("M11 2 L14 5 L11 8 M14 5 H6 A4 4 0 0 0 6 13 H10", Strings.EditorRedo, () => Change(s => s.Redo()), "Ctrl+Y");
        Mp4Button = Text("M8 2 V10 M4.5 6.5 L8 10 L11.5 6.5 M2.5 13.5 H13.5", Strings.VideoSaveCut, "", SaveCut);
        Mp4Button.Classes.Add("accent");
        ExportButton = Text(null, Strings.VideoExport, $"{Strings.VideoExportTip} (Ctrl+E)", SaveAs);
        GifButton = new Button { Content = Ui.Row(6, new TextBlock { Text = Strings.VideoSaveGif, VerticalAlignment = VerticalAlignment.Center }, Ui.Icon("M5 7 L8 10 L11 7")) };
        AutomationProperties.SetName(GifButton, Strings.VideoSaveGif);
        var sizes = new MenuFlyout { Placement = PlacementMode.Top };
        foreach (var size in Enum.GetValues<GifSize>())
        {
            var (wide, fps) = VideoExport.Of(size);
            var item = new MenuItem { Header = string.Format(size switch { GifSize.Small => Strings.GifSmall, GifSize.Normal => Strings.GifNormal, _ => Strings.GifLarge }, wide, fps) };
            item.Click += (_, _) => SaveGif(size);
            sizes.Items.Add(item);
        }
        GifButton.Flyout = sizes;
        StopButton = Text(null, Strings.TagCancel, Strings.TagCancel, () => export?.Cancel());
        var folder = Ui.Flat("M1.5 13 V3 H6 L7.5 5 H14.5 V13 Z", Strings.VideoReveal, () => App.Reveal(saved ?? path));

        static DockPanel Line2(Control right, Control left, Thickness margin) { DockPanel.SetDock(right, Dock.Right); var row = new DockPanel { Margin = margin, MinHeight = 34, Children = { right, left } }; DockPanel.SetDock(row, Dock.Bottom); return row; }
        DockPanel.SetDock(Progress, Dock.Left);
        var last = Line2(Ui.Row(8, folder, StopButton, GifButton, ExportButton, Mp4Button), new DockPanel { Children = { Progress, message } }, new(20, 4, 20, 14));
        var tools = Line2(Ui.Row(8, RemoveButton, RestoreButton, UndoButton, RedoButton), Ui.Row(4, BackButton, PlayButton, NextButton, time, length), new(20, 2, 20, 8));
        DockPanel.SetDock(Line, Dock.Bottom);
        Content = new DockPanel { Children = { last, tools, Line, new Border { Background = Overlay.Mark.Ink.Screen(), ClipToBounds = true, Child = picture } } };

        Line.Changed += holding => { Halt(); Show(holding); };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += async (_, _) => await Load();
        Closed += (_, _) => { closed = true; player?.Dispose(); player = null; image?.Dispose(); image = null; }; // un export en cours va à son terme, puis un message le dit
        Refresh();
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
            await player.Open();
            player.Seek(0);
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

    void Draw(uint[] pixels, int width, int height)
    {
        if (image?.PixelSize != new PixelSize(width, height))
        {
            image?.Dispose();
            picture.Source = image = new(new(width, height), new(96 * RenderScaling, 96 * RenderScaling), PixelFormat.Bgra8888, AlphaFormat.Opaque); // un pixel de la vidéo pour un pixel de l'écran
        }
        Ui.Put(image, System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()));
        picture.InvalidateVisual();
        Advance();
    }

    void Refresh(bool holding = false)
    {
        Line.InvalidateVisual();
        bool ready = session is not null, busy = export is not null, cut = ready && session!.Cut.KeptFrames < session.Frames;
        foreach (var b in new[] { PlayButton, BackButton, NextButton }) b.IsEnabled = ready;
        GifButton.IsEnabled = ExportButton.IsEnabled = ready && !busy;
        Mp4Button.IsEnabled = cut && !busy;
        ToolTip.SetTip(Mp4Button, cut ? $"{Strings.VideoSaveCutTip} (Ctrl+S)\n{string.Format(Strings.VideoLastExport, ExportWindow.Describe(Last, video!))}" : Strings.VideoSaveCutFirst);
        RemoveButton.IsEnabled = session?.CanRemove == true;
        RestoreButton.IsEnabled = session?.Restorable is not null;
        UndoButton.IsEnabled = session?.CanUndo == true;
        RedoButton.IsEnabled = session?.CanRedo == true;
        Progress.IsVisible = StopButton.IsVisible = busy;
        ((Path)PlayButton.Content!).Data = playing ? PauseShape : PlayShape;
        Ui.Describe(PlayButton, playing ? Strings.VideoPause : Strings.VideoPlay, Strings.KeySpace);
        if (!ready) return;
        time.Text = Clock(video!.TimeOf(session!.Position));
        length.Text = session.Selection is { } s ? string.Format(Strings.VideoSelected, Clock(video.TimeOf(s.Count)))
            : cut ? string.Format(Strings.VideoKept, Clock(video.TimeOf(session.Cut.KeptFrames)), Clock(video.TimeOf(session.Frames)))
            : string.Format(Strings.VideoLength, Clock(video.TimeOf(session.Frames)));
        if (!holding && !playing) AutomationProperties.SetHelpText(Line, $"{time.Text}, {length.Text}");
    }

    internal string Message => message.Text ?? "";
    internal VideoSession? Session => session;
    internal bool HasPicture => image is not null;
    void Say(string text) => message.Text = text;
    static void Later(Action act) => Dispatcher.UIThread.Post(act);
    static void Tell(string title, string text, string shown) => App.Tell(title, text, shown);
    static void Written() { }
    async Task<VideoExportOptions?> Choose(VideoInfo of, VideoCut cut, VideoExportOptions now) => await new ExportWindow(of, cut, now).ShowDialog<VideoExportOptions?>(this);

    void OnKey(object? sender, KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key is Key.Space or Key.Enter && e.Source is Button || Act((System.Windows.Input.Key)(int)e.Key, shift, control) is not { } act) return;
        act();
        e.Handled = true;
    }
}

/// <summary>La vidéo à plat : gardé en plein, retiré en hachures. Glisser sélectionne ; les deux poignées déplacent le début et la fin.</summary>
sealed class Timeline : Control
{
    const double Side = 14, Top = 14, Thick = 34, Grip = 10;
    VideoSession? session;
    Point pressed;
    (bool Trim, bool Start, bool Dragged)? gesture;

    /// <summary>Le repère, la sélection ou la découpe a changé à la souris. Vrai : l'utilisateur tient encore le bouton.</summary>
    public event Action<bool>? Changed;

    public Timeline()
    {
        (Focusable, Height, Cursor) = (true, Top + Thick + 12, new(StandardCursorType.Ibeam));
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public VideoSession? Session { get => session; set { session = value; InvalidateVisual(); } }

    double Wide => Math.Max(1, Bounds.Width - 2 * Side);
    internal double X(int frame) => Side + Wide * frame / session!.Frames;
    int FrameAt(double x) => (int)Math.Round((x - Side) / Wide * session!.Frames);

    Rect Handle(bool start) => new(start ? X(session!.Cut.Span.From) - Grip : X(session!.Cut.Span.To), Top - 4, Grip, Thick + 8);

    /// <summary>Saisie un peu plus large que la poignée.</summary>
    bool? HandleAt(Point p) => Handle(true).Inflate(new Thickness(3, 6)).Contains(p) ? true : Handle(false).Inflate(new Thickness(3, 6)).Contains(p) ? false : null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (session is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        Focus();
        pressed = e.GetPosition(this);
        if (HandleAt(pressed) is { } start) { gesture = (true, start, false); session.Grab(); }
        else
        {
            gesture = (false, false, false);
            if (e.ClickCount == 2 && session.Cut.Removed.FirstOrDefault(r => r.Contains(FrameAt(pressed.X))) is { Count: > 0 } removed) { session.MoveTo(removed.From); session.MoveTo(removed.To, extend: true); }
            else session.MoveTo(FrameAt(pressed.X), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
        e.Handled = true;
        Changed?.Invoke(true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (session is null) return;
        var p = e.GetPosition(this);
        if (gesture is not { } g) { Cursor = new(HandleAt(p) is null ? StandardCursorType.Ibeam : StandardCursorType.SizeWestEast); return; }
        if (!g.Dragged && Math.Abs(p.X - pressed.X) < 4) return;
        gesture = g with { Dragged = true };
        int frame = FrameAt(g.Trim ? p.X + (g.Start ? Grip : -Grip) / 2 : p.X);
        if (g.Trim) session.Trim(g.Start, frame); else session.MoveTo(frame, extend: true);
        Changed?.Invoke(true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); e.Pointer.Capture(null); Drop(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); Drop(); }
    void Drop()
    {
        if (gesture is null) return;
        gesture = null;
        session!.Drop();
        Changed?.Invoke(false);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    public override void Render(DrawingContext d)
    {
        d.DrawRectangle(Brushes.Transparent, null, new(Bounds.Size));
        if (session is null) return;
        IBrush Find(string key) => (IBrush)this.FindResource(ActualThemeVariant, key)!;
        IBrush text = Find(Ui.Text), back = Find(Ui.Background), kept = Find(Ui.Accent);
        var faint = new Pen(text, 1);
        Rect Part(FrameRange r) => new(new Point(X(r.From), Top), new Point(X(r.To), Top + Thick));

        using (d.PushOpacity(0.4))
        {
            var all = Part(new(0, session.Frames));
            d.DrawRectangle(null, faint, all);
            using (d.PushClip(all)) for (double x = all.X - Thick; x < all.Right; x += 8) d.DrawLine(new Pen(text, 1.5), new(x, all.Bottom), new(x + Thick, all.Y));
        }
        foreach (var r in session.Cut.Kept) { d.DrawRectangle(back, null, Part(r)); d.DrawRectangle(kept, null, Part(r)); }
        if (session.Selection is { } s)
        {
            using (d.PushOpacity(0.35)) d.DrawRectangle(text, null, Part(s));
            d.DrawRectangle(null, new Pen(text, 2), Part(s).Inflate(new Thickness(0, 3)));
        }
        foreach (bool start in new[] { true, false })
        {
            var r = Handle(start);
            d.DrawRectangle(text, new Pen(back, 1), r, 3, 3);
            double x = r.X + r.Width / 2, y = r.Y + r.Height / 2;
            d.DrawLine(new Pen(back, 2), new(x, y - 7), new(x, y + 7));
        }
        double at = X(session.Position);
        d.DrawLine(new Pen(back, 5), new(at, 6), new(at, Top + Thick + 9));
        d.DrawLine(new Pen(text, 2), new(at, 6), new(at, Top + Thick + 9));
        d.DrawEllipse(text, new Pen(back, 1.5), new(at, 6), 5.5, 5.5);
        if (IsFocused) d.DrawRectangle(null, new Pen(text, 1, new DashStyle([2, 2], 0)), new Rect(Bounds.Size).Deflate(1), 3, 3);
    }
}
