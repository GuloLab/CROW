using System.IO;
using Crow.Record;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

/// <summary>REC-12 : ce que décident les réglages d'export, sans écrire de vidéo.</summary>
public sealed class VideoExportOptionsTests
{
    static readonly VideoInfo Screen = new("a.mp4", 2560, 1440, 60, 3600, true); // une minute

    [Theory]
    [InlineData(2560, 1440, null, null, 2560, 1440)]
    [InlineData(2560, 1440, 1080, null, 1920, 1080)]
    [InlineData(2560, 1440, 2160, null, 2560, 1440)] // jamais agrandie
    [InlineData(2560, 1440, null, 4000, 2560, 1440)]
    [InlineData(3440, 1440, 480, null, 1146, 480)]
    [InlineData(1399, 503, null, 401, 400, 144)] // toujours paire
    [InlineData(2560, 1440, null, 10, 170, 96)] // assez grande pour les encodeurs
    [InlineData(500, 1200, 720, null, 300, 720)]
    [InlineData(2560, 1440, 720, 400, 1280, 720)] // la hauteur l'emporte
    public void Picture_is_even_in_proportion_and_never_larger(int width, int height, int? high, int? wide, int w, int h) =>
        Assert.Equal((w, h), new VideoExportOptions { Height = high, Width = wide }.SizeOf(Screen with { Width = width, Height = height }));

    [Theory]
    [InlineData(60, null, 60)]
    [InlineData(60, 24, 24)]
    [InlineData(30, 60, 30)]
    public void Rate_never_exceeds_the_original(int original, int? asked, int fps)
    {
        Assert.Equal(fps, new VideoExportOptions { Fps = asked }.FpsOf(Screen with { Fps = original }));
        Assert.Equal(10, new VideoExportOptions { Format = VideoFormat.Gif, Fps = asked }.FpsOf(Screen with { Fps = original }));
    }

    [Fact]
    public void Asked_size_gives_the_rate_sound_included()
    {
        var o = new VideoExportOptions { Mode = RateMode.Size, Megabytes = 10, SoundRate = 128 };
        Assert.Equal(10 * 8e6 * 0.97 / 60 - 128_000, o.Bits(Screen, 3600)!.Value, 1.0);
        Assert.Equal(10 * 8e6 * 0.97 / 60, (o with { Sound = false }).Bits(Screen, 3600)!.Value, 1.0);
        Assert.Equal(10 * 8e6 * 0.97 / 60, o.Bits(Screen with { HasSound = false }, 3600)!.Value, 1.0);
        Assert.Equal(10 * 8e6 * 0.97 / 30 - 128_000, o.Bits(Screen, 1800)!.Value, 1.0); // la durée gardée, et non celle de l'original
        Assert.Null(o.Bits(Screen, 3600 * 10)); // dix minutes en 10 Mo : 1 kbit/s
        Assert.False(o.Fits(Screen, 3600 * 10));
        Assert.True(o.IsPoor(Screen, 3600));
        Assert.False((o with { Height = 480, Fps = 15 }).IsPoor(Screen, 3600));
    }

    [Fact]
    public void Quality_seventy_five_is_the_normal_quality_of_a_recording()
    {
        Assert.Equal((double)VideoFile.Bitrate(2560, 1440, 60, VideoQuality.Normal), new VideoExportOptions().Bits(Screen, 3600)!.Value, 1.0);
        Assert.Equal((double)VideoFile.Bitrate(2560, 1440, 60, VideoQuality.High), new VideoExportOptions { Quality = 100 }.Bits(Screen, 3600)!.Value, 1.0);
        Assert.Equal((14, 21, 42), (new VideoCoding(default, 0, 100).Quantizer, new VideoCoding(default, 0, 75).Quantizer, new VideoCoding(default, 0, 1).Quantizer));
    }

    [Fact]
    public void Presets_are_recognized_whatever_the_unused_choices()
    {
        foreach (var preset in Enum.GetValues<ExportPreset>())
        {
            var o = VideoExportOptions.Of(preset);
            Assert.Equal(preset, o.Preset);
            Assert.Equal(o, o.Sane());
            Assert.Equal(preset, (o with { Encoder = EncoderChoice.Software, Megabits = 42 }).Preset);
        }
        Assert.Null(new VideoExportOptions { Quality = 33 }.Preset);
        Assert.Equal(ExportPreset.ShortGif, (VideoExportOptions.Of(ExportPreset.ShortGif) with { Quality = 3 }).Preset);
        Assert.Null((VideoExportOptions.Of(ExportPreset.Light) with { Megabytes = 25 }).Preset);
    }

    [Fact]
    public void Only_a_video_with_sound_has_sound_to_export()
    {
        var o = new VideoExportOptions { Format = VideoFormat.Sound };
        Assert.True(o.Fits(Screen, 3600));
        Assert.False(o.Fits(Screen with { HasSound = false }, 3600));
        Assert.False(new VideoExportOptions { Format = VideoFormat.Gif }.HasSound(Screen));
    }

    /// <summary>Trois fois deux secondes, sans jamais prendre une image retirée.</summary>
    [Fact]
    public void Extracts_hold_only_kept_images()
    {
        Assert.Equal(new VideoCut(200), Assert.Single(VideoExport.Extracts(new(200), 30))); // courte : en entier
        var cut = new VideoCut(2000).MoveStart(15).Remove(new(30, 700)).Remove(new(1970, 1990));
        var extracts = VideoExport.Extracts(cut, 30);
        Assert.Equal(3, extracts.Count);
        Assert.All(extracts, e => Assert.Equal(60, e.KeptFrames));
        var frames = extracts.SelectMany(e => e.Kept).SelectMany(r => Enumerable.Range(r.From, r.Count)).ToList();
        Assert.Equal(180, frames.Distinct().Count());
        Assert.All(frames, f => Assert.Contains(cut.Kept, r => r.Contains(f)));
        Assert.Equal((15, 1999), (frames[0], frames[^1]));
    }

    [Fact]
    public void Older_settings_open_and_odd_ones_are_put_right()
    {
        string folder = Directory.CreateTempSubdirectory("crow-").FullName, path = Path.Combine(folder, "settings.json");
        try
        {
            File.WriteAllText(path, """{ "FormatVersion": 1, "VideoFps": 30, "VideoQuality": "High" }"""); // avant REC-12
            var (old, state) = Settings.Load(path);
            Assert.Equal((SettingsState.Ok, 30, VideoQuality.High), (state, old.VideoFps, old.VideoQuality));
            Assert.Null(old.VideoExport);

            var chosen = old with { VideoExport = new() { Format = VideoFormat.Hevc, Mode = RateMode.Size, Megabytes = 25.5, Width = 900, GifLoop = false } };
            chosen.Save(path);
            Assert.Equal((chosen, SettingsState.Ok), Settings.Load(path));

            File.WriteAllText(path, """{ "VideoExport": { "Format": 99, "Mode": -1, "Quality": 9000, "Megabytes": -5, "Height": 0, "Fps": -3, "SoundRate": 1000, "GifWidth": 1, "GifFps": 0 } }""");
            var odd = Settings.Load(path).Settings.VideoExport!.Sane();
            Assert.Equal(new() { Quality = 100, Megabytes = 0.1, SoundRate = 256, GifWidth = 160, GifFps = 1 }, odd);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
