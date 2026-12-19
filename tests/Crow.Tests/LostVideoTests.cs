using System.IO;
using Crow.Capture;
using Crow.Record;
using Vortice.Direct3D11;
using Xunit;

namespace Crow.Tests;

/// <summary>REC-06 : vidéos coupées n'importe où, comme par un arrêt brutal.</summary>
public sealed class LostVideoTests(ITestOutputHelper output) : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("crow-video-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    string Film(int seconds, bool sound)
    {
        string path = Path.Combine(folder, "modele.mp4");
        using var device = ScreenCapturer.NewDevice(DeviceCreationFlags.VideoSupport).Item1;
        using var file = new VideoFile(path, device, 640, 360, 30, VideoQuality.High, hardware: false, sound);
        var block = new float[SoundTrack.Rate / 30 * 2];
        var dice = new Random(1);
        for (int n = 0; n < seconds * 30; n++)
        {
            VideoFrame? frame;
            while ((frame = file.Next()) is null) Thread.Sleep(1);
            device.ImmediateContext.ClearRenderTargetView(frame.Luma, new((n % 30) / 30f, 0, 0, 1));
            file.Write(frame, n);
            for (int i = 0; i < block.Length; i++) block[i] = dice.NextSingle() - 0.5f;
            if (sound) file.WriteSound(block, (long)n * block.Length / 2);
        }
        file.Finish();
        return path;
    }

    string[] Files => [.. Directory.GetFiles(folder, "x*").Select(f => Path.GetFileName(f)!).Order()];

    string Part(ReadOnlySpan<byte> bytes) { string part = Path.Combine(folder, "x.part.mp4"); File.WriteAllBytes(part, bytes); return part; }

    /// <summary>Processus tué : fin tronquée. Coupure de courant : fin remplie de zéros.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_video_cut_anywhere_is_recovered_up_to_there(bool sound)
    {
        byte[] whole = File.ReadAllBytes(Film(10, sound));
        foreach (int zeros in new[] { 0, 50_000, 3_000_000 })
            foreach (double at in new[] { 0.1, 0.25, 0.5, 0.73, 0.9, 0.9999 })
            {
                var bytes = new byte[(int)(whole.Length * at) + zeros];
                whole.AsSpan(0, bytes.Length - zeros).CopyTo(bytes);
                string part = Part(bytes);
                var (outcome, path, length) = LostVideos.Recover(part);
                output.WriteLine($"{at:P1}, {zeros} zéros : {outcome}, {length.TotalSeconds:F2} s");
                Assert.Equal(LostVideos.Outcome.Recovered, outcome);
                Assert.Equal(["x.mp4"], Files);
                Assert.InRange(length.TotalSeconds, 10 * at - 0.8, 10 * at + 0.5);
                if (sound) Assert.Equal(length.TotalSeconds, VideoFile.Measure(path)[1].End / 1e7, 0.6);
                File.Delete(path);
            }
    }

    [Fact]
    public void Nothing_filmed_leaves_nothing()
    {
        byte[] whole = File.ReadAllBytes(Film(1, sound: true));
        foreach (int kept in new[] { 0, 500, 1800 })
            foreach (int zeros in new[] { 0, 40_000 })
            {
                var bytes = new byte[kept + zeros];
                whole.AsSpan(0, kept).CopyTo(bytes);
                Assert.Equal(LostVideos.Outcome.Empty, LostVideos.Recover(Part(bytes)).Outcome);
                Assert.Empty(Files);
            }
    }

    [Fact]
    public void An_unreadable_video_is_kept_and_not_tried_again()
    {
        var bytes = new byte[300_000];
        new Random(1).NextBytes(bytes);
        Assert.Equal(LostVideos.Outcome.Damaged, LostVideos.Recover(Part(bytes)).Outcome);
        Assert.Equal(["x_abîmée.mp4"], Files);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(folder, "x_abîmée.mp4")));
        Assert.Empty(LostVideos.Find(folder));
    }

    [Fact]
    public void Images_after_a_hole_of_zeros_are_not_cut_off()
    {
        byte[] whole = File.ReadAllBytes(Film(2, sound: false));
        byte[] holed = [.. whole, .. new byte[50_000], .. whole];
        LostVideos.Recover(Part(holed));
        Assert.Equal(holed.Length, new FileInfo(Path.Combine(folder, Files.Single())).Length);
    }

    [Fact]
    public void A_copy_cut_short_or_already_done_is_not_a_problem()
    {
        byte[] whole = File.ReadAllBytes(Film(2, sound: true));
        File.WriteAllText(Path.Combine(folder, "x.tmp.mp4"), "copie commencée");
        Assert.Equal(LostVideos.Outcome.Recovered, LostVideos.Recover(Part(whole)).Outcome);
        Assert.Equal(["x.mp4"], Files);
        Assert.Equal(Path.Combine(folder, "x.mp4"), LostVideos.Recover(Part(whole)).Path); // copie finie, original pas encore effacé
        Assert.Equal(["x.mp4"], Files);

        File.WriteAllText(Path.Combine(folder, "x.mp4"), "un autre fichier");
        Part(whole);
        Assert.NotEqual(Path.Combine(folder, "x.mp4"), LostVideos.Recover(Path.Combine(folder, "x.part.mp4")).Path);
        Assert.Equal("un autre fichier", File.ReadAllText(Path.Combine(folder, "x.mp4")));
        Assert.Equal(2, Files.Length);
    }

    [Fact]
    public void Without_room_or_access_the_video_waits()
    {
        string part = Part(File.ReadAllBytes(Film(2, sound: true)));
        using (File.Open(part, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Equal(LostVideos.Outcome.Waiting, LostVideos.Recover(part).Outcome); // encore filmée
        var real = LostVideos.Free;
        try
        {
            LostVideos.Free = f => f == folder ? LostVideos.Reserve + 1000 : real(f);
            Assert.Equal(LostVideos.Outcome.Waiting, LostVideos.Recover(part).Outcome);
        }
        finally { LostVideos.Free = real; }
        Assert.Equal(["x.part.mp4"], Files);
        Assert.Equal(LostVideos.Outcome.Recovered, LostVideos.Recover(part).Outcome);
    }

    [Fact]
    public void Messages_say_what_happened_and_what_is_left()
    {
        static (LostVideos.Outcome, string, TimeSpan) V(LostVideos.Outcome o, string name) => (o, @"C:\v\" + name, TimeSpan.FromSeconds(75));
        var (good, bad, wait) = (V(LostVideos.Outcome.Recovered, "a.mp4"), V(LostVideos.Outcome.Damaged, "b_abîmée.mp4"), V(LostVideos.Outcome.Waiting, "c.part.mp4"));
        foreach (var (all, shown) in new[] { (new[] { good }, "a.mp4"), ([good, good], "a.mp4"), ([good, bad], "a.mp4"), ([bad], "b_abîmée.mp4"), ([wait], "c.part.mp4") })
        {
            var (title, text, path) = App.About([.. all]);
            output.WriteLine($"{title} | {text.ReplaceLineEndings(" / ")}");
            Assert.Equal(shown, Path.GetFileName(path));
            Assert.InRange(text.Length, 20, 255);
        }
        foreach (var end in Enum.GetValues<RecordingEnd>())
            foreach (string name in new[] { "CROW_2026-12-20_101500.mp4", "CROW_2026-12-20_101500.part.mp4" })
            {
                string text = App.About(new Recording(@"C:\v\" + name, TimeSpan.FromSeconds(75), 4500, 0, true, true, SoundLost: false, end));
                output.WriteLine(text);
                Assert.Contains(name, text);
                Assert.InRange(text.Length, 20, 255);
            }
    }
}
