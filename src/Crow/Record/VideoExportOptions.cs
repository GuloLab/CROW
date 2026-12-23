namespace Crow.Record;

public enum VideoFormat { H264, Hevc, Av1, Gif, Sound }

/// <summary>Ce que l'utilisateur fixe : la qualité, le débit ou la taille du fichier.</summary>
public enum RateMode { Quality, Bitrate, Size }

public enum EncoderChoice { Auto, Hardware, Software }

public enum ExportPreset { Light, Web, Archive, ShortGif }

/// <summary>Ce que l'encodeur doit savoir, en plus de la taille et de la cadence.</summary>
/// <param name="Bits">Par seconde, sans le son ; un simple repère quand la qualité est fixée.</param>
/// <param name="Quality">De 1 à 100 ; null : tenir le débit.</param>
/// <param name="SoundRate">En kbit/s.</param>
readonly record struct VideoCoding(VideoFormat Format, uint Bits, int? Quality = null, int SoundRate = 192)
{
    /// <summary>Même qualité, sur l'échelle de 0 à 51 de H.264 et de HEVC : plus c'est bas, plus c'est fin.</summary>
    public int Quantizer => (int)Math.Round(42 - 0.28 * (Quality ?? 75));
}

/// <summary>Réglages de l'export d'une vidéo (REC-12). Rien ici ne lit ni n'écrit de vidéo.</summary>
public sealed record VideoExportOptions
{
    public const int LeastWidth = 160, LeastHeight = 96, LeastBits = 100_000; // en dessous, les encodeurs refusent ou l'image n'est plus lisible
    const double Overhead = 0.97; // part de la taille voulue laissée à l'image et au son : le reste est la table du fichier

    public static readonly int[] Heights = [2160, 1440, 1080, 720, 480], Rates = [60, 30, 24, 15], GifRates = [30, 25, 20, 15, 10, 5], SoundRates = [96, 128, 192, 256];

    public VideoFormat Format { get; init; }
    public RateMode Mode { get; init; }

    /// <summary>De 1 à 100.</summary>
    public int Quality { get; init; } = 75;
    public double Megabits { get; init; } = 8;
    /// <summary>Taille du fichier, en millions d'octets.</summary>
    public double Megabytes { get; init; } = 10;
    public EncoderChoice Encoder { get; init; }

    /// <summary>Hauteur ou largeur voulue, la hauteur d'abord ; sans l'une ni l'autre, la taille d'origine.</summary>
    public int? Height { get; init; }
    public int? Width { get; init; }

    /// <summary>Null : la cadence d'origine.</summary>
    public int? Fps { get; init; }
    public bool Sound { get; init; } = true;
    public int SoundRate { get; init; } = 192;
    public int GifWidth { get; init; } = 800;
    public int GifFps { get; init; } = 10;
    public bool GifLoop { get; init; } = true;

    public bool IsFilm => Format <= VideoFormat.Av1;
    public bool HasLimit => IsFilm && Mode == RateMode.Size;
    public string Extension => Format switch { VideoFormat.Gif => ".gif", VideoFormat.Sound => ".m4a", _ => ".mp4" };

    /// <summary>Le fichier des réglages se modifie à la main : ce qui n'a pas de sens est ramené dans les limites.</summary>
    public VideoExportOptions Sane() => this with
    {
        Format = Enum.IsDefined(Format) ? Format : default, Mode = Enum.IsDefined(Mode) ? Mode : default, Encoder = Enum.IsDefined(Encoder) ? Encoder : default,
        Quality = Math.Clamp(Quality, 1, 100), Megabits = Math.Clamp(Megabits, 0.1, 500), Megabytes = Math.Clamp(Megabytes, 0.1, 100_000),
        Height = Height > 0 ? Height : null, Width = Width > 0 ? Width : null, Fps = Fps > 0 ? Fps : null,
        SoundRate = SoundRates.MinBy(r => Math.Abs((long)r - SoundRate)), GifWidth = Math.Clamp(GifWidth, LeastWidth, 4096), GifFps = Math.Clamp(GifFps, 1, 50),
    };

    /// <summary>Taille écrite : paire, aux proportions d'origine, jamais agrandie.</summary>
    public (int Width, int Height) SizeOf(VideoInfo video)
    {
        int w = video.Width & ~1, h = video.Height & ~1;
        if (Format == VideoFormat.Gif) return (Math.Min(GifWidth, w), Math.Max(1, (int)Math.Round((double)h * Math.Min(GifWidth, w) / w)));
        double scale = Height is { } high ? (double)high / h : Width is { } wide ? (double)wide / w : 1;
        scale = Math.Min(1, Math.Max(scale, Math.Max((double)LeastWidth / w, (double)LeastHeight / h)));
        int Even(double length) => Math.Max(2, (int)Math.Round(length * scale / 2) * 2);
        return (Even(w), Even(h));
    }

    /// <summary>Cadence écrite, jamais plus que l'original.</summary>
    public int FpsOf(VideoInfo video) => Math.Min(video.Fps, Format == VideoFormat.Gif ? GifFps : Fps ?? video.Fps);

    public bool HasSound(VideoInfo video) => video.HasSound && (Format == VideoFormat.Sound || IsFilm && Sound);

    /// <summary>Débit de l'image ; null si la taille voulue ne laisse presque rien pour cette durée.</summary>
    /// <param name="frames">Images gardées de l'original.</param>
    public uint? Bits(VideoInfo video, int frames)
    {
        var (width, height) = SizeOf(video);
        // La qualité 75 vaut la qualité normale de l'enregistrement, et 100 la plus haute.
        double bits = Mode switch
        {
            RateMode.Quality => (double)width * height * FpsOf(video) * 0.2 * Math.Pow(2, (Quality - 100) / 25.0) * (Format == VideoFormat.H264 ? 1 : 0.7),
            RateMode.Bitrate => Megabits * 1e6,
            _ => Megabytes * 8e6 * Overhead / Math.Max(video.TimeOf(frames).TotalSeconds, 0.001) - (HasSound(video) ? SoundRate * 1000 : 0),
        };
        return Mode == RateMode.Size && bits < LeastBits ? null : (uint)Math.Clamp(bits, LeastBits, 500_000_000);
    }

    /// <summary>Faux si ces réglages ne donneraient rien de cette vidéo.</summary>
    public bool Fits(VideoInfo video, int frames) => IsFilm ? Bits(video, frames) is not null : Format == VideoFormat.Gif || video.HasSound;

    /// <summary>L'image sera sans doute abîmée : bien moins que ce que demande un écran qui bouge peu.</summary>
    public bool IsPoor(VideoInfo video, int frames) => IsFilm && Mode != RateMode.Quality && Bits(video, frames) is { } bits && SizeOf(video) is var (width, height) && bits < width * (double)height * FpsOf(video) * 0.01;

    /// <summary>Un réglage tout prêt ; l'encodeur choisi reste celui de l'utilisateur.</summary>
    public static VideoExportOptions Of(ExportPreset preset) => preset switch
    {
        ExportPreset.Light => new() { Mode = RateMode.Size, Megabytes = 10, Height = 720, Fps = 30, SoundRate = 96 },
        ExportPreset.Web => new() { Quality = 65, Height = 1080, Fps = 30, SoundRate = 128 },
        ExportPreset.Archive => new() { Quality = 95 },
        _ => new() { Format = VideoFormat.Gif, GifWidth = 640, GifFps = 10 },
    };

    /// <summary>Le réglage tout prêt qui donnerait le même fichier ; null s'il n'y en a pas.</summary>
    public ExportPreset? Preset => Enum.GetValues<ExportPreset>().Cast<ExportPreset?>().FirstOrDefault(p => Of(p!.Value).What == What);

    /// <summary>Seulement ce qui sert à ce format : le reste garde le dernier choix, sans rien changer au fichier.</summary>
    VideoExportOptions What => Format switch
    {
        VideoFormat.Gif => new() { Format = Format, GifWidth = GifWidth, GifFps = GifFps, GifLoop = GifLoop },
        VideoFormat.Sound => new() { Format = Format, SoundRate = SoundRate },
        _ => new()
        {
            Format = Format, Mode = Mode, Height = Height, Width = Height is null ? Width : null, Fps = Fps, Sound = Sound, SoundRate = Sound ? SoundRate : 192,
            Quality = Mode == RateMode.Quality ? Quality : 75, Megabits = Mode == RateMode.Bitrate ? Megabits : 8, Megabytes = Mode == RateMode.Size ? Megabytes : 10,
        },
    };
}
