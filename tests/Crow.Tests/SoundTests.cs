using System.IO;
using Crow.Capture;
using Crow.Record;
#if WINDOWS
using Vortice.Direct3D11;
using Vortice.MediaFoundation;
#endif
using Xunit;

namespace Crow.Tests;

/// <summary>Son placé sur l'horloge de la vidéo, sans matériel : blocs fabriqués, puis fichier relu.</summary>
public class SoundTests
{
    /// <summary>Un bref signal au début de chaque seconde, capté par un périphérique dont l'horloge est fausse.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(33)] // micro de webcam, 120 ms par heure (P-06)
    [InlineData(-1000)]
    [InlineData(1000)]
    public void Pulses_stay_in_step_with_a_drifting_device(double partsPerMillion)
    {
        const int Seconds = 60, Block = 480;
        double rate = SoundTrack.Rate * (1 + partsPerMillion / 1e6);
        var random = new Random(7);
        var track = new SoundTrack();
        var heard = new float[Seconds * SoundTrack.Rate * 2];
        var block = new float[Block * 2];
        long mixed = 0;
        for (long n = 0; ; n++)
        {
            double time = n * Block / rate - 0.5; // le micro s'ouvre avant la première image
            if (time > Seconds + 0.3) break;
            for (int i = 0; i < Block; i++) block[i * 2] = block[i * 2 + 1] = time + i / rate is var t && t - Math.Floor(t) < 0.002 ? 0.5f : 0;
            bool muted = time is > 20 and < 23; // rien à entendre : aucun bloc
            if (!muted) track.Place(block, time * SoundTrack.Rate + (random.NextDouble() - 0.5) * 48); // heures à 0,5 ms près
            for (; (mixed + 800) / (double)SoundTrack.Rate < time - 0.2 && (mixed + 800) * 2 <= heard.Length; mixed += 800) track.MixInto(heard.AsSpan((int)mixed * 2, 1600), mixed);
        }
        var pulses = Onsets(heard, 0.25f);
        double[] wanted = [.. Enumerable.Range(0, Seconds - 1).Where(s => s is not (20 or 21 or 22 or 23)).Select(s => (double)s)];
        Assert.All(wanted, s => Assert.Contains(pulses, p => Math.Abs(p - s) < 0.002));
        Assert.DoesNotContain(pulses, p => p is > 20.5 and < 22.9);
        Assert.Equal(0, track.Late);
    }

    [Fact]
    public void Sources_add_up_and_late_or_far_samples_are_dropped()
    {
        float[] Flat(float v) => [.. Enumerable.Repeat(v, 960)];
        var (a, b) = (new SoundTrack(), new SoundTrack());
        a.Place(Flat(0.25f), 0);
        b.Place(Flat(0.5f), 0);
        b.Place(Flat(9), 480, silent: true);
        var mix = new float[1920];
        a.MixInto(mix, 0);
        b.MixInto(mix, 0);
        Assert.Equal(0.75f, mix[400], 0.001f);
        Assert.Equal(0f, mix[1500]);
        a.Place(Flat(1), 100); // déjà mixé
        Assert.Equal(480, a.Late);
        a.Place(Flat(1), 960 + 10 * SoundTrack.Rate); // trop loin : n'écrase pas ce qui attend
        Array.Clear(mix);
        a.MixInto(mix, 960);
        Assert.All(mix, v => Assert.Equal(0f, v));
    }

    /// <summary>REC-03 : ce qui est dit pendant la pause disparaît, la suite reste à sa place.</summary>
    [Fact]
    public void Paused_sound_is_cut_out()
    {
        const long Second = 10_000_000;
        var clock = new RecordClock();
        Assert.Null(clock.At(5 * Second));
        clock.Start(10 * Second);
        clock.Pause(12 * Second);
        clock.Pause(13 * Second); // sans effet
        Assert.True(clock.IsPaused);
        Assert.Equal(2, clock.Elapsed(14 * Second).TotalSeconds);
        Assert.Null(clock.At(14 * Second));
        clock.Resume(22 * Second);
        clock.Pause(23 * Second);
        clock.Resume(24 * Second);
        clock.Resume(30 * Second);
        Assert.False(clock.IsPaused);
        Assert.Equal(-Second, clock.At(9 * Second));
        Assert.Equal(Second, clock.At(11 * Second));
        Assert.Equal(2 * Second, clock.At(22 * Second));
        Assert.Equal(4 * Second, clock.At(25 * Second));
        Assert.Equal(5, clock.Elapsed(26 * Second).TotalSeconds);

        var track = new SoundTrack();
        var block = new float[960];
        for (long t = 95 * Second / 10; t < 27 * Second; t += Second / 100) // un signal toutes les demi-secondes
        {
            for (int i = 0; i < 480; i++) block[i * 2] = block[i * 2 + 1] = (t + i * Second / SoundTrack.Rate) % (Second / 2) < Second / 500 ? 0.5f : 0;
            if (clock.At(t) is { } at) track.Place(block, at * (SoundTrack.Rate / 1e7)); else track.Break();
        }
        var heard = new float[4 * SoundTrack.Rate * 2];
        track.MixInto(heard, 0); // la file garde quatre secondes
        Assert.All(Onsets(heard, 0.25f).Zip([0, 0.5, 1, 1.5, 2, 2.5, 3, 3.5]), p => Assert.Equal(p.Second, p.First, 0.001));
        Assert.Equal(8, Onsets(heard, 0.25f).Count);
    }

#if WINDOWS
    /// <summary>Deux bips à des instants connus, relus dans la copie finale : l'encodeur et la recopie ne décalent rien.</summary>
    [Fact]
    public void Sound_is_in_its_place_in_the_file()
    {
        string folder = Directory.CreateTempSubdirectory("crow-video-").FullName, part = Path.Combine(folder, "a.part.mp4"), path = Path.Combine(folder, "a.mp4");
        using var device = ScreenCapturer.NewDevice(DeviceCreationFlags.VideoSupport).Item1;
        try
        {
            using (var file = new VideoFile(part, device, 320, 240, 30, VideoQuality.Normal, hardware: false, withSound: true))
            using (var compositor = new Compositor(device, 320, 240))
            {
                for (int n = 0; n < 90; n++)
                {
                    VideoFrame? frame;
                    while ((frame = file.Next()) is null) Thread.Sleep(1);
                    compositor.Draw(frame, []);
                    file.Write(frame, n);
                    var mix = new float[3200];
                    for (int i = 0; i < 1600; i++)
                        if (n * 1600 + i is var k && k is >= 48000 and < 50400 or >= 110400 and < 112800) (mix[i * 2], mix[i * 2 + 1]) = (2 * MathF.Sin(k * 0.13f), 0); // trop fort à gauche, rien à droite
                    file.WriteSound(mix, n * 1600);
                }
                file.Finish();
            }
            VideoFile.Remux(part, path);
            var tracks = VideoFile.Measure(path);
            Assert.Equal(2, tracks.Length);
            Assert.Equal(90, tracks[0].Count);
            Assert.Equal(3.0, tracks[1].End / 1e7, 0.05);
            var sound = Decode(path);
            var beeps = Onsets(sound, 0.1f);
            Assert.Equal(2, beeps.Count);
            Assert.Equal(1.0, beeps[0], 0.003);
            Assert.Equal(2.3, beeps[1], 0.003);
            Assert.InRange(sound.Where((_, i) => i % 2 == 0).Max(), 0.9f, 1f);
            Assert.InRange(sound.Where((_, i) => i % 2 == 1).Max(), 0, 0.05f);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
#endif

    /// <summary>Débuts de signal à gauche, en secondes, séparés d'au moins un cinquième de seconde.</summary>
    internal static List<double> Onsets(float[] sound, float level)
    {
        var found = new List<double>();
        double last = -1;
        for (int i = 0; i < sound.Length; i += 2)
            if (Math.Abs(sound[i]) > level)
            {
                double at = i / 2.0 / SoundTrack.Rate;
                if (at - last > 0.2) found.Add(at);
                last = at;
            }
        return found;
    }

#if WINDOWS
    /// <summary>Son du fichier, gauche et droite alternées, placé d'après les heures écrites.</summary>
    internal static unsafe float[] Decode(string path)
    {
        using var reader = Mf.Reader(path);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstAudioStream, true);
        using (var type = Mf.Type())
        {
            type.Set(Mf.Major, Mf.Audio);
            type.Set(Mf.Sub, Mf.Pcm);
            type.Set(Mf.SampleBits, 16u);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }
        var sound = new List<float>();
        while (true)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out long time);
            if (sample is not null)
            {
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out int length);
                int at = (int)Math.Round(time / 1e7 * SoundTrack.Rate) * 2;
                while (sound.Count < at) sound.Add(0);
                foreach (short s in new Span<short>((void*)data, length / 2)) sound.Add(s / 32768f);
                buffer.Unlock();
            }
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) return [.. sound];
        }
    }
#endif
}
