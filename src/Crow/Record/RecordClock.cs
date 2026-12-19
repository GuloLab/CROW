using System.Diagnostics;

namespace Crow.Record;

/// <summary>Heure de la vidéo, commune à l'image et au son : celle de l'ordinateur, pauses déduites. Tout est en unités de 100 ns.</summary>
sealed class RecordClock
{
    readonly Lock gate = new();
    readonly List<(long From, long To)> pauses = []; // la dernière, si elle dure encore, finit à long.MaxValue
    long start;

    /// <summary>QueryPerformanceCounter : l'horloge dont Windows date aussi le son.</summary>
    public static long Now => (long)(Stopwatch.GetTimestamp() * (1e7 / Stopwatch.Frequency));

    public void Start(long now) { lock (gate) start = now; }

    public bool IsPaused { get { lock (gate) return pauses is [.., (_, long.MaxValue)]; } }

    public void Pause(long now) { lock (gate) if (pauses is not [.., (_, long.MaxValue)]) pauses.Add((now, long.MaxValue)); }

    public void Resume(long now) { lock (gate) if (pauses is [.., (var from, long.MaxValue)]) pauses[^1] = (from, now); }

    /// <summary>Place de cet instant dans la vidéo, négative s'il précède la première image ; null pendant une pause, ou tant que la vidéo n'a pas commencé.</summary>
    public long? At(long time)
    {
        lock (gate) return start == 0 || pauses.Exists(p => time >= p.From && time < p.To) ? null : Filmed(time);
    }

    /// <summary>Durée filmée jusqu'à cet instant, figée pendant une pause.</summary>
    public TimeSpan Elapsed(long time) { lock (gate) return start == 0 ? default : TimeSpan.FromTicks(Filmed(time)); }

    long Filmed(long time)
    {
        long t = time - start;
        foreach (var (from, to) in pauses) t -= Math.Max(0, Math.Min(to, time) - Math.Max(from, start));
        return t;
    }
}
