using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Shell;

namespace Crow.Record;

/// <summary>Lecture d'une vidéo avec son. Un seul fil parle à GStreamer ; les images arrivent sur celui de l'interface.</summary>
sealed class VideoPlayer : IDisposable
{
    readonly VideoInfo video;
    readonly SynchronizationContext screen = SynchronizationContext.Current ?? new();
    readonly Lock gate = new();
    readonly AutoResetEvent news = new(false);
    uint[] pixels = [];
    bool playing, muted, queued;
    volatile bool closed;
    int? wanted;
    int asked, shown; // déplacements demandés, et le dernier que l'image à l'écran a suivi
    (int Frame, int Asked) latest;

    /// <summary>Où va le son ; les essais le font taire.</summary>
    internal static string Speaker { get; set; } = "pulsesink client-name=CROW";

    /// <summary>Nouvelle image, sur le fil d'interface : pixels BGRA, largeur, hauteur.</summary>
    public event Action<uint[], int, int>? Drawn;
    public event Action? Failed, Ended;

    public VideoPlayer(VideoInfo video) => this.video = video;

    public Task Open() { new Thread(Run) { Name = "Lecture", IsBackground = true }.Start(); return Task.CompletedTask; }

    public void Play() => Tell(() => playing = true);
    public void Pause() => Tell(() => playing = false);
    public bool IsMuted { set => Tell(() => muted = value); }
    public bool IsSeeking => shown != asked;

    /// <summary>Va à une image. Pendant un déplacement, seul le dernier demandé est retenu : la souris en demande bien plus qu'il ne s'en fait.</summary>
    public void Seek(int frame) => Tell(() => { wanted = frame; asked++; });

    /// <summary>L'image à l'écran.</summary>
    public int Frame { get; private set; }

    void Tell(Action change) { lock (gate) change(); news.Set(); }

    Chain Start(bool sound)
    {
        var chain = new Chain($"""
            filesrc name=file ! qtdemux name=d {Gst.Both} d.video_0 ! both.sink_0 both.src_0 ! decodebin ! videoconvert ! video/x-raw,format=BGRx ! appsink name=out max-buffers=2 drop=true
            {(sound ? $"d.audio_0 ! both.sink_1 both.src_1 ! decodebin ! audioconvert ! audioresample ! volume name=volume ! {Speaker}" : "")}
            """).Set("file", "location", video.Path);
        try
        {
            chain.Pause();
            if (!chain.Ready(5000)) { chain.Check(); throw new InvalidDataException("Vidéo illisible."); }
            return chain;
        }
        catch { chain.Dispose(); throw; }
    }

    void Run()
    {
        Chain? chain = null;
        try
        {
            bool sound = video.HasSound, running = false, quiet = false;
            try { chain = Start(sound); }
            catch (Exception e) when (sound) { Log.Error("Lecture sans le son", e); chain = Start(sound = false); } // aucun haut-parleur
            while (!closed)
            {
                int? to;
                int served;
                bool play, mute;
                lock (gate) { (to, wanted, play, mute, served) = (wanted, null, playing, muted, asked); }
                if (to is { } frame) chain.Seek((video.TimeOf(frame) + video.TimeOf(1) / 2).Ticks * 100); // au milieu de l'image : son début, arrondi, montrerait parfois la précédente
                if (mute != quiet && sound) chain.Set("volume", "mute", mute ? "true" : "false");
                if (play != running) { if (play) chain.Play(); else chain.Pause(); }
                (quiet, running) = (mute, play);
                using var sample = running ? chain.Pull("out", 10) : chain.PullStill("out", to is null ? 5 : 1000);
                if (sample is not null) Show(sample, served);
                else if (running && chain.IsDone("out"))
                {
                    lock (gate) if (wanted is null) playing = false;
                    Post(() => Ended?.Invoke());
                    news.WaitOne(1000);
                }
                else if (!running) { chain.Check(); news.WaitOne(200); } // à l'arrêt, rien ne bouge
            }
        }
        catch (Exception e) when (!closed) { Log.Error("Lecture d'une vidéo", e); Post(() => Failed?.Invoke()); }
        finally { chain?.Dispose(); }
    }

    void Show(Sample sample, int served)
    {
        int width = sample["width"], height = sample["height"];
        lock (gate)
        {
            if (pixels.Length != width * height) pixels = new uint[width * height];
            sample.CopyTo(pixels.AsSpan());
            latest = (Math.Clamp((int)(sample.Time * (double)video.Fps / 1e9 + 0.1), 0, video.Frames - 1), served);
            if (queued) return; // l'interface n'a pas encore pris la précédente
            queued = true;
        }
        Post(() => { lock (gate) { queued = false; (Frame, shown) = latest; Drawn?.Invoke(pixels, width, height); } });
    }

    void Post(Action act) => screen.Post(_ => { if (!closed) act(); }, null);

    public void Dispose() { closed = true; news.Set(); }
}

/// <summary>Vignette, taille et durée d'une vidéo.</summary>
static class VideoPreview
{
    /// <returns>Sans image et de durée nulle si la vidéo est illisible.</returns>
    public static Task<(BitmapSource? Image, uint Width, uint Height, TimeSpan Length)> Read(string path, int side = 400) => Task.Run(() =>
    {
        try
        {
            using var chain = new Chain($"filesrc name=file ! qtdemux name=d d.video_0 ! queue ! decodebin ! videoconvert ! videoscale method=lanczos ! video/x-raw,format=BGRx,width=[2,{side}],height=[2,{side}],pixel-aspect-ratio=1/1 ! appsink name=out sync=false max-buffers=1").Set("file", "location", path).Pause();
            if (chain.PullStill("out", 5000) is not { } sample) return default;
            using var _ = sample;
            int width = sample["width"], height = sample["height"];
            var pixels = new uint[width * height];
            sample.CopyTo(pixels.AsSpan());
            for (int i = 0; i < pixels.Length; i++) pixels[i] |= 0xFF000000;
            var info = VideoInfo.Read(path);
            return ((BitmapSource?)BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4), (uint)info.Width, (uint)info.Height, info.TimeOf(info.Frames));
        }
        catch (Exception) { return default; } // supprimée ou abîmée, ou GStreamer absent : elle reste dans la liste, sans image
    });
}
