using System.Diagnostics;
using System.IO;
using Crow.Capture;
using Crow.Overlay;
using Crow.Shell;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Record;

/// <param name="Zone">En pixels du bureau ; pour une fenêtre, sa place au départ.</param>
/// <param name="Window">Fenêtre à suivre, même déplacée ou recouverte ; 0 pour une zone.</param>
public readonly record struct RecordTarget(PixelRect Zone, nint Window = 0);

/// <summary>Ce qui a mis fin à la vidéo. Dans tous les cas, ce qui précède est gardé.</summary>
public enum RecordingEnd { Normal, DiskFull, Failed }

/// <param name="Path">Le fichier .part.mp4 si sa remise en état attend le prochain démarrage.</param>
/// <param name="Dropped">Images perdues, l'encodeur étant en retard ; la précédente est alors prolongée.</param>
/// <param name="Ordinary">Faux si la copie finale a échoué : la vidéo est lisible, mais sa durée est mal annoncée.</param>
/// <param name="SoundLost">Un son demandé manquait à la fin : jamais trouvé, ou débranché sans être remplacé.</param>
public sealed record Recording(string Path, TimeSpan Length, long Frames, long Dropped, bool Hardware, bool Ordinary, bool SoundLost, RecordingEnd End);

/// <summary>Filme une zone, un écran ou une fenêtre dans un MP4, à cadence constante (ARCH § 7).</summary>
sealed class Recorder
{
    const int MaxSide = 4096, MaxArea = 4096 * 2304, MinWidth = 160, MinHeight = 96; // limites des encodeurs H.264
    static readonly TimeSpan FirstImages = TimeSpan.FromSeconds(1), SoundDelay = TimeSpan.FromMilliseconds(200); // le son est mixé après coup, pour attendre les blocs en retard
    readonly Lock gate = new(); // entre l'arrivée des images et leur dessin
    readonly ManualResetEventSlim stop = new();
    readonly RecordClock clock = new();
    readonly TaskCompletionSource<Recording> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly RecordTarget target;
    readonly string path;
    readonly int fps;
    readonly VideoQuality quality;
    readonly bool pointer, hardware;
    readonly SoundInput[] inputs;
    readonly InputMarks? marks;
    readonly Webcam? camera;
    readonly WebcamLook look;
    readonly float[] mix = new float[SoundTrack.Rate / 10 * 2];
    SoundSource[] sounds = [];
    List<Display> displays = []; // ceux que touche la zone
    long heard; // échantillons de son écrits
    RecordingEnd end;

    /// <param name="path">Fichier .mp4 final. Pendant l'enregistrement, la vidéo est à côté, en .part.mp4.</param>
    /// <param name="hardware">Chercher d'abord l'encodeur de la carte graphique.</param>
    /// <param name="marks">Clics et raccourcis à dessiner dans la vidéo.</param>
    /// <param name="camera">Webcam à incruster. Fermée dès la dernière image : la copie finale peut être longue.</param>
    /// <param name="inputs">Sons à mélanger sur une seule piste ; vide pour une vidéo muette.</param>
    public Recorder(RecordTarget target, string path, int fps, VideoQuality quality, bool pointer, bool hardware = true, InputMarks? marks = null, Webcam? camera = null, WebcamLook? look = null, params SoundInput[] inputs)
    {
        (this.target, this.path, this.fps, this.quality, this.pointer, this.hardware, this.marks, this.inputs) = (target, path, fps, quality, pointer, hardware, marks, inputs);
        (this.camera, this.look) = (camera, look ?? new());
        new Thread(Run) { Name = "Vidéo", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>Durée filmée jusqu'ici, sans les pauses ; zéro tant que la première image n'est pas arrivée.</summary>
    public TimeSpan Elapsed => clock.Elapsed(RecordClock.Now);

    internal RecordClock Clock => clock;

    public bool IsPaused => clock.IsPaused;

    /// <summary>Ce qui se passe et s'entend pendant une pause n'est pas dans la vidéo (REC-03).</summary>
    public void Pause() => clock.Pause(RecordClock.Now);

    public void Resume() => clock.Resume(RecordClock.Now);

    /// <summary>Encodeur de la carte graphique ; null tant que le fichier n'est pas ouvert.</summary>
    public bool? Hardware { get; private set; }

    /// <summary>Le son de l'ordinateur, ou le micro, est demandé mais introuvable en ce moment.</summary>
    public bool IsMissing(bool microphone) => Volatile.Read(ref sounds).Any(s => s.Microphone == microphone && s.Missing);

    /// <summary>Le micro est ouvert mais n'entend rien. Le silence de l'ordinateur, lui, est normal.</summary>
    public bool IsMicrophoneMute => Volatile.Read(ref sounds).Any(s => s.Microphone && s.Mute);

    /// <summary>Vidéo finie : arrêt demandé, fenêtre fermée ou écran débranché. En échec si rien n'a pu être filmé.</summary>
    public Task<Recording> Done => done.Task;

    public void Stop() => stop.Set();

    public bool IsStopping => stop.IsSet;

    void Run()
    {
        string part = LostVideos.PartOf(path), folder = System.IO.Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(folder);
            if (LostVideos.Free(folder) < LostVideos.Reserve) throw LostVideos.Full();
            // À part : un disque lent à répondre ne doit pas faire perdre d'images.
            using var room = new Timer(_ => { if (!stop.IsSet && LostVideos.Free(folder) < LostVideos.Reserve) { end = RecordingEnd.DiskFull; stop.Set(); } }, null, 1000, 1000);
            var (frames, dropped, hard, finished) = Film(part);
            camera?.Dispose();
            var (kept, ordinary) = Settle(part, finished);
            var length = TimeSpan.FromSeconds((double)(frames + dropped) / fps);
            if (end == RecordingEnd.Failed && ordinary) length = TimeSpan.FromTicks(VideoFile.Length(kept).End); // les dernières images n'ont pas toutes été écrites
            done.SetResult(new(kept, length, frames, dropped, hard, ordinary, sounds.Any(s => s.Missing), end));
        }
        catch (Exception e)
        {
            Log.Error("Enregistrement", e);
            try { if (new FileInfo(part) is { Exists: true, Length: 0 } empty) empty.Delete(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            done.SetException(e);
        }
    }

    /// <summary>MP4 ordinaire à la place du fragmenté. Si la copie échoue, l'original prend son nom ; mal fermé, sa durée serait absurde, et il attend d'être repris au prochain démarrage.</summary>
    (string Path, bool Ordinary) Settle(string part, bool finished)
    {
        try { LostVideos.Settle(part, path); return (path, true); }
        catch (Exception e) { Log.Error("Copie finale de la vidéo", e); }
        if (!finished) return (part, false);
        File.Move(part, path);
        return (path, false);
    }

    (long Frames, long Dropped, bool Hardware, bool Finished) Film(string part)
    {
        var (device, winrt) = ScreenCapturer.NewDevice(DeviceCreationFlags.VideoSupport);
        using var d = device;
        using var w = winrt;
        List<Source> sources = [];
        Dictionary<nint, Source?> drawings = []; // dessins en direct posés sur la fenêtre filmée ; sur un écran, ils sont déjà dans l'image
        VideoFile? file = null;
        // D'abord : un micro met parfois une demi-seconde à s'ouvrir.
        Volatile.Write(ref sounds, [.. inputs.Select(i => new SoundSource(i, clock.At))]);
        try
        {
            foreach (var (item, place, look) in Items()) sources.Add(new(this, device, winrt, item, place, look));
            var content = target.Window == 0 ? target.Zone : sources[0].Place;
            var (width, height) = SizeOf(content.Width, content.Height);
            file = VideoFile.Open(part, device, width, height, fps, quality, hardware, inputs.Length > 0);
            Hardware = file.Hardware;
            using var compositor = new Compositor(device, width, height);
            using var timer = new FrameTimer(fps);
            using var layer = camera is null ? null : new WebcamLayer(device, camera, look);
            using var painter = marks is null ? null : new MarkPainter(device, width, height, ScreenScale() * Reduction(content, width, height));

            var patience = Stopwatch.StartNew();
            while (!(sources.TrueForAll(s => s.HasImage) && Array.TrueForAll(sounds, s => s.Ready)) && patience.Elapsed < FirstImages && !stop.IsSet) Thread.Sleep(2);

            clock.Start(RecordClock.Now);
            var (frames, dropped) = (0L, 0L);
            try
            {
                long n = 0;
                for (bool resumed = true; ; n++)
                {
                    do
                    {
                        while (IsPaused && !stop.IsSet && !IsGone(0)) { resumed = true; stop.Wait(10); }
                        timer.Wait(Elapsed, n);
                    }
                    while (IsPaused && !stop.IsSet && !IsGone(0)); // pause demandée pendant l'attente
                    if (n > 0 && (stop.IsSet || IsGone(n))) break;
                    if (target.Window != 0 && n % fps == 0) sources[0].Look = LookOf(target.Window);
                    WriteSound(file, (long)((Elapsed - SoundDelay).TotalSeconds * SoundTrack.Rate));
                    if (target.Window != 0) Follow(drawings, device, winrt);
                    if (file.Next() is not { } frame) { dropped++; continue; }
                    lock (gate)
                    {
                        if (target.Window != 0) content = sources[0].Place;
                        compositor.Draw(frame, sources.Where(s => s.HasImage).Select(s => (s.Image!, PlaceIn(content, s.Place, width, height), s.Look.White)),
                            Drawn(drawings, content, width, height).Concat(painter is null ? [] : Mark(painter, sources, TimeSpan.FromSeconds((double)n / fps), content, width, height, resumed)),
                            layer?.Now() is var (face, shape) ? (face, PlaceIn(content, look.PlaceIn(content), width, height), shape) : null);
                    }
                    resumed = false;
                    file.Write(frame, n);
                    frames++;
                }
                long end = n * SoundTrack.Rate / fps; // le son finit avec l'image
                if (sounds.Length > 0) Thread.Sleep(SoundDelay);
                WriteSound(file, end);
            }
            catch (Exception e) when (frames > 0) { Log.Error("Vidéo interrompue, gardée jusque-là", e); Cut(e); } // carte graphique réinitialisée, disque plein
            foreach (var s in sources.Concat(drawings.Values)) s?.Dispose();
            bool finished = false;
            try { file.Finish(); finished = true; }
            catch (Exception e) when (frames > 0) { Log.Error("Fin de la vidéo", e); Cut(e); } // un MP4 fragmenté reste lisible (P-05)
            return (frames, dropped, file.Hardware, finished);
        }
        finally
        {
            foreach (var s in sounds) s.Dispose();
            foreach (var s in sources.Concat(drawings.Values)) s?.Dispose();
            file?.Dispose();
            device.ImmediateContext.Flush();
        }
    }

    /// <summary>Ajoute les dessins ouverts depuis l'image précédente, retire ceux qui sont fermés.</summary>
    void Follow(Dictionary<nint, Source?> drawings, ID3D11Device device, IDirect3DDevice winrt)
    {
        var shown = DrawWindow.Shown;
        foreach (nint gone in drawings.Keys.Where(h => !shown.Any(s => s.Handle == h)).ToList()) { drawings[gone]?.Dispose(); drawings.Remove(gone); }
        foreach (var (handle, place) in shown.Where(s => !drawings.ContainsKey(s.Handle)))
            try { drawings[handle] = new(this, device, winrt, ScreenCapturer.ItemFor(handle, window: true), place, default, drawing: true); } // 8 bits même en HDR : rien n'y dépasse le blanc SDR (P-03)
            catch (Exception e) { Log.Error("Dessin absent de la vidéo", e); drawings[handle] = null; } // fermé entre-temps
    }

    IEnumerable<(ID3D11ShaderResourceView, Viewport, float)> Drawn(Dictionary<nint, Source?> drawings, PixelRect content, int width, int height)
    {
        if (drawings.Count == 0) return [];
        var b = WindowSnapshot.Bounds((HWND)target.Window);
        return drawings.Values.OfType<Source>().Where(s => s.HasImage).Select(s => (s.Image!, PlaceIn(content, s.Place with { X = s.Place.X - b.X, Y = s.Place.Y - b.Y }, width, height), 1f));
    }

    /// <summary>Marques de cette image. Une fenêtre filmée ne montre que ce qui lui est destiné : ni clic sur ce qui la recouvre, ni raccourci tapé ailleurs.</summary>
    IEnumerable<(ID3D11ShaderResourceView, Viewport, float)> Mark(MarkPainter painter, List<Source> sources, TimeSpan at, PixelRect content, int width, int height, bool resumed)
    {
        var (x, y) = marks!.Follow(RecordClock.Now);
        var on = PInvoke.WindowFromPoint(new(x, y));
        bool unseen = PInvoke.GetWindowDisplayAffinity(on, out uint affinity) && affinity == (uint)WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE; // la barre de CROW : arrêter la vidéo n'est pas un clic à montrer
        var (window, inside, typing, origin) = ((HWND)target.Window, !unseen, true, (content.X, content.Y));
        if (target.Window != 0)
        {
            inside = PInvoke.GetAncestor(on, GET_ANCESTOR_FLAGS.GA_ROOT) == window;
            typing = PInvoke.GetAncestor(PInvoke.GetForegroundWindow(), GET_ANCESTOR_FLAGS.GA_ROOTOWNER) == window;
            origin = WindowSnapshot.Bounds(window) is var b ? (b.X, b.Y) : default;
        }
        var under = target.Window != 0 ? sources[0] : sources.Find(s => s.Place.Contains(x, y));
        (double X, double Y)? pointer = inside && marks.PointerAt(under?.Taken ?? long.MaxValue) is var (px, py) ? (px - origin.Item1, py - origin.Item2) : null;
        marks.Read(at, pointer, typing, resumed);
        return painter.Draw(marks, at, pointer, PlaceIn(content, content, width, height), Reduction(content, width, height));
    }

    static double Reduction(PixelRect content, int width, int height) => PlaceIn(content, content, width, height).Width / content.Width;

    double ScreenScale() => target.Window != 0 ? Displays.All().FirstOrDefault(d => d.Handle == Displays.Of(target.Window))?.Scale ?? 1 : displays.Select(d => d.Scale).DefaultIfEmpty(1).Max();

    void Cut(Exception e) { if (end == RecordingEnd.Normal) end = LostVideos.IsFull(e) ? RecordingEnd.DiskFull : RecordingEnd.Failed; }

    void WriteSound(VideoFile file, long until)
    {
        while (sounds.Length > 0 && heard < until)
        {
            var block = mix.AsSpan(0, (int)Math.Min(mix.Length / 2, until - heard) * 2);
            block.Clear();
            foreach (var s in sounds) s.Track.MixInto(block, heard);
            file.WriteSound(block, heard);
            heard += block.Length / 2;
        }
    }

    /// <param name="Hdr">Images en HDR, à convertir.</param>
    /// <param name="White">Blanc SDR, ou 0 si l'image est déjà en 8 bits.</param>
    readonly record struct Look(bool Hdr, float White);

    // GraphicsCaptureItem.Closed n'arrive jamais ici : il lui faudrait un fil à messages.
    bool IsGone(long n) => target.Window != 0 ? !PInvoke.IsWindow((HWND)target.Window) : n % fps == 0 && !displays.TrueForAll(Displays.IsCurrent);

    IEnumerable<(GraphicsCaptureItem, PixelRect, Look)> Items()
    {
        if (target.Window != 0)
        {
            var item = ScreenCapturer.ItemFor(target.Window, window: true);
            return [(item, new(0, 0, item.Size.Width, item.Size.Height), LookOf(target.Window))];
        }
        displays = [.. Displays.All().Where(d => !d.Bounds.Intersect(target.Zone).IsEmpty)];
        return [.. displays.Select(d => (ScreenCapturer.ItemFor(d.Handle), d.Bounds, new Look(d.IsHdr, d.IsHdr ? d.SdrWhite : 0)))];
    }

    /// <summary>Le blanc dépend de l'écran où se trouve la fenêtre, qui peut en changer en cours de route.</summary>
    static Look LookOf(nint window)
    {
        var all = Displays.All();
        nint on = Displays.Of(window);
        return all.Any(d => d.IsHdr) ? new(true, all.FirstOrDefault(d => d.Handle == on) is { IsHdr: true } d ? d.SdrWhite : 1) : default;
    }

    /// <summary>Taille de la vidéo : paire, réduite si l'encodeur ne la prend pas, agrandie par des bandes noires si elle est minuscule.</summary>
    internal static (int Width, int Height) SizeOf(int width, int height)
    {
        double w = width & ~1, h = height & ~1, scale = Math.Min(1, Math.Min(Math.Min(MaxSide / w, MaxSide / h), Math.Sqrt(MaxArea / (w * h))));
        static int Even(double v) => (int)v & ~1;
        return (Math.Max(MinWidth, Even(w * scale)), Math.Max(MinHeight, Even(h * scale)));
    }

    /// <summary>Place d'une image dans la vidéo. Le contenu filmé y est centré, jamais agrandi ; un pixel impair est coupé plutôt que tout réduire.</summary>
    internal static Viewport PlaceIn(PixelRect content, PixelRect place, int width, int height)
    {
        int w = Math.Max(2, content.Width & ~1), h = Math.Max(2, content.Height & ~1);
        float scale = Math.Min(1, Math.Min((float)width / w, (float)height / h));
        float left = MathF.Floor((width - w * scale) / 2), top = MathF.Floor((height - h * scale) / 2);
        return new(left + (place.X - content.X) * scale, top + (place.Y - content.Y) * scale, place.Width * scale, place.Height * scale);
    }

    /// <summary>Un écran, la fenêtre, ou un dessin en direct : sa dernière image.</summary>
    sealed class Source : IDisposable
    {
        readonly Recorder owner;
        readonly ID3D11Device device;
        readonly Direct3D11CaptureFramePool pool;
        readonly GraphicsCaptureSession session;
        readonly bool window;
        SizeInt32 size;
        ID3D11Texture2D? texture;
        bool closed;

        public ID3D11ShaderResourceView? Image { get; private set; }
        public bool HasImage => Image is not null;
        public PixelRect Place { get; private set; }
        /// <summary>Instant de la dernière image, à l'horloge de <see cref="RecordClock.Now"/>.</summary>
        public long Taken { get; private set; }
        public Look Look { get; set; }

        public Source(Recorder owner, ID3D11Device device, IDirect3DDevice winrt, GraphicsCaptureItem item, PixelRect place, Look look, bool drawing = false)
        {
            (this.owner, this.device, size, Place, Look, window) = (owner, device, item.Size, place, look, owner.target.Window != 0 && !drawing);
            var format = look.Hdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrt, format, 2, size);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = owner.pointer && !drawing; // la fenêtre filmée montre déjà le pointeur
            session.IsBorderRequired = window; // cadre dessiné par Windows : il suit la fenêtre et n'est pas dans l'image
            session.MinUpdateInterval = TimeSpan.FromMilliseconds(600.0 / owner.fps); // au plus juste, une image sur six serait répétée (P-05)
            pool.FrameArrived += (_, _) =>
            {
                lock (owner.gate)
                {
                    if (closed) return;
                    using var frame = pool.TryGetNextFrame();
                    if (frame is null) return;
                    Keep(frame);
                    if (!window || frame.ContentSize == size || frame.ContentSize is not { Width: > 0, Height: > 0 } now) return;
                    pool.Recreate(winrt, format, 2, size = now); // redimensionnée
                }
            };
            session.StartCapture();
        }

        void Keep(Direct3D11CaptureFrame frame)
        {
            Taken = frame.SystemRelativeTime.Ticks;
            using var from = ScreenCapturer.TextureOf(frame.Surface);
            var (whole, kept) = (from.Description, texture?.Description);
            // Après un changement de taille, la fenêtre ne remplit qu'une partie de l'image, ou la dépasse jusqu'à la suivante.
            uint width = Math.Min(whole.Width, (uint)Math.Max(1, frame.ContentSize.Width)), height = Math.Min(whole.Height, (uint)Math.Max(1, frame.ContentSize.Height));
            if (width != kept?.Width || height != kept?.Height)
            {
                Image?.Dispose();
                texture?.Dispose();
                texture = device.CreateTexture2D(new Texture2DDescription { Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = whole.Format, SampleDescription = new(1, 0), BindFlags = BindFlags.ShaderResource });
                Image = device.CreateShaderResourceView(texture);
                if (window) Place = new(0, 0, (int)width, (int)height);
            }
            device.ImmediateContext.CopySubresourceRegion(texture!, 0, 0, 0, 0, from, 0, new Box(0, 0, 0, (int)width, (int)height, 1));
        }

        public void Dispose()
        {
            lock (owner.gate)
            {
                if (closed) return;
                closed = true;
                session.Dispose();
                pool.Dispose();
                Image?.Dispose();
                texture?.Dispose();
            }
        }
    }

    /// <summary>Attend l'heure de chaque image. Minuterie de précision : les autres se relâchent quand CROW n'a aucune fenêtre visible.</summary>
    sealed unsafe class FrameTimer(int fps) : IDisposable
    {
        readonly Microsoft.Win32.SafeHandles.SafeFileHandle timer = PInvoke.CreateWaitableTimerEx(null, null, PInvoke.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, 0x1F0003);

        public void Wait(TimeSpan now, long index)
        {
            long left = index * TimeSpan.TicksPerSecond / fps - now.Ticks;
            if (left <= 0) return;
            long due = -left; // négatif : à partir de maintenant
            if (timer.IsInvalid || !PInvoke.SetWaitableTimer(timer, in due, 0, null, null, false)) { Thread.Sleep(TimeSpan.FromTicks(left)); return; }
            PInvoke.WaitForSingleObject(timer, uint.MaxValue);
        }

        public void Dispose() => timer.Dispose();
    }
}
