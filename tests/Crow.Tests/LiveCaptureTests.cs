using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Xunit;

namespace Crow.Tests;

/// <summary>Essais sur les vrais écrans, à lancer à la main : ils affichent une mire et exigent une session ouverte.
/// dotnet run --project tests/Crow.Tests -- -explicit only -showLiveOutput</summary>
public class LiveCaptureTests(ITestOutputHelper output)
{
    const int W = 200, H = 100;

    /// <summary>CAP-06 et CAP-10, plus une zone à cheval entre chaque paire d'écrans voisins.</summary>
    [Fact(Explicit = true)]
    public void Pattern_is_captured_exactly_on_every_display() => OnSta(() =>
    {
        using var capturer = new ScreenCapturer();
        var displays = Displays.All();
        var areas = displays.Select(d => new PixelRect(d.Bounds.X + 301, d.Bounds.Y + 203, W, H)).ToList();
        areas.AddRange(from a in displays from b in displays where a.Bounds.Right == b.Bounds.X select new PixelRect(b.Bounds.X - 77, Math.Max(a.Bounds.Y, b.Bounds.Y) + 500, W, H));
        var random = new Random(7);
        var patterns = areas.ConvertAll(_ => { var p = new byte[W * H * 4]; random.NextBytes(p); return p; });
        foreach (var d in displays) output.WriteLine($"{d}");

        // Une fenêtre à cheval sur deux échelles serait redimensionnée : un morceau de mire par écran.
        var windows = new List<nint>();
        for (int i = 0; i < areas.Count; i++)
            foreach (var d in displays)
                if (areas[i].Intersect(d.Bounds) is { IsEmpty: false } part) windows.Add(Show(part, areas[i], patterns[i]));
        Pump(500);
        var unplugged = new Display(1, "absent", new(9000, 0, 100, 100), 1, false, 1);
        using var desktop = capturer.Freeze([.. displays, unplugged]);
        using var fallback = new FrozenDesktop([.. displays.Select(d => new FrozenScreen(d))]);
        foreach (var screen in fallback.Screens) ScreenCapturer.BitBlt(screen);
        foreach (nint w in windows) DestroyWindow(w);

        Assert.Equal(displays, desktop.Screens.Select(s => s.Display)); // sans l'écran débranché
        Assert.Equal(0, Errors(desktop, "WGC", areas, patterns) + Errors(fallback, "BitBlt", areas, patterns));
    });

    int Errors(FrozenDesktop desktop, string method, List<PixelRect> areas, List<byte[]> patterns)
    {
        int errors = 0;
        for (int i = 0; i < areas.Count; i++)
        {
            var image = desktop.Crop(areas[i]);
            Assert.Equal((W, H), (image.PixelWidth, image.PixelHeight));
            var px = new byte[W * H * 4];
            image.CopyPixels(px, W * 4, 0);
            int wrong = Enumerable.Range(0, px.Length).Count(b => b % 4 != 3 && px[b] != patterns[i][b]);
            output.WriteLine($"{method}, zone {areas[i]} : {wrong} composante(s) fausse(s)");
            if (wrong > 0)
            {
                string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"crow-mire-{method}-{i}.png");
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
                using (var stream = System.IO.File.Create(file)) png.Save(stream);
                output.WriteLine(file);
            }
            errors += wrong;
        }
        return errors;
    }

    [Fact(Explicit = true)]
    public void Memory_does_not_grow_over_100_captures()
    {
        using var capturer = new ScreenCapturer();
        var times = new List<double>();
        long Private() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); using var p = Process.GetCurrentProcess(); return p.PrivateMemorySize64 >> 20; }
        long start = 0;
        for (int i = 0; i <= 100; i++)
        {
            var sw = Stopwatch.StartNew();
            using (var desktop = capturer.Freeze())
            {
                times.Add(sw.Elapsed.TotalMilliseconds);
                desktop.Crop(new(desktop.Bounds.X, desktop.Bounds.Y, 1920, 1080));
            }
            if (i == 10) start = Private();
            if (i % 10 == 0) { using var p = Process.GetCurrentProcess(); output.WriteLine($"{i} : {Private()} Mo, {p.HandleCount} handles"); }
            Thread.Sleep(50);
        }
        output.WriteLine($"Première {times[0]:F0} ms ; ensuite p50 {times.Skip(1).Order().ElementAt(49):F0}, p95 {times.Skip(1).Order().ElementAt(94):F0}");
        Assert.InRange(Private() - start, long.MinValue, 20);
    }

    static nint Show(PixelRect part, PixelRect area, byte[] pattern)
    {
        // Fenêtre Windows brute : WPF repeindrait par-dessus la mire.
        nint w = CreateWindowEx(0x08000088, "STATIC", "mire", 0x90000000, part.X, part.Y, part.Width, part.Height, 0, 0, 0, 0);
        SetWindowPos(w, -1, part.X, part.Y, part.Width, part.Height, 0x50);
        UpdateWindow(w); // Windows peint son fond maintenant, et non après la mire
        var header = new BitmapInfo { Size = 40, Width = W, Height = -H, Planes = 1, Bits = 32 };
        nint dc = GetDC(w);
        SetDIBitsToDevice(dc, area.X - part.X, area.Y - part.Y, W, H, 0, 0, 0, H, pattern, ref header, 0);
        _ = ReleaseDC(w, dc);
        return w;
    }

    static void Pump(int ms)
    {
        for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(5)) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    static void OnSta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XPels, YPels, Used, Important, Colors; }
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint CreateWindowEx(uint extended, string type, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32")] static extern bool UpdateWindow(nint window);
    [DllImport("user32")] static extern bool DestroyWindow(nint window);
    [DllImport("user32")] static extern nint GetDC(nint window);
    [DllImport("user32")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("gdi32")] static extern int SetDIBitsToDevice(nint dc, int x, int y, uint w, uint h, int sourceX, int sourceY, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);
}
