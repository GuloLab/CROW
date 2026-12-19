using System.Diagnostics;
using System.IO;
using Crow.Record;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Xunit;

namespace Crow.Tests;

/// <summary>Son réel, à lancer à la main. Rien ne sort des haut-parleurs : les bips vont dans une sortie audio inutilisée. Seules des mesures sont gardées, la vidéo est effacée.</summary>
public class LiveSoundTests(ITestOutputHelper output)
{
    static long Now => (long)(Stopwatch.GetTimestamp() * (1e7 / Stopwatch.Frequency));

    async Task<(Recording Video, float[] Sound, long Start, (int Count, long End)[] Tracks)> Film(double seconds, Action<Recorder, long>? during, params SoundInput[] inputs)
    {
        string folder = Directory.CreateTempSubdirectory("crow-film-").FullName, path = Path.Combine(folder, "essai.mp4");
        try
        {
            var recorder = new Recorder(new(seconds > 60 ? Crow.Capture.Displays.All().First(d => d.Bounds is { X: 0, Y: 0 }).Bounds : new(100, 100, 320, 240)), path, 60, VideoQuality.Light, pointer: false, inputs: inputs);
            while (recorder.Elapsed == default && !recorder.Done.IsCompleted) await Task.Delay(1, TestContext.Current.CancellationToken);
            long start = Now - recorder.Elapsed.Ticks;
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            during?.Invoke(recorder, start);
            await Task.Delay(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken);
            var process = Process.GetCurrentProcess();
            output.WriteLine($"processeur {100 * (process.TotalProcessorTime - cpu).TotalSeconds / seconds / Environment.ProcessorCount:F2} %, mémoire {process.PrivateMemorySize64 >> 20} Mo");
            recorder.Stop();
            var watch = Stopwatch.StartNew();
            var video = await recorder.Done;
            var tracks = VideoFile.Measure(path);
            output.WriteLine($"{video.Frames} images, {video.Dropped} perdues, image {tracks[0].End / 1e7:F3} s, son {(tracks.Length > 1 ? tracks[1].End / 1e7 : 0):F3} s, fin en {watch.ElapsedMilliseconds} ms, son manquant {video.SoundLost}");
            Assert.True(video.Ordinary);
            return (video, tracks.Length > 1 ? SoundTests.Decode(path) : [], start, tracks);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>REC-04 : des bips joués à des heures connues, relus dans la vidéo. CROW_SECONDES allonge l'essai, alors sur tout l'écran principal (NFR-03).</summary>
    [Fact(Explicit = true)]
    public async Task Computer_sound_is_in_step()
    {
        int seconds = int.TryParse(Environment.GetEnvironmentVariable("CROW_SECONDES"), out int s) ? s : 8;
        using var devices = new MMDeviceEnumerator();
        string main = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console).ID;
        var quiet = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).First(d => d.ID != main && d.FriendlyName.Contains("Realtek Digital"));
        long beat = Now + 10_000_000;
        using var stop = new ManualResetEventSlim();
        var player = new Thread(() => Beep(quiet.ID, beat, stop)) { IsBackground = true, Priority = ThreadPriority.Highest };
        player.Start();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        var (video, sound, start, tracks) = await Film(seconds, null, new SoundInput(false, quiet.ID));
        stop.Set();
        player.Join();
        double[] gaps = [.. SoundTests.Onsets(sound, 0.05f).Where(t => t > 0.2).Select(t => t + (start - beat) / 1e7).Select(t => (t - Math.Round(t)) * 1000)];
        output.WriteLine("écart des bips : " + string.Join(" ", gaps.Where((_, i) => i < 10 || i >= gaps.Length - 10).Select(g => $"{g:F1}")) + " ms");
        Assert.InRange(gaps.Length, seconds - 3, seconds + 1);
        Assert.InRange(video.Dropped, 0, video.Frames / 1000);
        Assert.All(gaps, g => Assert.InRange(g, -20, 20));
        Assert.InRange(gaps.Max() - gaps.Min(), 0, 3);
        Assert.Equal(tracks[0].End / 1e7, tracks[1].End / 1e7, 0.05);
        Assert.False(video.SoundLost);
    }

    /// <summary>REC-03 : les bips joués pendant la pause manquent, les autres sont à leur place ; la durée ne compte pas la pause.</summary>
    [Fact(Explicit = true)]
    public async Task Pause_is_cut_out()
    {
        using var devices = new MMDeviceEnumerator();
        string main = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console).ID;
        var quiet = devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).First(d => d.ID != main && d.FriendlyName.Contains("Realtek Digital"));
        long beat = RecordClock.Now + 5_000_000;
        using var stop = new ManualResetEventSlim();
        var player = new Thread(() => Beep(quiet.ID, beat, stop)) { IsBackground = true, Priority = ThreadPriority.Highest };
        player.Start();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        RecordClock? clock = null;
        var pausing = Task.CompletedTask;
        var (video, sound, _, tracks) = await Film(8, (r, _) =>
        {
            clock = r.Clock;
            pausing = Task.Run(async () => { await Task.Delay(2300); r.Pause(); await Task.Delay(2600); r.Resume(); });
        }, new SoundInput(false, quiet.ID));
        await pausing;
        stop.Set();
        player.Join();
        double[] wanted = [.. Enumerable.Range(0, 20).Select(k => clock!.At(beat + k * 10_000_000L)).OfType<long>().Select(t => t / 1e7).Where(t => t > 0.2 && t < video.Length.TotalSeconds - 0.1)];
        var found = SoundTests.Onsets(sound, 0.05f).Where(t => t > 0.2 && t < video.Length.TotalSeconds - 0.1).ToArray();
        output.WriteLine("attendus " + string.Join(" ", wanted.Select(t => $"{t:F4}")) + " ; relus " + string.Join(" ", found.Select(t => $"{t:F4}")));
        Assert.Equal(5.4, video.Length.TotalSeconds, 0.15);
        Assert.Equal(tracks[0].End / 1e7, tracks[1].End / 1e7, 0.05);
        Assert.Equal(0, video.Dropped);
        Assert.Equal(wanted.Length, found.Length);
        Assert.All(wanted.Zip(found), p => Assert.Equal(p.First, p.Second, 0.002));
    }

    /// <summary>Arrêtée pendant une pause, la vidéo se finit sans attendre la reprise.</summary>
    [Fact(Explicit = true)]
    public async Task Stop_works_while_paused()
    {
        var watch = Stopwatch.StartNew();
        var (video, _, _, _) = await Film(1.5, (r, start) => Task.Run(async () => { await Task.Delay(700); r.Pause(); }), new SoundInput(false));
        Assert.Equal(0.7, video.Length.TotalSeconds, 0.1);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 6);
    }

    static unsafe void Beep(string id, long beat, ManualResetEventSlim stop)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(id);
        using var client = device.CreateAudioClient();
        var format = client.MixFormat;
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 1_000_000, 0, format, Guid.Empty);
        using var render = client.AudioRenderClient;
        using var clock = client.AudioClockClient;
        long written = 0;
        for (bool started = false; !stop.IsSet;)
        {
            int n = client.BufferSize - client.CurrentPadding;
            if (n < 240) { Thread.Sleep(3); continue; }
            var (played, qpc) = (0.0, Now);
            if (started && clock.GetPosition(out ulong position, out ulong at)) (played, qpc) = (position * (double)format.SampleRate / clock.Frequency, (long)at);
            float* p = (float*)render.GetBuffer(n);
            for (int i = 0; i < n; i++)
            {
                long t = qpc + (long)((written + i - played) * 1e7 / format.SampleRate) - beat, m = t % 10_000_000;
                for (int c = 0; c < format.Channels; c++) p[i * format.Channels + c] = t >= 0 && m < 500_000 ? 0.25f * MathF.Sin(2 * MathF.PI * 1000 * m / 1e7f) : 0;
            }
            render.ReleaseBuffer(n, AudioClientBufferFlags.None);
            written += n;
            if (!started) { client.Start(); started = true; }
        }
        client.Stop();
    }

    /// <summary>Le bruit de la pièce, écouté en parallèle, se retrouve au même endroit dans la vidéo. Les deux sons restent en mémoire, et sont oubliés.</summary>
    [Fact(Explicit = true)]
    public async Task Microphone_is_in_the_video()
    {
        using var devices = new MMDeviceEnumerator();
        var all = devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        string main = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console).ID;
        foreach (var d in all) output.WriteLine($"{d.FriendlyName}{(d.ID == main ? " (par défaut)" : "")}, coupé : {d.AudioEndpointVolume.Mute}, volume {d.AudioEndpointVolume.MasterVolumeLevelScalar:P0}");
        var input = new SoundInput(true, all.FirstOrDefault(d => d.FriendlyName.Contains("BRIO"))?.ID); // le casque, posé, n'entend rien
        long start = 0;
        using var beside = new SoundSource(input, t => Volatile.Read(ref start) is var s and not 0 ? t - s : null);
        var reference = new float[3 * SoundTrack.Rate * 2];
        var (video, sound, _, _) = await Film(3.4, (_, t) => Volatile.Write(ref start, t), input);
        beside.Track.MixInto(reference, 0);
        output.WriteLine($"micro muet : {beside.Mute}");
        double Level(float[] s) => 20 * Math.Log10(Math.Sqrt(s.Average(v => (double)v * v)) + 1e-9);
        output.WriteLine($"niveau dans la vidéo {Level(sound):F1} dB, à côté {Level(reference):F1} dB ; échantillons nuls {100.0 * sound.Count(v => v == 0) / sound.Length:F0} %");
        double Match(int lag)
        {
            double ab = 0, aa = 0, bb = 0;
            for (int i = 48000; i < 120000; i++) { double a = sound[i * 2], b = reference[(i + lag) * 2]; (ab, aa, bb) = (ab + a * b, aa + a * a, bb + b * b); }
            return ab / Math.Sqrt(aa * bb + 1e-30);
        }
        var (best, at) = Enumerable.Range(-960, 1921).Select(l => (Match(l), l)).Max();
        output.WriteLine($"ressemblance {best:F3}, décalage {at / 48.0:F2} ms");
        Assert.SkipWhen(Level(reference) < -80, "pièce trop silencieuse pour comparer");
        Assert.InRange(best, 0.8, 1);
        Assert.InRange(at, -96, 96);
        Assert.False(video.SoundLost);
        Assert.InRange(sound.Count(v => v != 0), sound.Length / 10, sound.Length);
    }

    /// <summary>REC-10 : le périphérique manque, la vidéo continue et le dit.</summary>
    [Fact(Explicit = true)]
    public async Task Missing_device_gives_silence()
    {
        var (video, sound, _, tracks) = await Film(1.5, (r, _) => { Assert.True(r.IsMissing(microphone: true)); Assert.False(r.IsMissing(microphone: false)); }, new SoundInput(true, "{0.0.1.00000000}.{00000000-0000-0000-0000-000000000000}"));
        Assert.True(video.SoundLost);
        Assert.Equal(tracks[0].End / 1e7, tracks[1].End / 1e7, 0.05);
        Assert.All(sound, v => Assert.InRange(v, -0.001f, 0.001f));
    }

    /// <summary>REC-02 : aucune source choisie, aucune piste.</summary>
    [Fact(Explicit = true)]
    public async Task No_source_means_no_track() => Assert.Single((await Film(1, null)).Tracks);
}
