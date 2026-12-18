// P-04 : bordure de capture, exclusion des fenêtres de CROW, détection des contenus protégés. Prototype jetable.
//   tout      bordure, exclusion, lecture de la protection d'un autre processus
//   cibles    processus secondaire ouvrant des fenêtres protégées (lancé par « tout »)
//   noir n    pendant n secondes, part de noir pur des grandes fenêtres visibles (vidéo protégée)
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

static class Program
{
    const uint Monitor = 0x01, Exclude = 0x11;

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        switch (args.FirstOrDefault())
        {
            case "tout": var s = Capture.Screens(); Border(s); Exclusion(s); OtherProcess(); return 0;
            case "cibles": Targets(); return 0;
            case "noir": Black(int.Parse(args[1])); return 0;
            default: Console.WriteLine("Usage : tout | noir n"); return 1;
        }
    }

    static void PumpFor(int ms) { for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(5)) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background); }

    static (Window W, nint H) Open(int x, int y, int w, int h, Color c, bool layered)
    {
        var win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, AllowsTransparency = layered, Background = new SolidColorBrush(c) };
        nint hwnd = new WindowInteropHelper(win).EnsureHandle();
        win.Show();
        N.SetWindowPos(hwnd, -1, x, y, w, h, 0x10);
        return (win, hwnd);
    }

    // Session continue ; chaque image reçue est passée à onFrame.
    sealed class Session : IDisposable
    {
        readonly Direct3D11CaptureFramePool pool; readonly GraphicsCaptureSession session; public int Frames;
        public Session(GraphicsCaptureItem item, bool? border, Action<Direct3D11CaptureFrame>? onFrame = null)
        {
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(Capture.Device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            session = pool.CreateCaptureSession(item);
            if (border is bool b) session.IsBorderRequired = b;
            pool.FrameArrived += (p, _) => { using var f = p.TryGetNextFrame(); if (f == null) return; Interlocked.Increment(ref Frames); onFrame?.Invoke(f); };
            session.StartCapture();
        }
        public bool BorderRequired => session.IsBorderRequired;
        public void Dispose() { session.Dispose(); pool.Dispose(); }
    }

    // Pixels modifiés sur le pourtour (12 px) de la zone, et leur couleur la plus fréquente.
    static (int N, string Color) Edge(Frame a, Frame b)
    {
        var seen = new Dictionary<int, int>(); int n = 0;
        for (int y = 0; y < a.H; y++) for (int x = 0; x < a.W; x++)
        {
            if (x >= 12 && x < a.W - 12 && y >= 12 && y < a.H - 12) continue;
            int p = (y * a.W + x) * 4;
            if (Math.Abs(a.Px[p] - b.Px[p]) + Math.Abs(a.Px[p + 1] - b.Px[p + 1]) + Math.Abs(a.Px[p + 2] - b.Px[p + 2]) < 30) continue;
            n++; int c = b.Px[p + 2] << 16 | b.Px[p + 1] << 8 | b.Px[p]; seen[c] = seen.GetValueOrDefault(c) + 1;
        }
        return (n, n == 0 ? "-" : "#" + seen.MaxBy(k => k.Value).Key.ToString("X6"));
    }

    static void Border(List<Screen> screens)
    {
        var s = screens.First(s => s.X < 0);
        var (win, hwnd) = Open(s.X + 600, s.Y + 400, 700, 400, Color.FromRgb(0x30, 0x60, 0x90), false);
        PumpFor(500);
        Console.WriteLine("\n| Cible | IsBorderRequired | Valeur relue | Pixels de bordure à l'écran | Couleur |\n|---|---|---|---|---|");
        void Try(string when)
        {
            foreach (bool window in new[] { false, true })
                foreach (bool? border in new bool?[] { null, false })
                {
                    (int x, int y, int w, int h) = window ? (s.X + 590, s.Y + 390, 720, 420) : (s.X, s.Y, s.W, s.H);
                    var before = Capture.BitBlt(x, y, w, h);
                    try
                    {
                        using var ses = new Session(Capture.ItemFor(window ? hwnd : s.Handle, window), border);
                        PumpFor(700);
                        var (n, color) = Edge(before, Capture.BitBlt(x, y, w, h));
                        Console.WriteLine($"| {(window ? "Fenêtre" : "Écran")}{when} | {(border is null ? "non touché" : "false")} | {ses.BorderRequired} | {n} | {color} |");
                    }
                    catch (Exception e) { Console.WriteLine($"| {(window ? "Fenêtre" : "Écran")}{when} | {border} | {e.GetType().Name} 0x{e.HResult:X8} | - | - |"); }
                    PumpFor(500);
                }
        }
        Try("");
        string access;
        try
        {
            var op = GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
            for (var sw = Stopwatch.StartNew(); op.Status == Windows.Foundation.AsyncStatus.Started && sw.ElapsedMilliseconds < 60000;) PumpFor(50);
            access = op.Status == Windows.Foundation.AsyncStatus.Completed ? op.GetResults().ToString() : $"{op.Status} {op.ErrorCode?.Message}";
        }
        catch (Exception e) { access = $"{e.GetType().Name} 0x{e.HResult:X8} {e.Message}"; }
        Try(", après RequestAccessAsync");
        Console.WriteLine($"\nRequestAccessAsync(Borderless) : {access}");
        win.Close();
    }

    static int Count(Frame f, int x0, int y0, int w, int h, Color c)
    {
        int n = 0;
        for (int y = y0; y < y0 + h; y++) for (int x = x0; x < x0 + w; x++)
        {
            int p = (y * f.W + x) * 4;
            if (Math.Abs(f.Px[p] - c.B) < 4 && Math.Abs(f.Px[p + 1] - c.G) < 4 && Math.Abs(f.Px[p + 2] - c.R) < 4) n++;
        }
        return n;
    }

    static void Exclusion(List<Screen> screens)
    {
        Color back = Color.FromRgb(0x30, 0x60, 0x90), front = Color.FromRgb(0xF4, 0x13, 0xE5);
        Console.WriteLine("\n| Écran | Fenêtre | Protection | BitBlt : fenêtre / fond | WGC : fenêtre / fond | WGC continu : images avec la fenêtre |\n|---|---|---|---|---|---|");
        foreach (var s in screens.Take(2)) // l'écran HDR et un écran ordinaire
        {
            var (bw, _) = Open(s.X + 500, s.Y + 300, 600, 400, back, false);
            foreach (bool layered in new[] { false, true })
                foreach (uint aff in new[] { 0u, Exclude })
                {
                    var (w, h) = Open(s.X + 700, s.Y + 450, 200, 100, front, layered);
                    bool ok = SetWindowDisplayAffinity(h, aff);
                    PumpFor(500);
                    var blt = Capture.BitBlt(s.X, s.Y, s.W, s.H); var wgc = Capture.Wgc(s);
                    int bad = 0, total = 0;
                    using (new Session(Capture.ItemFor(s.Handle), false, f => { var fr = Capture.Read(f, s.W, s.H); Interlocked.Increment(ref total); if (Count(fr, 660, 440, 400, 150, front) > 0) Interlocked.Increment(ref bad); }))
                        for (int i = 0; i < 40; i++) { N.SetWindowPos(h, -1, s.X + 700 + i * 2, s.Y + 450, 200, 100, 0x10); PumpFor(40); } // bouge : force de nouvelles images
                    string At(Frame f) => $"{Count(f, 700, 450, 200, 100, front)} / {Count(f, 700, 450, 200, 100, back)}";
                    Console.WriteLine($"| {(s.Color.Contains("G2084") ? "HDR" : "SDR")} | {(layered ? "transparente" : "ordinaire")} | {(aff == 0 ? "aucune" : ok ? "EXCLUDEFROMCAPTURE" : "refusée " + Marshal.GetLastWin32Error())} | {At(blt)} | {At(wgc)} | {bad} / {total} |");
                    w.Close();
                }
            bw.Close();
        }
    }

    static void Targets()
    {
        foreach (bool layered in new[] { false, true })
            foreach (uint aff in new[] { 0u, Monitor, Exclude })
            {
                var (_, h) = Open(-1800 + (int)aff * 12, layered ? 700 : 500, 150, 100, Colors.Orange, layered);
                SetWindowDisplayAffinity(h, aff);
                Console.WriteLine($"{h} {layered} {aff}");
            }
        Console.WriteLine("fin"); Console.Out.Flush();
        PumpFor(5000);
    }

    static void OtherProcess()
    {
        var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "cibles") { RedirectStandardOutput = true, UseShellExecute = false })!;
        Console.WriteLine("\n| Fenêtre d'un autre processus | Protection réelle | GetWindowDisplayAffinity |\n|---|---|---|");
        var lines = new List<string>();
        for (string? l; (l = p.StandardOutput.ReadLine()) != null && l != "fin";) lines.Add(l);
        Thread.Sleep(500);
        foreach (var l in lines)
        {
            var f = l.Split(' ');
            bool ok = GetWindowDisplayAffinity(nint.Parse(f[0]), out uint a); int err = Marshal.GetLastWin32Error();
            Console.WriteLine($"| {(f[1] == "True" ? "transparente" : "ordinaire")} | 0x{uint.Parse(f[2]):X2} | {(ok ? $"0x{a:X2}" : $"échec {err}")} |");
        }
        p.WaitForExit();
    }

    static void Black(int seconds)
    {
        var last = new Dictionary<nint, string>();
        for (var sw = Stopwatch.StartNew(); sw.Elapsed.TotalSeconds < seconds; Thread.Sleep(1500))
        {
            nint h = GetForegroundWindow();
            if (h == 0 || !GetWindowRect(h, out var r) || r.R - r.L < 400 || r.B - r.T < 300) continue;
            var s = Capture.Screens().FirstOrDefault(s => (r.L + r.R) / 2 >= s.X && (r.L + r.R) / 2 < s.X + s.W);
            if (s == null) continue;
            GetWindowThreadProcessId(h, out uint pid); string name = Process.GetProcessById((int)pid).ProcessName;
            GetWindowDisplayAffinity(h, out uint aff);
            // Centre de la fenêtre : la moitié de la largeur et de la hauteur, là où se trouve la vidéo.
            int cw = (r.R - r.L) / 2, ch = (r.B - r.T) / 2, cx = r.L + cw / 2, cy = r.T + ch / 2;
            Frame Center(bool wgc)
            {
                if (!wgc) return Capture.BitBlt(cx, cy, cw, ch);
                var f = Capture.Wgc(s); var px = new byte[cw * ch * 4];
                for (int y = 0; y < ch; y++) if (cy - s.Y + y is >= 0 and var sy && sy < f.H && cx >= s.X && cx - s.X + cw <= f.W) Buffer.BlockCopy(f.Px, (sy * f.W + cx - s.X) * 4, px, y * cw * 4, cw * 4);
                return new(cw, ch, px);
            }
            string Part(bool wgc)
            {
                var f1 = Center(wgc); Thread.Sleep(400); var f2 = Center(wgc); int black = 0, moved = 0, t = cw * ch;
                for (int i = 0; i < t * 4; i += 4)
                {
                    if ((f2.Px[i] | f2.Px[i + 1] | f2.Px[i + 2]) == 0) black++;
                    if (Math.Abs(f1.Px[i] - f2.Px[i]) + Math.Abs(f1.Px[i + 1] - f2.Px[i + 1]) + Math.Abs(f1.Px[i + 2] - f2.Px[i + 2]) > 6) moved++;
                }
                return $"noir {100L * black / t} %, en mouvement {100L * moved / t} %";
            }
            string line = $"{name}, protection 0x{aff:X2} | BitBlt : {Part(false)} | WGC : {Part(true)}";
            if (last.GetValueOrDefault(h) == line) continue;
            last[h] = line; Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32", SetLastError = true)] static extern bool SetWindowDisplayAffinity(nint h, uint a);
    [DllImport("user32", SetLastError = true)] static extern bool GetWindowDisplayAffinity(nint h, out uint a);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h, out uint pid);
}
