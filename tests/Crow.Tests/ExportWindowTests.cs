using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Crow.Record;
using Crow.Resources;
using Xunit;

namespace Crow.Tests;

/// <summary>Fenêtre d'export (REC-12), jamais montrée. Le fichier n'existe pas : seul l'essai des encodeurs est vrai.</summary>
public sealed class ExportWindowTests
{
    static readonly VideoInfo Film = new("absente.mp4", 1280, 720, 60, 600, true);

    static void With(VideoInfo video, VideoExportOptions options, Func<ExportWindow, Task> check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            async Task Try() { var window = new ExportWindow(video, new(video.Frames), options); try { await check(window); } finally { window.Close(); } }
            var run = Try();
            run.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal), TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.Run();
            failure = run.Exception?.InnerException;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(60_000));
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    static bool Seen(FrameworkElement row) => row.Visibility == Visibility.Visible;
    static string[] Texts(ComboBox box) => [.. box.Items.Cast<ComboBoxItem>().Select(i => (string)i.Content)];

    [Fact]
    public void Each_format_shows_only_its_own_choices() => With(Film, new(), w =>
    {
        Assert.Equal(["D'origine : 1280 × 720", "480p : 854 × 480", Strings.ExportFree], Texts(w.SizeBox)); // rien de plus grand que l'original
        Assert.Equal(4, w.FpsBox.Items.Count); // 60, puis 30, 24 et 15
        Assert.True(Seen(w.QualityRow) && Seen(w.EncoderRow) && Seen(w.SoundRow) && !Seen(w.RateRow) && !Seen(w.WeightRow) && !Seen(w.WidthRow) && !Seen(w.GifWidthRow));
        w.ModeBox.SelectedIndex = (int)RateMode.Size;
        Assert.True(Seen(w.WeightRow) && !Seen(w.QualityRow));
        w.SizeBox.SelectedIndex = 2;
        Assert.True(Seen(w.WidthRow));
        w.WidthBox.Text = "801";
        Assert.Equal((801, null), (w.Options.Width, w.Options.Height));
        Assert.Equal((800, 450), w.Options.SizeOf(Film));
        w.SoundBox.IsChecked = false;
        Assert.False(w.Options.Sound || w.SoundRateBox.IsEnabled);
        w.FormatBox.SelectedIndex = (int)VideoFormat.Gif;
        Assert.True(Seen(w.GifWidthRow) && Seen(w.LoopRow) && !Seen(w.WeightRow) && !Seen(w.EncoderRow) && !Seen(w.WidthRow));
        w.FormatBox.SelectedIndex = (int)VideoFormat.Sound;
        Assert.True(Seen(w.SoundRateRow) && !Seen(w.SoundRow) && !Seen(w.GifWidthRow));
        return Task.CompletedTask;
    });

    [Fact]
    public void Presets_fill_everything_and_a_change_makes_them_custom() => With(Film, new() { Encoder = EncoderChoice.Software }, w =>
    {
        w.PresetBox.SelectedIndex = 1 + (int)ExportPreset.Light;
        Assert.Equal(VideoExportOptions.Of(ExportPreset.Light) with { Encoder = EncoderChoice.Software }, w.Options);
        Assert.Equal(((int)RateMode.Size, "10"), (w.ModeBox.SelectedIndex, w.WeightBox.Text));
        w.WeightBox.Text = "12,5";
        Assert.Equal((12.5, 0), (w.Options.Megabytes, w.PresetBox.SelectedIndex));
        w.WeightBox.Text = "12.";
        Assert.Equal((12, "12."), (w.Options.Megabytes, w.WeightBox.Text)); // on tape encore
        w.PresetBox.SelectedIndex = 1 + (int)ExportPreset.ShortGif;
        Assert.Equal((VideoFormat.Gif, "640"), (w.Options.Format, w.GifWidthBox.Text));
        return Task.CompletedTask;
    });

    [Fact]
    public void A_number_that_makes_no_sense_blocks_the_export() => With(Film, new() { Mode = RateMode.Bitrate }, w =>
    {
        Assert.True(w.SaveButton.IsEnabled);
        foreach (string wrong in new[] { "", "abc", "0", "-3", "1e9", "501" })
        {
            w.RateBox.Text = wrong;
            Assert.False(w.SaveButton.IsEnabled, wrong);
            Assert.Equal((string.Format(Strings.ExportNumber, 0.1, 500), wrong), (w.About.Text, w.RateBox.Text));
            Assert.Equal(8, w.Options.Megabits);
        }
        w.RateBox.Text = "2,5";
        Assert.True(w.SaveButton.IsEnabled);
        w.ModeBox.SelectedIndex = (int)RateMode.Size;
        w.WeightBox.Text = "0,1"; // dix secondes en 100 Ko : moins que le son seul
        Assert.Equal((false, Strings.ExportTooSmall), (w.SaveButton.IsEnabled, w.About.Text));
        return Task.CompletedTask;
    });

    [Fact]
    public void What_cannot_be_encoded_is_disabled_and_says_why() => With(Film with { HasSound = false }, new() { Format = VideoFormat.Sound, SoundRate = 256 }, async w =>
    {
        Assert.Equal((VideoFormat.H264, 192), (w.Options.Format, w.Options.SoundRate)); // ce que cette vidéo et Windows permettent
        static (bool, object?) Of(ComboBox box, int i) => (((ComboBoxItem)box.Items[i]).IsEnabled, ((ComboBoxItem)box.Items[i]).ToolTip);
        Assert.Equal((false, Strings.ExportNoSound), Of(w.FormatBox, (int)VideoFormat.Sound));
        Assert.Equal((false, string.Format(Strings.ExportSoundLimit, 192)), Of(w.SoundRateBox, 3));
        Assert.False(w.SoundBox.IsEnabled);
        bool software = await Task.Run(() => VideoExport.Works(VideoFormat.Av1, false)), hardware = await Task.Run(() => VideoExport.Works(VideoFormat.Av1, true));
        for (int i = 0; i < 200 && w.SaveButton.IsEnabled; i++) await Task.Delay(50); // la vidéo absente finit par être refusée
        Assert.Equal(Strings.ExportRefused, w.About.Text);
        for (int i = 0; i < 600 && !w.Tested; i++) await Task.Delay(50); // les encodeurs s'essaient à l'écart
        Assert.True(w.Tested);
        Assert.Equal(hardware || software, ((ComboBoxItem)w.FormatBox.Items[(int)VideoFormat.Av1]).IsEnabled);
        if (!hardware && !software) return;
        w.FormatBox.SelectedIndex = (int)VideoFormat.Av1;
        Assert.Equal((software, software ? null : Strings.ExportNoSoftware), Of(w.EncoderBox, (int)EncoderChoice.Software));
    });
}
