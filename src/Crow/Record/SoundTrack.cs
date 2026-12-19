namespace Crow.Record;

/// <summary>
/// Un son ramené sur l'horloge de la vidéo, en 48 kHz stéréo (P-06). Chaque bloc est placé d'après l'heure où il a été capté, jamais
/// d'après le nombre d'échantillons reçus : un micro de webcam dérive de 120 ms par heure, et un son arrêté ne livre aucun bloc.
/// </summary>
sealed class SoundTrack
{
    public const int Rate = 48000;
    const int Ring = Rate * 4;
    readonly float[] ring = new float[Ring * 2];
    readonly Lock gate = new(); // entre le son qui arrive et le mixage
    double next = double.NaN, gap;
    float left, right; // dernier échantillon reçu
    long mixed;

    /// <summary>Échantillons arrivés trop tard pour être mixés.</summary>
    public long Late { get; private set; }

    /// <param name="block">Gauche et droite alternées.</param>
    /// <param name="at">Rang du premier échantillon dans la vidéo, d'après son heure ; négatif avant le départ.</param>
    /// <param name="silent">Le contenu du bloc est à ignorer.</param>
    public void Place(ReadOnlySpan<float> block, double at, bool silent = false)
    {
        int count = block.Length / 2;
        if (double.IsNaN(next) || Math.Abs(at - next) > Rate / 20) (next, gap, left, right) = (at, 0, 0, 0); // plus de 50 ms : un trou, laissé en silence
        else gap += (at - next - gap) * 0.05; // les heures fournies tremblent
        double step = 1 / (1 + Math.Clamp(gap / Rate, -0.002, 0.002)); // rattrapage inaudible
        double length = count / step;
        lock (gate)
        {
            for (long k = (long)Math.Ceiling(next); k < next + length; k++)
            {
                if (k < mixed) { if (k >= 0) Late++; continue; }
                double x = (k - next) * step;
                int i = (int)x;
                if (silent || i >= count || k >= mixed + Ring) continue;
                float a = (float)(x - i), l = i == 0 ? left : block[i * 2 - 2], r = i == 0 ? right : block[i * 2 - 1];
                int q = (int)(k % Ring) * 2;
                (ring[q], ring[q + 1]) = (l + (block[i * 2] - l) * a, r + (block[i * 2 + 1] - r) * a);
            }
        }
        (left, right) = silent || count == 0 ? (0, 0) : (block[^2], block[^1]);
        next += length;
    }

    /// <summary>Pause : le prochain bloc sera placé exactement à son heure, sans rattrapage.</summary>
    public void Break() => next = double.NaN;

    /// <summary>Ajoute au mélange ce qui a été entendu à partir du rang donné. Les rangs se suivent d'un appel à l'autre.</summary>
    public void MixInto(Span<float> mix, long from)
    {
        lock (gate)
        {
            for (int i = 0; i < mix.Length; i += 2)
            {
                int q = (int)((from + i / 2) % Ring) * 2;
                mix[i] += ring[q];
                mix[i + 1] += ring[q + 1];
                ring[q] = ring[q + 1] = 0;
            }
            mixed = from + mix.Length / 2;
        }
    }
}
