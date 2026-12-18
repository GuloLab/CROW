// P-06 : le son reste-t-il synchronisé avec l'image ? Prototype jetable.
//   enregistre fichier minutes   métronome (flash et bip toutes les 2 s), pause de 10 s au sixième,
//                                aucun son pendant un douzième à partir du tiers
//   verifie fichier              écart flash/bip au fil du fichier
// Seul le son du métronome est écrit. Le micro et le casque ne servent qu'à mesurer leur horloge : leurs échantillons sont mis à zéro dès réception.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using DataFlow = NAudio.CoreAudioApi.DataFlow;
using Role = NAudio.CoreAudioApi.Role;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

// Horloge unique : QPC en unités de 100 ns, pauses déduites.
sealed class Clock
{
    readonly Lock gate = new(); readonly List<(long From, long To)> pauses = [];
    public static long Qpc => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));
    public long T0;
    public void Pause() { lock (gate) pauses.Add((Qpc, long.MaxValue)); }
    public void Resume() { lock (gate) pauses[^1] = (pauses[^1].From, Qpc); }
    // Temps de la vidéo pour un instant QPC ; null pendant une pause ou avant le départ.
    public long? At(long qpc)
    {
        if (qpc < T0) return null;
        long t = qpc - T0;
        lock (gate) foreach (var (from, to) in pauses) { if (qpc >= to) t -= to - from; else if (qpc >= from) return null; }
        return t;
    }
}

// Une source audio ramenée sur l'horloge commune, à 48 kHz stéréo.
sealed class Source(string name, string deviceId, bool loopback, bool keepContent, Clock clock)
{
    public const int Rate = 48000; const int Ring = Rate * 4;
    readonly float[] ring = new float[Ring * 2]; readonly Lock gate = new();
    double next = -1, err; float pl, pr; long mixed, dev0 = -1, qpc0;
    public int Jumps, Reopened, Late; public double MaxErrMs, DeviceDriftMs; public string Name => name; public volatile bool Stop; public double ErrMs => err * 1000 / Rate;

    public void Start() => new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    void Run()
    {
        bool first = true;
        while (!Stop)
        {
            try
            {
                using var en = new MMDeviceEnumerator(); using var d = en.GetDevice(deviceId); var c = d.CreateAudioClient(); var f = c.MixFormat;
                c.Initialize(AudioClientShareMode.Shared, loopback ? AudioClientStreamFlags.Loopback : AudioClientStreamFlags.None, 2_000_000, 0, f, Guid.Empty);
                using var cap = c.AudioCaptureClient; c.Start();
                if (!first) { Reopened++; Console.WriteLine($"{name} : périphérique rouvert"); }
                first = false; dev0 = -1;
                while (!Stop)
                {
                    while (cap.GetNextPacketSize() > 0)
                    {
                        nint p = cap.GetBuffer(out int n, out var flags, out long dev, out long qpc);
                        Packet(p, n, f.Channels, f.SampleRate, qpc, dev, (flags & AudioClientBufferFlags.Silent) != 0);
                        cap.ReleaseBuffer(n);
                    }
                    Thread.Sleep(5);
                }
            }
            catch (Exception e) { if (!Stop) { Console.WriteLine($"{name} : 0x{e.HResult:X8}, nouvelle tentative"); first = false; Thread.Sleep(500); } }
        }
    }

    unsafe void Packet(nint data, int n, int ch, int rate, long qpc, long dev, bool silent)
    {
        if (dev0 < 0) { dev0 = dev; qpc0 = qpc; }
        DeviceDriftMs = (dev - dev0) * 1000.0 / rate - (qpc - qpc0) / 10000.0;
        if (clock.At(qpc) is not long t) return;
        double target = t * (double)Rate / 1e7, e = target - next;
        if (next < 0 || Math.Abs(e) > Rate / 20) { if (next >= 0) Jumps++; next = target; err = 0; pl = pr = 0; } // trou ou saut : silence, puis recalage
        else { err += (e - err) * 0.05; MaxErrMs = Math.Max(MaxErrMs, Math.Abs(ErrMs)); }
        double step = (double)rate / Rate / (1 + Math.Clamp(err / Rate, -0.002, 0.002)); // rééchantillonnage léger
        double len = n / step; float* s = (float*)data;
        lock (gate)
        {
            for (long k = (long)Math.Ceiling(next); k < next + len; k++)
            {
                double x = (k - next) * step; int i = (int)x; float a = (float)(x - i);
                if (k < mixed) { Late++; continue; }
                if (!keepContent || silent || i >= n) continue;
                float l0 = i == 0 ? pl : s[(i - 1) * ch], r0 = i == 0 ? pr : s[(i - 1) * ch + (ch > 1 ? 1 : 0)], l1 = s[i * ch], r1 = s[i * ch + (ch > 1 ? 1 : 0)];
                int q = (int)(k % Ring) * 2; ring[q] = l0 + (l1 - l0) * a; ring[q + 1] = r0 + (r1 - r0) * a;
            }
            if (keepContent && !silent) { pl = s[(n - 1) * ch]; pr = s[(n - 1) * ch + (ch > 1 ? 1 : 0)]; } else pl = pr = 0;
        }
        next += len;
    }

    public void MixInto(float[] dst, long from, int n)
    {
        lock (gate)
        {
            for (int i = 0; i < n; i++) { int q = (int)((from + i) % Ring) * 2; dst[i * 2] += ring[q]; dst[i * 2 + 1] += ring[q + 1]; ring[q] = ring[q + 1] = 0; }
            mixed = from + n;
        }
    }
}

static unsafe class Program
{
    const int W = 640, H = 360, Fps = 60; const long Period = 20_000_000, Flash = 1_000_000, Beep = 500_000;
    static readonly object Sink = new();

    [STAThread]
    static int Main(string[] a)
    {
        Console.OutputEncoding = Encoding.UTF8; MediaFactory.MFStartup(false); timeBeginPeriod(1);
        if (a.Length == 3 && a[0] == "enregistre") return Record(a[1], double.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture));
        if (a.Length == 2 && a[0] == "verifie") return Verify(a[1]);
        Console.WriteLine("Usage : enregistre fichier minutes | verifie fichier"); return 1;
    }
    static void PumpFor(int ms) { for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(1)) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); }

    // ---- Métronome : le bip est placé d'après l'horloge QPC, pas d'après le nombre d'échantillons joués.
    static volatile bool renderOn = true, renderStop; static long beat0;
    static void Render(string deviceId)
    {
        while (!renderStop)
        {
            if (!renderOn) { Thread.Sleep(50); continue; }
            using var en = new MMDeviceEnumerator(); using var d = en.GetDevice(deviceId); var c = d.CreateAudioClient(); var f = c.MixFormat;
            c.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 1_000_000, 0, f, Guid.Empty);
            using var r = c.AudioRenderClient; using var clk = c.AudioClockClient; long written = 0; int size = c.BufferSize; bool started = false;
            while (renderOn && !renderStop)
            {
                int n = size - c.CurrentPadding; if (n < 240) { Thread.Sleep(3); continue; }
                double played = 0; long qpc = Clock.Qpc;
                if (started && clk.GetPosition(out ulong pos, out ulong q)) { played = pos * (double)f.SampleRate / clk.Frequency; qpc = (long)q; }
                float* p = (float*)r.GetBuffer(n);
                for (int i = 0; i < n; i++)
                {
                    long t = qpc + (long)((written + i - played) * 1e7 / f.SampleRate) - beat0; long m = t % Period;
                    float v = t >= 0 && m < Beep ? 0.25f * MathF.Sin(2 * MathF.PI * 1000 * m / 1e7f) : 0;
                    for (int k = 0; k < f.Channels; k++) p[i * f.Channels + k] = v;
                }
                r.ReleaseBuffer(n, AudioClientBufferFlags.None); written += n;
                if (!started) { c.Start(); started = true; }
            }
            c.Stop();
        }
    }

    // ---- Media Foundation
    static Guid G(string s) => new(s);
    static readonly Guid Major = G("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = G("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), Vid = G("73646976-0000-0010-8000-00AA00389B71"), Aud = G("73647561-0000-0010-8000-00AA00389B71");
    static IMFAttributes Attributes() { Marshal.ThrowExceptionForHR(MFCreateAttributes(out nint p, 8)); return new(p); }
    static IMFMediaType Type(Guid major, Guid sub) { Marshal.ThrowExceptionForHR(MFCreateMediaType(out nint p)); var t = new IMFMediaType(p); t.Set(Major, major); t.Set(Sub, sub); return t; }
    static IMFMediaType Video(Guid sub) { var t = Type(Vid, sub); t.Set(G("1652c33d-d6b2-4012-b834-72030849a37d"), (ulong)W << 32 | H); t.Set(G("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), (ulong)Fps << 32 | 1); t.Set(G("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), 1UL << 32 | 1); t.Set(G("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), 2u); return t; }
    static IMFMediaType Audio(Guid sub, uint bytesPerSec) { var t = Type(Aud, sub); t.Set(G("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), 16u); t.Set(G("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), 48000u); t.Set(G("37e48bf5-645e-4c5b-89de-ada9e29b696a"), 2u); t.Set(G("1aab75c8-cfef-451c-ab95-ac034b8e1731"), bytesPerSec); return t; }
    static void SetLength(IMFMediaBuffer b, int n) => Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, int, int>)(*(void***)b.NativePointer)[6])(b.NativePointer, n));
    static void SetTime(IMFSample s, long t, long d) { var v = *(void***)s.NativePointer; ((delegate* unmanaged<nint, long, int>)v[36])(s.NativePointer, t); ((delegate* unmanaged<nint, long, int>)v[38])(s.NativePointer, d); }
    static int Refs(nint p) { Marshal.AddRef(p); return Marshal.Release(p); }

    static int Record(string path, double minutes)
    {
        using var en = new MMDeviceEnumerator();
        var outs = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        var quiet = outs.First(d => d.FriendlyName.Contains("Realtek Digital")); // sortie inutilisée : métronome inaudible
        var clock = new Clock(); long total = (long)(minutes * 600_000_000);
        var sources = new List<Source> { new("Son système", quiet.ID, true, true, clock), new("Casque, horloge seule", en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID, true, false, clock) };
        if (en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault(d => d.FriendlyName.Contains("BRIO")) is { } mic) sources.Add(new("Micro, horloge seule", mic.ID, false, false, clock));

        var screen = Capture.Screens().First(s => s.X < 0);
        var win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Background = Brushes.Black };
        nint hwnd = new WindowInteropHelper(win).EnsureHandle(); win.Show(); N.SetWindowPos(hwnd, -1, screen.X + 40, screen.Y + 40, W, H, 0x10);
        beat0 = Clock.Qpc + Period; bool lit = false;
        CompositionTarget.Rendering += (_, _) => { long t = Clock.Qpc - beat0; bool on = t >= 0 && t % Period < Flash; if (on != lit) { lit = on; win.Background = on ? Brushes.White : Brushes.Black; } };
        PumpFor(300);

        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, null!, out ID3D11Device? d0).CheckError(); var dev = d0!; var ctx = dev.ImmediateContext;
        using (var mt = dev.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        nint wp; using (var dxgi = dev.QueryInterface<IDXGIDevice>()) Marshal.ThrowExceptionForHR(N.CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out wp));
        var wdev = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(wp);
        var desc = new Texture2DDescription { Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource };
        var latest = dev.CreateTexture2D(desc); long arrived = 0;

        var mgr = MediaFactory.MFCreateDXGIDeviceManager(); mgr.ResetDevice(dev).CheckError();
        using var at = Attributes(); at.Set(G("a634a91c-822b-41b9-a494-4de4643612b0"), 1u); at.Set(G("08b845d8-2b74-4afe-9d53-be16d2d5ae4f"), 1u); at.Set(G("ec822da2-e1e9-4b29-a0d8-563c719f5269"), (SharpGen.Runtime.IUnknown)mgr); at.Set(G("150ff23f-4abc-478b-ac4f-e1916fba1cca"), G("9ba876f1-419f-4b77-a1e0-35959d9d4004"));
        var w = MediaFactory.MFCreateSinkWriterFromURL(path, null!, at);
        using var vo = Video(G("34363248-0000-0010-8000-00AA00389B71")); vo.Set(G("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), 2_000_000u); vo.Set(G("ad76a80b-2d5c-4e0b-b375-64e520137036"), 100u); vo.Set(G("c16eb52b-73a1-476f-8d62-839d6a020652"), 120u);
        int vs = w.AddStream(vo); using var vi = Video(G("00000016-0000-0010-8000-00AA00389B71")); using var noB = Attributes(); noB.Set(G("8d390aac-dc5c-4200-b57f-814d04babab2"), 0u); w.SetInputMediaType(vs, vi, noB);
        using var ao = Audio(G("00001610-0000-0010-8000-00AA00389B71"), 24000); int aus = w.AddStream(ao);
        using var ai = Audio(G("00000001-0000-0010-8000-00AA00389B71"), 192000); ai.Set(G("322de230-9eeb-43bd-ab7a-ff412251541d"), 4u); w.SetInputMediaType(aus, ai, null!);
        w.BeginWriting();

        var slots = Enumerable.Range(0, 12).Select(_ => { var tex = dev.CreateTexture2D(desc); return (Tex: tex, Idle: Refs(tex.NativePointer)); }).ToList();

        var lat = new List<(double Display, double Capture)>();
        var item = Capture.ItemFor(hwnd, true);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(wdev, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size); using var ses = pool.CreateCaptureSession(item);
        ses.IsBorderRequired = false; ses.IsCursorCaptureEnabled = false; ses.MinUpdateInterval = TimeSpan.FromMilliseconds(10);
        pool.FrameArrived += (p, _) =>
        {
            using var f = p.TryGetNextFrame(); if (f == null) return;
            long shown = f.SystemRelativeTime.Ticks, since = (shown - beat0) % Period;
            if (shown > beat0 && since < Flash * 9 / 10) lock (lat) lat.Add((since / 1e4, (Clock.Qpc - shown) / 1e4));
            Guid access = G("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), id = typeof(ID3D11Texture2D).GUID; nint surf = WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(f.Surface), tex;
            Marshal.QueryInterface(surf, in access, out nint acc); int hr = ((delegate* unmanaged<nint, Guid*, nint*, int>)(*(void***)acc)[3])(acc, &id, &tex); Marshal.Release(acc); Marshal.Release(surf); if (hr < 0) return;
            using var src = new ID3D11Texture2D(tex); ctx.CopySubresourceRegion(latest, 0, 0, 0, 0, src, 0, new Vortice.Mathematics.Box(0, 0, 0, W, H, 1)); Interlocked.Increment(ref arrived);
        };
        ses.StartCapture(); SetThreadExecutionState(0x80000003); // écran et poste maintenus éveillés
        new Thread(() => Render(quiet.ID)) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
        while (Interlocked.Read(ref arrived) < 2) PumpFor(20);

        clock.T0 = Clock.Qpc + 5_000_000; sources.ForEach(s => s.Start());
        long frames = 0, dropped = 0; bool done = false; string fail = "";
        var video = new Thread(() =>
        {
            try
            {
                for (long n = 0; n * 10_000_000 / Fps < total;)
                {
                    if (clock.At(Clock.Qpc) is not long now || now < n * 10_000_000 / Fps) { Thread.Sleep(1); continue; }
                    int i = slots.FindIndex(s => Refs(s.Tex.NativePointer) <= s.Idle);
                    if (i < 0) dropped++;
                    else
                    {
                        ctx.CopyResource(slots[i].Tex, latest); Guid iid = typeof(ID3D11Texture2D).GUID;
                        Marshal.ThrowExceptionForHR(MFCreateDXGISurfaceBuffer(&iid, slots[i].Tex.NativePointer, 0, 0, out nint bp)); using var b = new IMFMediaBuffer(bp); SetLength(b, W * H * 4);
                        Marshal.ThrowExceptionForHR(MFCreateSample(out nint sp)); using var smp = new IMFSample(sp); smp.AddBuffer(b); SetTime(smp, n * 10_000_000 / Fps, 10_000_000 / Fps);
                        lock (Sink) w.WriteSample(vs, smp); frames++;
                    }
                    n++;
                }
            }
            catch (Exception e) { fail = e.Message; }
            done = true;
        }) { IsBackground = true }; video.Start();
        bool audioDone = false;
        new Thread(() =>
        {
            const int N480 = 480; long at0 = 0; var mix = new float[N480 * 2];
            try
            {
                while (at0 * 10_000_000 / 48000 < total)
                {
                    if (clock.At(Clock.Qpc) is not long now || now < (at0 + N480) * 10_000_000 / 48000 + 2_000_000) { Thread.Sleep(2); continue; } // 200 ms de marge
                    Array.Clear(mix); foreach (var s in sources) s.MixInto(mix, at0, N480);
                    Marshal.ThrowExceptionForHR(MFCreateMemoryBuffer(N480 * 4, out nint bp)); using var b = new IMFMediaBuffer(bp); b.Lock(out nint p, out _, out _);
                    for (int i = 0; i < mix.Length; i++) ((short*)p)[i] = (short)(Math.Clamp(mix[i], -1, 1) * 32767); b.Unlock(); SetLength(b, N480 * 4);
                    Marshal.ThrowExceptionForHR(MFCreateSample(out nint sp)); using var smp = new IMFSample(sp); smp.AddBuffer(b); SetTime(smp, at0 * 10_000_000 / 48000, N480 * 10_000_000L / 48000);
                    lock (Sink) w.WriteSample(aus, smp); at0 += N480;
                }
            }
            catch (Exception e) { fail += e.Message; }
            audioDone = true;
        }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();

        bool paused = false; long pauseAt = total / 6, muteFrom = total / 3, muteTo = total / 3 + total / 12, report = 0; var pw = new Stopwatch();
        while (!done || !audioDone)
        {
            PumpFor(20);
            if (clock.At(Clock.Qpc) is long t)
            {
                if (!paused && t >= pauseAt) { paused = true; clock.Pause(); pw.Start(); Console.WriteLine("pause"); }
                renderOn = t < muteFrom || t >= muteTo;
                if (t >= report) { Console.WriteLine($"t={t / 10_000_000} s  " + string.Join("  ", sources.Select(s => $"[{s.Name}] horloge {s.DeviceDriftMs:+0.0;-0.0} ms, erreur {s.ErrMs:+0.0;-0.0} ms, recalages {s.Jumps}"))); report += Math.Max(total / 12, 100_000_000); }
            }
            else if (pw.IsRunning && pw.Elapsed.TotalSeconds >= 10) { pw.Reset(); clock.Resume(); Console.WriteLine("reprise"); }
        }
        renderStop = true; sources.ForEach(s => s.Stop = true); ses.Dispose();
        string fin = "réussie"; try { w.Finalize(); } catch (Exception e) { fin = $"échec 0x{e.HResult:X8}"; }
        Console.WriteLine($"FIN {fail} finalisation {fin} images={frames} abandonnées={dropped} fichier={new FileInfo(path).Length >> 20} Mo");
        foreach (var s in sources) Console.WriteLine($"{s.Name} : dérive brute de l'horloge {s.DeviceDriftMs:+0.0;-0.0} ms ; erreur corrigée max {s.MaxErrMs:F1} ms ; recalages {s.Jumps} ; réouvertures {s.Reopened} ; échantillons tardifs {s.Late}");
        Console.WriteLine($"Flash : affiché {lat.Average(x => x.Display):F1} ms après l'heure prévue (max {lat.Max(x => x.Display):F1}) ; reçu {lat.Average(x => x.Capture):F1} ms après l'affichage (max {lat.Max(x => x.Capture):F1}) ; {lat.Count} flashs");
        Environment.Exit(0); return 0;
    }

    // ---- Vérification
    static int Verify(string path)
    {
        var flashes = new List<double>(); var beeps = new List<double>();
        using (var rd = Open(path, SourceReaderIndex.FirstVideoStream, Type(Vid, G("3231564E-0000-0010-8000-00AA00389B71"))))
        {
            bool on = false;
            Read(rd, SourceReaderIndex.FirstVideoStream, (p, len, t) => { bool lit = ((byte*)p)[W * (H / 2) + W / 2] > 127; if (lit && !on) flashes.Add(t / 1e4); on = lit; });
        }
        using (var rd = Open(path, SourceReaderIndex.FirstAudioStream, Type(Aud, G("00000001-0000-0010-8000-00AA00389B71"))))
        {
            double lastLoud = -1e9;
            Read(rd, SourceReaderIndex.FirstAudioStream, (p, len, t) => { var s = (short*)p; for (int i = 0; i < len / 4; i++) if (Math.Abs((int)s[i * 2]) > 1600) { double ms = t / 1e4 + i / 48.0; if (ms - lastLoud > 500) beeps.Add(ms); lastLoud = ms; } });
        }
        var pairs = new List<(double T, double D)>();
        foreach (double b in beeps) { double f = flashes.MinBy(x => Math.Abs(x - b)); if (Math.Abs(f - b) < 500) pairs.Add((b / 1000, b - f)); }
        Console.WriteLine($"{Path.GetFileName(path)} : flashs={flashes.Count} bips={beeps.Count} paires={pairs.Count}\n| Période | Paires | Écart moyen bip − flash (ms) | Min | Max |\n|---|---|---|---|---|");
        double end = flashes[^1] / 1000, slice = end / 12;
        var means = new List<double>();
        for (int k = 0; k < 12; k++)
        {
            var g = pairs.Where(p => p.T >= k * slice && p.T < (k + 1) * slice + (k == 11 ? 1 : 0)).Select(p => p.D).ToList();
            if (g.Count == 0) { Console.WriteLine($"| {k * slice / 60:F1}–{(k + 1) * slice / 60:F1} min | 0 | silence | | |"); continue; }
            means.Add(g.Average()); Console.WriteLine($"| {k * slice / 60:F1}–{(k + 1) * slice / 60:F1} min | {g.Count} | {g.Average():F1} | {g.Min():F1} | {g.Max():F1} |");
        }
        Console.WriteLine($"DÉRIVE début → fin : {means[^1] - means[0]:+0.0;-0.0} ms ; écart entre périodes extrêmes : {means.Max() - means.Min():F1} ms");
        return 0;
    }
    static IMFSourceReader Open(string path, SourceReaderIndex s, IMFMediaType t)
    {
        using var at = Attributes(); var rd = MediaFactory.MFCreateSourceReaderFromURL(Path.GetFullPath(path), at);
        rd.SetStreamSelection(SourceReaderIndex.AllStreams, false); rd.SetStreamSelection(s, true); rd.SetCurrentMediaType(s, t); t.Dispose(); return rd;
    }
    static void Read(IMFSourceReader rd, SourceReaderIndex s, Action<nint, int, long> on)
    {
        while (true)
        {
            var smp = rd.ReadSample(s, SourceReaderControlFlag.None, out _, out var flags, out long t);
            if (smp != null) { using var b = smp.ConvertToContiguousBuffer(); b.Lock(out nint p, out _, out int len); on(p, len, t); b.Unlock(); smp.Dispose(); }
            if ((flags & SourceReaderFlag.EndOfStream) != 0) return;
        }
    }

    [DllImport("mfplat")] static extern int MFCreateAttributes(out nint a, int n);
    [DllImport("mfplat")] static extern int MFCreateMediaType(out nint t);
    [DllImport("mfplat")] static extern int MFCreateSample(out nint s);
    [DllImport("mfplat")] static extern int MFCreateMemoryBuffer(int n, out nint b);
    [DllImport("mfplat")] static extern int MFCreateDXGISurfaceBuffer(Guid* iid, nint surface, uint sub, int bottomUp, out nint buffer);
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint f);
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
}
