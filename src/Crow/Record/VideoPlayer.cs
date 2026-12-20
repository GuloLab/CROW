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
    readonly MediaPlayer player = new() { IsVideoFrameServerEnabled = true, AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Movie };
    readonly MediaPlaybackSession session;
    readonly VideoInfo video;
    readonly ID3D11Device device;
    readonly IDirect3DDevice winrt;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly Lock gate = new();
    ID3D11Texture2D? texture, staging;
    IDirect3DSurface? surface;
    uint[] pixels = [];
    int width, height;
    bool queued, closed, seeking, played, detour;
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
        Resize(video.Width, video.Height);
    }

    void OnFrame(MediaPlayer _, object __) => Take();
    void OnEnded(MediaPlayer _, object __) => dispatcher.BeginInvoke(() => { if (!closed) Ended?.Invoke(); });
    void OnFailed(MediaPlayer _, MediaPlayerFailedEventArgs __) => dispatcher.BeginInvoke(() => { if (!closed) Failed?.Invoke(); });

    void OnSought(MediaPlaybackSession _, object __) => dispatcher.BeginInvoke(() =>
    {
        seeking = detour = false;
        if (!closed && wanted is { } next) Seek(next);
    });

    public async Task Open() => player.Source = source = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(System.IO.Path.GetFullPath(video.Path)));

    public void Play() => player.Play();

    public void Pause() { player.Pause(); played = true; }

    public bool IsSeeking => seeking;

    public bool IsMuted { set => player.IsMuted = value; }

    /// <summary>Va à une image. Pendant un déplacement, seul le dernier demandé est retenu : la souris en demande bien plus que Windows n'en fait.</summary>
    public void Seek(int frame)
    {
        if (seeking) { wanted = frame; return; }
        (seeking, wanted) = (true, null);
        if (played && frame > 0)
        {
            // Windows garde en réserve les images qui suivent la pause et n'envoie pas celle qu'on y demande : reculer, sans le montrer, vide la réserve.
            (played, detour, wanted) = (false, true, frame);
            frame = Math.Max(0, Math.Min(frame, Frame) - 10);
        }
        session.Position = video.TimeOf(frame) + video.TimeOf(1) / 2; // au milieu de l'image : son début, arrondi, montrerait parfois la précédente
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
        Take();
    }

    unsafe void Take()
    {
        lock (gate)
        {
            if (closed) return;
            try { player.CopyFrameToVideoSurface(surface); } catch (COMException) { return; } // pas encore d'image
            device.ImmediateContext.CopyResource(staging!, texture!);
            var map = device.ImmediateContext.Map(staging!, 0, MapMode.Read);
            if (pixels.Length != width * height) pixels = new uint[width * height];
            for (int y = 0; y < height; y++) new Span<uint>((byte*)map.DataPointer + y * (nint)map.RowPitch, width).CopyTo(pixels.AsSpan(y * width));
            device.ImmediateContext.Unmap(staging!, 0);
            if (queued) return;
            queued = true;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            lock (gate) { queued = false; if (!closed && !detour) Drawn?.Invoke(pixels, width, height); }
        });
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
        player.VideoFrameAvailable -= OnFrame; // sans quoi Windows garderait en vie le lecteur et ses images, environ 30 Mo
        player.MediaEnded -= OnEnded;
        player.MediaFailed -= OnFailed;
        session.SeekCompleted -= OnSought;
        player.Source = null;
        source?.Dispose();
        player.Dispose();
        surface?.Dispose(); texture?.Dispose(); staging?.Dispose();
        winrt.Dispose();
        device.Dispose();
    }
}
