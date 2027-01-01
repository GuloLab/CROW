using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using SkiaSharp;
using PixelRect = Crow.Capture.PixelRect;
using Xunit;

namespace Crow.Tests;

/// <summary>Filmer, revoir et découper, sans écran : la scène est fabriquée. Ce qui écrit ou lit une vidéo demande GStreamer, et ne tourne que sous Linux.</summary>
public sealed class FilmTests
{
    static Button Named(Window w, string name) => w.All<Button>().First(b => AutomationProperties.GetName(b) == name);

    /// <summary>Un carré clair qui avance sur fond vert.</summary>
    sealed class Moving(PixelRect content) : IScene
    {
        int n;
        public PixelRect Content => content;
        public double Scale => 1;
        public bool Ready => true;
        public bool Gone => false;
        public void Dispose() { }
        public void Draw(SKCanvas canvas, SKSamplingOptions smooth)
        {
            canvas.Clear(new(0x2E, 0x9E, 0x44));
            using var paint = new SKPaint { Color = new(0xF4, 0xF6, 0xFA) };
            canvas.DrawRect(n++ * 2 % content.Width, content.Height / 3, 80, 80, paint);
        }
        public (bool Inside, bool Typing) Aims(int x, int y) => (true, true);
    }

    [Fact]
    public void The_bar_never_stands_in_what_is_filmed()
    {
        PixelRect[] one = [new(0, 0, 1400, 900)], two = [.. one, new(1400, 0, 1000, 800)];
        foreach (var (zone, screens, expected) in new (PixelRect, PixelRect[], (int, int)?)[]
        {
            (new(300, 200, 400, 300), one, (389, 140)),   // au-dessus
            (new(300, 10, 400, 300), one, (389, 322)),    // en dessous
            (new(300, 0, 400, 900), one, (712, 426)),     // à droite
            (new(1000, 0, 400, 900), one, (766, 426)),    // à gauche
            (new(0, 0, 1400, 900), one, null),            // tout l'écran, et il n'y en a qu'un
            (new(0, 0, 1400, 900), two, (1412, 426)),     // l'autre écran
            (new(-20, 100, 60, 60), one, (0, 40)),        // jamais hors de l'écran
        })
            Assert.Equal(expected, RecordingBar.PlaceFor(zone, screens, 222, 48, 12));
    }

    [Fact]
    public void A_window_is_found_by_its_transparency()
    {
        var pixels = new uint[100 * 60];
        Array.Fill(pixels, 0x30000000u); // ombre
        for (int y = 5; y < 45; y++) pixels.AsSpan(y * 100 + 10, 70).Fill(0xFF808080);
        (pixels[5 * 100 + 10], pixels[44 * 100 + 79]) = (0, 0); // coins arrondis
        Assert.Equal(new PixelRect(10, 5, 70, 40), Portal.Film.Solid(pixels, 100, 60));
        Array.Clear(pixels);
        Assert.Equal(new PixelRect(0, 0, 100, 60), Portal.Film.Solid(pixels, 100, 60)); // format sans transparence
    }

    [Fact]
    public void Every_screen_in_the_zone_must_be_shared()
    {
        PixelRect left = new(0, 0, 1920, 1080), right = new(1920, 0, 1280, 1024), all = new(0, 0, 3200, 1080);
        PixelRect[] screens = [left, right];
        foreach (var (zone, shared, scale, expected) in new (PixelRect, PixelRect?[], double, bool)[]
        {
            (all, [left], 1, false),                               // un seul écran coché : l'autre serait noir
            (all, [right], 1, false),
            (all, [right, left], 1, true),
            (all, [all], 1, true),                                 // tout le bureau d'un seul tenant
            (left, [left], 1, true),
            (left, [right], 1, false),
            (new(1900, 100, 40, 40), [left], 1, false),            // à cheval
            (new(0, 0, 4800, 1620), [left], 1.5, false),           // image plus grande que la place des fenêtres
            (new(0, 0, 4800, 1620), [left, right], 1.5, true),
            (all, [left with { Width = 1921 }], 1, false),         // un pixel de trop ne montre pas l'écran voisin
            (all, [null], 1, false),                               // places inconnues : le nombre seul
            (all, [null, null], 1, true),
            (left, [null], 1, true),
        })
            Assert.Equal(expected, Portal.Shows(zone, screens, [.. shared.Select((p, i) => ((uint)i, p))], scale));
    }

    [Fact]
    public Task The_selector_films_a_zone_or_a_window() => Screen.Run(async () =>
    {
        App.Settings = App.Settings with { RecordSound = false };
        var desk = Screen.Desk() with { Handles = [7, 9] };
        async Task<(PixelRect? Zone, bool, int, CaptureUse Use, nuint Window)> Choose(Action<SelectorWindow> act, CaptureUse use)
        {
            var result = Selector.Choose(desk, new(CaptureKind.Zone, use));
            Screen.Jobs();
            act(Selector.Current!.Windows[0]);
            await Screen.Until(() => result.IsCompleted, "zone choisie");
            return await result;
        }
        var window = await Choose(w => { w.Press(Key.V); w.Press(Key.S); w.Keep("selecteur-video"); w.Click(new Point(350, 250)); }, CaptureUse.Photo);
        Assert.Equal((new PixelRect(300, 200, 400, 300), CaptureUse.Video, (nuint)7), (window.Zone, window.Use, window.Window));
        Assert.True(App.Settings.RecordSound);
        Assert.False(App.Settings.RecordMicrophone);
        var zone = await Choose(w => { w.MouseMove(new(100, 100)); w.MouseDown(new(100, 100), MouseButton.Left); w.MouseMove(new(299, 199), RawInputModifiers.LeftMouseButton); w.MouseUp(new(299, 199), MouseButton.Left); }, CaptureUse.Video);
        Assert.Equal((new PixelRect(100, 100, 200, 100), CaptureUse.Video, (nuint)0), (zone.Zone, zone.Use, zone.Window));
    });

    [Fact]
    public Task The_videos_tab_shows_videos_and_their_choices() => Screen.Run(async () =>
    {
        Screen.Saved("a", Screen.Page());
        Directory.CreateDirectory(App.VideoFolder);
        File.WriteAllBytes(Path.Combine(App.VideoFolder, "illisible.mp4"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(App.VideoFolder, "en cours.part.mp4"), new byte[1000]);
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        (home.Width, home.Height) = (1000, 700);
        List<HistoryCell> Cells() => [.. home.All<HistoryCell>().Where(c => c.IsEffectivelyVisible)];
        await Screen.Until(() => Cells() is [{ Item.IsVideo: false }], "la capture seule");
        home.Press(Key.Tab, RawInputModifiers.Control);
        Assert.True(App.Settings.VideoTab);
        await Screen.Until(() => Cells() is [{ Item.IsVideo: true }], "la vidéo seule");
        home.Keep("accueil-videos");
        var sound = home.All<CheckBox>().First(b => b.IsEffectivelyVisible && b.Content as string == Strings.SoundShort.Replace("_", ""));
        home.Click(sound);
        Assert.False(App.Settings.RecordSound);

        App.OpenVideo(Cells()[0].Item.Path); // abîmée : le dire, sans rien casser
        var video = App.Windows.OfType<VideoWindow>().Single();
        await Screen.Until(() => video.Message == Strings.VideoUnreadable, "vidéo illisible");
        Assert.False(video.PlayButton.IsEnabled);
        video.Close();
        home.Close();
    });

    /// <summary>Sans fichier ni GStreamer : seulement ce que montre la fenêtre.</summary>
    [Fact]
    public Task The_export_window_shows_what_each_format_needs() => Screen.Run(async () =>
    {
        var w = new ExportWindow(new("absente.mp4", 1280, 720, 60, 600, true), new(600), new() { Mode = RateMode.Bitrate });
        w.Show();
        Screen.Jobs();
        Assert.Equal((3, 4), (w.SizeBox.ItemCount, w.FpsBox.ItemCount)); // rien de plus grand ni de plus rapide que l'original
        Assert.True(w.RateRow.IsVisible && w.SoundRow.IsVisible && !w.QualityRow.IsVisible && !w.GifWidthRow.IsVisible);
        w.RateBox.Text = "0";
        await Screen.Until(() => w.Tested, "les encodeurs essayés"); // leur réponse ne remplace pas ce qui est tapé
        Screen.Jobs();
        Assert.Equal((false, string.Format(Strings.ExportNumber, 0.1, 500), "0"), (w.SaveButton.IsEnabled, w.About.Text, w.RateBox.Text));
        w.RateBox.Text = "2,5";
        Screen.Jobs();
        Assert.Equal(2.5, w.Options.Megabits);
        w.PresetBox.SelectedIndex = 1 + (int)ExportPreset.Light;
        Screen.Jobs();
        Assert.Equal((VideoExportOptions.Of(ExportPreset.Light), "10", 1), (w.Options, w.WeightBox.Text, w.PresetBox.SelectedIndex));
        w.Keep("export-leger");
        w.FormatBox.SelectedIndex = (int)VideoFormat.Gif;
        Screen.Jobs();
        Assert.True(w.GifWidthRow.IsVisible && w.LoopRow.IsVisible && !w.WeightRow.IsVisible && !w.EncoderRow.IsVisible);
        w.Close();
    });

    [Fact]
    public Task Filming_pauses_stops_and_opens_the_video_to_cut() => Screen.Run(async () =>
    {
        Assert.SkipUnless(Gst.Missing == "", $"Manque : {Gst.Missing}");
        App.Settings = App.Settings with { RecordSound = false, VideoTab = true, VideoFps = 30 };
        App.Prepare = (target, _) => Task.FromResult(new Stage(() => new Moving(target.Zone)));
        VideoPlayer.Speaker = "fakesink sync=true";
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        (home.Width, home.Height) = (1000, 700);
        Screen.Jobs();
        home.Click(Named(home, Strings.ModeZone));
        await Screen.Until(() => Selector.Current is not null, "sélecteur");
        var select = Selector.Current!.Windows[0];
        select.MouseMove(new(100, 100));
        select.MouseDown(new(100, 100), MouseButton.Left);
        select.MouseMove(new(739, 459), RawInputModifiers.LeftMouseButton);
        select.MouseUp(new(739, 459), MouseButton.Left);
        await Screen.Until(() => App.IsFilming, "vidéo commencée");
        Assert.False(home.IsVisible);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        App.Pause(true);
        Assert.True(App.IsPaused);
        App.ShowMain(); // rappelée pendant la vidéo : elle propose de l'arrêter
        Screen.Jobs();
        home.Keep("accueil-filme");
        App.Pause(false);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        home.Click(Named(home, Strings.ModeFilmStop));
        VideoWindow? video = null;
        await Screen.Until(() => (video = App.Windows.OfType<VideoWindow>().SingleOrDefault()) is { HasPicture: true }, "vidéo ouverte");
        Assert.False(App.IsFilming);
        Assert.True(home.IsVisible);
        Assert.InRange(video!.Session!.Frames, 50, 75);

        // Retirer le milieu, à la souris, puis enregistrer.
        int frames = video.Session.Frames;
        Point At(int frame) => video.Line.TranslatePoint(new(video.Line.X(frame), 30), video)!.Value;
        Assert.False(video.Mp4Button.IsEnabled);
        video.MouseDown(At(10), MouseButton.Left);
        video.MouseMove(At(20), RawInputModifiers.LeftMouseButton);
        video.MouseMove(At(30), RawInputModifiers.LeftMouseButton);
        video.MouseUp(At(30), MouseButton.Left);
        Screen.Jobs();
        video.Click(video.RemoveButton);
        Assert.Equal(frames - 20, video.Session.Cut.KeptFrames);
        video.Keep("decoupe");
        video.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal(frames, video.Session.Cut.KeptFrames);
        video.Press(Key.Y, RawInputModifiers.Control);
        video.Click(video.Mp4Button);
        Assert.True(video.IsExporting);
        Assert.False(App.Recycle(video.VideoPath)); // l'export la lit encore
        Assert.True(video.IsVisible && File.Exists(video.VideoPath));
        await Screen.Until(() => Directory.GetFiles(App.VideoFolder, "*.mp4").Count(f => !LostVideos.IsWork(f)) == 2, "découpe enregistrée");
        string cut = Directory.GetFiles(App.VideoFolder, "*.mp4").Single(f => f != video.VideoPath);
        Assert.Equal(frames - 20, VideoInfo.Read(cut).Frames);

        // REC-12 : la fenêtre d'export, au clavier ; annulée, puis pour de bon.
        ExportWindow Exporting() => video.OwnedWindows.OfType<ExportWindow>().Single();
        await Screen.Until(() => video.ExportButton.IsEnabled, "export possible");
        video.Press(Key.E, RawInputModifiers.Control);
        Exporting().Press(Key.Escape);
        Assert.Empty(video.OwnedWindows);
        Assert.Null(App.Settings.VideoExport);
        video.Click(video.ExportButton);
        var export = Exporting();
        export.SizeBox.SelectedIndex = export.SizeBox.ItemCount - 1; // largeur libre
        export.WidthBox.Focus();
        export.WidthBox.Text = "320";
        await Screen.Until(() => export.Options.Width == 320, "largeur lue"); // Avalonia annonce le texte au tour suivant
        export.FpsBox.SelectedIndex = 2; // 15 images par seconde
        await Screen.Until(() => export.About.Text!.StartsWith(Strings.ExportWeight.Split('{')[0]), "taille prévue");
        export.Keep("export");
        export.Press(Key.Enter);
        Assert.Equal((320, 15), (App.Settings.VideoExport!.Width, App.Settings.VideoExport.Fps));
        await Screen.Until(() => Directory.GetFiles(App.VideoFolder, "*.mp4").Count(f => !LostVideos.IsWork(f)) == 3 && video.ExportButton.IsEnabled, "export enregistré");
        var small = VideoInfo.Read(Directory.GetFiles(App.VideoFolder, "*.mp4").Single(f => f != video.VideoPath && f != cut));
        Assert.Equal((320, 180, 15), (small.Width, small.Height, small.Fps));
        Assert.Equal((frames - 20 + 1) / 2, small.Frames);
        File.Delete(small.Path);
        await Screen.Until(() => home.All<HistoryCell>().Count(c => c.IsEffectivelyVisible && c.All<Image>().Any(i => i.Source is not null)) == 2, "deux vignettes");
        home.Keep("accueil-deux-videos");
        video.Click(video.Mp4Button);
        video.Close();
        Assert.False(App.Recycle(video.VideoPath)); // fenêtre fermée, l'export continue
        Assert.True(App.IsWritingVideo);
        await Screen.Until(() => !App.IsWritingVideo, "export fini");
        Assert.True(App.Recycle(video.VideoPath));
        Assert.Empty(App.Windows.OfType<VideoWindow>());
        home.Close();
    });
}
