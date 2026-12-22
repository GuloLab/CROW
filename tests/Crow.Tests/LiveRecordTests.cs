using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Record;
using Vortice.MediaFoundation;
using Xunit;

namespace Crow.Tests;

/// <summary>Filme vraiment l'écran, sans rien y afficher ; à lancer à la main. Seules des mesures sont gardées, la vidéo est effacée.</summary>
public class LiveRecordTests(ITestOutputHelper output)
{
    /// <summary>REC-01 : durée. NFR-03 : images perdues.</summary>
    [Theory(Explicit = true)]
    [InlineData("principal", 60, true, 15)]
    [InlineData("principal", 60, false, 6)]
    [InlineData("gauche", 60, true, 5)]
    [InlineData("fenêtre", 30, true, 4)]
    [InlineData("tous", 30, true, 4)]
    [InlineData("minuscule", 60, true, 2)]
    [InlineData("minuscule", 60, false, 2)]
    public async Task Recording_has_the_right_length(string what, int fps, bool hardware, int seconds)
    {
        var all = Displays.All();
        var main = all.First(d => d.Bounds is { X: 0, Y: 0 });
        RecordTarget target = what switch
        {
            "principal" => new(main.Bounds),
            "gauche" => new(all.MinBy(d => d.Bounds.X)!.Bounds),
            "tous" => new(all.Aggregate(default(PixelRect), (r, d) => r.Union(d.Bounds))),
            "minuscule" => new(new(100, 100, 21, 13)),
            _ => WindowSnapshot.Take().First(w => w.Bounds.Width > 600 && !w.Protected) is var w ? new(w.Bounds, w.Handle) : default,
        };
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        try
        {
            var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var recorder = new Recorder(target, path, fps, VideoQuality.Normal, pointer: true, hardware);
            while (recorder.Elapsed == default && !recorder.Done.IsCompleted) await Task.Delay(1, TestContext.Current.CancellationToken);
            var watch = Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken);
            process.Refresh();
            var (used, memory) = (process.TotalProcessorTime - cpu, process.PrivateMemorySize64 >> 20);
            recorder.Stop();
            double wall = watch.Elapsed.TotalSeconds;
            var finish = Stopwatch.StartNew();
            var r = await recorder.Done;
            var (frames, end) = VideoFile.Length(path);
            output.WriteLine($"{what} {target.Zone.Width}×{target.Zone.Height}, {fps} images/s, carte graphique {r.Hardware} : filmé {wall:F2} s, vidéo {end / 1e7:F2} s, {frames} images, {r.Dropped} perdues ; processeur {100 * used.TotalSeconds / wall / Environment.ProcessorCount:F1} %, mémoire {memory} Mo ; fin en {finish.ElapsedMilliseconds} ms ; {new FileInfo(path).Length / 1e6:F1} Mo ; MP4 ordinaire {r.Ordinary}");
            Assert.Equal([path], Directory.GetFiles(folder));
            Assert.Equal(wall, end / 1e7, 0.2);
            Assert.True(r.Ordinary);
            Assert.Equal(hardware, r.Hardware);
            Assert.InRange(r.Dropped, 0, (r.Frames + r.Dropped) / 100);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [System.Runtime.InteropServices.DllImport("powrprof.dll")]
    static extern int CallNtPowerInformation(int level, nint input, uint inputSize, out uint state, uint size);

    /// <summary>Filmer sans toucher à rien ne laisse pas l'ordinateur s'endormir ni l'écran s'éteindre ; une pause, si.</summary>
    [Fact(Explicit = true)]
    public async Task Filming_keeps_the_computer_awake()
    {
        static bool Awake() { Assert.Equal(0, CallNtPowerInformation(16, 0, 0, out uint state, 4)); return (state & 3) == 3; } // ce que demandent tous les programmes réunis
        static async Task Until(bool awake) { for (int i = 0; Awake() != awake; i++) { Assert.True(i < 100, $"veille retenue : {!awake}"); await Task.Delay(50, TestContext.Current.CancellationToken); } }
        Assert.SkipWhen(Awake(), "Un autre programme empêche déjà la veille.");
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName;
        try
        {
            var recorder = new Recorder(new(new(100, 100, 21, 13)), Path.Combine(folder, "essai.mp4"), 30, VideoQuality.Light, pointer: false);
            await Until(true);
            recorder.Pause();
            await Until(false);
            recorder.Resume();
            await Until(true);
            recorder.Stop();
            await recorder.Done;
            await Until(false);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>Mêmes pixels qu'une photo prise au même moment : place, échelle et couleurs, écran HDR compris.</summary>
    [Theory(Explicit = true)]
    [InlineData("principal")]
    [InlineData("gauche")]
    [InlineData("à cheval")]
    [InlineData("fenêtre")]
    public async Task Recording_matches_a_still_image(string what)
    {
        var all = Displays.All();
        var main = all.First(d => d.Bounds is { X: 0, Y: 0 }).Bounds;
        RecordTarget target = what switch
        {
            "principal" => new(main),
            "gauche" => new(all.MinBy(d => d.Bounds.X)!.Bounds),
            "à cheval" => new(new(main.X - 501, 300, 1001, 601)),
            _ => WindowSnapshot.Take().First(w => w.Bounds is { Width: > 600, Height: > 400 } && main.Intersect(w.Bounds) == w.Bounds && !w.Protected) is var w ? new(w.Bounds, w.Handle) : default,
        };
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        try
        {
            var recorder = new Recorder(target, path, 30, VideoQuality.High, pointer: false);
            while (recorder.Elapsed == default) await Task.Delay(1, TestContext.Current.CancellationToken);
            await Task.Delay(700, TestContext.Current.CancellationToken);
            using var capturer = new ScreenCapturer();
            int at = (int)(recorder.Elapsed.TotalSeconds * 30);
            using var still = capturer.Freeze();
            await Task.Delay(300, TestContext.Current.CancellationToken);
            recorder.Stop();
            await recorder.Done;
            var (luma, pitch) = Luma(path, at);
            var image = still.Crop(target.Zone);
            var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
            image.CopyPixels(pixels, image.PixelWidth * 4, 0);
            var gaps = new int[256];
            int w = target.Zone.Width & ~1, h = target.Zone.Height & ~1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = (y * image.PixelWidth + x) * 4;
                    gaps[(int)Math.Abs(luma[y * pitch + x] - (16 + 219 * (0.0722 * pixels[p] + 0.7152 * pixels[p + 1] + 0.2126 * pixels[p + 2]) / 255))]++;
                }
            double close = 100.0 * gaps.Take(5).Sum() / gaps.Sum(), far = 100.0 * gaps.Skip(20).Sum() / gaps.Sum();
            output.WriteLine($"{what} {target.Zone.Width}×{target.Zone.Height} : {close:F1} % des pixels à moins de 5 niveaux sur 255, {far:F2} % à plus de 20");
            Assert.InRange(close, 90, 100);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>OVL-06 et OVL-07 : clic et raccourci simulés, retrouvés à leur place, sans perdre d'images.</summary>
    [Fact(Explicit = true)]
    public async Task Marks_are_in_the_video()
    {
        var main = Displays.All().First(d => d.Bounds is { X: 0, Y: 0 });
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        try
        {
            Recorder? recorder = null;
            bool Between(double from, double to) => recorder?.Elapsed.TotalSeconds is { } t && t >= from && t < to;
            var source = new InputSource(k => (k switch
            {
                Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_CONTROL => Between(0.8, 1.5),
                Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_C => Between(1, 1.4),
                Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_LBUTTON => Between(2, 2.5),
                _ => false,
            }, false), () => (main.Bounds.Width / 2, main.Bounds.Height / 2));
            var process = Process.GetCurrentProcess();
            recorder = new Recorder(new(main.Bounds), path, 60, VideoQuality.High, pointer: true, marks: new(true, true, source));
            while (recorder.Elapsed == default && !recorder.Done.IsCompleted) await Task.Delay(1, TestContext.Current.CancellationToken);
            var cpu = process.TotalProcessorTime;
            await Task.Delay(4000, TestContext.Current.CancellationToken);
            process.Refresh();
            var used = process.TotalProcessorTime - cpu;
            recorder.Stop();
            var r = await recorder.Done;
            var (with, pitch) = Luma(path, 75);
            var (after, _) = Luma(path, 170);
            int rows = with.Length / pitch, bottom = (int)(rows * 0.026 * 1.4);
            // Dans l'étiquette, tout près de son bord bas : fond presque noir. Plus haut : texte clair.
            byte[] edge = [.. Enumerable.Range(-20, 41).Select(i => with[(rows - bottom - 6) * pitch + pitch / 2 + i])];
            byte text = Enumerable.Range(0, 40).SelectMany(y => Enumerable.Range(-60, 120).Select(x => with[(rows - bottom - 10 - y) * pitch + pitch / 2 + x])).Max();
            output.WriteLine($"{pitch}×{rows} : fond {edge.Min()} à {edge.Max()}, texte {text}, ensuite {after[(rows - bottom - 6) * pitch + pitch / 2]} ; {r.Frames} images, {r.Dropped} perdues ; processeur {100 * used.TotalSeconds / 4 / Environment.ProcessorCount:F1} %");
            Assert.True(edge.Max() < 70);
            Assert.True(text > 180);
            Assert.InRange(r.Dropped, 0, r.Frames / 100);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>OVL-05, avec une image simulée : aucune webcam ne s'allume.</summary>
    [Fact(Explicit = true)]
    public Task Simulated_webcam_is_in_the_video() => FilmWebcam(real: false);

    /// <summary>OVL-05. Allume la webcam quelques secondes : seules des mesures en sont gardées, ni image ni vidéo.</summary>
    [Fact(Explicit = true)]
    public Task Real_webcam_turns_on() => FilmWebcam(real: true);

    async Task FilmWebcam(bool real)
    {
        var main = Displays.All().First(d => d.Bounds is { X: 0, Y: 0 }).Bounds;
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        var watch = Stopwatch.StartNew();
        using var camera = real ? new Webcam(null) : new Webcam();
        try
        {
            int seen = 0, count = 0;
            (int W, int H) size = default;
            void Count() { if (camera.Read(ref seen, (_, w, h) => size = (w, h))) count++; }
            if (!real) camera.Put(1280, 720, p => Array.Fill(p, (byte)255));
            while (count == 0 && watch.ElapsedMilliseconds < 10000) { await Task.Delay(5, TestContext.Current.CancellationToken); Count(); }
            output.WriteLine($"première image après {watch.ElapsedMilliseconds} ms, {size.W}×{size.H}, introuvable {camera.Missing}");
            Assert.Equal(1, count);
            var look = new WebcamLook();
            var recorder = new Recorder(new(main), path, 60, VideoQuality.High, pointer: false, camera: camera, look: look);
            while (recorder.Elapsed == default && !recorder.Done.IsCompleted) await Task.Delay(1, TestContext.Current.CancellationToken);
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            for (count = 0; recorder.Elapsed.TotalSeconds < 4;) { Count(); await Task.Delay(5, TestContext.Current.CancellationToken); }
            double used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / 4 / Environment.ProcessorCount;
            recorder.Stop();
            var r = await recorder.Done;
            Assert.True(camera.IsClosed);
            var (luma, pitch) = Luma(path, 120);
            var place = look.PlaceIn(main);
            int rim = luma[(place.Y + 3) * pitch + place.X + place.Width / 2], center = luma[(place.Y + place.Height / 2) * pitch + place.X + place.Width / 2];
            output.WriteLine($"{count / 4.0:F1} images de webcam par seconde ; vidéo {r.Frames} images, {r.Dropped} perdues ; processeur {100 * used:F1} % ; liseré {rim}");
            Assert.InRange(rim, 215, 235);
            if (!real) Assert.InRange(center, 230, 238);
            Assert.InRange(r.Dropped, 0, r.Frames / 100);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    static unsafe (byte[] Luma, int Pitch) Luma(string path, int index)
    {
        using var reader = Mf.Reader(path);
        using (var type = Mf.Type())
        {
            type.Set(Mf.Major, Mf.Video);
            type.Set(Mf.Sub, Mf.Nv12);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }
        for (int n = 0; ; n++)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out _, out _);
            if (n < index) continue;
            using var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
            ulong size = current.GetUInt64(Mf.FrameSize);
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out nint data, out _, out _);
            byte[] luma = new Span<byte>((void*)data, (int)(size >> 32) * (int)(uint)size).ToArray();
            buffer.Unlock();
            return (luma, (int)(size >> 32));
        }
    }

    /// <summary>La vidéo garde sa taille, la fenêtre y est centrée entre deux bandes ; la fermer termine l'enregistrement. Elle ne dépasse que d'un pixel, dans un coin : à calque, elle est dessinée en entier malgré cela.</summary>
    [Fact(Explicit = true)]
    public void Window_can_shrink_then_close() => OnSta(() =>
    {
        var corner = Displays.All().MaxBy(d => d.Bounds.Right)!.Bounds;
        var window = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = corner.Right - 1, Top = corner.Bottom - 1, Width = 640, Height = 400, Background = Brushes.White };
        window.Show();
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        try
        {
            var recorder = new Recorder(new(new(0, 0, 640, 400), new WindowInteropHelper(window).Handle), path, 30, VideoQuality.Normal, pointer: false);
            Pump(() => recorder.Elapsed > TimeSpan.FromSeconds(0.5));
            (window.Width, window.Height) = (400, 200);
            Pump(() => recorder.Elapsed > TimeSpan.FromSeconds(1.2));
            window.Close();
            Pump(() => recorder.Done.IsCompleted);
            output.WriteLine(recorder.Done.Result.ToString());
            foreach (var (frame, black, white) in new[] { (10, 0, 5), (32, 60, 130) })
            {
                var (luma, pitch) = Luma(path, frame);
                output.WriteLine($"image {frame} : " + string.Join(" ", new[] { 5, 60, 130, 320, 500, 635 }.Select(x => luma[200 * pitch + x])));
                if (black > 0) Assert.InRange(luma[200 * pitch + black], 14, 20);
                Assert.InRange(luma[200 * pitch + white], 230, 238);
                if (black == 0) Assert.All(Enumerable.Range(0, 640), x => Assert.InRange(luma[x], 230, 238)); // le cadre de Windows n'est pas filmé
                Assert.InRange(luma[200 * pitch + 320], 230, 238);
            }
        }
        finally { window.Close(); Directory.Delete(folder, recursive: true); }
    });

    /// <summary>OVL-04 : un trait tracé en cours de route est dans la vidéo de la fenêtre, à sa place, puis disparaît avec le dessin. Les deux fenêtres ne dépassent que d'un pixel, dans un coin.</summary>
    [Fact(Explicit = true)]
    public void Live_drawing_is_in_the_video_of_a_window() => OnSta(() =>
    {
        var corner = Displays.All().MaxBy(d => d.Bounds.Right)!;
        int x = corner.Bounds.Right - 1, y = corner.Bounds.Bottom - 1;
        var window = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = x / corner.Scale, Top = y / corner.Scale, Width = 640, Height = 400, Background = Brushes.White };
        window.Show();
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        Overlay.DrawWindow? drawing = null;
        try
        {
            var recorder = new Recorder(new(new(0, 0, 640, 400), new WindowInteropHelper(window).Handle), path, 60, VideoQuality.High, pointer: false);
            Pump(() => recorder.Elapsed > TimeSpan.FromSeconds(0.5));
            drawing = new(corner with { Bounds = new(x, y, 1000, 700), Scale = 1 });
            drawing.Paint(System.Windows.Media.Color.FromRgb(0x15, 0x18, 0x1E), 12);
            var session = (Write.EditorSession)typeof(Overlay.DrawWindow).GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(drawing)!;
            session.Tool = Write.Tool.Line;
            session.Press(new(100, 200), 10);
            session.MoveTo(new(500, 200), false);
            session.Release();
            session.Tool = Write.Tool.Highlighter; // ambre, 28 de large
            session.Press(new(100, 300), 10);
            session.MoveTo(new(500, 300), false);
            session.Release();
            typeof(Overlay.DrawWindow).GetMethod("Refresh", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(drawing, null);
            Pump(() => recorder.Elapsed > TimeSpan.FromSeconds(2));
            drawing.Close();
            Pump(() => recorder.Elapsed > TimeSpan.FromSeconds(3));
            recorder.Stop();
            Pump(() => recorder.Done.IsCompleted);
            var r = recorder.Done.Result;
            var (during, pitch) = Luma(path, 110);
            var (after, _) = Luma(path, 170);
            output.WriteLine($"{r.Frames} images, {r.Dropped} perdues ; colonne 300 : " + string.Join(" ", Enumerable.Range(190, 20).Select(i => during[i * pitch + 300])) + $" ; surligneur {during[300 * pitch + 300]}, hors du trait {during[100 * pitch + 300]}, {during[200 * pitch + 560]} ; ensuite {after[200 * pitch + 300]}");
            Assert.InRange(during[200 * pitch + 300], 30, 42); // encre : 16 + 219 × 0,093 = 36
            Assert.InRange(during[192 * pitch + 300], 228, 238);
            Assert.InRange(during[207 * pitch + 300], 228, 238);
            Assert.InRange(during[300 * pitch + 300], 205, 214); // ambre à 40 % sur blanc : 209
            Assert.InRange(during[200 * pitch + 560], 228, 238); // le dessin vide ne voile rien
            Assert.InRange(after[200 * pitch + 300], 230, 238);
            Assert.InRange(r.Dropped, 0, 6);
        }
        finally { drawing?.Close(); window.Close(); Directory.Delete(folder, recursive: true); }
    });

    /// <summary>CAP-17 : fenêtre prise en entier alors qu'un seul de ses pixels est à l'écran, et coins restés transparents.</summary>
    [Fact(Explicit = true)]
    public void Live_window_is_taken_whole() => OnSta(() =>
    {
        var corner = Displays.All().MaxBy(d => d.Bounds.Right)!;
        var window = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = (corner.Bounds.Right - 1) / corner.Scale, Top = (corner.Bounds.Bottom - 1) / corner.Scale, Width = 640, Height = 400, Background = Brushes.Transparent, Content = new System.Windows.Controls.Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2B, 0x6C, 0xB0)), CornerRadius = new(20) } };
        window.Show();
        try
        {
            Pump(() => window.IsLoaded);
            using var capturer = new ScreenCapturer();
            nint handle = new WindowInteropHelper(window).Handle;
            var shot = Task.Run(() => capturer.Shoot(handle));
            Pump(() => shot.IsCompleted);
            var image = shot.Result;
            uint At(int x, int y) { var p = new uint[1]; image.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0); return p[0]; }
            output.WriteLine($"{image.PixelWidth} × {image.PixelHeight}, centre {At(320, 200):X}, coin {At(0, 0):X}, bord du coin {string.Join(" ", Enumerable.Range(0, 12).Select(i => At(i, 5).ToString("X8")))}");
            Assert.Equal((640, 400), (image.PixelWidth, image.PixelHeight));
            for (int c = 0; c < 24; c += 8) Assert.InRange((int)(At(320, 200) >> c & 0xFF) - (int)(0x2B6CB0 >> c & 0xFF), -3, 3);
            Assert.Equal(0u, At(0, 0) >> 24);
            Assert.Equal(0u, At(639, 399) >> 24);
        }
        finally { window.Close(); }
    });

    static void Pump(Func<bool> until)
    {
        for (var patience = Stopwatch.StartNew(); !until(); Thread.Sleep(5))
        {
            Assert.InRange(patience.Elapsed.TotalSeconds, 0, 10);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }
    }

    static void OnSta(Action run)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { run(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }
}
