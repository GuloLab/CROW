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
        await Screen.Until(() => Directory.GetFiles(App.VideoFolder, "*.mp4").Count(f => !LostVideos.IsWork(f)) == 2, "découpe enregistrée");
        string cut = Directory.GetFiles(App.VideoFolder, "*.mp4").Single(f => f != video.VideoPath);
        Assert.Equal(frames - 20, VideoInfo.Read(cut).Frames);
        await Screen.Until(() => home.All<HistoryCell>().Count(c => c.IsEffectivelyVisible && c.All<Image>().Any(i => i.Source is not null)) == 2, "deux vignettes");
        home.Keep("accueil-deux-videos");
        video.Close();
        home.Close();
    });
}
