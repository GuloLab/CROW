// P-03 : l'écran HDR est-il converti fidèlement en SDR ? Prototype jetable.
//   mesure    une fois, au réglage actuel
//   temps     surcoût du format FP16 et de sa conversion, trois écrans
//   attente   à chaque nouveau réglage de luminosité SDR, jusqu'à trois différents
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX;

static unsafe class Program
{
    const int W = 512, H = 128, X0 = 301, Y0 = 203;
    static readonly float[][] Hdr = // multiples du blanc SDR, en linéaire
        [[0.5f, 0.5f, 0.5f], [1, 1, 1], [1.5f, 1.5f, 1.5f], [2, 2, 2], [4, 4, 4], [3, 1.5f, 0.3f], [0.2f, 1, 4], [2, 0.5f, 0.5f]];

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var s = Capture.Screens().FirstOrDefault(s => s.Color.Contains("G2084"));
        if (s == null) { Console.WriteLine("Aucun écran en mode HDR."); return 1; }
        if (args.FirstOrDefault() == "mesure") { Run(s, SdrWhite(s)); return 0; }
        if (args.FirstOrDefault() == "temps") { Time(Capture.Screens(), SdrWhite(s)); return 0; }
        if (args.FirstOrDefault() != "attente") { Console.WriteLine("Usage : mesure | temps | attente"); return 1; }
        var done = new HashSet<uint>();
        for (var sw = Stopwatch.StartNew(); done.Count < 3 && sw.Elapsed < TimeSpan.FromMinutes(10);)
        {
            uint a = SdrWhite(s); Thread.Sleep(1500);
            if (a != SdrWhite(s) || done.Any(d => Math.Abs((int)d - (int)a) < 300)) continue; // curseur en mouvement ou réglage trop proche
            Run(s, a); done.Add(a); Console.Beep();
        }
        Console.WriteLine($"{done.Count} réglages mesurés");
        return done.Count == 3 ? 0 : 2;
    }

    static void PumpFor(int ms) { for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(5)) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); }

    static HwndSource Window(Screen s, int y)
    {
        var w = new HwndSource(new HwndSourceParameters("hdr") { WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000088, Width = W, Height = H, PositionX = s.X + X0, PositionY = s.Y + y });
        N.SetWindowPos(w.Handle, -1, s.X + X0, s.Y + y, W, H, 0x50);
        return w;
    }

    static void Run(Screen s, uint level)
    {
        float white = level / 1000f;
        Console.WriteLine($"\n### Blanc SDR {level} ({white * 80:F0} nits)");

        // Mire SDR : rampe de gris sur 32 lignes, puis couleurs aléatoires.
        var pat = new byte[W * H * 4]; new Random(7).NextBytes(pat);
        for (int y = 0; y < 32; y++) for (int x = 0; x < W; x++) pat.AsSpan((y * W + x) * 4, 4).Fill((byte)(x / 2));
        var bi = new N.BITMAPINFO { size = 40, width = W, height = -H, planes = 1, bits = 32 };
        using var sdr = Window(s, Y0);
        using var hdr = Window(s, Y0 + 200);
        PumpFor(400);
        nint dc = N.GetDC(sdr.Handle); N.SetDIBitsToDevice(dc, 0, 0, W, H, 0, 0, 0, H, pat, ref bi, 0); N.ReleaseDC(sdr.Handle, dc);
        using var present = new HdrContent(hdr.Handle, white);
        PumpFor(400);

        var blt = Capture.BitBlt(s.X, s.Y, s.W, s.H);
        var w8 = Capture.Wgc(s);
        var raw = Capture.Wgc(s, DirectXPixelFormat.R16G16B16A16Float, 8);
        var clip = Convert(raw, white, false);
        var hue = Convert(raw, white, true);

        Console.WriteLine("| Méthode | Écart max (sur 255) | Pixels différents |\n|---|---|---|");
        foreach (var (name, f) in new[] { ("BitBlt", blt), ("WGC 8 bits", w8), ("WGC FP16, écrêté", clip), ("WGC FP16, teinte gardée", hue) })
        {
            int max = 0, n = 0;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int d = 0;
                for (int c = 0; c < 3; c++) d = Math.Max(d, Math.Abs(f.Px[((Y0 + y) * f.W + X0 + x) * 4 + c] - pat[(y * W + x) * 4 + c]));
                max = Math.Max(max, d); if (d > 0) n++;
            }
            Console.WriteLine($"| {name} | {max} | {n} / {W * H} |");
        }
        Console.WriteLine("\n| Contenu HDR (× blanc SDR) | BitBlt | WGC 8 bits | FP16 écrêté | FP16 teinte gardée | FP16 relu |\n|---|---|---|---|---|---|");
        for (int i = 0; i < Hdr.Length; i++)
        {
            int px = X0 + i * (W / Hdr.Length) + 30, py = Y0 + 200 + 60;
            string At(Frame f) { int p = (py * f.W + px) * 4; return $"{f.Px[p + 2]}, {f.Px[p + 1]}, {f.Px[p]}"; }
            var h = MemoryMarshal.Cast<byte, Half>(raw.Px).Slice((py * raw.W + px) * 4, 3);
            Console.WriteLine($"| {string.Join(" ; ", Hdr[i])} | {At(blt)} | {At(w8)} | {At(clip)} | {At(hue)} | {(float)h[0] / white:F2} ; {(float)h[1] / white:F2} ; {(float)h[2] / white:F2} |");
        }
    }

    // scRGB linéaire → sRGB 8 bits, le blanc SDR de l'écran valant 1.
    static Frame Convert(Frame f, float white, bool keepHue)
    {
        // Table des 65 536 valeurs Half : évite une puissance par canal.
        var lut = new byte[65536];
        for (int i = 0; i < lut.Length; i++) lut[i] = Srgb((float)BitConverter.UInt16BitsToHalf((ushort)i) / white);
        Half limit = (Half)white;
        var dst = new byte[f.W * f.H * 4];
        Parallel.For(0, f.H, y =>
        {
            var src = MemoryMarshal.Cast<byte, Half>(f.Px);
            var bits = MemoryMarshal.Cast<byte, ushort>(f.Px);
            for (int x = 0; x < f.W; x++)
            {
                int p = (y * f.W + x) * 4;
                dst[p + 3] = 255;
                if (!keepHue || (src[p] <= limit && src[p + 1] <= limit && src[p + 2] <= limit))
                {
                    dst[p] = lut[bits[p + 2]]; dst[p + 1] = lut[bits[p + 1]]; dst[p + 2] = lut[bits[p]];
                    continue;
                }
                float r = (float)src[p] / white, g = (float)src[p + 1] / white, b = (float)src[p + 2] / white;
                float m = Math.Max(r, Math.Max(g, b));
                dst[p] = Srgb(b / m); dst[p + 1] = Srgb(g / m); dst[p + 2] = Srgb(r / m);
            }
        });
        return new(f.W, f.H, dst);
    }
    static void Time(List<Screen> screens, uint level)
    {
        Console.WriteLine("| Capture des trois écrans | p50 (ms) | p95 (ms) |\n|---|---|---|");
        foreach (bool fp16 in new[] { false, true })
        {
            var t = new List<double>();
            for (int i = 0; i < 51; i++)
            {
                var sw = Stopwatch.StartNew();
                Parallel.ForEach(screens, s =>
                {
                    if (fp16 && s.Color.Contains("G2084")) Convert(Capture.Wgc(s, DirectXPixelFormat.R16G16B16A16Float, 8), level / 1000f, true);
                    else Capture.Wgc(s);
                });
                if (i > 0) t.Add(sw.Elapsed.TotalMilliseconds);
                Thread.Sleep(100);
            }
            t.Sort();
            Console.WriteLine($"| {(fp16 ? "FP16 et conversion sur l'écran HDR" : "8 bits partout")} | {t[24]:F0} | {t[47]:F0} |");
        }
    }
    static byte Srgb(float v)
    {
        v = Math.Clamp(v, 0, 1);
        return (byte)MathF.Round(255 * (v <= 0.0031308f ? 12.92f * v : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f));
    }

    // Fenêtre affichant les bandes Hdr en scRGB flottant.
    sealed class HdrContent : IDisposable
    {
        readonly ID3D11Device dev; readonly IDXGISwapChain1 chain;
        public HdrContent(nint hwnd, float white)
        {
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, null!, out dev!).CheckError();
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
            chain = factory.CreateSwapChainForHwnd(dev, hwnd, new SwapChainDescription1 { Width = W, Height = H, Format = Format.R16G16B16A16_Float, BufferCount = 2, BufferUsage = Usage.RenderTargetOutput, SampleDescription = new(1, 0), SwapEffect = SwapEffect.FlipSequential, Scaling = Scaling.None });
            using (var c3 = chain.QueryInterface<IDXGISwapChain3>()) c3.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);
            var px = new Half[W * H * 4];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                var v = Hdr[x / (W / Hdr.Length)];
                for (int c = 0; c < 3; c++) px[(y * W + x) * 4 + c] = (Half)(v[c] * white);
                px[(y * W + x) * 4 + 3] = (Half)1f;
            }
            using var back = chain.GetBuffer<ID3D11Texture2D>(0);
            fixed (Half* p = px) dev.ImmediateContext.UpdateSubresource(back, 0, null, (nint)p, W * 8, 0);
            chain.Present(1, PresentFlags.None).CheckError();
        }
        public void Dispose() { chain.Dispose(); dev.Dispose(); }
    }

    // SDRWhiteLevel de l'écran : 1000 = 80 nits.
    static uint SdrWhite(Screen s)
    {
        Marshal.ThrowExceptionForHR(GetDisplayConfigBufferSizes(2, out uint np, out uint nm));
        byte[] paths = new byte[np * 72], modes = new byte[nm * 64];
        fixed (byte* p = paths) fixed (byte* m = modes)
        {
            int rc = QueryDisplayConfig(2, ref np, p, ref nm, m, 0);
            if (rc != 0) throw new System.ComponentModel.Win32Exception(rc);
            byte* name = stackalloc byte[84];
            byte* lvl = stackalloc byte[24];
            for (int i = 0; i < np; i++)
            {
                byte* path = p + i * 72;
                *(int*)name = 1; *(int*)(name + 4) = 84; *(long*)(name + 8) = *(long*)path; *(int*)(name + 16) = *(int*)(path + 8);
                if (DisplayConfigGetDeviceInfo(name) != 0 || new string((char*)(name + 20)) != s.Name) continue;
                *(int*)lvl = 11; *(int*)(lvl + 4) = 24; *(long*)(lvl + 8) = *(long*)(path + 20); *(int*)(lvl + 16) = *(int*)(path + 28);
                if (DisplayConfigGetDeviceInfo(lvl) == 0) return *(uint*)(lvl + 20);
            }
        }
        throw new InvalidOperationException("Blanc SDR introuvable pour " + s.Name);
    }
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags, ref uint np, byte* p, ref uint nm, byte* m, nint topo);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(byte* info);
}
