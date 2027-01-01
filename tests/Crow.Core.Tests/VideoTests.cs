using System.Collections.Concurrent;
using System.Diagnostics;
using Crow.Capture;
using Crow.Record;
using SkiaSharp;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Xunit;

namespace Crow.Tests;

/// <summary>Vidéo sous Linux, avec GStreamer : chaque image fabriquée porte son numéro, chaque bip son heure. Ni écran, ni son, ni webcam.</summary>
public sealed class VideoTests : IDisposable
{
    const int Cell = 24;
    readonly ITestOutputHelper output;
    readonly string folder = Directory.CreateTempSubdirectory("crow-video-").FullName;

    public VideoTests(ITestOutputHelper output)
    {
        this.output = output;
        Assert.SkipUnless(Gst.Missing == "", $"Manque : {Gst.Missing}");
        VideoPlayer.Speaker = "fakesink sync=true";
    }

    public void Dispose() { Webcam.Source = null; Directory.Delete(folder, recursive: true); }

    [Fact]
    public void A_chain_that_cannot_start_is_released()
    {
        var chain = new Chain("filesrc name=file ! fakesink").Set("file", "location", At("absent"));
        Assert.ThrowsAny<Exception>(() => chain.Play());
        Assert.True(chain.IsClosed);
        chain.Dispose(); // celui de l'appelant ne fait plus rien
    }

    static CancellationToken Stop => TestContext.Current.CancellationToken;
    string At(string name) => Path.Combine(folder, name);

    /// <summary>Numéro en cases noires et blanches, gris en haut, rouge en bas.</summary>
    static void Paint(SKCanvas canvas, int n, int width, int height)
    {
        canvas.Clear(new SKColor(130, 130, 130));
        using var paint = new SKPaint { Color = SKColors.Red };
        canvas.DrawRect(0, height / 2, width, height, paint);
        for (int b = 0; b < 10; b++) { paint.Color = (n >> b & 1) != 0 ? SKColors.White : SKColors.Black; canvas.DrawRect(b * Cell, 0, Cell, Cell, paint); }
    }

    static int NumberIn(ReadOnlySpan<uint> pixels, int width) { int n = 0; for (int b = 0; b < 10; b++) if ((pixels[Cell / 2 * width + b * Cell + Cell / 2] & 0xFF) > 127) n |= 1 << b; return n; }

    /// <summary>Un bip de 10 ms toutes les dix images, à partir de la sixième : les 21 premières millisecondes sont perdues.</summary>
    /// <param name="lost">Image non écrite : la précédente est prolongée.</param>
    string Film(int count, int fps, int width = 640, int height = 360, bool sound = true, int lost = -1, bool fragmented = false, bool hardware = false)
    {
        string path = At("original.mp4");
        using var file = VideoFile.Open(path, width, height, fps, VideoQuality.High, hardware, sound, fragmented);
        output.WriteLine($"carte graphique : {file.Hardware}");
        using var frame = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(frame);
        for (int n = 0; n < count; n++)
        {
            while (!file.Takes()) Thread.Sleep(1);
            Paint(canvas, n, width, height);
            if (n != lost) file.Write(frame.GetPixelSpan(), n);
            if (!sound) continue;
            var block = new float[SoundTrack.Rate / fps * 2];
            if (n % 10 == 5) for (int i = 0; i < SoundTrack.Rate / 100 * 2; i++) block[i] = 0.8f * MathF.Sin(i / 2 * 0.4f);
            file.WriteSound(block, (long)n * SoundTrack.Rate / fps);
        }
        file.Finish();
        return path;
    }

    static VideoExportOptions Mp4 => new() { Mode = RateMode.Bitrate, Megabits = 3, Encoder = EncoderChoice.Software };
    static VideoExportOptions Gif(GifSize size) => VideoExport.Of(size) is var (width, fps) ? new() { Format = VideoFormat.Gif, GifWidth = width, GifFps = fps } : null!;

    static List<(int Number, double Time, uint[] Pixels)> Images(string path, bool keep = false)
    {
        using var chain = new Chain("filesrc name=file ! qtdemux name=d d.video_0 ! queue ! decodebin ! videoconvert ! video/x-raw,format=BGRx ! appsink name=out sync=false max-buffers=4").Set("file", "location", path).Play();
        List<(int, double, uint[])> all = [];
        foreach (var sample in chain.All("out"))
            using (sample)
            {
                var pixels = new uint[sample["width"] * sample["height"]];
                sample.CopyTo(pixels.AsSpan());
                all.Add((NumberIn(pixels, sample["width"]), sample.Time / 1e9, keep ? pixels : []));
            }
        return all;
    }

    static List<double> Beeps(string path)
    {
        using var chain = new Chain("filesrc name=file ! qtdemux name=d d.audio_0 ! queue ! decodebin ! audioconvert ! audio/x-raw,format=F32LE,channels=2,layout=interleaved ! appsink name=out sync=false").Set("file", "location", path).Play();
        List<double> found = [];
        double quiet = -1;
        foreach (var sample in chain.All("out"))
            using (sample)
            {
                var data = new float[sample.Length / 4];
                sample.CopyTo(data.AsSpan());
                for (int i = 0; i < data.Length; i += 2)
                    if (Math.Abs(data[i]) > 0.3f)
                    {
                        double at = sample.Time / 1e9 + i / 2.0 / SoundTrack.Rate;
                        if (at - quiet > 0.05) found.Add(at);
                        quiet = at;
                    }
            }
        return found;
    }

    [Theory]
    [InlineData(60, 640, 360, false)]
    [InlineData(30, 640, 360, true)]
    [InlineData(60, 1398, 502, false)]
    public void Every_image_and_every_sound_is_in_its_place(int fps, int width, int height, bool fragmented)
    {
        string path = Film(200, fps, width, height, fragmented: fragmented);
        var video = VideoInfo.Read(path);
        Assert.Equal((width, height, fps, 200, true), (video.Width, video.Height, video.Fps, video.Frames, video.HasSound));
        var seen = Images(path, keep: true);
        Assert.Equal(Enumerable.Range(0, 200), seen.Select(s => s.Number));
        Assert.All(seen, s => Assert.Equal((double)s.Number / fps, s.Time, 0.001));
        uint Pixel(int x, int y) => seen[100].Pixels[y * width + x];
        uint red = Pixel(width - 40, height - 40), gray = Pixel(width - 40, 40);
        Assert.True((red >> 16 & 0xFF) > 245 && (red >> 8 & 0xFF) < 12 && (red & 0xFF) < 12, $"rouge {red:X}");
        Assert.True(Math.Abs((int)(gray & 0xFF) - 130) < 5, $"gris {gray:X}");
        var beeps = Beeps(path);
        double worst = beeps.Index().Max(b => Math.Abs(b.Item - (b.Index * 10 + 5.0) / fps));
        output.WriteLine($"{beeps.Count} bips, écart {worst * 1000:F2} ms");
        Assert.Equal(20, beeps.Count);
        Assert.InRange(worst, 0, 0.003);
    }

    [Theory]
    [InlineData(60, 640, 360)]
    [InlineData(30, 1398, 502)]
    public void Cut_keeps_exactly_the_chosen_images_and_their_sound(int fps, int width, int height)
    {
        var video = VideoInfo.Read(Film(400, fps, width, height));
        byte[] original = File.ReadAllBytes(video.Path);
        var cut = new VideoCut(400).MoveStart(37).MoveEnd(351).Remove(new(133, 187)).Remove(new(200, 201));
        double progress = 0;
        VideoExport.To(video, cut, At("coupée.mp4"), Mp4, p => { Assert.True(p >= progress); progress = p; }, Stop);

        Assert.Equal(1, progress);
        Assert.Equal(original, File.ReadAllBytes(video.Path));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        int[] kept = [.. cut.Kept.SelectMany(r => Enumerable.Range(r.From, r.Count))];
        var seen = Images(At("coupée.mp4"));
        Assert.Equal(kept, seen.Select(s => s.Number));
        for (int i = 0; i < kept.Length; i++) Assert.Equal((double)i / fps, seen[i].Time, 0.001);
        var tracks = VideoFile.Measure(At("coupée.mp4"));
        Assert.Equal((double)kept.Length / fps, tracks[0].End / 1e7, 0.001);
        Assert.Equal((double)kept.Length / fps, tracks[1].End / 1e7, 0.025); // un bloc d'AAC dure 21 ms
        double[] expected = [.. kept.Index().Where(k => k.Item % 10 == 5).Select(k => (double)k.Index / fps)];
        var beeps = Beeps(At("coupée.mp4"));
        Assert.Equal(expected.Length, beeps.Count);
        double worst = expected.Zip(beeps).Max(p => Math.Abs(p.First - p.Second));
        output.WriteLine($"{beeps.Count} bips, écart {worst * 1000:F2} ms");
        Assert.InRange(worst, 0, 0.003);
    }

    static string CodecOf(string path)
    {
        foreach (var (name, parser) in new[] { ("H264", "h264parse"), ("HEVC", "h265parse"), ("AV1", "av1parse") })
            try { using var chain = new Chain($"filesrc name=file ! qtdemux name=d d.video_0 ! {parser} ! appsink name=out sync=false max-buffers=1").Set("file", "location", path).Play(); using var first = chain.All("out").First(); return name; }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException) { }
        return "";
    }

    /// <summary>REC-12. Plus petite, moins rapide, dans chaque codec installé : les bonnes images, à leur heure, avec leur son.</summary>
    [Theory]
    [InlineData(VideoFormat.H264, true, "H264")]
    [InlineData(VideoFormat.H264, false, "H264")]
    [InlineData(VideoFormat.Hevc, true, "HEVC")]
    [InlineData(VideoFormat.Hevc, false, "HEVC")]
    [InlineData(VideoFormat.Av1, true, "AV1")]
    [InlineData(VideoFormat.Av1, false, "AV1")]
    public void Every_codec_writes_the_asked_size_rate_and_sound(VideoFormat format, bool hardware, string codec)
    {
        Assert.SkipUnless(VideoExport.Works(format, hardware), "Pas d'encodeur ici");
        var video = VideoInfo.Read(Film(400, 60, 1280, 720));
        var cut = new VideoCut(400).MoveStart(40).Remove(new(100, 160));
        foreach (var mode in Enum.GetValues<RateMode>())
        {
            string path = At($"{mode}.mp4");
            VideoExport.To(video, cut, path, new() { Format = format, Mode = mode, Megabits = 3, Megabytes = 2, Height = 480, Fps = 30, SoundRate = 128, Encoder = hardware ? EncoderChoice.Hardware : EncoderChoice.Software }, _ => { }, Stop);
            var written = VideoInfo.Read(path);
            output.WriteLine($"{mode} : {new FileInfo(path).Length / 1000} Ko");
            Assert.Equal((codec, 854, 480, 30, 150, true), (CodecOf(path), written.Width, written.Height, written.Fps, written.Frames, written.HasSound));
            int[] kept = [.. cut.Kept.SelectMany(r => Enumerable.Range(r.From, r.Count)).Where((_, i) => i % 2 == 0)];
            var seen = Images(path, keep: true);
            Assert.Equal(kept, seen.Select(s => Enumerable.Range(0, 10).Sum(b => (s.Pixels[(int)(Cell / 2 / 1.5) * 854 + (int)((b + 0.5) * Cell / 1.5)] & 0xFF) > 127 ? 1 << b : 0)));
            Assert.All(seen.Index(), s => Assert.Equal(s.Index / 30.0, s.Item.Time, 0.001));
            Assert.Equal(5, VideoFile.Measure(path)[1].End / 1e7, 0.025);
        }
    }

    [Fact]
    public void Sound_alone_and_picture_alone()
    {
        var video = VideoInfo.Read(Film(300, 30));
        var cut = new VideoCut(300).MoveStart(30);
        double progress = 0;
        VideoExport.To(video, cut, At("son.m4a"), new() { Format = VideoFormat.Sound, SoundRate = 96 }, p => progress = p, Stop);
        Assert.Equal(1, progress);
        var beeps = Beeps(At("son.m4a"));
        Assert.Equal(27, beeps.Count);
        Assert.All(beeps.Index(), b => Assert.Equal((b.Index * 10 + 5) / 30.0, b.Item, 0.003));
        VideoExport.To(video, cut, At("muette.mp4"), new() { Sound = false }, _ => { }, Stop);
        Assert.Equal((270, false), VideoInfo.Read(At("muette.mp4")) is var v ? (v.Frames, v.HasSound) : default);
    }

    /// <summary>Des carrés gris qui changent à chaque image : de quoi occuper l'encodeur.</summary>
    VideoInfo Busy(int count, int fps, int width, int height)
    {
        using (var file = VideoFile.Open(At("original.mp4"), width, height, fps, VideoQuality.High, false, false, false))
        {
            using var frame = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using var canvas = new SKCanvas(frame);
            using var paint = new SKPaint();
            var dice = new Random(1);
            for (int n = 0; n < count; n++)
            {
                while (!file.Takes()) Thread.Sleep(1);
                Paint(canvas, n, width, height);
                for (int i = 0; i < 150; i++) { byte gray = (byte)dice.Next(256); paint.Color = new(gray, gray, gray); canvas.DrawRect(dice.Next(width - 32), dice.Next(height / 4, height / 2 - 32), dice.Next(4, 32), dice.Next(4, 32), paint); }
                file.Write(frame.GetPixelSpan(), n);
            }
            file.Finish();
        }
        return VideoInfo.Read(At("original.mp4"));
    }

    [Theory]
    [InlineData(VideoFormat.H264, true)]
    [InlineData(VideoFormat.H264, false)]
    [InlineData(VideoFormat.Hevc, true)]
    [InlineData(VideoFormat.Hevc, false)]
    [InlineData(VideoFormat.Av1, false)]
    public void Size_is_foreseen_and_never_exceeded(VideoFormat format, bool hardware)
    {
        Assert.SkipUnless(VideoExport.Works(format, hardware), "Pas d'encodeur ici");
        var video = Busy(450, 30, 1280, 720);
        var cut = new VideoCut(450).Remove(new(150, 180));
        long Weigh(VideoExportOptions o)
        {
            o = o with { Format = format, Encoder = hardware ? EncoderChoice.Hardware : EncoderChoice.Software };
            var watch = Stopwatch.StartNew();
            long foreseen = VideoExport.Estimate(video, cut, o, Stop), took = watch.ElapsedMilliseconds;
            VideoExport.To(video, cut, At("a.mp4"), o, _ => { }, Stop);
            long real = new FileInfo(At("a.mp4")).Length;
            File.Delete(At("a.mp4"));
            output.WriteLine($"{o.Mode} {(o.Mode == RateMode.Quality ? o.Quality : o.Mode == RateMode.Bitrate ? o.Megabits : o.Megabytes)} : {real / 1000} Ko, prévu {foreseen / 1000} en {took} ms, export {watch.ElapsedMilliseconds - took} ms");
            if (o.Mode != RateMode.Size) Assert.InRange((double)foreseen / real, 0.85, 1.15);
            return real;
        }
        long low = Weigh(new() { Quality = 30 }), middle = Weigh(new() { Quality = 60 }), high = Weigh(new() { Quality = 90 });
        Assert.True(low * 1.1 < middle && middle * 1.1 < high);
        const double Asked = 14 * (1_000_000 + 192_000) / 8; // 14 secondes, son compris
        Assert.InRange(Weigh(new() { Mode = RateMode.Bitrate, Megabits = 1 }), Asked * (format == VideoFormat.Av1 ? 0.4 : 0.55), Asked * 1.15); // x264 et surtout SVT-AV1 restent sous le débit demandé
        Assert.InRange(Weigh(new() { Mode = RateMode.Size, Megabytes = 1 }), (format == VideoFormat.Av1 ? 450_000 : 600_000), 1_000_000);
    }

    [Fact]
    public void A_lost_image_stays_replaced_by_the_one_before()
    {
        var video = VideoInfo.Read(Film(100, 30, sound: false, lost: 50));
        Assert.Equal((30, 100, false), (video.Fps, video.Frames, video.HasSound));
        VideoExport.To(video, new VideoCut(100).MoveStart(50).MoveEnd(60), At("coupée.mp4"), Mp4, _ => { }, Stop);
        Assert.Equal([49, 51, 52, 53, 54, 55, 56, 57, 58, 59], Images(At("coupée.mp4")).Select(n => n.Number));
    }

    [Fact]
    public void Gif_shows_the_chosen_images_at_the_right_time()
    {
        var video = VideoInfo.Read(Film(300, 60, 960, 540, sound: false));
        var cut = new VideoCut(300).MoveStart(30).Remove(new(90, 150));
        VideoExport.To(video, cut, At("a.gif"), Gif(GifSize.Normal), _ => { }, Stop);
        using var codec = SKCodec.Create(At("a.gif"));
        Assert.Equal((800, 450), (codec.Info.Width, codec.Info.Height));
        int[] kept = [.. cut.Kept.SelectMany(r => Enumerable.Range(r.From, r.Count))];
        int time = 0;
        using var picture = new SKBitmap(new SKImageInfo(800, 450, SKColorType.Bgra8888, SKAlphaType.Premul));
        foreach (var (i, frame) in codec.FrameInfo.Index())
        {
            codec.GetPixels(picture.Info, picture.GetPixels(), new SKCodecOptions(i));
            int number = Enumerable.Range(0, 10).Sum(b => picture.GetPixel((int)((b + 0.5) * Cell / 1.2), 10).Blue > 127 ? 1 << b : 0);
            Assert.Equal(kept[(int)Math.Round(time / 100.0) * 6], number);
            var red = picture.GetPixel(600, 400);
            Assert.True(red is { Red: > 240, Green: < 15, Blue: < 15 }, red.ToString());
            time += frame.Duration;
        }
        Assert.Equal(kept.Length * 1000 / 60, time);
    }

    [Fact]
    public void Cancelling_leaves_only_the_original()
    {
        var video = VideoInfo.Read(Film(200, 30));
        foreach (bool gif in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            void Cancel(double p) { if (p > 0.3) stop.Cancel(); }
            Assert.Throws<OperationCanceledException>(() => VideoExport.To(video, new(200), At(gif ? "a.gif" : "a.mp4"), gif ? Gif(GifSize.Small) : Mp4, Cancel, stop.Token));
            Assert.Equal([video.Path], Directory.GetFiles(folder));
        }
    }

    /// <summary>REC-06. Processus tué : fin tronquée. Coupure de courant : fin remplie de zéros.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_video_cut_anywhere_is_recovered_up_to_there(bool sound)
    {
        byte[] whole = File.ReadAllBytes(Film(300, 30, sound: sound, fragmented: true));
        File.Delete(At("original.mp4"));
        foreach (int zeros in new[] { 0, 50_000, 3_000_000 })
            foreach (double at in new[] { 0.25, 0.5, 0.73, 0.9, 0.9999 })
            {
                var bytes = new byte[(int)(whole.Length * at) + zeros];
                whole.AsSpan(0, bytes.Length - zeros).CopyTo(bytes);
                File.WriteAllBytes(At("x.part.mp4"), bytes);
                var (outcome, path, length) = LostVideos.Recover(At("x.part.mp4"));
                output.WriteLine($"{at:P1}, {zeros} zéros : {outcome}, {length.TotalSeconds:F2} s");
                Assert.Equal(LostVideos.Outcome.Recovered, outcome);
                Assert.Equal([At("x.mp4")], Directory.GetFiles(folder));
                Assert.InRange(length.TotalSeconds, 10 * at - 1.3, 10 * at + 0.8);
                if (sound) Assert.Equal(length.TotalSeconds, VideoFile.Measure(path)[1].End / 1e7, 0.6);
                Assert.Equal(Enumerable.Range(0, VideoFile.Length(path).Frames), Images(path).Select(i => i.Number)); // ni trou, ni image abîmée
                File.Delete(path);
            }
    }

    [Fact]
    public void An_unreadable_or_empty_video_is_not_tried_again()
    {
        File.WriteAllBytes(At("x.part.mp4"), [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))]);
        Assert.Equal(LostVideos.Outcome.Damaged, LostVideos.Recover(At("x.part.mp4")).Outcome);
        Assert.Equal([At("x_abîmée.mp4")], Directory.GetFiles(folder));
        File.WriteAllBytes(At("y.part.mp4"), new byte[10]);
        Assert.Equal(LostVideos.Outcome.Empty, LostVideos.Recover(At("y.part.mp4")).Outcome);
        Assert.Throws<InvalidDataException>(() => VideoInfo.Read(At("x_abîmée.mp4")));
    }

    /// <summary>Fil d'interface des essais : tout ce qui lui est confié y passe, dans l'ordre.</summary>
    sealed class OneThread : SynchronizationContext
    {
        readonly BlockingCollection<(SendOrPostCallback, object?)> queue = [];
        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));
        public static void Run(Func<Task> what)
        {
            var mine = new OneThread();
            SetSynchronizationContext(mine);
            var task = what();
            task.ContinueWith(_ => mine.queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (act, state) in mine.queue.GetConsumingEnumerable()) act(state);
            SetSynchronizationContext(null);
            task.GetAwaiter().GetResult();
        }
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(30, false)]
    public void Player_shows_the_image_asked_for(int fps, bool sound)
    {
        var video = VideoInfo.Read(Film(400, fps, sound: sound));
        OneThread.Run(async () =>
        {
            using var player = new VideoPlayer(video);
            int seen = -1, images = 0;
            bool ended = false;
            player.Drawn += (p, w, h) => { images++; seen = NumberIn(p, w); Assert.Equal(seen, player.Frame); };
            player.Ended += () => ended = true;
            player.Failed += () => Assert.Fail("illisible");
            async Task<int> Wait(Func<bool> ok) { var watch = Stopwatch.StartNew(); while (!ok() && watch.ElapsedMilliseconds < 3000) await Task.Delay(1); return (int)watch.ElapsedMilliseconds; }
            await player.Open();
            output.WriteLine($"ouverture {await Wait(() => seen == 0)} ms");
            foreach (int ask in new[] { 0, 1, 2, 3, 119, 120, 121, 250, 399, 398, 57, 56, 55, 0 })
            {
                player.Seek(ask);
                int time = await Wait(() => seen == ask && !player.IsSeeking);
                output.WriteLine($"{ask} : {seen}, {time} ms");
                Assert.Equal(ask, seen);
            }
            for (int i = 0; i < 200; i++) player.Seek(i); // glissé à la souris
            output.WriteLine($"après 200 demandes : {await Wait(() => seen == 199 && !player.IsSeeking)} ms");
            Assert.Equal(199, seen);
            images = 0;
            var watch = Stopwatch.StartNew();
            player.Play();
            await Task.Delay(1000);
            player.Pause();
            double played = (seen - 199) / (double)fps;
            output.WriteLine($"lecture : {images} images, {played:F2} s de vidéo en {watch.ElapsedMilliseconds} ms");
            Assert.InRange(played, 0.6, 1.3);
            await Task.Delay(100);
            int still = seen;
            await Task.Delay(200);
            Assert.Equal(still, seen);
            player.Seek(390);
            player.Play();
            await Wait(() => ended);
            Assert.Equal((true, 399), (ended, seen));
            player.Seek(5);
            await Wait(() => seen == 5);
            Assert.Equal(5, seen);
        });
    }

    [Fact]
    public async Task History_shows_a_picture_and_the_length()
    {
        var (image, width, height, length) = await VideoPreview.Read(Film(45, 30, 640, 300));
        Assert.Equal((640u, 300u, 1.5), (width, height, Math.Round(length.TotalSeconds, 1)));
        Assert.Equal((400, 188), (image!.PixelWidth, image.PixelHeight));
        File.WriteAllBytes(At("abîmée.mp4"), new byte[5000]);
        Assert.Equal(default, await VideoPreview.Read(At("abîmée.mp4")));
        Assert.Equal(default, await VideoPreview.Read(At("absente.mp4")));
    }

    /// <summary>Scène fabriquée : l'heure y est écrite en cases, en images depuis le départ.</summary>
    sealed class Numbers(PixelRect content, Func<int> number) : IScene
    {
        public PixelRect Content => content;
        public double Scale => 1;
        public bool Ready => true;
        public bool Gone { get; set; }
        public void Dispose() { }
        public void Draw(SKCanvas canvas, SKSamplingOptions smooth) => Paint(canvas, number(), content.Width, content.Height);
        public (bool Inside, bool Typing) Aims(int x, int y) => (content.Contains(x, y), true);
    }

    sealed class Slow(PixelRect content) : IScene
    {
        public PixelRect Content => content;
        public double Scale => 1;
        public bool Ready => true;
        public bool Gone => false;
        public void Dispose() { }
        public void Draw(SKCanvas canvas, SKSamplingOptions smooth) { canvas.Clear(SKColors.Gray); Thread.Sleep(40); }
        public (bool Inside, bool Typing) Aims(int x, int y) => default;
    }

    /// <summary>Un écran trop grand pour ce processeur : des images manquent, mais la vidéo dure ce qui a été filmé.</summary>
    [Fact]
    public async Task A_slow_computer_loses_images_not_time()
    {
        var recorder = new Recorder(() => new Slow(new(0, 0, 640, 360)), At("a.mp4"), 60, VideoQuality.Normal, hardware: false);
        while (recorder.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(5, Stop);
        recorder.Stop();
        var video = await recorder.Done;
        output.WriteLine($"{video.Length}, {video.Frames} images, {video.Dropped} perdues");
        Assert.InRange(video.Length.TotalSeconds, 2.9, 3.2);
        Assert.InRange(video.Dropped, 60, 160);
        Assert.InRange(VideoFile.Length(video.Path).End / 1e7, 2.9, 3.2);
    }

    /// <summary>L'image s'arrête quatre secondes avant le son : la copie finale ne doit pas s'attendre elle-même.</summary>
    [Fact]
    public async Task A_short_picture_does_not_block_the_final_copy()
    {
        using (var file = VideoFile.Open(At("a.part.mp4"), 640, 360, 30, VideoQuality.Normal, hardware: false, withSound: true))
        {
            var image = new byte[640 * 360 * 4];
            for (int n = 0; n < 30; n++) file.Write(image, n);
            for (int n = 0; n < 50; n++) file.WriteSound(new float[SoundTrack.Rate / 10 * 2], n * SoundTrack.Rate / 10);
            file.Finish();
        }
        await Task.Run(() => VideoFile.Remux(At("a.part.mp4"), At("b.mp4")), Stop).WaitAsync(TimeSpan.FromSeconds(10), Stop);
        Assert.Equal(30, VideoFile.Length(At("b.mp4")).Frames);
    }

    /// <summary>REC-01 et REC-03, sans écran : la durée, la cadence et la pause. Le son manque ici : la vidéo se fait, et le dit.</summary>
    [Fact]
    public async Task Filmed_time_is_right_and_pauses_are_cut_out()
    {
        int n = 0;
        var scene = new Numbers(new(100, 50, 640, 360), () => n++);
        var recorder = new Recorder(() => scene, At("a.mp4"), 60, VideoQuality.Normal, hardware: false, inputs: [new SoundInput(false, "absent")]);
        while (recorder.Elapsed < TimeSpan.FromSeconds(1)) await Task.Delay(1, Stop);
        Assert.True(recorder.IsMissing(microphone: false));
        recorder.Pause();
        await Task.Delay(700, Stop);
        recorder.Resume();
        while (recorder.Elapsed < TimeSpan.FromSeconds(2)) await Task.Delay(1, Stop);
        recorder.Stop();
        var video = await recorder.Done;
        output.WriteLine(video.ToString());
        Assert.Equal((At("a.mp4"), RecordingEnd.Normal, true, true, false), (video.Path, video.End, video.Ordinary, video.SoundLost, video.Hardware));
        Assert.InRange(video.Length.TotalSeconds, 1.95, 2.1);
        Assert.Equal([At("a.mp4")], Directory.GetFiles(folder));
        var info = VideoInfo.Read(At("a.mp4"));
        Assert.Equal((60, true), (info.Fps, info.HasSound));
        Assert.Equal(video.Length.TotalSeconds, info.Frames / 60.0, 0.02);
        if (video.Dropped == 0) Assert.Equal(Enumerable.Range(0, info.Frames), Images(At("a.mp4")).Select(i => i.Number));
    }

    /// <summary>OVL-05 à OVL-07 : webcam fabriquée en bas à droite, halo et clic au pointeur, raccourci en bas.</summary>
    [Fact]
    public async Task Webcam_clicks_and_shortcuts_are_in_the_video()
    {
        Webcam.Source = _ => new Chain("videotestsrc pattern=solid-color foreground-color=0xff00c000 is-live=true ! video/x-raw,format=BGRx,width=320,height=240,framerate=30/1 ! appsink name=out sync=false max-buffers=1 drop=true");
        using var camera = new Webcam(null);
        int seen = 0;
        for (int i = 0; i < 300 && !camera.Read(ref seen, (_, _, _) => { }); i++) await Task.Delay(10, Stop);
        HashSet<VIRTUAL_KEY> down = [];
        var marks = new InputMarks(clicks: true, keys: true, new(k => (down.Contains(k), false), () => (300, 200)));
        var recorder = new Recorder(() => new Numbers(new(100, 50, 640, 360), () => 0), At("a.mp4"), 30, VideoQuality.High, hardware: false, marks, camera);
        while (recorder.Elapsed < TimeSpan.FromSeconds(0.3)) await Task.Delay(1, Stop);
        down = [VIRTUAL_KEY.VK_CONTROL];
        await Task.Delay(100, Stop);
        down = [VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_C, VIRTUAL_KEY.VK_LBUTTON];
        await Task.Delay(500, Stop);
        recorder.Stop();
        await recorder.Done;
        Assert.True(camera.IsClosed);
        var last = Images(At("a.mp4"), keep: true)[^1].Pixels;
        if (Environment.GetEnvironmentVariable("CROW_LOOK") is { } look) unsafe { fixed (uint* p = last) using (var image = SKImage.FromPixels(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)p)) using (var file = File.Create(look)) image.Encode(SKEncodedImageFormat.Png, 100).SaveTo(file); }
        SKColor Pixel(int x, int y) => new(last[y * 640 + x] | 0xFF000000);
        var place = new WebcamLook().PlaceIn(new(0, 0, 640, 360));
        var (face, corner, click, far) = (Pixel(place.X + place.Width / 2, place.Y + place.Height / 2), Pixel(place.X + 2, place.Y + 2), Pixel(200, 150), Pixel(60, 150));
        output.WriteLine($"webcam {face}, coin {corner}, clic {click}, loin {far}");
        Assert.True(face is { Green: > 170, Red: < 40, Blue: < 40 }, $"webcam {face}");
        Assert.True(corner.Red > 200 && corner.Green < 60 || corner.Red is > 110 and < 150, $"coin {corner}"); // rond : le coin montre la vidéo
        Assert.True(click.Red > 180 && click.Blue < 90, $"clic {click}"); // ambre
        Assert.InRange(far.Red, 120, 140);
        Assert.True(Enumerable.Range(280, 80).Any(x => Pixel(x, 318) is { Red: > 180, Green: > 180, Blue: > 180 }), "raccourci absent");
    }

    [Fact]
    public async Task A_closed_window_ends_the_video()
    {
        var scene = new Numbers(new(0, 0, 320, 200), () => 1);
        var recorder = new Recorder(() => scene, At("a.mp4"), 30, VideoQuality.Light, hardware: false);
        while (recorder.Elapsed < TimeSpan.FromSeconds(0.5)) await Task.Delay(1, Stop);
        scene.Gone = true;
        Assert.InRange((await recorder.Done).Length.TotalSeconds, 0.45, 0.8);
    }
}
