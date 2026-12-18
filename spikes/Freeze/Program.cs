// P-02 : figer tous les écrans assez vite et au pixel près. Prototype jetable.
//   mesure [n]   délai jusqu'à l'image visible, BitBlt et WGC, fenêtres cachées ou masquées par DWM
//   froid v      premier appui d'un processus neuf ; v = rien, périphérique, session, blanc, bitblt
//   mire         mire de 200 x 100 pixels physiques sur chaque écran, capturée et comparée
//   menu         menu contextuel et infobulle présents dans l'image figée
//   memoire      coût au repos des fenêtres prêtes
//   cible        fenêtre unie, à lancer en administrateur
//   admin        cherche la cible dans l'image figée
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class Program
{
    static readonly uint[] Marks = [0x2040E0, 0x30C050, 0xD06030]; // COLORREF (0xBBVVRR)

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var screens = Capture.Screens();
        foreach (var s in screens) Console.WriteLine($"{s.Name} ({s.X},{s.Y}) {s.W}x{s.H} échelle {s.Dpi * 100 / 96} % {s.Color}");
        if (args.Contains("logiciel")) { RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; Console.WriteLine("Rendu WPF logiciel"); }
        switch (args.FirstOrDefault())
        {
            case "mesure": Measure(screens, args.Length > 1 ? int.Parse(args[1]) : 50, args); return 0;
            case "froid": Cold(screens, args[1]); return 0;
            case "mire": return Pattern(screens);
            case "menu": return Menu(screens);
            case "memoire": Memory(screens, args); return 0;
            case "cible": Target(); return 0;
            case "admin": return Find(screens, 0x12, 0xF3, 0xE4, "fenêtre administrateur");
            default: Console.WriteLine("Usage : mesure [n] | mire | menu | memoire | cible | admin"); return 1;
        }
    }

    static void Pump(DispatcherPriority p = DispatcherPriority.Background) => Dispatcher.CurrentDispatcher.Invoke(() => { }, p);
    static void PumpFor(int ms) { for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(5)) Pump(); }

    class Overlay
    {
        public readonly Screen S; WriteableBitmap? Bmp; readonly Image img; readonly nint hwnd; readonly bool cloak, empty; readonly Window win;
        public Overlay(Screen s, bool cloak, Frame? now = null, bool empty = false)
        {
            S = s; this.cloak = cloak; this.empty = empty;
            img = new Image { Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            win = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Content = img, Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.Manual };
            hwnd = new WindowInteropHelper(win).EnsureHandle();
            N.SetWindowLongPtr(hwnd, -20, N.GetWindowLongPtr(hwnd, -20) | 0x08000000 | 0x80); // NOACTIVATE, TOOLWINDOW
            if (now != null)
            {
                Load(now);
                N.SetWindowPos(hwnd, -1, s.X, s.Y, s.W, s.H, 0x10);
                win.Show();
                return;
            }
            Cloak(true);
            N.SetWindowPos(hwnd, -1, s.X, s.Y, s.W, s.H, 0x10);
            win.Show();
            N.SetWindowPos(hwnd, -1, s.X, s.Y, s.W, s.H, 0x10); // après passage à l'échelle de l'écran
            PumpFor(300);
            if (!cloak) { N.ShowWindow(hwnd, 0); Cloak(false); }
        }
        void Cloak(bool on) { int v = on ? 1 : 0; N.DwmSetWindowAttribute(hwnd, 13, ref v, 4); }
        public void Load(Frame f)
        {
            if (Bmp == null) img.Source = Bmp = new WriteableBitmap(S.W, S.H, 96, 96, PixelFormats.Bgr32, null);
            if (empty) N.SetWindowPos(hwnd, -1, S.X, S.Y, S.W, S.H, 0x10);
            Bmp.WritePixels(new Int32Rect(0, 0, f.W, f.H), f.Px, f.W * 4, 0);
        }
        public void Show() { if (cloak) Cloak(false); else N.ShowWindow(hwnd, 8); }
        public void Hide()
        {
            if (cloak) Cloak(true); else N.ShowWindow(hwnd, 0);
            if (empty) { img.Source = Bmp = null; N.SetWindowPos(hwnd, -1, S.X, S.Y, 1, 1, 0x10); }
        }
        public void Close() => win.Close();
    }

    static void Measure(List<Screen> screens, int n, string[] args)
    {
        nint dc = N.GetDC(0);
        Console.WriteLine("\n| Capture | Fenêtres | À froid (ms) | Capture p50/p95 | Visible p50 | Visible p95 | Max | Pixels faux |\n|---|---|---|---|---|---|---|---|");
        foreach (string mode in args.Contains("vidées") ? new[] { "vidées, cachées", "vidées, DWM" } : ["cachées", "masquées DWM", "à la demande"])
            foreach (bool wgc in new[] { false, true })
            {
                bool cloak = mode.EndsWith("DWM"), empty = mode.StartsWith("vidées"), demand = mode == "à la demande";
                Capture.ResetWgc();
                var ov = demand ? [] : screens.Select(s => new Overlay(s, cloak, empty: empty)).ToList();
                var cap = new List<double>(); var vis = new List<double>(); double cold = 0; long wrong = -1;
                for (int i = 0; i <= n; i++)
                {
                    uint mark = Marks[i % Marks.Length];
                    var sw = Stopwatch.StartNew();
                    var frames = Capture.All(screens, wgc);
                    double tc = sw.Elapsed.TotalMilliseconds;
                    for (int k = 0; k < screens.Count; k++)
                    {
                        for (int y = 0; y < 6; y++) for (int x = 0; x < 6; x++)
                        {
                            int p = (y * frames[k].W + x) * 4;
                            frames[k].Px[p] = (byte)(mark >> 16); frames[k].Px[p + 1] = (byte)(mark >> 8); frames[k].Px[p + 2] = (byte)mark;
                        }
                        if (demand) ov.Add(new Overlay(screens[k], false, frames[k])); else ov[k].Load(frames[k]);
                    }
                    if (!demand) { Pump(DispatcherPriority.Render); ov.ForEach(o => o.Show()); }
                    bool all = false;
                    while (!all && sw.ElapsedMilliseconds < 3000) { Pump(); all = screens.All(s => N.GetPixel(dc, s.X + 2, s.Y + 2) == mark); }
                    double tv = all ? sw.Elapsed.TotalMilliseconds : double.PositiveInfinity;
                    if (i == 0) cold = tv; else { cap.Add(tc); vis.Add(tv); }
                    if (i == n) { PumpFor(60); wrong = screens.Select((s, k) => Diff(Capture.BitBlt(s.X, s.Y, s.W, s.H), frames[k])).Sum(); }
                    PumpFor(60);
                    if (demand) Close(ov); else ov.ForEach(o => o.Hide());
                    PumpFor(120);
                }
                ov.ForEach(o => o.Close());
                Console.WriteLine($"| {(wgc ? "WGC" : "BitBlt")} | {mode} | {cold:F0} | {P(cap, 50):F0} / {P(cap, 95):F0} | {P(vis, 50):F0} | {P(vis, 95):F0} | {vis.Max():F0} | {wrong} |");
            }
        N.ReleaseDC(0, dc);
    }
    static void Cold(List<Screen> screens, string variant)
    {
        nint dc = N.GetDC(0);
        var ov = screens.Select(s => new Overlay(s, false, empty: true)).ToList();
        ov.ForEach(o => o.Hide());
        var prep = Stopwatch.StartNew();
        if (variant is "périphérique" or "session") Capture.Prepare(screens, variant == "session");
        if (variant == "blanc") Capture.All(screens, true);
        long tp = prep.ElapsedMilliseconds;
        PumpFor(800);
        var sw = Stopwatch.StartNew();
        var frames = Capture.All(screens, variant != "bitblt");
        double tc = sw.Elapsed.TotalMilliseconds;
        for (int k = 0; k < ov.Count; k++)
        {
            for (int y = 0; y < 6; y++) for (int x = 0; x < 6; x++) { int p = (y * frames[k].W + x) * 4; frames[k].Px[p] = 0x20; frames[k].Px[p + 1] = 0x40; frames[k].Px[p + 2] = 0xE0; }
            ov[k].Load(frames[k]);
        }
        Pump(DispatcherPriority.Render);
        ov.ForEach(o => o.Show());
        while (sw.ElapsedMilliseconds < 3000 && !screens.All(s => N.GetPixel(dc, s.X + 2, s.Y + 2) == 0x2040E0)) Pump();
        Console.WriteLine($"FROID {variant} préparation={tp} capture={tc:F0} visible={sw.Elapsed.TotalMilliseconds:F0}");
    }

    static void Memory(List<Screen> screens, string[] args)
    {
        void Say(string t)
        {
            for (int i = 0; i < 3; i++) { GC.Collect(2, GCCollectionMode.Aggressive, true, true); GC.WaitForPendingFinalizers(); PumpFor(700); }
            using var p = Process.GetCurrentProcess();
            N.GetProcessMemoryInfo(p.Handle, out var m, System.Runtime.InteropServices.Marshal.SizeOf<N.PMC2>());
            Console.WriteLine($"| {t} | {m.PrivateWorkingSet >> 20} | {m.PrivateUsage >> 20} | {GC.GetTotalMemory(false) >> 20} |");
        }
        new Window { Width = 1, Height = 1, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None }.Show();
        Console.WriteLine("\n| Étape | Gestionnaire des tâches (Mo) | Réservé (Mo) | .NET (Mo) |\n|---|---|---|---|");
        Say("WPF seul");
        Capture.All(screens, true);
        Say("après une capture WGC, périphérique gardé");
        Capture.ResetWgc();
        Say("périphérique libéré");
        if (args.Contains("vidées"))
        {
            foreach (bool cloak in new[] { false, true })
            {
                var ov = Open(screens, cloak, true);
                Say($"fenêtres vidées, {(cloak ? "masquées DWM" : "cachées")}, au repos");
                Close(ov);
            }
            return;
        }
        for (int i = 0; i < 10; i++)
        {
            var f = Capture.All(screens, true);
            var ov = screens.Select((s, k) => new Overlay(s, false, f[k])).ToList();
            PumpFor(250); Close(ov); PumpFor(150);
        }
        Say("10 captures à la demande, fenêtres fermées");
        Capture.ResetWgc();
        Say("idem, périphérique libéré");
        foreach (bool cloak in new[] { false, true })
        {
            var ov = Open(screens, cloak);
            Say($"fenêtres {(cloak ? "masquées DWM" : "cachées")}, au repos");
            Close(ov);
            Capture.ResetWgc();
            Say("fenêtres fermées, périphérique libéré");
        }
    }
    static List<Overlay> Open(List<Screen> screens, bool cloak, bool empty = false)
    {
        var ov = screens.Select(s => new Overlay(s, cloak, empty: empty)).ToList();
        for (int i = 0; i < 10; i++)
        {
            var f = Capture.All(screens, true);
            for (int k = 0; k < ov.Count; k++) ov[k].Load(f[k]);
            ov.ForEach(o => o.Show()); PumpFor(150); ov.ForEach(o => o.Hide()); PumpFor(150);
        }
        return ov;
    }
    static void Close(List<Overlay> ov) { ov.ForEach(o => o.Close()); ov.Clear(); }
    static double P(List<double> v, int p) => v.Order().ElementAt(Math.Min(v.Count - 1, (int)Math.Ceiling(v.Count * p / 100.0) - 1));

    static long Diff(Frame a, Frame b)
    {
        long n = 0;
        for (int i = 0; i < a.Px.Length; i += 4) if (a.Px[i] != b.Px[i] || a.Px[i + 1] != b.Px[i + 1] || a.Px[i + 2] != b.Px[i + 2]) n++;
        return n;
    }
    static Frame Crop(Frame f, int x, int y, int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int r = 0; r < h; r++) Buffer.BlockCopy(f.Px, ((y + r) * f.W + x) * 4, px, r * w * 4, w * 4);
        return new(w, h, px);
    }

    static int Pattern(List<Screen> screens)
    {
        const int W = 200, H = 100;
        var rnd = new Random(7); var pat = new byte[W * H * 4]; rnd.NextBytes(pat);
        var bi = new N.BITMAPINFO { size = 40, width = W, height = -H, planes = 1, bits = 32 };
        var windows = new List<HwndSource>();
        foreach (var s in screens)
        {
            var src = new HwndSource(new HwndSourceParameters("mire") { WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000088, Width = W, Height = H, PositionX = s.X + 301, PositionY = s.Y + 203 });
            N.SetWindowPos(src.Handle, -1, s.X + 301, s.Y + 203, W, H, 0x50);
            windows.Add(src);
        }
        PumpFor(500);
        foreach (var w in windows) { nint dc = N.GetDC(w.Handle); N.SetDIBitsToDevice(dc, 0, 0, W, H, 0, 0, 0, H, pat, ref bi, 0); N.ReleaseDC(w.Handle, dc); }
        PumpFor(200);
        bool ok = true;
        Console.WriteLine("\n| Écran | Échelle | Méthode | Pixels faux sur 20000 |\n|---|---|---|---|");
        foreach (bool wgc in new[] { false, true })
        {
            var frames = Capture.All(screens, wgc);
            for (int i = 0; i < screens.Count; i++)
            {
                long d = Diff(Crop(frames[i], 301, 203, W, H), new(W, H, pat)); ok &= d == 0;
                Console.WriteLine($"| {screens[i].Name} | {screens[i].Dpi * 100 / 96} % | {(wgc ? "WGC" : "BitBlt")} | {d} |");
            }
        }
        windows.ForEach(w => w.Dispose());
        return ok ? 0 : 2;
    }

    static int Menu(List<Screen> screens)
    {
        var s = screens[0];
        var menu = new ContextMenu { Background = new SolidColorBrush(Color.FromRgb(0x12, 0xF3, 0xE4)), Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint, HorizontalOffset = s.X + 400, VerticalOffset = s.Y + 300 };
        for (int i = 0; i < 6; i++) menu.Items.Add(new MenuItem { Header = "Élément " + i, Background = menu.Background });
        var tip = new ToolTip { Content = "Infobulle d'essai", Background = new SolidColorBrush(Color.FromRgb(0xF4, 0x13, 0xE5)), Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint, HorizontalOffset = s.X + 800, VerticalOffset = s.Y + 300 };
        menu.IsOpen = true; tip.IsOpen = true;
        PumpFor(700);
        int r = Find(screens, 0x12, 0xF3, 0xE4, "menu contextuel") | Find(screens, 0xF4, 0x13, 0xE5, "infobulle");
        menu.IsOpen = tip.IsOpen = false;
        return r;
    }

    static int Find(List<Screen> screens, byte r, byte g, byte b, string what)
    {
        int rc = 0;
        foreach (bool wgc in new[] { false, true })
        {
            long n = Capture.All(screens, wgc).Sum(f => { long c = 0; for (int i = 0; i < f.Px.Length; i += 4) if (f.Px[i] == b && f.Px[i + 1] == g && f.Px[i + 2] == r) c++; return c; });
            Console.WriteLine($"{what}, {(wgc ? "WGC" : "BitBlt")} : {n} pixels {(n > 500 ? "PRÉSENT" : "ABSENT")}");
            if (n <= 500) rc = 2;
        }
        return rc;
    }

    static void Target()
    {
        new Window { Title = "Cible P-02, administrateur : " + Environment.IsPrivilegedProcess, Width = 500, Height = 300, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(Color.FromRgb(0x12, 0xF3, 0xE4)) }.Show();
        PumpFor(12000);
    }
}
