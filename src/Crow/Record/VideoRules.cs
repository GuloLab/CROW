using System.IO;

namespace Crow.Record;

/// <summary>Léger, normal ou grand : largeur et images par seconde.</summary>
public enum GifSize { Small, Normal, Large }

/// <param name="Frames">À cadence constante ; une image perdue à l'enregistrement compte, la précédente étant prolongée.</param>
public sealed partial record VideoInfo(string Path, int Width, int Height, int Fps, int Frames, bool HasSound)
{
    public TimeSpan TimeOf(int frame) => TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / Fps);
}

// Ce que l'export décide, sans lire ni écrire de vidéo lui-même.
partial class VideoExport
{
    const int Fade = SoundTrack.Rate / 200; // 5 ms : un son coupé net claque

    /// <summary>Écrit la vidéo découpée selon ces réglages. L'original n'est que lu.</summary>
    /// <param name="progress">De 0 à 1.</param>
    /// <exception cref="ArgumentException">Taille de fichier trop petite pour cette durée ou pour cette image.</exception>
    public static void To(VideoInfo video, VideoCut cut, string path, VideoExportOptions options, Action<double> progress, CancellationToken stop) => Write(path, temporary =>
    {
        long size = Fitting(video, cut, options, bits =>
        {
            File.Delete(temporary);
            Make(video, cut, temporary, options, bits, progress, stop);
            return new FileInfo(temporary).Length;
        });
        if (options.HasLimit && size > options.Megabytes * 1e6) throw new ArgumentException("L'encodeur ne descend pas si bas.");
    });

    /// <summary>Écrit au débit prévu, puis plus bas, trois fois au plus, tant que le fichier dépasse la taille voulue : elle passe avant le temps.</summary>
    static long Fitting(VideoInfo video, VideoCut cut, VideoExportOptions options, Func<uint, long> write)
    {
        uint bits = BitsFor(video, cut, options);
        long size = write(bits);
        double sound = options.HasSound(video) ? video.TimeOf(cut.KeptFrames).TotalSeconds * options.SoundRate * 125 : 0, most = options.Megabytes * 1e6;
        for (int tries = 0; options.HasLimit && size > most && tries < 3 && bits > VideoExportOptions.LeastBits; tries++)
        {
            bits = (uint)Math.Clamp(bits * (0.95 * most - sound) / Math.Max(1, size - sound), VideoExportOptions.LeastBits, bits); // le son, lui, ne baisse pas
            size = write(bits);
        }
        return size;
    }

    static uint BitsFor(VideoInfo video, VideoCut cut, VideoExportOptions options) => !options.IsFilm ? 0 : options.Bits(video, cut.KeptFrames) ?? throw new ArgumentException("Taille trop petite pour cette durée.");

    static void Make(VideoInfo video, VideoCut cut, string path, VideoExportOptions options, uint bits, Action<double> progress, CancellationToken stop)
    {
        var coding = new VideoCoding(options.Format, bits, options.Mode == RateMode.Quality ? options.Quality : null, Math.Min(options.SoundRate, MostSound));
        if (options.Format == VideoFormat.Gif) Gif(video, cut, path, options, progress, stop);
        else if (options.Format == VideoFormat.Sound) Listen(video, cut, path, coding, progress, stop);
        else Film(video, cut, path, options, coding, progress, stop);
    }

    /// <summary>Taille probable du fichier, d'après de vrais extraits : aucun calcul ne dit ce que pèse une image avant de l'avoir encodée.</summary>
    /// <exception cref="Exception">Cet ordinateur ne sait pas écrire ce fichier.</exception>
    public static long Estimate(VideoInfo video, VideoCut cut, VideoExportOptions options, CancellationToken stop)
    {
        if (options.Format == VideoFormat.Sound) return (long)(video.TimeOf(cut.KeptFrames).TotalSeconds * Math.Min(options.SoundRate, MostSound) * 125);
        return Fitting(video, cut, options, bits => Estimate(video, cut, options, bits, stop));
    }

    static long Estimate(VideoInfo video, VideoCut cut, VideoExportOptions options, uint bits, CancellationToken stop)
    {
        long Size(VideoCut part)
        {
            string path = Path.Combine(Path.GetTempPath(), $"crow-{Guid.NewGuid():N}{options.Extension}");
            try { Make(video, part, path, options, bits, _ => { }, stop); return new FileInfo(path).Length; }
            finally { File.Delete(path); }
        }
        var extracts = Extracts(cut, video.Fps);
        if (extracts.Count == 1) return Size(cut);
        int frames = extracts.Sum(e => e.KeptFrames);
        if (options.IsFilm) return Size(cut with { Removed = [.. Gaps(extracts)] }) * cut.KeptFrames / frames;
        // Un GIF n'écrit que sa première image en entier : elle ne compte qu'une fois.
        long[] first = [.. extracts.Select(e => Size(e.MoveEnd(e.Span.From + 1)))];
        return first[0] + extracts.Zip(first, (e, f) => Math.Max(0, Size(e) - f)).Sum() * cut.KeptFrames / frames;
    }

    /// <summary>Le début, le milieu et la fin, deux secondes chacun : une image complète toutes les deux secondes, comme dans le fichier entier. Une vidéo courte est prise en entier.</summary>
    internal static List<VideoCut> Extracts(VideoCut cut, int fps)
    {
        int part = 2 * fps, kept = cut.KeptFrames;
        if (kept <= 4 * part) return [cut];
        int At(int rank) { foreach (var r in cut.Kept) { if (rank < r.Count) return r.From + rank; rank -= r.Count; } return cut.Span.To; }
        return [.. new[] { 0, (kept - part) / 2, kept - part }.Select(from => cut.Remove(new(0, At(from))).Remove(new(At(from + part - 1) + 1, cut.Frames)))];
    }

    /// <summary>Ce qu'aucun extrait ne garde.</summary>
    static IEnumerable<FrameRange> Gaps(List<VideoCut> extracts)
    {
        int from = 0;
        foreach (var r in extracts.SelectMany(e => e.Kept)) { if (r.From > from) yield return new(from, r.From); from = r.To; }
        if (from < extracts[0].Frames) yield return new(from, extracts[0].Frames);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(VideoFormat, bool), Lazy<bool>> tried = [];
    /// <summary>Vrai si cet encodeur a su écrire quelques images : un encodeur annoncé n'a pas toujours sa carte. Prend un instant la première fois.</summary>
    public static bool Works(VideoFormat format, bool hardware) => tried.GetOrAdd((format, hardware), k => new(() =>
    {
        try { return Try(k.Item1, k.Item2); }
        catch (Exception e) { Shell.Log.Info($"Encodeur {k.Item1} écarté ({(k.Item2 ? "carte graphique" : "logiciel")}) : {e.GetType().Name}"); return false; }
    })).Value;

    public static (int Width, int Fps) Of(GifSize size) => size switch { GifSize.Small => (480, 10), GifSize.Normal => (800, 10), _ => (1200, 15) };

    /// <summary>Le nom final n'apparaît qu'une fois le fichier complet.</summary>
    static void Write(string path, Action<string> write)
    {
        string temporary = path + ".tmp" + Path.GetExtension(path);
        try
        {
            write(temporary);
            File.Move(temporary, path);
        }
        catch { try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
    }

    /// <summary>Son gardé, bout à bout, en morceaux de gauche et droite alternées. Ce qui manque est en silence : il finit avec l'image.</summary>
    /// <param name="read">Blocs de l'original depuis cet échantillon, ou un peu avant, chacun avec le rang de son premier.</param>
    static IEnumerable<float[]> Sound(VideoInfo video, VideoCut cut, Func<long, IEnumerable<(long Start, float[] Data)>> read)
    {
        foreach (var range in cut.Kept)
        {
            long from = (long)range.From * SoundTrack.Rate / video.Fps, to = (long)range.To * SoundTrack.Rate / video.Fps, at = from;
            float Level(long p) => Math.Min(range.From == 0 ? 1 : Math.Min(1, (p - from + 1f) / Fade), range.To == video.Frames ? 1 : Math.Min(1, (float)(to - p) / Fade));
            foreach (var (start, data) in read(Math.Max(0, from - SoundTrack.Rate / 10))) // un bloc d'AAC s'appuie sur le précédent
            {
                if (start > at) { long gap = Math.Min(start, to) - at; foreach (var s in Silence(gap)) yield return s; at += gap; }
                int skip = (int)Math.Min(at - start, data.Length / 2), take = (int)Math.Min(data.Length / 2 - skip, to - at);
                if (take > 0)
                {
                    var piece = data[(skip * 2)..((skip + take) * 2)];
                    for (int i = 0; i < take; i++) { float level = Level(at + i); piece[i * 2] *= level; piece[i * 2 + 1] *= level; }
                    yield return piece;
                    at += take;
                }
                if (at >= to) break;
            }
            foreach (var s in Silence(to - at)) yield return s;
        }
    }

    static IEnumerable<float[]> Silence(long samples)
    {
        for (; samples > 0; samples -= SoundTrack.Rate) yield return new float[Math.Min(samples, SoundTrack.Rate) * 2];
    }
}
