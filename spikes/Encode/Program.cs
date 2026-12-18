// P-05 : encodage 1440p à 60 images/s, arrêt brutal, disque plein. Prototype jetable.
//   enregistre fichier secondes materiel|logiciel mp4|fmp4 [seuilMo]   arrêt propre sous le seuil d'espace libre
//   verifie fichier                                                    relit chaque image et son numéro
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

static unsafe class Program
{
    const int W = 2560, H = 1440, Fps = 60, Bits = 24, Cell = 16, Bitrate = 24_000_000;

    [STAThread]
    static int Main(string[] a)
    {
        Console.OutputEncoding = Encoding.UTF8;
        MediaFactory.MFStartup(false);
        if (a.Length >= 5 && a[0] == "enregistre") return Record(a[1], int.Parse(a[2]), a[3] == "materiel", a[4] == "fmp4", a.Length > 5 ? long.Parse(a[5]) : 0);
        if (a.Length == 2 && a[0] == "verifie") return Verify(a[1]);
        Console.WriteLine("Usage : enregistre fichier secondes materiel|logiciel mp4|fmp4 [seuilMo] | verifie fichier"); return 1;
    }

    // ---- Media Foundation
    static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), Video = new("73646976-0000-0010-8000-00AA00389B71"),
        FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");
    static IMFAttributes Attributes() { Marshal.ThrowExceptionForHR(MFCreateAttributes(out nint p, 8)); return new IMFAttributes(p); }
    static IMFMediaType VideoType(Guid sub)
    {
        Marshal.ThrowExceptionForHR(MFCreateMediaType(out nint p));
        var t = new IMFMediaType(p);
        t.Set(Major, Video); t.Set(Sub, sub);
        t.Set(FrameSize, (ulong)W << 32 | H);
        t.Set(new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), (ulong)Fps << 32 | 1);
        t.Set(new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), 1UL << 32 | 1);
        t.Set(new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), 2u); // progressif
        return t;
    }

    static IMFSinkWriter Writer(string path, bool hardware, bool fragmented, ID3D11Device dev, out IMFDXGIDeviceManager mgr)
    {
        mgr = MediaFactory.MFCreateDXGIDeviceManager();
        mgr.ResetDevice(dev).CheckError();
        using var at = Attributes();
        at.Set(new Guid("a634a91c-822b-41b9-a494-4de4643612b0"), hardware ? 1u : 0u);       // MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS
        at.Set(new Guid("08b845d8-2b74-4afe-9d53-be16d2d5ae4f"), 1u);                       // MF_SINK_WRITER_DISABLE_THROTTLING
        at.Set(new Guid("ec822da2-e1e9-4b29-a0d8-563c719f5269"), (SharpGen.Runtime.IUnknown)mgr); // MF_SINK_WRITER_D3D_MANAGER
        at.Set(new Guid("150ff23f-4abc-478b-ac4f-e1916fba1cca"), fragmented ? new Guid("9ba876f1-419f-4b77-a1e0-35959d9d4004") : new Guid("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a"));
        var w = MediaFactory.MFCreateSinkWriterFromURL(path, null!, at);
        using var o = VideoType(new Guid("34363248-0000-0010-8000-00AA00389B71")); // H.264
        o.Set(new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), (uint)Bitrate);
        o.Set(new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036"), 100u);   // profil High
        o.Set(new Guid("c16eb52b-73a1-476f-8d62-839d6a020652"), 2u * Fps); // image clé toutes les 2 s
        int s = w.AddStream(o);
        using var i = VideoType(new Guid("00000016-0000-0010-8000-00AA00389B71")); // RGB32
        w.SetInputMediaType(s, i, NoB());
        w.BeginWriting();
        return w;
    }

    static string Transforms(IMFSinkWriter w)
    {
        var names = new List<string>();
        using var ex = w.QueryInterface<IMFSinkWriterEx>();
        for (int i = 0; i < 6; i++)
        {
            try
            {
                ex.GetTransformForStream(0, i, out _, out var t);
                nint at = 0; string n = "MFT";
                ((delegate* unmanaged<nint, nint*, int>)(*(void***)t.NativePointer)[8])(t.NativePointer, &at); // IMFTransform::GetAttributes
                if (at != 0) { using var x = new IMFAttributes(at); try { n = x.GetString(new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3")); } catch { } try { if (!string.IsNullOrEmpty(x.GetString(new Guid("2fb866ac-b078-4942-ab6c-003d05cda674")))) n += " [matériel]"; } catch { } }
                names.Add(string.IsNullOrEmpty(n) ? "MFT sans nom" : n); t.Dispose();
            }
            catch { break; }
        }
        return names.Count == 0 ? "?" : string.Join(" → ", names);
    }

    // ---- Enregistrement
    // CODECAPI_AVEncMPVDefaultBPictureCount = 0 : sans cela, la vidéo logicielle commence deux images trop tard dans un MP4 fragmenté.
    static IMFAttributes NoB() { var a = Attributes(); a.Set(new Guid("8d390aac-dc5c-4200-b57f-814d04babab2"), 0u); return a; }
    sealed class Slot { public required ID3D11Texture2D Tex; public int Idle; }
    static int Refs(nint p) { Marshal.AddRef(p); return Marshal.Release(p); }

    static int Record(string path, int seconds, bool hardware, bool fragmented, long minFreeMb)
    {
        timeBeginPeriod(1);
        var screen = Capture.Screens().First(s => s.W == W && s.H == H);
        var win = Animation(screen);
        PumpFor(500);

        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, null!, out ID3D11Device? d).CheckError();
        var dev = d!; var ctx = dev.ImmediateContext;
        using (var mt = dev.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        nint wp; using (var dxgi = dev.QueryInterface<IDXGIDevice>()) Marshal.ThrowExceptionForHR(N.CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out wp));
        var wdev = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(wp);

        var desc = new Texture2DDescription { Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource };
        var latest = dev.CreateTexture2D(desc); long arrived = 0;
        var writer = Writer(path, hardware, fragmented, dev, out _);
        Console.WriteLine($"Chaîne : {Transforms(writer)}");

        // Seules les textures sont réutilisées : un IMFMediaBuffer gardé d'une image à l'autre rend l'image précédente à l'encodeur logiciel.
        var slots = Enumerable.Range(0, 12).Select(_ => { var tex = dev.CreateTexture2D(desc); return new Slot { Tex = tex, Idle = Refs(tex.NativePointer) }; }).ToList();

        var item = Capture.ItemFor(screen.Handle);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(wdev, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        using var session = pool.CreateCaptureSession(item); session.IsBorderRequired = false;
        session.MinUpdateInterval = TimeSpan.FromMilliseconds(10); // 16 ms par défaut : une image sur six répétée sur un écran à 143 Hz
        pool.FrameArrived += (p, _) =>
        {
            using var f = p.TryGetNextFrame(); if (f == null) return;
            using var src = Texture(f.Surface);
            ctx.CopySubresourceRegion(latest, 0, 0, 0, 0, src, 0, new Vortice.Mathematics.Box(0, 0, 0, W, H, 1));
            Interlocked.Increment(ref arrived);
        };
        session.StartCapture();
        while (Interlocked.Read(ref arrived) < 5) PumpFor(20);

        long written = 0, dropped = 0, stale = 0, late = 0; string end = "durée atteinte"; var times = new List<double>(); bool done = false;
        var cpu0 = Process.GetCurrentProcess().TotalProcessorTime; var sw = Stopwatch.StartNew();
        long rendered0 = Rendered;
        var thread = new Thread(() =>
        {
            long seen = 0; var code = new uint[Bits * Cell * Cell]; string root = Path.GetPathRoot(Path.GetFullPath(path))!;
            try
            {
                for (long n = 0; n < (long)seconds * Fps; n++)
                {
                    double due = n * 1000.0 / Fps, now;
                    while ((now = sw.Elapsed.TotalMilliseconds) < due) { if (due - now > 2) Thread.Sleep(1); else Thread.SpinWait(50); }
                    if (now - due > 1000.0 / Fps) late++;
                    if (n % (5 * Fps) == 0)
                    {
                        if (minFreeMb > 0 && new DriveInfo(root).AvailableFreeSpace >> 20 < minFreeMb) { end = $"espace libre sous {minFreeMb} Mo"; break; }
                        Console.WriteLine($"t={n / Fps} écrites={written} abandonnées={dropped}");
                    }
                    long ar = Interlocked.Read(ref arrived); if (ar == seen) stale++; seen = ar;
                    var slot = slots.Find(s => Refs(s.Tex.NativePointer) <= s.Idle);
                    if (slot == null) { dropped++; continue; }
                    for (int b = 0; b < Bits; b++) { uint c = (n >> b & 1) != 0 ? 0xFFFFFFFF : 0xFF000000; for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell; x++) code[y * Bits * Cell + b * Cell + x] = c; }
                    ctx.CopyResource(slot.Tex, latest);
                    fixed (uint* pc = code) ctx.UpdateSubresource(slot.Tex, 0, new Vortice.Mathematics.Box(0, 0, 0, Bits * Cell, Cell, 1), (nint)pc, Bits * Cell * 4, 0);
                    Guid iid = typeof(ID3D11Texture2D).GUID;
                    Marshal.ThrowExceptionForHR(MFCreateDXGISurfaceBuffer(&iid, slot.Tex.NativePointer, 0, 0, out nint bp)); using var buffer = new IMFMediaBuffer(bp);
                    Marshal.ThrowExceptionForHR(MFCreateSample(out nint sp)); using var sample = new IMFSample(sp);
                    SetLength(buffer, W * H * 4); sample.AddBuffer(buffer);
                    SetTime(sample, n * 10_000_000 / Fps, 10_000_000 / Fps);
                    var t0 = Stopwatch.GetTimestamp();
                    writer.WriteSample(0, sample);
                    times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                    written++;
                }
            }
            catch (Exception e) { end = $"erreur 0x{e.HResult:X8} {e.Message}"; }
            done = true;
        }) { Priority = ThreadPriority.AboveNormal };
        thread.Start();
        while (!done) PumpFor(20);
        double wall = sw.Elapsed.TotalSeconds; var cpu = Process.GetCurrentProcess().TotalProcessorTime - cpu0;
        var fin = Stopwatch.StartNew(); string f = "réussie";
        try { writer.Finalize(); } catch (Exception e) { f = $"échec 0x{e.HResult:X8}"; }
        times.Sort();
        Console.WriteLine($"FIN : {end} ; finalisation {f} en {fin.ElapsedMilliseconds} ms");
        Console.WriteLine($"durée={wall:F1}s écrites={written} abandonnées={dropped} ({100.0 * dropped / Math.Max(1, written + dropped):F2} %) en retard={late} sans nouvelle image={stale} images WGC={arrived} images animées={Rendered - rendered0}");
        Console.WriteLine($"WriteSample p50={times[times.Count / 2]:F2} p95={times[times.Count * 95 / 100]:F2} max={times[^1]:F1} ms ; processeur={100 * cpu.TotalSeconds / wall / Environment.ProcessorCount:F1} % du total ; mémoire={Process.GetCurrentProcess().WorkingSet64 >> 20} Mo ; fichier={new FileInfo(path).Length >> 20} Mo");
        Environment.Exit(0); return 0;
    }

    static ID3D11Texture2D Texture(IDirect3DSurface s)
    {
        Guid access = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), id = typeof(ID3D11Texture2D).GUID; nint surf = WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(s), tex;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surf, in access, out nint acc));
        int hr = ((delegate* unmanaged<nint, Guid*, nint*, int>)(*(void***)acc)[3])(acc, &id, &tex);
        Marshal.Release(acc); Marshal.Release(surf); Marshal.ThrowExceptionForHR(hr);
        return new(tex);
    }
    // IMFMediaBuffer : Lock 3, Unlock 4, GetCurrentLength 5, SetCurrentLength 6. IMFSample : 30 méthodes d'IMFAttributes, puis Flags 33-34, Time 35-36, Duration 37-38.
    static void SetLength(IMFMediaBuffer b, int n) => Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, int, int>)(*(void***)b.NativePointer)[6])(b.NativePointer, n));
    static void SetTime(IMFSample s, long t, long d)
    {
        var v = *(void***)s.NativePointer;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, long, int>)v[36])(s.NativePointer, t));
        Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, long, int>)v[38])(s.NativePointer, d));
    }

    // Image de texte et de bruit qui défile : contenu difficile à encoder, renouvelé à chaque image.
    static long Rendered;
    static Window Animation(Screen s)
    {
        const int IH = 2880; var px = new byte[W * IH * 4]; var r = new Random(3);
        for (int y = 0; y < IH; y++) for (int x = 0; x < W; x++)
        {
            int p = (y * W + x) * 4; bool noise = x / 320 % 4 == 0 && y / 240 % 3 == 0; byte v = (byte)(noise ? r.Next(256) : (y % 22 < 14 && (x * 7919 ^ y / 22 * 104729) % 13 < 5) ? 30 : 235);
            px[p] = v; px[p + 1] = noise ? (byte)r.Next(256) : v; px[p + 2] = noise ? (byte)r.Next(256) : (byte)(v - x * 20 / W);
        }
        var bmp = BitmapSource.Create(W, IH, 96, 96, PixelFormats.Bgr32, null, px, W * 4); bmp.Freeze();
        var brush = new ImageBrush(bmp) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, W, IH), Stretch = Stretch.None };
        var win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Background = brush };
        nint h = new WindowInteropHelper(win).EnsureHandle(); win.Show(); N.SetWindowPos(h, -1, s.X, s.Y, s.W, s.H, 0x10);
        var sw = Stopwatch.StartNew();
        CompositionTarget.Rendering += (_, _) => { Rendered++; brush.Viewport = new Rect(0, -(sw.Elapsed.TotalSeconds * 240 % IH), W, IH); };
        return win;
    }
    static void PumpFor(int ms) { for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(1)) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); }

    // ---- Vérification
    static int Verify(string path)
    {
        string player;
        try
        {
            var file = Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().Result;
            using var src = Windows.Media.Core.MediaSource.CreateFromStorageFile(file);
            src.OpenAsync().AsTask().Wait(); player = $"ouvert, {src.Duration?.TotalSeconds:F1} s";
        }
        catch (Exception e) { player = "refusé : " + (e.InnerException ?? e).Message.Trim(); }
        Console.WriteLine($"{Path.GetFileName(path)} : {new FileInfo(path).Length >> 20} Mo ; moteur du Lecteur multimédia Windows : {player}");

        IMFSourceReader rd;
        try { using var at = Attributes(); rd = MediaFactory.MFCreateSourceReaderFromURL(Path.GetFullPath(path), at); }
        catch (Exception e) { Console.WriteLine($"ILLISIBLE 0x{e.HResult:X8}"); return 2; }
        using (var t = VideoTypeMinimal()) rd.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, t);
        using var cur = rd.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
        ulong size = cur.GetUInt64(FrameSize); int fw = (int)(size >> 32);
        long count = 0, missing = 0, unordered = 0, prev = -1, lastTime = 0, first = -1, wrong = 0, shifted = 0; double gap = 0; string stop = "fin du fichier";
        try
        {
            while (true)
            {
                var smp = rd.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
                if (smp != null)
                {
                    using var buf = smp.ConvertToContiguousBuffer(); buf.Lock(out nint p, out _, out _);
                    long n = 0; for (int b = 0; b < Bits; b++) if (((byte*)p)[fw * (Cell / 2) + b * Cell + Cell / 2] > 127) n |= 1L << b;
                    long want = (long)Math.Round(time * Fps / 1e7);
                    if (n != want)
                    {
                        wrong++; if (Math.Abs(n - want) <= 12) shifted++;
                        if (wrong <= 12) Console.WriteLine($"  image {want} lue {n} ; luma des cellules : " + string.Join(" ", Enumerable.Range(0, Bits).Select(b => ((byte*)p)[fw * (Cell / 2) + b * Cell + Cell / 2])));
                    }
                    buf.Unlock(); smp.Dispose();
                    if (first < 0) first = n;
                    if (prev >= 0) { if (n <= prev) unordered++; else missing += n - prev - 1; gap = Math.Max(gap, (time - lastTime) / 10000.0); }
                    prev = n; lastTime = time; count++;
                }
                if ((flags & SourceReaderFlag.EndOfStream) != 0) break;
            }
        }
        catch (Exception e) { stop = $"erreur 0x{e.HResult:X8}"; }
        Console.WriteLine($"images relues={count} première={first} dernière={prev} manquantes={missing} ({100.0 * missing / Math.Max(1, count + missing):F2} %) désordonnées={unordered} numéro inattendu={wrong} (dont décalage ≤ 12 : {shifted}) plus grand trou={gap:F1} ms ; {stop} à {lastTime / 1e7:F1} s");
        return 0;
    }
    static IMFMediaType VideoTypeMinimal() { Marshal.ThrowExceptionForHR(MFCreateMediaType(out nint p)); var t = new IMFMediaType(p); t.Set(Major, Video); t.Set(Sub, Nv12); return t; }

    [DllImport("mfplat")] static extern int MFCreateAttributes(out nint a, int n);
    [DllImport("mfplat")] static extern int MFCreateMediaType(out nint t);
    [DllImport("mfplat")] static extern int MFCreateSample(out nint s);
    [DllImport("mfplat")] static extern int MFCreateDXGISurfaceBuffer(Guid* iid, nint surface, uint sub, int bottomUp, out nint buffer);
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
}
