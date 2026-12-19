using System.Collections.Immutable;

namespace Crow.Record;

/// <summary>Suite d'images, la dernière exclue.</summary>
public readonly record struct FrameRange(int From, int To)
{
    public int Count => To - From;
    public bool Contains(int frame) => frame >= From && frame < To;
}

/// <summary>Ce qui est retiré d'une vidéo (REC-08). Le début et la fin sont des passages comme les autres.</summary>
/// <param name="Frames">Nombre d'images de l'original.</param>
/// <param name="Removed">Dans l'ordre, sans se toucher.</param>
public sealed record VideoCut(int Frames, ImmutableArray<FrameRange> Removed)
{
    public VideoCut(int frames) : this(frames, []) { }

    public IEnumerable<FrameRange> Kept
    {
        get
        {
            int from = 0;
            foreach (var r in Removed)
            {
                if (r.From > from) yield return new(from, r.From);
                from = r.To;
            }
            if (from < Frames) yield return new(from, Frames);
        }
    }

    public int KeptFrames => Frames - Removed.Sum(r => r.Count);

    /// <summary>Première et dernière image gardées ; le début et la fin de l'original si tout est retiré.</summary>
    public FrameRange Span => Kept.Any() ? new(Kept.First().From, Kept.Last().To) : new(0, Frames);

    /// <summary>Retire un passage. Inchangé s'il ne resterait plus rien.</summary>
    public VideoCut Remove(FrameRange range)
    {
        range = new(Math.Max(0, range.From), Math.Min(Frames, range.To));
        if (range.Count <= 0) return this;
        var touching = Removed.Where(r => r.From <= range.To && r.To >= range.From).Append(range).ToList();
        var whole = new FrameRange(touching.Min(r => r.From), touching.Max(r => r.To));
        var cut = this with { Removed = [.. Removed.Where(r => r.From > range.To || r.To < range.From).Append(whole).OrderBy(r => r.From)] };
        return cut.KeptFrames > 0 ? cut : this;
    }

    /// <summary>Remet un passage, ou la partie d'un passage, qui avait été retiré.</summary>
    public VideoCut Restore(FrameRange range) => this with
    {
        Removed = [.. Removed.SelectMany(r => new[] { new FrameRange(r.From, Math.Min(r.To, range.From)), new FrameRange(Math.Max(r.From, range.To), r.To) }).Where(r => r.Count > 0).Distinct()],
    };

    /// <summary>Déplace le début ou la fin de la vidéo, les passages retirés au milieu restant en place.</summary>
    public VideoCut MoveStart(int frame) { int to = Math.Clamp(frame, 0, Span.To - 1); return Restore(new(0, Span.From)).Remove(new(0, to)); }

    public VideoCut MoveEnd(int frame) { int from = Math.Clamp(frame, Span.From + 1, Frames); return Restore(new(Span.To, Frames)).Remove(new(from, Frames)); }

    /// <summary>Première image gardée à partir de celle-ci ; null s'il n'y en a plus.</summary>
    public int? NextKept(int frame) => Kept.FirstOrDefault(r => r.To > frame) is { Count: > 0 } r ? Math.Max(frame, r.From) : null;

    /// <summary>Rang d'une image dans la vidéo découpée.</summary>
    public int RankOf(int frame) => Kept.Sum(r => Math.Clamp(frame - r.From, 0, r.Count));
}
