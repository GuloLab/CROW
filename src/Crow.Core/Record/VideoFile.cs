using Crow.Shell;

namespace Crow.Record;

/// <summary>Fichier vidéo en cours d'écriture : H.264 dans un MP4 fragmenté, lisible même après un arrêt brutal. Même rôle que sous Windows, avec GStreamer.</summary>
sealed partial class VideoFile : IDisposable
{
    const int Frames = 8; // en attente de l'encodeur, au plus
    readonly Chain chain;
    readonly int fps, size;
    readonly int late = Gst.First(Gst.Aac) == "voaacenc" ? 1600 : 1024; // échantillons de silence que l'encodeur ajoute au début, mesurés
    readonly bool sound;

    /// <summary>L'encodeur de la carte graphique est utilisé.</summary>
    public bool Hardware { get; }

    /// <param name="width">Pair, comme la hauteur.</param>
    /// <param name="withSound">Ajouter une piste AAC, 48 kHz stéréo.</param>
    /// <param name="fragmented">Lisible même après un arrêt brutal ; inutile si l'original existe encore.</param>
    /// <param name="format">Des images à écrire : BGRx, ou I420 telles que décodées.</param>
    VideoFile(string path, int width, int height, int fps, VideoQuality quality, string encoder, bool withSound, bool fragmented, string format)
    {
        (this.fps, sound, size, Hardware) = (fps, withSound, format == "I420" ? width * height * 3 / 2 : width * height * 4, Array.IndexOf(Gst.Hardware, encoder) >= 0);
        uint bits = Bitrate(width, height, fps, quality);
        chain = new Chain($"""
            appsrc name=video format=time max-bytes=0 caps="video/x-raw,format={format},width={width},height={height},framerate={fps}/1{(format == "I420" ? ",colorimetry=bt709" : "")}"
            ! videoconvert n-threads=4 ! video/x-raw,format={(encoder.StartsWith('x') || encoder.StartsWith('o') ? "I420" : "NV12")},colorimetry=bt709
            ! {encoder} {Options(encoder, bits, 2 * fps, (long)width * height * fps)} ! h264parse ! queue max-size-buffers=0 max-size-bytes=0 max-size-time=0 ! mp4mux name=mux {(fragmented ? "fragment-duration=500" : "")} ! filesink name=file {(fragmented ? "buffer-mode=unbuffered" : "")}
            {(withSound ? $"appsrc name=sound format=time max-bytes=0 caps=\"audio/x-raw,format=F32LE,layout=interleaved,rate={SoundTrack.Rate},channels=2\" ! audioconvert ! {Gst.First(Gst.Aac)} bitrate=192000 ! aacparse ! queue max-size-buffers=0 max-size-bytes=0 max-size-time=0 ! mux." : "")}
            """);
        try { chain.Set("file", "location", path).Play(); }
        catch { chain.Dispose(); throw; }
    }

    /// <summary>Sans images B, qui retardent la vidéo ; une image complète toutes les deux secondes.</summary>
    static string Options(string encoder, uint bits, int key, long pixels) => encoder switch
    {
        "x264enc" => $"threads={Math.Min(Environment.ProcessorCount, 8)} bitrate={bits / 1000} key-int-max={key} bframes=0 speed-preset={(pixels > 150_000_000 ? "ultrafast" : "veryfast")}", // au-delà du 1080p à 60 images, le processeur ne suivrait pas ; chaque fil garde ses images, 1 Go sur un processeur à 32 cœurs
        "openh264enc" => $"bitrate={bits} gop-size={key} complexity=low rate-control=bitrate",
        "nvh264enc" => $"bitrate={bits / 1000} gop-size={key} bframes=0",
        _ => $"bitrate={bits / 1000} key-int-max={key} b-frames=0",
    };

    /// <summary>Avec l'encodeur de la carte graphique s'il est demandé et qu'il marche, sinon avec le processeur.</summary>
    public static VideoFile Open(string path, int width, int height, int fps, VideoQuality quality, bool hardware, bool withSound, bool fragmented = true, string format = "BGRx")
    {
        string? fast = hardware ? Fastest(width, height) : null;
        return new(path, width, height, fps, quality, fast ?? Gst.First(Gst.Software) ?? throw new InvalidOperationException("Aucun encodeur H.264."), withSound, fragmented, format);
    }

    /// <summary>L'encodeur de la carte graphique pour cette taille. À demander d'avance : les essayer prend une ou deux secondes la première fois.</summary>
    public static string? Fastest(int width, int height) => Gst.Hardware.FirstOrDefault(e => Works(e, width, height));

    /// <summary>Un encodeur installé n'a pas toujours sa carte, ou refuse cette taille : il encode d'abord quelques images, nulle part.</summary>
    static bool Works(string encoder, int width, int height)
    {
        if (Gst.First(encoder) is null) return false;
        lock (tried)
        {
            if (tried.TryGetValue((encoder, width, height), out bool known)) return known;
            try
            {
                using var test = new Chain($"videotestsrc num-buffers=3 ! video/x-raw,format=NV12,width={width},height={height},framerate=30/1 ! {encoder} ! fakesink").Play();
                return tried[(encoder, width, height)] = test.Ended(3_000_000_000);
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException) { Log.Info($"Encodeur {encoder} écarté : {e.Message}"); return tried[(encoder, width, height)] = false; }
        }
    }
    static readonly Dictionary<(string, int, int), bool> tried = [];

    /// <summary>Faux si trop d'images attendent déjà l'encodeur : celle-ci est à abandonner. Lève l'erreur qui l'a arrêté.</summary>
    public bool Takes() { chain.Check(); return chain.Waiting("video") <= (long)size * (Frames - 1); }

    long At(long index) => index * 1_000_000_000 / fps;

    /// <param name="index">Rang dans la vidéo. Un rang sauté prolonge l'image d'avant.</param>
    /// <param name="count">Nombre de rangs qu'elle couvre.</param>
    public void Write(ReadOnlySpan<byte> pixels, long index, int count = 1) => chain.Push("video", pixels, At(index), At(index + count) - At(index));

    /// <param name="mix">Gauche et droite alternées ; ce qui dépasse 1 est écrêté.</param>
    /// <param name="from">Rang du premier échantillon dans la vidéo. Les blocs se suivent sans trou.</param>
    public void WriteSound(Span<float> mix, long from)
    {
        foreach (ref float s in mix) s = Math.Clamp(s, -1, 1);
        static long At(long rank) => rank * 1_000_000_000 / SoundTrack.Rate;
        // Ces premiers instants sont donnés en moins : le reste tombe juste, dans tous les lecteurs.
        int skip = (int)Math.Clamp(late - from, 0, mix.Length / 2);
        if (skip == mix.Length / 2) return;
        from += skip - late;
        chain.Push<float>("sound", mix[(skip * 2)..], At(from), At(from + mix.Length / 2 - skip) - At(from));
    }

    /// <summary>Attend la fin de l'encodage et ferme le fichier.</summary>
    public void Finish()
    {
        chain.End("video");
        if (sound) chain.End("sound");
        chain.Ended(-1);
    }

    public void Dispose() => chain.Dispose();

    /// <summary>Recopie sans réencoder dans un MP4 ordinaire : la durée annoncée devient juste. La copie est comparée à l'original.</summary>
    /// <exception cref="InvalidDataException">Copie incomplète.</exception>
    public static void Remux(string from, string to)
    {
        bool sound = Measure(from).Length > 1;
        using (var chain = new Chain($"filesrc name=from ! qtdemux name=d {Gst.Both} d.video_0 ! both.sink_0 both.src_0 ! h264parse ! mp4mux name=mux ! filesink name=to {(sound ? "d.audio_0 ! both.sink_1 both.src_1 ! aacparse ! mux." : "")}"))
        {
            chain.Set("from", "location", from).Set("to", "location", to).Play();
            chain.Ended(-1);
        }
        if (!Same(from, to)) throw new InvalidDataException("Copie incomplète.");
    }

    /// <summary>Mêmes pistes, avec autant d'échantillons et la même fin.</summary>
    internal static bool Same(string one, string other) => (Measure(one), Measure(other)) is var (a, b) && a.Length == b.Length && a.Zip(b).All(p => p.First.Count == p.Second.Count && Math.Abs(p.First.End - p.Second.End) <= 100_000); // 10 ms : les durées sont arrondies

    /// <summary>Nombre d'images et fin de la dernière, en unités de 100 ns, sans décoder.</summary>
    public static (int Frames, long End) Length(string path) => Measure(path)[0];

    /// <summary>L'image puis le son, s'il y en a et qu'il n'est pas vide : nombre d'échantillons codés et fin du dernier.</summary>
    internal static (int Count, long End)[] Measure(string path)
    {
        var video = Times(path, "video_0");
        if (video.Count == 0) throw new InvalidDataException("Vidéo sans image.");
        return Times(path, "audio_0") is { Count: > 0 } sound ? [Of(video), Of(sound)] : [Of(video)];
        static (int, long) Of(List<(long At, long Long)> all) => (all.Count, all.Max(t => t.At + t.Long) / 100);
    }

    /// <summary>Heure et durée de chaque échantillon d'une piste ; vide si elle manque.</summary>
    internal static List<(long At, long Long)> Times(string path, string track)
    {
        // Une chaîne par piste : reliées à la même, celle qui manquerait ferait attendre l'autre sans fin.
        using var chain = new Chain($"filesrc name=file ! qtdemux name=d d.{track} ! appsink name=out sync=false max-buffers=64").Set("file", "location", path).Play();
        List<(long, long)> all = [];
        try { foreach (var sample in chain.All("out")) using (sample) all.Add((Math.Max(0, sample.Time), Math.Max(0, sample.Duration))); }
        catch (InvalidDataException) when (track != "video_0" || all.Count > 0) { } // pas de son, ou une fin coupée
        return all;
    }
}
