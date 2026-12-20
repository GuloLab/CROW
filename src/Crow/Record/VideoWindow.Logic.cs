using System.IO;
using System.Windows.Input;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Record;

// Ce que fait la fenêtre d'une vidéo, sans ses contrôles. Chaque version fournit Refresh, Say, Tell, Later et Written.
partial class VideoWindow
{
    const int LongGif = 30; // secondes
    readonly string path;
    VideoInfo? video;
    VideoSession? session;
    VideoPlayer? player;
    string? saved; // dernier fichier écrit
    bool playing, closed;
    CancellationTokenSource? export;
    Task? writing;

    public string VideoPath => path;
    public bool IsExporting => writing is not null;

    /// <summary>La lecture montre une nouvelle image : le repère la suit, et les passages retirés sont sautés.</summary>
    void Advance()
    {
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

    /// <summary>Ce que fait une touche ; null si elle ne sert pas ici.</summary>
    Action? Act(Key key, bool shift, bool control)
    {
        if (session is null) return null;
        int step = control ? video!.Fps : 1;
        return key switch
        {
            Key.Space => Toggle,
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
    }

    static string Size(long bytes) => bytes < 1_000_000 ? string.Format(Strings.Kilobytes, Math.Max(1, bytes / 1000)) : string.Format(Strings.Megabytes, (bytes / 1e6).ToString("0.0"));

    static string Clock(TimeSpan t) => $"{RecordingBar.Clock(t)},{t.Milliseconds / 10:00}";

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
                Later(() => Progress.Value = p);
            }, stop.Token));
            await writing;
            saved = to;
            told = string.Format(Strings.VideoExported, name, Size(new FileInfo(to).Length));
            if (closed) Tell(Strings.VideoExportedTitle, told, to);
        }
        catch (OperationCanceledException) { told = Strings.VideoExportStopped; }
        catch (Exception e)
        {
            Log.Error("Export d'une vidéo", e);
            told = LostVideos.IsFull(e) ? Strings.VideoExportFull : Strings.VideoExportFailed;
            if (closed) Tell(Strings.VideoExportFailedTitle, told, path);
        }
        (export, writing) = (null, null);
        stop.Dispose();
        if (!closed) { Say(told); Refresh(); }
        Written();
    }

    /// <summary>CROW se ferme : l'export s'arrête et efface son fichier de travail.</summary>
    internal void Abandon()
    {
        export?.Cancel();
        try { writing?.Wait(3000); } catch (AggregateException) { }
    }
}
