using System.Runtime.InteropServices;
using System.Windows.Threading;
using Crow.Capture;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Crow.Record;

/// <summary>Lecture d'une vidéo avec son, dessinée dans une image WPF de la taille voulue.</summary>
sealed class VideoPlayer : IDisposable
{
    const int Most = 3; // reprises par demande
    static readonly TimeSpan Late = TimeSpan.FromMilliseconds(50), GiveUp = TimeSpan.FromSeconds(1);
    /// <summary>Attente d'une image avant d'avancer pour l'obtenir. Les essais l'abrègent : l'image et l'avance se croisent alors souvent.</summary>
    internal TimeSpan Patience { get; init; } = Late;
    readonly MediaPlayer player = new() { IsVideoFrameServerEnabled = true, AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Movie };
    readonly MediaPlaybackSession session;
    readonly VideoInfo video;
    readonly ID3D11Device device;
    readonly IDirect3DDevice winrt;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer timer = new(DispatcherPriority.Normal);
    readonly Lock gate = new();
    ID3D11Texture2D? texture, staging;
    IDirect3DSurface? surface;
    uint[] pixels = [];
    int width, height;
    bool queued, closed, playing, played, draining, resting, detour, again, copied;
    bool odd; // image en trop, ou vide
    bool seeking = true, sought = true, stepped = true; // l'ouverture est un déplacement vers la première image
    volatile int turn, came = -1; // rang du déplacement en cours ; celui dont une image est venue
    int pictured; // rang de l'image copiée
    int target, shown = -1; // image demandée ; image affichée, -1 si on l'ignore
    int retries; // reprises encore permises pour cette demande
    TimeSpan asked; // position demandée à Windows
    int? wanted;
    MediaSource? source;

    /// <summary>Nouvelle image, sur le fil d'interface : pixels BGRA, largeur, hauteur.</summary>
    public event Action<uint[], int, int>? Drawn;
    public event Action? Failed, Ended;

    public VideoPlayer(VideoInfo video)
    {
        this.video = video;
        (device, winrt) = ScreenCapturer.NewDevice(DeviceCreationFlags.VideoSupport);
        player.CommandManager.IsEnabled = false; // absent des commandes multimédias de Windows
        session = player.PlaybackSession;
        player.VideoFrameAvailable += OnFrame;
        player.MediaEnded += OnEnded;
        player.MediaFailed += OnFailed;
        session.SeekCompleted += OnSought;
        session.PositionChanged += OnMoved;
        timer.Tick += OnLate;
        Resize(video.Width, video.Height);
    }

    void OnFrame(MediaPlayer _, object __)
    {
        int mine = came = turn;
        bool empty = !Take(mine);
        dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (mine != turn) return; // en retard, elle passerait pour celle du déplacement suivant
            (copied, odd) = (true, empty || !seeking);
            Settle();
            Check();
        });
    }

    void OnMoved(MediaPlaybackSession _, object __) => dispatcher.BeginInvoke(Check);
    void Check() { if (closed || seeking || shown != target || !Missed) return; seeking = true; Finish(); }
    void OnEnded(MediaPlayer _, object __) => dispatcher.BeginInvoke(() => { if (closed || !playing) return; playing = false; Ended?.Invoke(); });
    void OnFailed(MediaPlayer _, MediaPlayerFailedEventArgs __) => dispatcher.BeginInvoke(() => { if (!closed) Failed?.Invoke(); });

    void OnSought(MediaPlaybackSession _, object __) => dispatcher.BeginInvoke(() =>
    {
        if (closed || !seeking || sought) return;
        sought = true;
        Wait(retries < Most ? 4 * Late : Patience); // une reprise patiente : avancer trop tôt la gâcherait aussi
        Settle();
    });

    void Wait(TimeSpan time) { timer.Stop(); timer.Interval = time; timer.Start(); }

    void Settle()
    {
        if (closed || !seeking || !sought) return;
        if ((draining || resting) && !playing) Wait(Late); // la lecture ou l'avance envoie encore des images
        else if (playing || copied) Finish();
    }

    /// <summary>
    /// À l'arrêt, Windows annonce parfois la fin du déplacement avant d'avoir décodé l'image, puis ne l'envoie jamais. Redemander la même
    /// position n'y change rien ; avancer d'une image donne celle qui manque. Si elle est déjà affichée, Windows n'envoie rien non plus, et avancer montrerait la suivante.
    /// </summary>
    void OnLate(object? _, EventArgs __)
    {
        timer.Stop();
        if (resting) { Next(); return; }
        if (Arrived && !draining) return; // bientôt copiée : Settle suit
        if (playing || stepped || shown == target || wanted is not null && !detour) { Finish(); return; }
        stepped = true;
        Wait(GiveUp);
        player.StepForwardOneFrame();
    }

    bool Arrived => came == turn;

    /// <summary>
    /// Windows a montré l'image suivante, surtout quand celle demandée arrive en même temps que l'avance : il quitte alors la position demandée,
    /// parfois un peu après avoir envoyé l'image, ou en envoie une de plus. Au bout de la vidéo, il en donne une vide. Ou bien rien n'est venu, même en avançant.
    /// </summary>
    bool Missed => !playing && !played && retries > 0 && (Arrived ? odd || session.Position > asked + video.TimeOf(1) / 10 : stepped);

    void Finish()
    {
        timer.Stop();
        bool missed = Missed;
        if (Arrived) shown = played || missed ? -1 : target;
        if (missed && wanted is null) (wanted, again, retries) = (target, true, retries - 1);
        if (stepped && !draining && !playing && wanted is not null) { resting = true; Wait(Late); } // l'avance envoie parfois une image de plus, que le déplacement suivant prendrait pour la sienne
        else Next();
    }

    void Next()
    {
        timer.Stop();
        var (drained, around, retry) = (draining && !playing, detour && (playing || !played), again && !playing);
        seeking = draining = resting = detour = again = false;
        if (wanted is not { } next) return;
        wanted = null;
        if (drained) { played = false; Go(next, true); }
        else if (retry) Go(next, true);
        else if (!around) Seek(next);
        else if (Arrived && next == shown) Take(turn); // l'image du détour, pas encore montrée
        else Go(next, false);
    }

    public async Task Open()
    {
        player.Source = source = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(System.IO.Path.GetFullPath(video.Path)));
        Wait(GiveUp);
    }

    public void Play() { player.Play(); (playing, played, shown) = (true, true, -1); Settle(); }

    public void Pause() { player.Pause(); playing = false; }

    public bool IsSeeking => seeking;

    public bool IsMuted { set => player.IsMuted = value; }

    /// <summary>Va à une image. Pendant un déplacement, seul le dernier demandé est retenu : la souris en demande bien plus que Windows n'en fait.</summary>
    public void Seek(int frame)
    {
        retries = Most;
        if (seeking) { wanted = frame; return; }
        if (frame == shown && frame == Frame) return;
        if (played && !playing) (seeking, sought, stepped, draining, wanted) = (true, true, true, true, frame);
        if (draining) Wait(Late); else Go(frame, !playing && (Frame == video.Frames - 1 || frame == shown));
    }

    /// <param name="around">
    /// Aller d'abord ailleurs, sans le montrer. Windows garde en réserve les images qui suivent la pause et n'envoie pas celle qu'on y demande ;
    /// en quittant la dernière image, il envoie parfois celle d'après ; en revenant à l'image affichée, parfois rien. Le détour évite les trois.
    /// </param>
    void Go(int frame, bool around)
    {
        (seeking, sought, stepped, copied, odd) = (true, false, false, false, false);
        turn++;
        if (around)
        {
            (detour, wanted) = (true, frame);
            frame = frame > 0 ? Math.Max(0, Math.Min(frame, Frame) - 10) : Math.Min(10, video.Frames / 2);
        }
        (target, asked) = (frame, video.TimeOf(frame) + video.TimeOf(1) / 2); // au milieu de l'image : son début, arrondi, montrerait parfois la précédente
        session.Position = asked;
    }

    public int Frame => Math.Clamp((int)(session.Position.Ticks * video.Fps / TimeSpan.TicksPerSecond), 0, video.Frames - 1);

    /// <summary>Place offerte, en pixels de l'écran. Jamais plus grand que la vidéo.</summary>
    public void Resize(double w, double h)
    {
        double scale = Math.Min(1, Math.Min(w / video.Width, h / video.Height));
        var (newWidth, newHeight) = (Math.Max(1, (int)(video.Width * scale)), Math.Max(1, (int)(video.Height * scale)));
        lock (gate)
        {
            if (closed || (newWidth, newHeight) == (width, height)) return;
            (width, height) = (newWidth, newHeight);
            surface?.Dispose(); texture?.Dispose(); staging?.Dispose();
            var d = new Texture2DDescription { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource };
            texture = device.CreateTexture2D(d);
            (d.Usage, d.BindFlags, d.CPUAccessFlags) = (ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read);
            staging = device.CreateTexture2D(d);
            surface = SurfaceOf(texture);
        }
        Take(turn);
    }

    /// <param name="mine">Déplacement auquel cette image répond.</param>
    /// <returns>Faux si Windows n'a rien donné, ou une image vide, transparente.</returns>
    unsafe bool Take(int mine)
    {
        lock (gate)
        {
            if (closed) return false;
            try { player.CopyFrameToVideoSurface(surface); } catch (COMException) { return false; } // pas encore d'image
            device.ImmediateContext.CopyResource(staging!, texture!);
            var map = device.ImmediateContext.Map(staging!, 0, MapMode.Read);
            if (*(uint*)map.DataPointer >> 24 == 0) { device.ImmediateContext.Unmap(staging!, 0); return false; }
            if (pixels.Length != width * height) pixels = new uint[width * height];
            for (int y = 0; y < height; y++) new Span<uint>((byte*)map.DataPointer + y * (nint)map.RowPitch, width).CopyTo(pixels.AsSpan(y * width));
            device.ImmediateContext.Unmap(staging!, 0);
            pictured = mine;
            if (queued) return true;
            queued = true;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            lock (gate) { queued = false; if (!closed && !detour && pictured == turn && !Missed) Drawn?.Invoke(pixels, width, height); }
        });
        return true;
    }

    static IDirect3DSurface SurfaceOf(ID3D11Texture2D texture)
    {
        using var dxgi = texture.QueryInterface<IDXGISurface>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi.NativePointer, out nint abi));
        try { return WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(abi); } finally { Marshal.Release(abi); }
    }

    [DllImport("d3d11")] static extern int CreateDirect3D11SurfaceFromDXGISurface(nint surface, out nint abi);

    public void Dispose()
    {
        lock (gate) closed = true; // plus aucune image ne sera prise
        timer.Stop();
        player.VideoFrameAvailable -= OnFrame; // sans quoi Windows garderait en vie le lecteur et ses images, environ 30 Mo
        player.MediaEnded -= OnEnded;
        player.MediaFailed -= OnFailed;
        session.SeekCompleted -= OnSought;
        session.PositionChanged -= OnMoved;
        player.Source = null;
        source?.Dispose();
        player.Dispose();
        surface?.Dispose(); texture?.Dispose(); staging?.Dispose();
        winrt.Dispose();
        device.Dispose();
    }
}
