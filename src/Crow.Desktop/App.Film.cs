using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Crow.Trigger;
using Crow.Write;
using PixelRect = Crow.Capture.PixelRect;

namespace Crow;

/// <summary>Ce qu'il faut pour filmer, prêt avant le compte à rebours.</summary>
/// <param name="Open">Ouvre l'image, sur le fil de la vidéo.</param>
sealed record Stage(Func<IScene> Open)
{
    public InputSource? Inputs { get; init; }
    public RecordingFrame? Frame { get; init; }
    /// <summary>À rendre une fois la vidéo finie.</summary>
    public IDisposable? Hold { get; init; }
}

// La vidéo. Même déroulé que sous Windows (src/Crow/App.xaml.cs) ; ici, la barre et le cadre ne peuvent pas être retirés de l'image du bureau : ils restent hors de la zone.
partial class App
{
    const int FilmDelay = 3; // secondes avant de filmer
    static Recorder? recorder;
    static RecordingBar? recordingBar;

    internal static bool IsFilming => recorder is not null;
    internal static bool IsPaused => recorder?.IsPaused == true;
    internal static string? PauseKeys => Hotkeys[HotkeyAction.Pause]?.Display();

    /// <summary>Filme, ou arrête la vidéo en cours (REC-01).</summary>
    internal static void Record() { if (recorder is not null) recorder.Stop(); else Capture(null, new(CaptureKind.Zone, CaptureUse.Video)); }

    internal static void Pause(bool on)
    {
        if (recorder is null || recorder.IsStopping) return;
        if (on) recorder.Pause(); else recorder.Resume();
        recordingBar?.Refresh();
        tray?.Fill();
    }

    /// <summary>Session verrouillée : il n'y a plus rien à filmer, et ce qui s'entend ne regarde personne.</summary>
    static void Locked() { Countdown.Cancel(); Pause(true); }

    /// <summary>Ouvre ce qui est filmé ; les essais donnent une scène fabriquée.</summary>
    internal static Func<RecordTarget, double, Task<Stage>> Prepare { get; set; } = OpenStage;

    static async Task<Stage> OpenStage(RecordTarget target, double scale)
    {
        if (!Portal.Needed)
        {
            var (x, around) = (new X11(), ScaleAt(target.Zone));
            bool pointer = Settings.ShowPointer || Settings.ShowClicks;
            return new(() => new X11.Film(target.Zone, (nuint)target.Window, pointer, around)) { Inputs = x.Inputs(), Hold = x, Frame = target.Window == 0 ? new(target.Zone, Layout().Screens, around) : null };
        }
        bool window = target.Window != 0;
        var cast = await Cast(window, Settings.ShowPointer, target.Zone, scale);
        return new(() => new Portal.Film(cast, window ? null : target.Zone, scale)) { Hold = cast };
    }

    /// <summary>Agrandissement de l'écran où est cette zone.</summary>
    internal static double ScaleAt(PixelRect zone) => new Window().Screens.ScreenFromPoint(new(zone.X + zone.Width / 2, zone.Y + zone.Height / 2))?.Scaling ?? 1;

    /// <summary>Filme jusqu'à ce qu'on l'arrête.</summary>
    /// <param name="scale">Pixels de la zone par pixel où se placent les fenêtres.</param>
    /// <returns>La vidéo à montrer ; null s'il n'y en a pas.</returns>
    static async Task<string?> Film(RecordTarget target, double scale)
    {
        if (Gst.Missing != "") { Tell(Strings.VideoFailedTitle, string.Format(Strings.DeskVideoMissing, Gst.Missing)); return Free(); }
        Stage stage;
        try { stage = await Prepare(target, scale); }
        catch (OperationCanceledException) { return Free(); } // refusée au bureau par l'utilisateur
        catch (Exception e) { Log.Error("Vidéo", e); Tell(Strings.VideoFailedTitle, Strings.CaptureRefused); return Free(); }
        using var hold = stage.Hold;
        using var awake = OperatingSystem.IsLinux() ? await DesktopBus.StayAwake() : null; // filmer sans toucher à rien ne laisse pas l'écran s'éteindre
        using var frame = stage.Frame;
        using var camera = Settings.ShowWebcam ? new Webcam(Settings.WebcamId) : null; // dès le compte à rebours : elle met une ou deux secondes à s'allumer
        var (wide, high) = Recorder.SizeOf(target.Zone.Width, target.Zone.Height);
        _ = Task.Run(() => VideoFile.Fastest(wide, high)); // pendant le compte à rebours
        using (camera is null || Portal.Needed ? null : new WebcamPreview(camera, Settings.Webcam.PlaceIn(target.Zone), Settings.Webcam)) // sous Wayland, une fenêtre ne choisit pas sa place
            if (!await Countdown.Run(FilmDelay)) return Free();
        await Task.Delay(250); // le compte à rebours quitte l'écran
        var marks = stage.Inputs is { } source && (Settings.ShowClicks || Settings.ShowKeys) ? new InputMarks(Settings.ShowClicks, Settings.ShowKeys, source, own: Settings.PauseHotkey) : null;
        recorder = new Recorder(stage.Open, Path.Combine(VideoFolder, ImageExporter.FileName(DateTime.Now) + ".mp4"), Settings.VideoFps, Settings.VideoQuality, marks: marks, camera: camera, look: Settings.Webcam, inputs: [.. Settings.RecordSound ? [new SoundInput(false)] : Array.Empty<SoundInput>(), .. Settings.RecordMicrophone ? [new SoundInput(true)] : Array.Empty<SoundInput>()]);
        capturing = false; // une photo reste possible pendant la vidéo
        int At(int v) => (int)Math.Round(v / scale);
        recordingBar = RecordingBar.Show(recorder, target with { Zone = PixelRect.FromEdges(At(target.Zone.X), At(target.Zone.Y), At(target.Zone.Right), At(target.Zone.Bottom)) }, frame, () => Pause(recorder?.IsPaused == false), camera);
        Follow();
        string? made = null;
        try
        {
            var video = await recorder.Done;
            Log.Info($"Vidéo de {video.Length.TotalSeconds:F1} s, {video.Frames} images, {video.Dropped} perdues, {(video.Hardware ? "carte graphique" : "processeur")}");
            bool usable = !video.Path.EndsWith(LostVideos.Part);
            if (usable) made = video.Path;
            if (!usable || video.End != RecordingEnd.Normal || video.SoundLost || Lost(video) > 1) Tell(Strings.VideoSavedTitle, About(video), video.Path);
        }
        catch (Exception e) when (LostVideos.IsFull(e)) { Tell(Strings.VideoFullTitle, Strings.VideoFullText); }
        catch (Exception) { Tell(Strings.VideoFailedTitle, Strings.VideoFailedText); } // déjà dans le journal
        recorder = null;
        recordingBar.Close();
        recordingBar = null;
        Follow();
        foreach (var w in windows) (w is EditorWindow e ? e.Captures : (w as HomeWindow)?.Captures)?.Read(); // le dossier des vidéos vient peut-être d'être créé
        return made;

        static string? Free() { capturing = false; return null; }
    }

    /// <summary>Filmer, ou arrêter : les boutons et l'icône suivent.</summary>
    static void Follow()
    {
        home?.Follow();
        foreach (var editor in windows.OfType<EditorWindow>()) editor.FollowFilm();
        tray?.Fill();
    }

    static VideoWindow? VideoOf(string path) => windows.OfType<VideoWindow>().FirstOrDefault(w => w.VideoPath == path);

    /// <summary>Revoir et découper une vidéo, dans sa fenêtre si elle est déjà ouverte.</summary>
    internal static void OpenVideo(string path)
    {
        if (VideoOf(path) is not { } open) { Show(new VideoWindow(path)); return; }
        if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
        open.Activate();
    }

    internal static async Task PickVideo(Window from)
    {
        var start = Directory.Exists(VideoFolder) ? await from.StorageProvider.TryGetFolderFromPathAsync(VideoFolder) : null;
        var found = await from.StorageProvider.OpenFilePickerAsync(new() { SuggestedStartLocation = start, FileTypeFilter = [new(Strings.VideoFilter) { Patterns = ["*" + LostVideos.Extension] }] });
        if (found is [var file, ..] && file.TryGetLocalPath() is { } path) OpenVideo(path);
    }

    /// <summary>Remet en état, sans rien demander, les vidéos qu'un arrêt brutal a coupées (REC-06).</summary>
    static async void RecoverVideos()
    {
        if (!Directory.Exists(VideoFolder) || Gst.Missing != "") return;
        var all = await Task.Run(() => LostVideos.Find(VideoFolder).Select(p => LostVideos.Recover(p)).Where(v => v.Outcome != LostVideos.Outcome.Empty).ToList());
        if (all.Count == 0) return;
        Log.Info($"Vidéos interrompues : {string.Join(", ", all.Select(v => v.Outcome))}");
        var (title, text, shown) = About(all);
        Tell(title, text, shown);
    }

    static bool quitting;

    /// <summary>Quitte CROW, sauf si l'utilisateur garde une capture qui n'a pas pu être enregistrée. La vidéo en cours est gardée.</summary>
    /// <param name="last">À faire une fois l'arrêt certain.</param>
    internal static async void Quit(Action? last = null)
    {
        if (quitting) return;
        quitting = true;
        foreach (var guide in windows.OfType<GuideWindow>().ToList()) await guide.Finish(); // tant qu'une fenêtre retient sa fermeture, l'arrêt est refusé
        foreach (var editor in windows.OfType<EditorWindow>().ToList())
            if (!await editor.TryClose()) { quitting = false; return; }
        last?.Invoke();
        if (recorder is { } film)
        {
            film.Stop();
            try { await film.Done.WaitAsync(TimeSpan.FromSeconds(20)); } catch (Exception e) { Log.Error("Vidéo à l'arrêt", e); }
        }
        foreach (var w in windows.OfType<VideoWindow>().ToList()) w.Abandon();
        (Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.TryShutdown();
        quitting = false;
    }
}
