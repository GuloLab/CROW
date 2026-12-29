using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Record;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Vortice.MediaFoundation;
using Xunit;
using VideoFormat = Crow.Record.VideoFormat;
using VideoInfo = Crow.Record.VideoInfo;

namespace Crow.Tests;

/// <summary>REC-08, REC-09 et REC-12 : vidéos dont chaque image porte son numéro, découpées puis relues.</summary>
public sealed class VideoExportTests(ITestOutputHelper output) : IDisposable
{
    const int Cell = 24;
    readonly string folder = Directory.CreateTempSubdirectory("crow-video-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>Un fichier piégé peut annoncer une image plus grande que celle qu'il contient.</summary>
    [Theory]
    [InlineData(640 * 360 * 3 / 2, 640, 360, true)]
    [InlineData(640 * 368 * 3 / 2, 640, 368, true)]
    [InlineData(640 * 360 * 3 / 2 - 1, 640, 360, false)]
    [InlineData(320 * 180 * 3 / 2, 320, 180, false)]
    [InlineData(int.MaxValue, 639, 360, false)]
    [InlineData(int.MaxValue, 640, 359, false)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, false)]
    [InlineData(int.MaxValue, -640, 360, false)]
    public void Reads_only_inside_the_picture(int length, int pitch, int rows, bool fits) => Assert.Equal(fits, VideoExport.Fits(length, pitch, rows, 640, 360));

    /// <summary>Numéro en cases noires et blanches ; un bip de 10 ms toutes les dix images ; rouge en bas.</summary>
    /// <param name="lost">Image non écrite : la précédente est prolongée.</param>
    /// <param name="busy">Des carrés gris qui changent à chaque image, au milieu : de quoi occuper l'encodeur.</param>
    VideoInfo Film(int count, int fps, int width = 640, int height = 360, bool sound = true, int lost = -1, bool busy = false)
    {
        var dice = new Random(1);
        string path = Path.Combine(folder, "original.mp4");
        using var device = TestDevice.New(DeviceCreationFlags.VideoSupport);
        using var context = device.ImmediateContext.QueryInterface<ID3D11DeviceContext1>();
        using var file = new VideoFile(path, device, width, height, fps, VideoQuality.High, hardware: false, sound, fragmented: false);
        for (int n = 0; n < count; n++)
        {
            VideoFrame? frame;
            while ((frame = file.Next()) is null) Thread.Sleep(1);
            context.ClearRenderTargetView(frame.Luma, new(128 / 255f, 0, 0, 1));
            context.ClearRenderTargetView(frame.Chroma, new(128 / 255f, 128 / 255f, 0, 1));
            for (int b = 0; b < 10; b++) context.ClearView(frame.Luma, new Color4((n >> b & 1) != 0 ? 235 / 255f : 16 / 255f, 0, 0, 1), [new Vortice.RawRect(b * Cell, 0, (b + 1) * Cell, Cell)]);
            context.ClearView(frame.Luma, new Color4(63 / 255f, 0, 0, 1), [new Vortice.RawRect(0, height / 2, width, height)]);
            context.ClearView(frame.Chroma, new Color4(102 / 255f, 240 / 255f, 0, 1), [new Vortice.RawRect(0, height / 4, width / 2, height / 2)]);
            if (busy) for (int i = 0; i < 150; i++) { int x = dice.Next(width - 32), y = dice.Next(height / 4, height / 2 - 32); context.ClearView(frame.Luma, new Color4(dice.Next(16, 236) / 255f, 0, 0, 1), [new Vortice.RawRect(x, y, x + dice.Next(4, 32), y + dice.Next(4, 32))]); }
            if (n != lost) file.Write(frame, n);
            if (!sound) continue;
            var block = new float[SoundTrack.Rate / fps * 2];
            if (n % 10 == 0) for (int i = 0; i < SoundTrack.Rate / 100 * 2; i++) block[i] = 0.8f * MathF.Sin(i / 2 * 0.4f);
            file.WriteSound(block, (long)n * SoundTrack.Rate / fps);
        }
        file.Finish();
        return VideoInfo.Read(path);
    }

    [Fact]
    public async Task History_shows_a_picture_and_the_length()
    {
        var film = Film(45, 30, 640, 300);
        var (image, width, height, length) = await VideoPreview.Read(film.Path);
        Assert.Equal((640u, 300u, 1.5), (width, height, Math.Round(length.TotalSeconds, 1)));
        Assert.NotNull(image);
        Assert.Equal(640 / 300.0, (double)image.PixelWidth / image.PixelHeight, 0.05); // entière, et non rognée
        var pixel = new byte[4];
        new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(new(image.PixelWidth / 4, image.PixelHeight * 3 / 4, 1, 1), pixel, 4, 0);
        Assert.True(pixel[2] > 150 && pixel[1] < 90, $"{pixel[2]}, {pixel[1]}, {pixel[0]}"); // le rouge du bas

        string broken = Path.Combine(folder, "abîmée.mp4");
        File.WriteAllBytes(broken, new byte[5000]);
        Assert.Equal(default, await VideoPreview.Read(broken));
        Assert.Equal(default, await VideoPreview.Read(Path.Combine(folder, "absente.mp4")));
        using (File.Open(film.Path, FileMode.Open, FileAccess.Read, FileShare.None)) { } // Windows ne retient pas le fichier
    }

    static VideoExportOptions Mp4(bool hardware = true) => new() { Mode = RateMode.Bitrate, Megabits = 3, Encoder = hardware ? EncoderChoice.Auto : EncoderChoice.Software };
    static VideoExportOptions Gif(GifSize size, bool hardware = true) => VideoExport.Of(size) is var (width, fps) ? new() { Format = VideoFormat.Gif, GifWidth = width, GifFps = fps, Encoder = hardware ? EncoderChoice.Auto : EncoderChoice.Software } : null!;

    /// <param name="scale">Taille des images par rapport à celles de <see cref="Film"/>.</param>
    static unsafe List<(int Number, double Time)> Numbers(string path, double scale = 1)
    {
        using var reader = Mf.Reader(path);
        using (var type = Mf.Type())
        {
            type.Set(Mf.Major, Mf.Video);
            type.Set(Mf.Sub, Mf.Nv12);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }
        var found = new List<(int, double)>();
        for (int pitch = 0; ;)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
            if (sample is not null)
            {
                if (pitch == 0) { using var type = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream); pitch = (int)(type.GetUInt64(Mf.FrameSize) >> 32); }
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out _);
                found.Add((Enumerable.Range(0, 10).Sum(b => ((byte*)data)[pitch * (int)(Cell / 2 * scale) + (int)((b * Cell + Cell / 2) * scale)] > 127 ? 1 << b : 0), time / 1e7));
                buffer.Unlock();
            }
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) return found;
        }
    }

    static unsafe List<double> Beeps(string path)
    {
        using var reader = Mf.Reader(path);
        using (var type = Mf.Type())
        {
            type.Set(Mf.Major, Mf.Audio);
            type.Set(Mf.Sub, Mf.Float);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }
        var found = new List<double>();
        double quiet = -1;
        while (true)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
            if (sample is not null)
            {
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out int length);
                for (int i = 0; i < length / 8; i++)
                    if (Math.Abs(((float*)data)[i * 2]) > 0.3f)
                    {
                        double at = time / 1e7 + (double)i / SoundTrack.Rate;
                        if (at - quiet > 0.05) found.Add(at);
                        quiet = at;
                    }
                buffer.Unlock();
            }
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) return found;
        }
    }

    [Theory]
    [InlineData(60, 640, 360, true)]
    [InlineData(30, 640, 360, false)]
    [InlineData(60, 1398, 502, true)]
    [InlineData(60, 1398, 502, false)]
    public void Cut_keeps_exactly_the_chosen_images_and_their_sound(int fps, int width, int height, bool hardware)
    {
        var video = Film(400, fps, width, height);
        Assert.Equal((width, height, fps, 400, true), (video.Width, video.Height, video.Fps, video.Frames, video.HasSound));
        byte[] original = File.ReadAllBytes(video.Path);
        var cut = new VideoCut(400).MoveStart(37).MoveEnd(351).Remove(new(133, 187)).Remove(new(200, 201));
        string path = Path.Combine(folder, "coupée.mp4");
        double progress = 0;
        VideoExport.To(video, cut, path, Mp4(hardware), p => { Assert.True(p >= progress); progress = p; }, TestContext.Current.CancellationToken);

        Assert.Equal(1, progress);
        Assert.Equal(original, File.ReadAllBytes(video.Path));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        int[] kept = [.. cut.Kept.SelectMany(r => Enumerable.Range(r.From, r.Count))];
        var seen = Numbers(path);
        Assert.Equal(kept, seen.Select(s => s.Number));
        for (int i = 0; i < kept.Length; i++) Assert.Equal((double)i / fps, seen[i].Time, 0.001);
        var tracks = VideoFile.Measure(path);
        Assert.Equal((double)kept.Length / fps, tracks[0].End / 1e7, 0.001);
        Assert.Equal((double)kept.Length / fps, tracks[1].End / 1e7, 0.025); // un bloc d'AAC dure 21 ms

        double[] expected = [.. kept.Index().Where(k => k.Item % 10 == 0).Select(k => (double)k.Index / fps)];
        var beeps = Beeps(path);
        double worst = expected.Zip(beeps).Max(p => Math.Abs(p.First - p.Second));
        output.WriteLine($"{kept.Length} images, {beeps.Count} bips, écart {worst * 1000:F2} ms");
        Assert.Equal(expected.Length, beeps.Count);
        Assert.InRange(worst, 0, 0.002);
    }

    static string CodecOf(string path)
    {
        using var reader = Mf.Reader(path);
        using var type = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0);
        return System.Text.Encoding.ASCII.GetString(type.GetGUID(Mf.Sub).ToByteArray()[..4]);
    }

    /// <summary>Plus petite, moins rapide, dans chaque codec que cet ordinateur sait écrire : les bonnes images, à leur heure, avec leur son.</summary>
    [Theory]
    [InlineData(VideoFormat.H264, true, "H264")]
    [InlineData(VideoFormat.H264, false, "H264")]
    [InlineData(VideoFormat.Hevc, true, "HEVC")]
    [InlineData(VideoFormat.Hevc, false, "HEVC")]
    [InlineData(VideoFormat.Av1, true, "AV01")]
    [InlineData(VideoFormat.Av1, false, "AV01")]
    public void Every_codec_writes_the_asked_size_rate_and_sound(VideoFormat format, bool hardware, string codec)
    {
        Assert.SkipUnless(VideoExport.Works(format, hardware), "Pas d'encodeur ici");
        var video = Film(400, 60, 1280, 720);
        var cut = new VideoCut(400).MoveStart(40).Remove(new(100, 160));
        foreach (var mode in Enum.GetValues<RateMode>())
        {
            string path = Path.Combine(folder, $"{mode}.mp4");
            VideoExport.To(video, cut, path, new() { Format = format, Mode = mode, Megabits = 3, Megabytes = 2, Height = 480, Fps = 30, SoundRate = 128, Encoder = hardware ? EncoderChoice.Hardware : EncoderChoice.Software }, _ => { }, TestContext.Current.CancellationToken);
            var written = VideoInfo.Read(path);
            output.WriteLine($"{mode} : {new FileInfo(path).Length / 1000} Ko");
            Assert.Equal((codec, 854, 480, 30, 150, true), (CodecOf(path), written.Width, written.Height, written.Fps, written.Frames, written.HasSound));
            int[] kept = [.. cut.Kept.SelectMany(r => Enumerable.Range(r.From, r.Count))];
            var seen = Numbers(path, 480 / 720.0);
            Assert.Equal(kept.Where((_, i) => i % 2 == 0), seen.Select(s => s.Number));
            Assert.All(seen.Index(), s => Assert.Equal(s.Index / 30.0, s.Item.Time, 0.001));
            Assert.Equal(5, VideoFile.Measure(path)[1].End / 1e7, 0.025);
        }
    }

    [Fact]
    public void Sound_alone_and_picture_alone()
    {
        var video = Film(300, 30);
        var cut = new VideoCut(300).MoveStart(25);
        string sound = Path.Combine(folder, "son.m4a"), mute = Path.Combine(folder, "muette.mp4");
        double progress = 0;
        VideoExport.To(video, cut, sound, new() { Format = VideoFormat.Sound, SoundRate = 96 }, p => progress = p, TestContext.Current.CancellationToken);
        Assert.Equal(1, progress);
        Assert.Equal(27, Beeps(sound).Count);
        Assert.InRange(new FileInfo(sound).Length, 90_000, 125_000); // 9,2 s à 96 kbit/s
        VideoExport.To(video, cut, mute, new() { Sound = false }, _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal((275, false), VideoInfo.Read(mute) is var v ? (v.Frames, v.HasSound) : default);
    }

    /// <summary>Réduite par la carte graphique, l'image garde ses couleurs et sa moyenne.</summary>
    [Fact]
    public void A_smaller_picture_keeps_its_colors()
    {
        var video = Film(30, 30, 1398, 502, sound: false);
        string path = Path.Combine(folder, "a.gif"), small = Path.Combine(folder, "petite.mp4");
        VideoExport.To(video, new(30), small, new() { Width = 400, Quality = 100 }, _ => { }, TestContext.Current.CancellationToken);
        var written = VideoInfo.Read(small);
        Assert.Equal((400, 144), (written.Width, written.Height));
        VideoExport.To(written, new(30), path, new() { Format = VideoFormat.Gif, GifWidth = 400, GifLoop = false }, _ => { }, TestContext.Current.CancellationToken);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal(-1, bytes.AsSpan().IndexOf("NETSCAPE"u8)); // une seule lecture
        var (width, _, frames) = Decode(bytes);
        uint red = frames[0].Pixels[110 * width + 300], gray = frames[0].Pixels[50 * width + 300];
        Assert.True((red >> 16 & 0xFF) > 240 && (red >> 8 & 0xFF) < 18 && (red & 0xFF) < 18, $"{red:X}");
        Assert.True(Math.Abs((int)(gray & 0xFF) - 130) < 6, $"{gray:X}");
    }

    [Theory]
    [InlineData(VideoFormat.H264, true)]
    [InlineData(VideoFormat.H264, false)]
    [InlineData(VideoFormat.Hevc, true)]
    [InlineData(VideoFormat.Av1, true)]
    public void Size_is_foreseen_and_never_exceeded(VideoFormat format, bool hardware)
    {
        Assert.SkipUnless(VideoExport.Works(format, hardware), "Pas d'encodeur ici");
        var video = Film(450, 30, 1280, 720, busy: true);
        var cut = new VideoCut(450).Remove(new(150, 180));
        string path = Path.Combine(folder, "a.mp4");
        long Weigh(VideoExportOptions o)
        {
            o = o with { Format = format, Encoder = hardware ? EncoderChoice.Hardware : EncoderChoice.Software };
            var watch = Stopwatch.StartNew();
            long foreseen = VideoExport.Estimate(video, cut, o, TestContext.Current.CancellationToken), took = watch.ElapsedMilliseconds;
            VideoExport.To(video, cut, path, o, _ => { }, TestContext.Current.CancellationToken);
            long real = new FileInfo(path).Length;
            File.Delete(path);
            output.WriteLine($"{o.Mode} {(o.Mode == RateMode.Quality ? o.Quality : o.Mode == RateMode.Bitrate ? o.Megabits : o.Megabytes)} : {real / 1000} Ko, prévu {foreseen / 1000} en {took} ms, export {watch.ElapsedMilliseconds - took} ms");
            if (o.Mode != RateMode.Size) Assert.InRange((double)foreseen / real, 0.85, 1.15);
            return real;
        }
        long low = Weigh(new() { Quality = 30 }), middle = Weigh(new() { Quality = 60 }), high = Weigh(new() { Quality = 90 });
        Assert.True(low * 1.1 < middle && middle * 1.1 < high);
        const double Asked = 14 * (1_000_000 + 192_000) / 8; // 14 secondes, son compris
        Assert.InRange(Weigh(new() { Mode = RateMode.Bitrate, Megabits = 1 }), Asked * 0.8, Asked * 1.15);
        var small = new VideoExportOptions { Mode = RateMode.Size, Megabytes = 1 };
        try { Assert.InRange(Weigh(small), 600_000, 1_000_000); Assert.True(hardware); return; }
        catch (ArgumentException) { }
        // L'encodeur de Windows, ou H.264 chez Intel (1,18 Mo au moins), ne descend pas si bas pour cette image : mieux vaut le dire que d'écrire un fichier trop gros.
        Assert.Empty(Directory.GetFiles(folder, "a.*"));
        Assert.True(VideoExport.Estimate(video, cut, small with { Format = format, Encoder = hardware ? EncoderChoice.Hardware : EncoderChoice.Software }, TestContext.Current.CancellationToken) > (hardware ? 1_000_000 : 1_150_000));
        Assert.InRange(Weigh(small with { Megabytes = 2 }), 1_200_000, 2_000_000);
    }

    /// <summary>La fenêtre d'export essaie les encodeurs pendant qu'elle prévoit la taille : le pilote Intel faisait alors planter tout le programme.</summary>
    [Fact]
    public void Several_encoders_open_and_close_together()
    {
        static void Try(VideoFormat format) { try { VideoExport.Try(format, hardware: true); } catch (Exception e) when (e is NotSupportedException or SharpGen.Runtime.SharpGenException) { } } // pas d'encodeur ici
        for (int i = 0; i < 4; i++) Parallel.Invoke(() => { Try(VideoFormat.H264); Try(VideoFormat.Hevc); Try(VideoFormat.Av1); }, () => { Thread.Sleep(i * 60); Try(VideoFormat.Av1); Try(VideoFormat.H264); });
    }

    [Fact]
    public void Size_of_a_long_gif_is_foreseen()
    {
        var video = Film(600, 30, 640, 360, sound: false, busy: true);
        string path = Path.Combine(folder, "a.gif");
        long foreseen = VideoExport.Estimate(video, new(600), Gif(GifSize.Small), TestContext.Current.CancellationToken);
        VideoExport.To(video, new(600), path, Gif(GifSize.Small), _ => { }, TestContext.Current.CancellationToken);
        output.WriteLine($"{new FileInfo(path).Length / 1000} Ko, prévu {foreseen / 1000}");
        Assert.InRange((double)foreseen / new FileInfo(path).Length, 0.85, 1.15);
    }

    /// <summary>La fenêtre d'export interrompt un calcul à chaque réglage changé : retenu, le décodeur coûterait 90 ressources et 160 Mo à chaque fois.</summary>
    [Fact]
    public void An_interrupted_export_gives_everything_back()
    {
        var video = Film(60, 30);
        void Interrupt()
        {
            using var stop = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => VideoExport.To(video, new(60), Path.Combine(folder, "interrompu.gif"), Gif(GifSize.Small), p => { if (p > 0.3) stop.Cancel(); }, stop.Token));
        }
        static int Held() { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(300); using var me = Process.GetCurrentProcess(); return me.HandleCount; }
        Interrupt();
        int before = Held();
        for (int i = 0; i < 10; i++) Interrupt();
        int more = Held() - before;
        output.WriteLine($"{more} ressources de plus");
        Assert.True(more < 300, $"{more}"); // les autres essais en ouvrent aussi
    }

    /// <summary>L'image montrée est bien celle du repère, à l'arrêt comme en lecture.</summary>
    [Theory]
    [InlineData(60)]
    [InlineData(30)]
    public void Player_shows_the_image_asked_for(int fps)
    {
        var video = Film(400, fps);
        OnScreen(async () =>
        {
            using var player = new VideoPlayer(video) { IsMuted = true };
            int seen = -1, images = 0;
            player.Drawn += (p, w, h) => { images++; seen = NumberIn(p, w); };
            await player.Open();
            output.WriteLine($"ouverture {await Wait(() => seen == 0)} ms, image {seen}");
            var wrong = new List<string>();
            foreach (int ask in new[] { 0, 1, 2, 3, 119, 120, 121, 250, 399, 398, 57, 56, 55, 0 })
            {
                player.Seek(ask);
                int time = await Wait(() => seen == ask);
                await Task.Delay(30);
                await Wait(() => seen == ask); // une image de plus, venue entre-temps, est corrigée
                if (seen != ask) wrong.Add($"{ask} → {seen}");
                output.WriteLine($"{ask} : {seen}, {time} ms, position {player.Frame}");
            }
            Assert.Empty(wrong);
            for (int i = 0; i < 200; i++) player.Seek(i); // glissé à la souris
            output.WriteLine($"après 200 demandes : {await Wait(() => seen == 199)} ms, image {seen}");
            player.Seek(199); await Wait(() => !player.IsSeeking); // au même endroit
            Assert.Equal((199, false), (seen, player.IsSeeking));
            images = 0;
            player.Play();
            for (int i = 0; i < 5; i++) { await Task.Delay(300); output.WriteLine($"lecture : image {seen}, position {player.Frame}, {images} montrées"); }
            // À l'arrêt, la position devance l'image d'une ou deux. Le repère, lui, montre toujours la sienne : sur place, aux flèches, et au début.
            foreach (int start in new[] { 200, 100, 3 })
                foreach (int move in new[] { 0, 1, 2, -1, -start })
                {
                    player.Seek(start);
                    player.Play();
                    await Task.Delay(150);
                    player.Pause();
                    int position = player.Frame, ask = move == -start ? 0 : Math.Max(0, position + move);
                    player.Seek(ask);
                    int time = await Wait(() => seen == ask && !player.IsSeeking);
                    if ((seen, player.Frame) != (ask, ask)) wrong.Add($"pause à {position}, {ask} → {seen}, position {player.Frame}");
                    output.WriteLine($"pause à {position}, {ask} : {seen}, {time} ms");
                }
            Assert.Empty(wrong);
        });
    }

    /// <summary>Sans attendre l'image avant d'avancer, elle et l'avance se croisent sans cesse, comme parfois sur un ordinateur chargé : la suivante ne doit pas rester à l'écran.</summary>
    [Fact]
    public void Player_is_right_even_when_the_image_comes_late()
    {
        var video = Film(400, 30);
        OnScreen(async () =>
        {
            using var player = new VideoPlayer(video) { IsMuted = true, Patience = TimeSpan.Zero };
            int seen = -1;
            player.Drawn += (p, w, h) => seen = NumberIn(p, w);
            await player.Open();
            await Wait(() => seen == 0);
            var wrong = new List<string>();
            for (int round = 0; round < 8; round++)
                foreach (int ask in new[] { 1, 2, 3, 119, 120, 121, 250, 399, 398, 57, 56, 55, 0 })
                {
                    player.Seek(ask);
                    await Wait(() => seen == ask && !player.IsSeeking);
                    await Task.Delay(40); // une image de plus peut encore venir : elle est corrigée
                    await Wait(() => seen == ask && !player.IsSeeking);
                    if (seen != ask) wrong.Add($"{ask} → {seen}");
                }
            Assert.Empty(wrong);
        });
    }

    static int NumberIn(uint[] pixels, int width) => Enumerable.Range(0, 10).Sum(b => (pixels[Cell / 2 * width + b * Cell + Cell / 2] & 0xFF) > 127 ? 1 << b : 0);
    static async Task<int> Wait(Func<bool> ok) { var watch = Stopwatch.StartNew(); while (!ok() && watch.ElapsedMilliseconds < 3000) await Task.Delay(1); return (int)watch.ElapsedMilliseconds; }

    /// <summary>Sur un fil d'interface, sans rien montrer.</summary>
    static void OnScreen(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var run = test();
            run.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal), TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.Run();
            failure = run.Exception?.InnerException;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(60_000));
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    [Fact]
    public void A_lost_image_stays_replaced_by_the_one_before()
    {
        var video = Film(100, 30, sound: false, lost: 50);
        Assert.Equal((100, false), (video.Frames, video.HasSound));
        string path = Path.Combine(folder, "coupée.mp4");
        VideoExport.To(video, new VideoCut(100).MoveStart(50).MoveEnd(60), path, Mp4(), _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal([49, 51, 52, 53, 54, 55, 56, 57, 58, 59], Numbers(path).Select(n => n.Number));
        Assert.Equal((10, 3_333_333), VideoFile.Length(path) is var l ? (l.Frames, (int)l.End) : default);
    }

    [Fact]
    public void Cancelling_leaves_only_the_original()
    {
        var video = Film(200, 30);
        using var stop = new CancellationTokenSource();
        foreach (bool gif in new[] { false, true })
        {
            void Cancel(double p) { if (p > 0.3) stop.Cancel(); }
            Assert.Throws<OperationCanceledException>(() => VideoExport.To(video, new(200), Path.Combine(folder, gif ? "a.gif" : "a.mp4"), gif ? Gif(GifSize.Small) : Mp4(), Cancel, stop.Token));
            Assert.Equal([video.Path], Directory.GetFiles(folder));
        }
    }

    [Theory]
    [InlineData(GifSize.Small, true)]
    [InlineData(GifSize.Large, false)]
    public void Gif_shows_the_chosen_images_at_the_right_time(GifSize size, bool hardware)
    {
        var video = Film(300, 60, 960, 540, sound: false);
        var cut = new VideoCut(300).MoveStart(30).Remove(new(90, 150));
        string path = Path.Combine(folder, "a.gif");
        VideoExport.To(video, cut, path, Gif(size, hardware), _ => { }, TestContext.Current.CancellationToken);

        var (most, fps) = VideoExport.Of(size);
        int[] kept = [.. cut.Kept.SelectMany(r => Enumerable.Range(r.From, r.Count))];
        var (width, height, frames) = Decode(File.ReadAllBytes(path));
        output.WriteLine($"{width}×{height}, {frames.Count} images, {new FileInfo(path).Length / 1024} Ko");
        Assert.Equal((Math.Min(960, most), Math.Min(960, most) * 9 / 16), (width, height));
        Assert.Equal(kept.Length * 100 / 60, frames.Sum(f => f.Delay));
        int time = 0;
        foreach (var (pixels, delay) in frames)
        {
            double scale = width / 960.0;
            uint At(double x, double y) => pixels[(int)(y * scale) * width + (int)(x * scale)];
            int number = Enumerable.Range(0, 10).Sum(b => (At(b * Cell + Cell / 2, Cell / 2) & 0xFF) > 127 ? 1 << b : 0);
            Assert.Equal(kept[(int)Math.Round(time * fps / 100.0) * 60 / fps], number);
            uint red = At(600, 400), gray = At(600, 200);
            Assert.True((red >> 16 & 0xFF) > 245 && (red >> 8 & 0xFF) < 12 && (red & 0xFF) < 12, $"{red:X}");
            Assert.True(Math.Abs((int)(gray & 0xFF) - 130) < 6, $"{gray:X}");
            time += delay;
        }
    }

    [Fact]
    public void Gif_survives_noise_and_stillness()
    {
        var (w, h) = (301, 97);
        var dice = new Random(1);
        var noise = new uint[w * h];
        for (int i = 0; i < noise.Length; i++) noise[i] = 0xFF000000 | (uint)dice.Next(1 << 24);
        var photo = new uint[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) photo[y * w + x] = 0xFF000000 | (uint)(x * 255 / w) << 16 | (uint)(y * 255 / h) << 8 | (uint)((x + y) * 255 / (w + h));
        var memory = new MemoryStream();
        var gif = new GifWriter(memory, w, h);
        gif.Add(noise, 0); gif.Add(noise, 10); gif.Add(photo, 20); photo[0] ^= 0xFFFFFF; gif.Add(photo, 33); gif.Finish(50);
        var (width, height, frames) = Decode(memory.ToArray());
        Assert.Equal((w, h), (width, height));
        Assert.Equal([20, 13, 17], frames.Select(f => f.Delay)); // l'image inchangée prolonge la précédente
        Assert.Equal(photo[0], frames[2].Pixels[0]);
        double away = frames[1].Pixels.Zip(photo).Skip(1).Average(p => Math.Abs((int)(p.First >> 8 & 0xFF) - (int)(p.Second >> 8 & 0xFF)));
        output.WriteLine($"dégradé : écart moyen {away:F1} sur 255");
        Assert.InRange(away, 0, 5.5);
    }

    /// <summary>Relu par le décodeur de Windows, puis superposé comme le ferait un navigateur.</summary>
    static (int Width, int Height, List<(uint[] Pixels, int Delay)> Frames) Decode(byte[] gif)
    {
        var decoder = new GifBitmapDecoder(new MemoryStream(gif), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        int width = (ushort)decoder.Metadata.GetQuery("/logscrdesc/Width"), height = (ushort)decoder.Metadata.GetQuery("/logscrdesc/Height");
        var canvas = new uint[width * height];
        var frames = new List<(uint[], int)>();
        foreach (var f in decoder.Frames)
        {
            var m = (BitmapMetadata)f.Metadata;
            int left = (ushort)m.GetQuery("/imgdesc/Left"), top = (ushort)m.GetQuery("/imgdesc/Top");
            var part = new uint[f.PixelWidth * f.PixelHeight];
            new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0).CopyPixels(part, f.PixelWidth * 4, 0);
            for (int i = 0; i < part.Length; i++) if (part[i] >> 24 != 0) canvas[(top + i / f.PixelWidth) * width + left + i % f.PixelWidth] = part[i];
            frames.Add(((uint[])canvas.Clone(), (ushort)m.GetQuery("/grctlext/Delay")));
        }
        return (width, height, frames);
    }
}
