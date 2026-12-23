using System.Globalization;
using Crow.Resources;
using Crow.Shell;
#if WINDOWS
using System.Windows.Controls;
#else
using Avalonia.Controls;
#endif

namespace Crow.Record;

// Ce que fait la fenêtre d'export, commun aux deux versions : chacune fournit ses contrôles, Fill, Reveal, Say et OnCheck.
partial class ExportWindow
{
    readonly VideoInfo video;
    readonly VideoCut cut;
    VideoExportOptions options;
    Dictionary<(VideoFormat Format, bool Hardware), bool> able = []; // vide tant que l'essai des encodeurs n'est pas fini
    CancellationTokenSource? weighing;
    bool filling, left;
    bool refused, heavy; // un extrait n'a pas pu être encodé avec ces réglages, ou pas sous la taille voulue
    long? weight; // taille prévue, une fois calculée

    public VideoExportOptions Options => options;

    /// <summary>« 1280 × 720, 30 images/s » : ce que contiendra le fichier.</summary>
    internal static string Describe(VideoExportOptions o, VideoInfo v)
    {
        var (width, height) = o.SizeOf(v);
        return o.Format == VideoFormat.Sound ? NameOf(o.Format) : string.Format(Strings.ExportAbout, NameOf(o.Format), width, height, o.FpsOf(v));
    }

    static string NameOf(VideoFormat format) => format switch { VideoFormat.H264 => Strings.ExportH264, VideoFormat.Hevc => Strings.ExportHevc, VideoFormat.Av1 => Strings.ExportAv1, VideoFormat.Gif => Strings.ExportGif, _ => Strings.ExportSound };

    /// <summary>Vrai tant que l'essai n'est pas fini : un choix n'est grisé qu'en connaissance de cause.</summary>
    bool Can(VideoFormat format, bool hardware) => !able.TryGetValue((format, hardware), out bool yes) || yes;

    /// <summary>Les nombres à taper : la case, si elle sert, sa valeur, ses limites et ce qu'elle change.</summary>
    (TextBox Box, bool Used, double Now, double Least, double Most, Func<double, VideoExportOptions> Set)[] Numbers => [
        (WidthBox, options.IsFilm && options is { Height: null, Width: not null }, Math.Min(options.Width ?? video.Width, video.Width), VideoExportOptions.LeastWidth, Math.Max(VideoExportOptions.LeastWidth, video.Width), n => options with { Width = (int)n }),
        (RateBox, options.IsFilm && options.Mode == RateMode.Bitrate, options.Megabits, 0.1, 500, n => options with { Megabits = n }),
        (WeightBox, options.IsFilm && options.Mode == RateMode.Size, options.Megabytes, 0.1, 100_000, n => options with { Megabytes = n }),
        (GifWidthBox, options.Format == VideoFormat.Gif, Math.Min(options.GifWidth, video.Width), VideoExportOptions.LeastWidth, Math.Max(VideoExportOptions.LeastWidth, video.Width), n => options with { GifWidth = (int)n })];

    static string Text(double number) => number.ToString("0.##");

    /// <summary>La virgule et le point conviennent tous les deux.</summary>
    static double? Number(string? text) => double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) ? n : null;

    void Start()
    {
        PresetBox.SelectionChanged += (_, _) => { if (PresetBox.SelectedIndex > 0) Set(VideoExportOptions.Of((ExportPreset)(PresetBox.SelectedIndex - 1)) with { Encoder = options.Encoder }); };
        FormatBox.SelectionChanged += (_, _) => Pick(FormatBox, i => options with { Format = (VideoFormat)i });
        SizeBox.SelectionChanged += (_, _) => Pick(SizeBox, i => i == 0 ? options with { Height = null, Width = null } : i <= Heights.Length ? options with { Height = Heights[i - 1], Width = null } : options with { Height = null, Width = options.SizeOf(video).Width });
        FpsBox.SelectionChanged += (_, _) => Pick(FpsBox, i => options with { Fps = i == 0 ? null : Rates[i - 1] });
        ModeBox.SelectionChanged += (_, _) => Pick(ModeBox, i => options with { Mode = (RateMode)i });
        EncoderBox.SelectionChanged += (_, _) => Pick(EncoderBox, i => options with { Encoder = (EncoderChoice)i });
        SoundRateBox.SelectionChanged += (_, _) => Pick(SoundRateBox, i => options with { SoundRate = VideoExportOptions.SoundRates[i] });
        GifFpsBox.SelectionChanged += (_, _) => Pick(GifFpsBox, i => options with { GifFps = GifRates[i] });
        QualityBar.ValueChanged += (_, _) => { if (!filling) Set(options with { Quality = (int)Math.Round(QualityBar.Value) }); };
        OnCheck(SoundBox, on => Set(options with { Sound = on }));
        OnCheck(LoopBox, on => Set(options with { GifLoop = on }));
        foreach (var box in Numbers.Select(n => n.Box)) box.TextChanged += (_, _) => Typed(box);
        Refresh();
        Weigh();
        TryEncoders();
    }

    int[] Heights => [.. VideoExportOptions.Heights.Where(h => h < video.Height)];
    int[] Rates => [.. VideoExportOptions.Rates.Where(r => r < video.Fps)];
    int[] GifRates => [.. VideoExportOptions.GifRates.Where(r => r <= video.Fps || r == 5)];

    void Pick(ComboBox box, Func<int, VideoExportOptions> with) { if (!filling && box.SelectedIndex >= 0) Set(with(box.SelectedIndex)); }

    void Typed(TextBox box)
    {
        if (filling) return;
        var number = Numbers.First(n => n.Box == box);
        typing = box;
        if (Number(box.Text) is { } value && value >= number.Least && value <= number.Most && value != Number(Text(number.Now))) Set(number.Set(value));
        else Refresh(); // illisible : le dire, sans rien changer
        typing = null;
    }
    TextBox? typing; // la case où l'on écrit garde son texte, même faux

    void Set(VideoExportOptions wanted)
    {
        if (filling || wanted == options) return;
        options = wanted;
        refused = heavy = false;
        Refresh();
        Weigh();
    }

    /// <summary>Un encodeur annoncé ne marche pas toujours : chacun écrit quelques images, à l'écart.</summary>
    async void TryEncoders()
    {
        var found = await Task.Run(() => new[] { VideoFormat.H264, VideoFormat.Hevc, VideoFormat.Av1 }.SelectMany(f => new[] { (f, true), (f, false) }).ToDictionary(k => k, k => VideoExport.Works(k.f, k.Item2)));
        if (left) return;
        able = found;
        var before = options;
        Refresh(numbers: false); // on y tape peut-être déjà
        if (options == before) return;
        refused = heavy = false;
        Weigh();
    }
    internal bool Tested => able.Count > 0;

    VideoExportOptions Possible(VideoExportOptions o)
    {
        if (o.Format == VideoFormat.Sound && !video.HasSound || o.IsFilm && !Can(o.Format, true) && !Can(o.Format, false)) o = o with { Format = VideoFormat.H264 };
        if (o.IsFilm && o.Encoder != EncoderChoice.Auto && !Can(o.Format, o.Encoder == EncoderChoice.Hardware)) o = o with { Encoder = EncoderChoice.Auto };
        return o.SoundRate > VideoExport.MostSound ? o with { SoundRate = VideoExport.MostSound } : o;
    }

    void Refresh(bool numbers = true)
    {
        options = Possible(options);
        filling = true;
        try
        {
            var o = options;
            Fill(PresetBox, [(Strings.ExportCustom, null), (Strings.ExportLight, null), (Strings.ExportWeb, null), (Strings.ExportArchive, null), (Strings.ExportShortGif, null)], o.Preset is { } p ? (int)p + 1 : 0); // ordre d'ExportPreset
            Fill(FormatBox, [.. Enum.GetValues<VideoFormat>().Select(f => (NameOf(f), f == VideoFormat.Sound ? video.HasSound ? null : Strings.ExportNoSound : f == VideoFormat.Gif || Can(f, true) || Can(f, false) ? null : Strings.ExportNoEncoder))], (int)o.Format);
            var (width, height) = (o with { Height = null, Width = null, Format = VideoFormat.H264 }).SizeOf(video);
            int[] heights = Heights, rates = Rates, gifRates = GifRates;
            Fill(SizeBox, [(string.Format(Strings.ExportWhole, width, height), null), .. heights.Select(h => (string.Format(Strings.ExportHeight, h, (o with { Height = h, Format = VideoFormat.H264 }).SizeOf(video).Width), (string?)null)), (Strings.ExportFree, null)],
                o.Height is { } high ? Array.IndexOf(heights, high) + 1 : o.Width is null ? 0 : heights.Length + 1);
            Fill(FpsBox, [(string.Format(Strings.ExportSameFps, video.Fps), null), .. rates.Select(r => (string.Format(Strings.ExportFps, r), (string?)null))], o.Fps is { } fps ? Array.IndexOf(rates, fps) + 1 : 0);
            Fill(ModeBox, [(Strings.ExportByQuality, null), (Strings.ExportByRate, null), (Strings.ExportBySize, null)], (int)o.Mode); // ordre de RateMode
            Fill(EncoderBox, [(Strings.ExportAuto, null), (Strings.ExportHardware, Can(o.Format, true) ? null : Strings.ExportNoHardware), (Strings.ExportSoftware, Can(o.Format, false) ? null : Strings.ExportNoSoftware)], (int)o.Encoder); // ordre d'EncoderChoice
            Fill(SoundRateBox, [.. VideoExportOptions.SoundRates.Select(r => (string.Format(Strings.ExportKilobits, r), r > VideoExport.MostSound ? string.Format(Strings.ExportSoundLimit, VideoExport.MostSound) : null))], Array.IndexOf(VideoExportOptions.SoundRates, o.SoundRate));
            Fill(GifFpsBox, [.. gifRates.Select(r => (string.Format(Strings.ExportFps, r), (string?)null))], Array.IndexOf(gifRates, gifRates.MinBy(r => Math.Abs(r - o.GifFps))));
            QualityBar.Value = o.Quality;
            QualityText.Text = $"{o.Quality}";
            (SoundBox.IsChecked, SoundBox.IsEnabled, LoopBox.IsChecked) = (o.Sound && video.HasSound, video.HasSound, o.GifLoop);
            SoundRateBox.IsEnabled = o.HasSound(video);
            foreach (var n in Numbers) if (numbers && n.Box != typing && Number(n.Box.Text) != Number(Text(n.Now))) n.Box.Text = Text(n.Now);
            var used = Numbers;
            Reveal(o.IsFilm, SizeRow, FpsRow, ModeRow, EncoderRow, SoundRow);
            Reveal(used[0].Used, WidthRow); Reveal(used[1].Used, RateRow); Reveal(used[2].Used, WeightRow);
            Reveal(o.IsFilm && o.Mode == RateMode.Quality, QualityRow);
            Reveal(o.Format != VideoFormat.Gif, SoundRateRow);
            Reveal(o.Format == VideoFormat.Gif, GifWidthRow, GifFpsRow, LoopRow);
        }
        finally { filling = false; }
        Tell();
    }

    /// <summary>Ce qui empêche d'exporter ; null si tout va.</summary>
    string? Problem()
    {
        foreach (var n in Numbers) if (n.Used && !(Number(n.Box.Text) is { } value && value >= n.Least && value <= n.Most)) return string.Format(Strings.ExportNumber, n.Least, n.Most);
        if (options.IsFilm && options.Bits(video, cut.KeptFrames) is null) return Strings.ExportTooSmall;
        return refused ? Strings.ExportRefused : heavy ? Strings.ExportHeavy : null;
    }

    void Tell()
    {
        string? problem = Problem();
        SaveButton.IsEnabled = problem is null;
        string length = VideoWindow.Clock(video.TimeOf(cut.KeptFrames)), size = weight is { } bytes ? string.Format(Strings.ExportWeight, VideoWindow.Size(bytes)) : Strings.ExportWeighing;
        Say(problem ?? $"{size}\n{string.Format(Strings.ExportResult, Describe(options, video), length)}{(options.IsPoor(video, cut.KeptFrames) ? "\n" + Strings.ExportPoor : "")}");
    }

    async void Weigh()
    {
        weighing?.Cancel();
        weight = null;
        Tell();
        if (Problem() is not null) return;
        using var mine = weighing = new();
        var o = options;
        try
        {
            await Task.Delay(300, mine.Token); // le curseur glisse encore
            long size = await Task.Run(() => VideoExport.Estimate(video, cut, o, mine.Token), mine.Token);
            if (mine.IsCancellationRequested) return;
            heavy = o.HasLimit && size > o.Megabytes * 1.15e6; // moins, c'est peut-être l'erreur de la prévision
            weight = o.HasLimit ? Math.Min(size, (long)(o.Megabytes * 1e6)) : size;
            Tell();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (!mine.IsCancellationRequested)
        {
            Log.Error("Taille prévue d'un export", e);
            if (LostVideos.IsFull(e)) return; // le dossier provisoire est plein, pas forcément celui des vidéos
            refused = true;
            Tell();
        }
        catch (Exception) { } // ces réglages ne sont déjà plus ceux de l'écran
        finally { if (weighing == mine) weighing = null; }
    }

    void Leave() { left = true; weighing?.Cancel(); }
}
