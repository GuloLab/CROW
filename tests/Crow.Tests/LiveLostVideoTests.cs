using System.Diagnostics;
using System.IO;
using Crow.Capture;
using Crow.Record;
using Xunit;

namespace Crow.Tests;

/// <summary>REC-06 sur de vraies vidéos de l'écran, interrompues ; à lancer à la main. Rien n'est affiché, tout est effacé.</summary>
public sealed class LiveLostVideoTests(ITestOutputHelper output) : IDisposable
{
    const string Victim = "CROW_VIDEO_A_TUER";
    readonly string folder = Directory.CreateTempSubdirectory("crow-film-").FullName;

    string Final => Path.Combine(folder, "essai.mp4");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    static Recorder Film(string path) => new(new(Displays.All().First(d => d.Bounds is { X: 0, Y: 0 }).Bounds), path, 60, VideoQuality.Normal, pointer: true, inputs: new SoundInput(false));

    static async Task Reach(Recorder recorder, double seconds) { while (recorder.Elapsed.TotalSeconds < seconds && !recorder.Done.IsCompleted) await Task.Delay(5, TestContext.Current.CancellationToken); }

    /// <summary>Le programme que l'essai suivant lance et tue.</summary>
    [Fact(Explicit = true)]
    public async Task Films_until_killed()
    {
        if (Environment.GetEnvironmentVariable(Victim) is not { } path) return;
        var recorder = Film(path);
        while (recorder.Elapsed == default) await Task.Delay(1, TestContext.Current.CancellationToken);
        File.WriteAllText(path + ".parti", "");
        await recorder.Done.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    [Fact(Explicit = true)]
    public async Task A_killed_process_loses_less_than_a_second()
    {
        using var victim = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["-explicit", "only", "-method", "*." + nameof(Films_until_killed)]) { CreateNoWindow = true, RedirectStandardOutput = true, Environment = { [Victim] = Final } })!;
        try
        {
            for (int i = 0; !File.Exists(Final + ".parti"); i++) { Assert.True(i < 3000); await Task.Delay(10, TestContext.Current.CancellationToken); }
            var watch = Stopwatch.StartNew();
            await Task.Delay(8000, TestContext.Current.CancellationToken);
            victim.Kill();
            double filmed = watch.Elapsed.TotalSeconds;
            await victim.WaitForExitAsync(TestContext.Current.CancellationToken);
            File.Delete(Final + ".parti");
            await Task.Delay(500, TestContext.Current.CancellationToken); // Windows rend le fichier environ 40 ms après l'arrêt
            var finish = Stopwatch.StartNew();
            var (outcome, path, length) = LostVideos.Recover(LostVideos.Find(folder).Single());
            var tracks = VideoFile.Measure(path);
            output.WriteLine($"filmé {filmed:F2} s, {outcome} : {length.TotalSeconds:F2} s, {tracks[0].Count} images, son jusqu'à {tracks[1].End / 1e7:F2} s, en {finish.ElapsedMilliseconds} ms");
            Assert.Equal([Final], Directory.GetFiles(folder));
            Assert.InRange(length.TotalSeconds, filmed - 1, filmed + 0.2);
        }
        finally { if (!victim.HasExited) victim.Kill(); }
    }

    /// <summary>Le disque se remplit pendant la vidéo : arrêt propre, avant qu'il soit plein.</summary>
    [Fact(Explicit = true)]
    public async Task A_filling_disk_stops_the_video_in_time()
    {
        var real = LostVideos.Free;
        try
        {
            var recorder = Film(Final);
            await Reach(recorder, 4);
            LostVideos.Free = f => f == folder ? LostVideos.Reserve - 1 : real(f);
            var r = await recorder.Done.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            output.WriteLine($"{r} ; fichiers {string.Join(" ", Directory.GetFiles(folder).Select(Path.GetFileName))}");
            Assert.Equal((RecordingEnd.DiskFull, false, Final), (r.End, r.Ordinary, r.Path)); // pas de place pour la copie : l'original, bien fermé, prend le nom final
            Assert.Equal([Final], Directory.GetFiles(folder));
            Assert.Equal(r.Frames, VideoFile.Length(Final).Frames);
            Assert.InRange(r.Length.TotalSeconds, 4, 5.5);

            var refused = await Assert.ThrowsAsync<IOException>(() => Film(Path.Combine(folder, "autre.mp4")).Done);
            Assert.True(LostVideos.IsFull(refused));
            Assert.Equal([Final], Directory.GetFiles(folder));
        }
        finally { LostVideos.Free = real; }
    }

    /// <summary>Le disque refuse l'écriture en pleine vidéo : elle est gardée, puis remise en état.</summary>
    [Theory(Explicit = true)]
    [InlineData(true)]
    [InlineData(false)] // rien n'est libre pour la copie : elle attend le prochain démarrage
    public async Task A_refused_write_keeps_what_was_filmed(bool room)
    {
        var real = LostVideos.Free;
        var recorder = Film(Final);
        await Reach(recorder, 4);
        Recording r;
        using (var other = new FileStream(LostVideos.PartOf(Final), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            other.Lock(other.Length + 100_000, 1L << 40);
            if (!room) LostVideos.Free = f => f == folder ? LostVideos.Reserve + 1 : real(f);
            try { r = await recorder.Done.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken); }
            finally { LostVideos.Free = real; }
        }
        output.WriteLine($"{r} ; fichiers {string.Join(" ", Directory.GetFiles(folder).Select(Path.GetFileName))}");
        Assert.Equal(RecordingEnd.Failed, r.End);
        Assert.Equal(room ? Final : LostVideos.PartOf(Final), r.Path);
        if (!room) Assert.Equal(LostVideos.Outcome.Recovered, LostVideos.Recover(r.Path).Outcome);
        Assert.Equal([Final], Directory.GetFiles(folder));
        double kept = VideoFile.Length(Final).End / 1e7;
        output.WriteLine($"gardé {kept:F2} s");
        Assert.InRange(kept, 3.5, 6);
    }
}
