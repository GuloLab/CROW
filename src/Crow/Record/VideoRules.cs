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
