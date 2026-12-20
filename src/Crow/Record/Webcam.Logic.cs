using Crow.Shell;

namespace Crow.Record;

/// <summary>Dernière image de la webcam. Perdue ou prise par un autre programme, elle est redemandée sans arrêt. La lumière de l'appareil s'éteint à la fermeture.</summary>
sealed partial class Webcam : IDisposable
{
    const int Retry = 1500, Frozen = 5000; // ms
    readonly Lock gate = new();
    readonly CancellationTokenSource stop = new();
    byte[] pixels = [];
    int width, height, version;
    long last;
    volatile bool missing;

    /// <param name="id">Appareil choisi ; absent, le premier trouvé.</param>
    public Webcam(string? id) => Task.Run(() => Listen(id));

    /// <summary>Sans appareil, pour les tests.</summary>
    internal Webcam() { }

    public bool IsClosed => stop.IsCancellationRequested;

    /// <summary>Introuvable, occupée, ou refusée par les réglages de confidentialité de Windows.</summary>
    public bool Missing => missing;

    /// <summary>Donne l'image si elle a changé depuis la version <paramref name="seen"/> : pixels BGRA, largeur et hauteur, nulles s'il n'y en a plus.</summary>
    public bool Read(ref int seen, Action<byte[], int, int> use)
    {
        lock (gate)
        {
            if (seen == version) return false;
            seen = version;
            use(pixels, width, height);
            return true;
        }
    }

    internal void Put(int w, int h, Action<byte[]> fill)
    {
        lock (gate)
        {
            if (stop.IsCancellationRequested) return;
            if (pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
            fill(pixels);
            (width, height, last) = (w, h, Environment.TickCount64);
            version++;
        }
    }

    internal void Clear() => Put(0, 0, _ => { });

    async Task Listen(string? id)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Film(id); }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                if (!missing) Log.Error("Webcam", e);
                missing = true;
                Clear();
            }
            try { await Task.Delay(Retry, stop.Token); } catch (OperationCanceledException) { }
        }
    }

    public void Dispose() => stop.Cancel();
}
