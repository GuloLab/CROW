using System.IO;
using Crow.Capture;
using Crow.Shell;
#if WINDOWS
using Vortice.Mathematics;
#endif

namespace Crow.Record;

/// <param name="Zone">En pixels du bureau ; pour une fenêtre, sa place au départ.</param>
/// <param name="Window">Fenêtre à suivre, même déplacée ou recouverte ; 0 pour une zone.</param>
public readonly record struct RecordTarget(PixelRect Zone, nint Window = 0);

/// <summary>Ce qui a mis fin à la vidéo. Dans tous les cas, ce qui précède est gardé.</summary>
public enum RecordingEnd { Normal, DiskFull, Failed }

/// <param name="Path">Le fichier .part.mp4 si sa remise en état attend le prochain démarrage.</param>
/// <param name="Dropped">Images perdues, l'encodeur étant en retard ; la précédente est alors prolongée.</param>
/// <param name="Ordinary">Faux si la copie finale a échoué : la vidéo est lisible, mais sa durée est mal annoncée.</param>
/// <param name="SoundLost">Un son demandé manquait à la fin : jamais trouvé, ou débranché sans être remplacé.</param>
public sealed record Recording(string Path, TimeSpan Length, long Frames, long Dropped, bool Hardware, bool Ordinary, bool SoundLost, RecordingEnd End);

public enum VideoQuality { Light, Normal, High }

/// <param name="Device">Identifiant du système ; null pour le périphérique par défaut, suivi s'il change.</param>
readonly record struct SoundInput(bool Microphone, string? Device = null);

// Déroulé commun à Windows et à Linux : l'horloge, le son, la place sur le disque et la fin du fichier. Chaque version fournit Film, qui capte et encode les images.
partial class Recorder
{
    static readonly TimeSpan FirstImages = TimeSpan.FromSeconds(1), SoundDelay = TimeSpan.FromMilliseconds(200); // le son est mixé après coup, pour attendre les blocs en retard
    readonly ManualResetEventSlim stop = new();
    readonly RecordClock clock = new();
    readonly TaskCompletionSource<Recording> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly string path;
    readonly int fps;
    readonly VideoQuality quality;
    readonly bool hardware;
    readonly SoundInput[] inputs;
    readonly InputMarks? marks;
    readonly Webcam? camera;
    readonly WebcamLook look;
    readonly float[] mix = new float[SoundTrack.Rate / 10 * 2];
    SoundSource[] sounds = [];
    long heard; // échantillons de son écrits
    RecordingEnd end;

    /// <summary>Durée filmée jusqu'ici, sans les pauses ; zéro tant que la première image n'est pas arrivée.</summary>
    public TimeSpan Elapsed => clock.Elapsed(RecordClock.Now);

    internal RecordClock Clock => clock;

    public bool IsPaused => clock.IsPaused;

    /// <summary>Ce qui se passe et s'entend pendant une pause n'est pas dans la vidéo (REC-03).</summary>
    public void Pause() => clock.Pause(RecordClock.Now);

    public void Resume() => clock.Resume(RecordClock.Now);

    /// <summary>Encodeur de la carte graphique ; null tant que le fichier n'est pas ouvert.</summary>
    public bool? Hardware { get; private set; }

    /// <summary>Le son de l'ordinateur, ou le micro, est demandé mais introuvable en ce moment.</summary>
    public bool IsMissing(bool microphone) => Volatile.Read(ref sounds).Any(s => s.Microphone == microphone && s.Missing);

    /// <summary>Le micro est ouvert mais n'entend rien. Le silence de l'ordinateur, lui, est normal.</summary>
    public bool IsMicrophoneMute => Volatile.Read(ref sounds).Any(s => s.Microphone && s.Mute);

    /// <summary>Vidéo finie : arrêt demandé, fenêtre fermée ou écran débranché. En échec si rien n'a pu être filmé.</summary>
    public Task<Recording> Done => done.Task;

    public void Stop() => stop.Set();

    public bool IsStopping => stop.IsSet;

    void Run()
    {
        string part = LostVideos.PartOf(path), folder = System.IO.Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(folder);
            if (LostVideos.Free(folder) < LostVideos.Reserve) throw LostVideos.Full();
            // À part : un disque lent à répondre ne doit pas faire perdre d'images.
            using var room = new Timer(_ => { if (!stop.IsSet && LostVideos.Free(folder) < LostVideos.Reserve) { end = RecordingEnd.DiskFull; stop.Set(); } }, null, 1000, 1000);
            var (frames, dropped, hard, finished) = Film(part);
            camera?.Dispose();
            var (kept, ordinary) = Settle(part, finished);
            var length = TimeSpan.FromSeconds((double)(frames + dropped) / fps);
            if (end == RecordingEnd.Failed && ordinary) length = TimeSpan.FromTicks(VideoFile.Length(kept).End); // les dernières images n'ont pas toutes été écrites
            done.SetResult(new(kept, length, frames, dropped, hard, ordinary, sounds.Any(s => s.Missing), end));
        }
        catch (Exception e)
        {
            Log.Error("Enregistrement", e);
            try { if (new FileInfo(part) is { Exists: true, Length: 0 } empty) empty.Delete(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            done.SetException(e);
        }
    }

    /// <summary>MP4 ordinaire à la place du fragmenté. Si la copie échoue, l'original prend son nom ; mal fermé, sa durée serait absurde, et il attend d'être repris au prochain démarrage.</summary>
    (string Path, bool Ordinary) Settle(string part, bool finished)
    {
        try { LostVideos.Settle(part, path); return (path, true); }
        catch (Exception e) { Log.Error("Copie finale de la vidéo", e); }
        if (!finished) return (part, false);
        File.Move(part, path);
        return (path, false);
    }

    void WriteSound(VideoFile file, long until)
    {
        while (sounds.Length > 0 && heard < until)
        {
            var block = mix.AsSpan(0, (int)Math.Min(mix.Length / 2, until - heard) * 2);
            block.Clear();
            foreach (var s in sounds) s.Track.MixInto(block, heard);
            file.WriteSound(block, heard);
            heard += block.Length / 2;
        }
    }

    // Limites des encodeurs H.264, niveau 5.2 : en blocs de 16 × 16 pixels par image, et par seconde.
    const int MaxSide = 4096, MaxBlocks = 36_864, MaxBlocksPerSecond = 2_073_600, MinWidth = 160, MinHeight = 96;

    /// <summary>Taille de la vidéo : paire, réduite si l'encodeur ne la prend pas à cette cadence, agrandie par des bandes noires si elle est minuscule.</summary>
    internal static (int Width, int Height) SizeOf(int width, int height, int fps)
    {
        int most = Math.Min(MaxBlocks, MaxBlocksPerSecond / fps);
        double w = width & ~1, h = height & ~1, scale = Math.Min(1, Math.Min(Math.Min(MaxSide / w, MaxSide / h), Math.Sqrt(most * 256.0 / (w * h))));
        static int Even(double v) => (int)v & ~1;
        for (; ; scale *= 0.998) // les blocs entamés comptent
        {
            var (across, down) = (Math.Max(MinWidth, Even(w * scale)), Math.Max(MinHeight, Even(h * scale)));
            if ((across + 15) / 16 * ((down + 15) / 16) <= most) return (across, down);
        }
    }

    /// <summary>Place d'une image dans la vidéo. Le contenu filmé y est centré, jamais agrandi ; un pixel impair est coupé plutôt que tout réduire.</summary>
    internal static Viewport PlaceIn(PixelRect content, PixelRect place, int width, int height)
    {
        int w = Math.Max(2, content.Width & ~1), h = Math.Max(2, content.Height & ~1);
        float scale = Math.Min(1, Math.Min((float)width / w, (float)height / h));
        float left = MathF.Floor((width - w * scale) / 2), top = MathF.Floor((height - h * scale) / 2);
        return new(left + (place.X - content.X) * scale, top + (place.Y - content.Y) * scale, place.Width * scale, place.Height * scale);
    }

    static double Reduction(PixelRect content, int width, int height) => PlaceIn(content, content, width, height).Width / content.Width;

    void Cut(Exception e) { if (end == RecordingEnd.Normal) end = LostVideos.IsFull(e) ? RecordingEnd.DiskFull : RecordingEnd.Failed; }
}

partial class VideoFile
{
    /// <summary>Bits par seconde : texte net et défilement fluide en normal.</summary>
    internal static uint Bitrate(int width, int height, int fps, VideoQuality quality) =>
        (uint)Math.Max(1_000_000, (double)width * height * fps * quality switch { VideoQuality.Light => 0.05, VideoQuality.Normal => 0.1, _ => 0.2 });
}
