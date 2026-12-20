using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Crow.Shell;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Crow.Record;

/// <summary>Dernière image de la webcam. Perdue ou prise par un autre programme, elle est redemandée sans arrêt. La lumière de l'appareil s'éteint à la fermeture.</summary>
sealed class Webcam : IDisposable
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

    /// <summary>Les vraies d'abord : la première sert de choix par défaut, et Windows ajoute parfois une caméra virtuelle. N'en allume aucune.</summary>
    public static async Task<IReadOnlyList<(string Id, string Name)>> All() => [.. (await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)).OrderBy(d => d.Id.Contains("#SWD#", StringComparison.OrdinalIgnoreCase)).Select(d => (d.Id, d.Name))];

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

    /// <summary>Jusqu'à la fermeture. Lève si l'appareil manque ou ne répond plus.</summary>
    async Task Film(string? id)
    {
        var all = await All();
        if (all.Count == 0) throw new IOException("Aucune webcam.");
        string device = all.FirstOrDefault(d => d.Id == id, all[0]).Id;
        var mine = await Open(device, MediaCaptureSharingMode.ExclusiveControl);
        using var capture = mine ?? await Open(device, MediaCaptureSharingMode.SharedReadOnly) ?? throw new IOException("Webcam occupée.");
        var source = capture.FrameSources.Values.First(s => s.Info.SourceKind == MediaFrameSourceKind.Color); // une webcam de reconnaissance faciale a aussi un capteur infrarouge
        if (mine is not null && Best(source.SupportedFormats) is { } format) await source.SetFormatAsync(format);
        Exception? failure = null;
        capture.Failed += (_, e) => failure = new IOException($"Webcam arrêtée, 0x{e.Code:X8}.");
        using var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime; // la plus récente, quitte à en perdre
        reader.FrameArrived += (r, _) =>
        {
            using var frame = r.TryAcquireLatestFrame();
            using var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is not { BitmapPixelFormat: BitmapPixelFormat.Bgra8 }) return;
            Put(bitmap.PixelWidth, bitmap.PixelHeight, to => bitmap.CopyToBuffer(to.AsBuffer()));
            missing = false;
        };
        last = Environment.TickCount64;
        if (await reader.StartAsync() is not MediaFrameReaderStartStatus.Success and var status) throw new IOException($"Webcam refusée, {status}.");
        try
        {
            while (true)
            {
                await Task.Delay(200, stop.Token);
                if (failure is not null) throw failure;
                if (Environment.TickCount64 - last > Frozen) throw new TimeoutException("Webcam sans image.");
            }
        }
        finally { await reader.StopAsync(); }
    }

    static async Task<MediaCapture?> Open(string device, MediaCaptureSharingMode sharing)
    {
        var capture = new MediaCapture();
        try
        {
            await capture.InitializeAsync(new() { VideoDeviceId = device, StreamingCaptureMode = StreamingCaptureMode.Video, SharingMode = sharing, MemoryPreference = MediaCaptureMemoryPreference.Cpu });
            return capture;
        }
        catch (Exception e) when (e is not UnauthorizedAccessException && sharing == MediaCaptureSharingMode.ExclusiveControl) { capture.Dispose(); return null; } // un autre programme la règle : elle est seulement regardée
        catch { capture.Dispose(); throw; }
    }

    /// <summary>Environ 720 lignes à 30 images par seconde : au-delà, l'incrustation n'y gagne rien.</summary>
    static MediaFrameFormat? Best(IEnumerable<MediaFrameFormat> formats) => formats
        .Where(f => f.VideoFormat is { Width: > 0, Height: > 0 } && f.FrameRate.Denominator > 0)
        .OrderBy(f => Penalty((int)f.VideoFormat.Width, (int)f.VideoFormat.Height, (double)f.FrameRate.Numerator / f.FrameRate.Denominator)).FirstOrDefault();

    internal static double Penalty(int width, int height, double fps) => Math.Abs(height - 720) / 72.0 + (fps < 24 ? 10 + 24 - fps : fps > 31 ? (fps - 30) / 30 : 0) + Math.Abs((double)width / height - 16 / 9.0);

    public void Dispose() => stop.Cancel();
}
