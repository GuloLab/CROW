using System.IO;
using Crow.Overlay;
using Crow.Record;
using Crow.Resources;

namespace Crow;

// Ce que CROW dit d'une vidéo finie ou reprise.
partial class App
{
    /// <summary>Images perdues, en pour cent.</summary>
    static double Lost(Recording video) => 100.0 * video.Dropped / Math.Max(1, video.Frames + video.Dropped);

    /// <summary>Message de fin, le plus important d'abord : Windows n'en montre que 255 caractères.</summary>
    internal static string About(Recording video)
    {
        string text = string.Format(Strings.VideoSavedText, Path.GetFileName(video.Path), RecordingBar.Clock(video.Length));
        if (video.End != RecordingEnd.Normal) text = $"{(video.End == RecordingEnd.DiskFull ? Strings.VideoFullStopText : Strings.VideoCutText)} {text}";
        if (video.Path.EndsWith(LostVideos.Part)) text += " " + Strings.VideoUnsettledText;
        if (Lost(video) > 1) text += " " + string.Format(Strings.VideoLostText, Math.Ceiling(Lost(video)));
        if (video.SoundLost) text += " " + Strings.VideoSoundLostText;
        return text;
    }

    internal static (string Title, string Text, string Shown) About(List<(LostVideos.Outcome Outcome, string Path, TimeSpan Length)> all)
    {
        var saved = all.FindAll(v => v.Outcome == LostVideos.Outcome.Recovered);
        var (title, text) = (Strings.VideoRecoveredTitle, "");
        if (saved.Count == 1) text = string.Format(Strings.VideoSavedText, Path.GetFileName(saved[0].Path), RecordingBar.Clock(saved[0].Length));
        else if (saved.Count > 1) text = string.Format(Strings.VideoRecoveredMany, saved.Count);
        else title = Strings.VideoLostTitle;
        if (all.Find(v => v.Outcome != LostVideos.Outcome.Recovered) is { Path: not null } lost)
            text += (text == "" ? "" : "\n") + string.Format(lost.Outcome == LostVideos.Outcome.Damaged ? Strings.VideoDamagedText : Strings.VideoWaitingText, Path.GetFileName(lost.Path));
        return (title, text, (saved.Count > 0 ? saved : all)[^1].Path);
    }
}
