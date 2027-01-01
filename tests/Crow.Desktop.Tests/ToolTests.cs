using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Xunit;
using Pixels = System.Windows.Media.Imaging.BitmapSource;
using PixelRect = Crow.Capture.PixelRect;

namespace Crow.Tests;

/// <summary>Lot 6 : page qui défile, texte d'une image, guides, élément d'une fenêtre, reprise d'une image, données sensibles et préréglages. Le bureau, la page et la lecture sont fabriqués.</summary>
public sealed class ToolTests
{
    static Button Named(Visual on, string name) => on.All<Button>().First(b => AutomationProperties.GetName(b) == name);

    /// <summary>Une longue page blanche semée de blocs de couleur, tous différents.</summary>
    static Pixels Tall(int width, int height)
    {
        var p = new uint[width * height];
        Array.Fill(p, 0xFFFFFFFF);
        var random = new Random(6);
        for (int top = 10; top < height - 20; top += 24)
            for (int left = 10 + random.Next(30); left < width - 60; left += 40 + random.Next(80))
            {
                uint color = 0xFF000000 | (uint)random.Next(0x1000000);
                int w = 20 + random.Next(40), h = 8 + random.Next(10);
                for (int y = top; y < top + h; y++) p.AsSpan(y * width + left, w).Fill(color);
            }
        return Pixels.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, p, width * 4);
    }

    static Pixels Part(Pixels page, int top, int height) => new System.Windows.Media.Imaging.CroppedBitmap(page, new(0, top, page.PixelWidth, height));

    static async Task<EditorWindow> Editor(int tries = 500)
    {
        EditorWindow? editor = null;
        await Screen.Until(() => (editor = App.Windows.OfType<EditorWindow>().SingleOrDefault()) is not null, "éditeur", tries);
        return editor!;
    }

    /// <summary>Répond à la question posée avant le défilement.</summary>
    static async Task Answer(params Key[] keys)
    {
        await Screen.Until(() => ScrollChoice.Current is not null, "question");
        Screen.Jobs();
        foreach (var key in keys) ScrollChoice.Current!.Press(key);
    }

    [Fact]
    public Task A_page_is_scrolled_and_assembled() => Screen.Run(async () =>
    {
        var page = Tall(400, 1200);
        int offset = 0, turns = 0;
        App.Freeze = () => Task.FromResult(Desk.Of(Part(page, 0, 300), [new(0, 0, 400, 300)], (200, 100)));
        App.Watch = (zone, scale) => Task.FromResult(new View(_ => Part(page, offset, 300), notches => { turns++; offset = Math.Clamp(offset + notches * 40, 0, 900); return true; }, () => false) { Erases = true });
        App.Capture(null, new(CaptureKind.Screen, CaptureUse.Scroll));
        await Answer(Key.Enter); // automatique est proposé d'abord
        var editor = await Editor();
        Assert.Equal((400, 1200), (editor.Document.Crop.Width, editor.Document.Crop.Height)); // jusqu'au bas de la page
        Assert.InRange(turns, 3, 40);
        Assert.Empty(editor.Document.Items); // le pointeur n'a rien à faire sur une page assemblée
        editor.Close();
    });

    [Fact]
    public Task The_user_takes_over_and_escape_ends() => Screen.Run(async () =>
    {
        var page = Tall(400, 600);
        bool done = false;
        App.Freeze = () => Task.FromResult(Desk.Of(Part(page, 0, 300), [new(0, 0, 400, 300)], (200, 100)));
        App.Watch = (zone, scale) => Task.FromResult(new View(_ => Part(page, 0, 300), _ => false, () => done)); // Wayland : pas de molette
        App.Capture(null, new(CaptureKind.Screen, CaptureUse.Scroll));
        await Answer(Key.Enter);
        await Task.Delay(600);
        Assert.Empty(App.Windows);
        done = true;
        var editor = await Editor();
        Assert.Equal(300, editor.Document.Crop.Height);
        editor.Close();
    });

    [Fact]
    public Task The_user_scrolls_by_hand_and_the_choice_is_kept() => Screen.Run(async () =>
    {
        var page = Tall(400, 1200);
        int offset = 0, turns = 0;
        bool done = false;
        App.Freeze = () => Task.FromResult(Desk.Of(Part(page, 0, 300), [new(0, 0, 400, 300)], (200, 100)));
        App.Watch = (zone, scale) => Task.FromResult(new View(_ => Part(page, Volatile.Read(ref offset), 300), _ => { turns++; return true; }, () => done) { Erases = true });
        App.Capture(null, new(CaptureKind.Screen, CaptureUse.Scroll));
        await Answer(Key.Right, Key.Enter);
        await Screen.Until(() => App.Settings.ScrollByHand, "choix gardé");
        await Task.Delay(400);
        for (int i = 0; i < 6; i++) { Volatile.Write(ref offset, offset + 50); await Task.Delay(150); Screen.Jobs(); }
        done = true;
        var editor = await Editor();
        Assert.Equal((600, 0), (editor.Document.Crop.Height, turns)); // CROW n'a pas touché à la molette
        editor.Close();

        App.Capture(null, new(CaptureKind.Screen, CaptureUse.Scroll));
        await Screen.Until(() => ScrollChoice.Current is not null, "question");
        Screen.Jobs();
        Assert.Contains("accent", Named(ScrollChoice.Current!, Strings.ScrollAskHand).Classes);
        await Answer(Key.Escape);
        await Task.Delay(300);
        Screen.Jobs();
        Assert.Empty(App.Windows); // abandonnée
        Assert.Single(RecentCaptures.List(App.LibraryFolder));
    });

    [Fact]
    public Task Without_room_for_its_bar_wayland_refuses() => Screen.Run(async () =>
    {
        App.Watch = (zone, scale) => Task.FromResult(new View(_ => Screen.Page(), _ => false, () => false)); // la barre ne peut pas être effacée
        App.Capture(null, new(CaptureKind.AllScreens, CaptureUse.Scroll));
        await Answer(Key.Enter);
        await Screen.Until(() => Screen.Asked.Contains(Strings.ModeScroll), "refus");
        Assert.Empty(App.Windows);
    });

    [Fact]
    public Task Text_is_read_then_copied() => Screen.Run(async () =>
    {
        var engine = ScreenText.Engine;
        try
        {
            ScreenText.Engine = () => (_ => Task.FromResult<List<List<TextWord>>>([[new("Bonjour", new(10, 10, 60, 12)), new("CROW", new(80, 10, 40, 12))], [new("ligne", new(10, 30, 40, 12))]]), 32000);
            App.Capture(null, new(CaptureKind.Screen, CaptureUse.Text));
            await Screen.Until(() => Screen.Asked.Contains(Strings.TextCopied) || Screen.Asked.Contains(Strings.CopyFailedTitle), "texte lu");
            Assert.Equal(Strings.TextCopied, Screen.Asked[^1]);
            Assert.Equal($"Bonjour CROW{Environment.NewLine}ligne", await new Window().Clipboard!.TryGetTextAsync());
            Assert.Empty(App.Windows);
            ScreenText.Engine = () => null; // rien n'est installé pour lire
            App.Capture(null, new(CaptureKind.Screen, CaptureUse.Text));
            await Screen.Until(() => Screen.Asked.Contains(Strings.TextFailedTitle), "lecture impossible");
        }
        finally { ScreenText.Engine = engine; }
    });

    [Fact]
    public Task Each_click_becomes_a_step_of_a_guide() => Screen.Run(async () =>
    {
        bool down = false;
        App.Steps = (taken, ours) => (new StepRecorder(taken, z => Screen.Page(z.Width, z.Height), new(k => (k == VIRTUAL_KEY.VK_LBUTTON && down, false), () => (350, 250)), _ => new PixelRect(300, 200, 400, 300), _ => "Enregistrer"), null);
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        App.RecordSteps(home);
        Assert.False(home.IsVisible); // CROW ne se photographie pas
        await Task.Delay(100);
        down = true;
        await Task.Delay(100);
        down = false;
        await Screen.Until(() => RecentCaptures.List(App.LibraryFolder).Count == 1, "étape");
        App.Capture(null, new(CaptureKind.Zone)); // la touche de capture termine le guide
        GuideWindow? guide = null;
        await Screen.Until(() => (guide = App.Windows.OfType<GuideWindow>().SingleOrDefault()) is not null, "guide");
        Assert.True(home.IsVisible);
        guide!.Keep("guide");
        Assert.Contains(guide!.All<TextBox>(), t => t.Text == "Cliquez sur « Enregistrer ».");
        string file = Path.Combine(App.Folder, "guide.md");
        await guide!.Export(file, Guides.WriteMarkdown);
        Assert.Contains("Enregistrer", File.ReadAllText(file));
        guide.Close();
        await Screen.Until(() => App.Windows.OfType<GuideWindow>().FirstOrDefault() is null, "guide fermé");
        home.Close();
    });

    [Fact]
    public Task Quitting_keeps_the_last_words_of_a_guide() => Screen.Run(async () =>
    {
        var id = Guid.NewGuid();
        string path = Screen.Saved("a", Screen.Page(), d => d with { Guide = new(id, "Avant", 1, "") });
        App.OpenGuide(id);
        GuideWindow? guide = null;
        await Screen.Until(() => (guide = App.Windows.OfType<GuideWindow>().SingleOrDefault()) is not null, "guide");
        guide!.All<TextBox>().First(t => t.Text == "Avant").Text = "Après";
        App.Quit();
        await Screen.Until(() => App.Windows.Count == 0, "guide fermé");
        Assert.Equal("Après", CrowFile.Read(path).Document.Guide!.Title);
    });

    [Fact]
    public Task The_selector_offers_an_element_a_page_and_its_text() => Screen.Run(async () =>
    {
        var desk = Screen.Desk() with { ElementAt = _ => Task.FromResult<PixelRect?>(new PixelRect(310, 210, 60, 24)) };
        async Task<(PixelRect? Zone, bool, int, CaptureUse Use, nuint)> Choose(Action<SelectorWindow> act)
        {
            var result = Selector.Choose(desk, new(CaptureKind.Zone));
            Screen.Jobs();
            act(Selector.Current!.Windows[0]);
            await Screen.Until(() => result.IsCompleted, "zone choisie");
            return await result;
        }
        var element = await Choose(w => { w.Press(Key.I); w.MouseMove(new(320, 220)); w.Keep("selecteur-element"); w.Click(new Avalonia.Point(320, 220)); });
        Assert.Equal(new PixelRect(310, 210, 60, 24), element.Zone);
        Assert.Equal(CaptureUse.Scroll, (await Choose(w => { w.Press(Key.R); w.Click(new Avalonia.Point(650, 400)); })).Use);
        Assert.Equal(CaptureUse.Text, (await Choose(w => { w.Press(Key.X); w.Click(new Avalonia.Point(650, 400)); })).Use);
        desk = desk with { ElementAt = null }; // Wayland
        await Choose(w => { w.Press(Key.I); Assert.Equal(Strings.DeskNoElement, Selector.Current!.Hint); w.Press(Key.Escape); });
    });

    [Fact]
    public Task A_capture_takes_a_new_image_under_its_annotations() => Screen.Run(async () =>
    {
        string path = Screen.Saved("avant", Screen.Page(), d => d with { Items = d.Items.Add(new Redaction(new(10, 10), new(50, 50)) { Style = new(System.Windows.Media.Colors.Black, 4) }) });
        var editor = Screen.Open(path);
        App.Renew(editor);
        await Screen.Until(() => Selector.Current is not null, "sélecteur");
        Selector.Current!.Windows[0].Press(Key.E); // l'écran entier
        await Screen.Until(() => editor.Document.Source.Width == 1400, "image reprise");
        Assert.Equal(path, editor.ProjectPath);
        Assert.IsType<Redaction>(Assert.Single(editor.Document.Items));
        Assert.Single(RecentCaptures.List(App.LibraryFolder)); // pas de nouvelle capture
        editor.Close();
    });

    [Fact]
    public Task Sensitive_data_read_in_the_image_is_masked() => Screen.Run(async () =>
    {
        var engine = ScreenText.Engine;
        try
        {
            ScreenText.Engine = () => (_ => Task.FromResult<List<List<TextWord>>>([[new("Courriel", new(40, 40, 120, 28)), new("jean.dupont@exemple.fr", new(180, 40, 300, 28))]]), 32000);
            var editor = Screen.Open(Screen.Saved("mail", Screen.Page()));
            var button = Named(editor, Strings.Suggest);
            if (!button.IsEffectivelyVisible) editor.Click(Named(editor, Strings.GroupImage));
            editor.Click(button);
            await Screen.Until(() => editor.Document.Items.Count > 0, "masque");
            var mask = Assert.IsType<Redaction>(Assert.Single(editor.Document.Items));
            Assert.InRange(mask.From.X, 80, 95); // le texte avait été lu deux fois plus grand
            editor.Close();
        }
        finally { ScreenText.Engine = engine; }
    });

    /// <summary>Tournée pendant la lecture, l'image est relue : les masques tombaient à côté, et la donnée restait lisible.</summary>
    [Fact]
    public Task An_image_turned_while_it_is_read_is_read_again() => Screen.Run(async () =>
    {
        var engine = ScreenText.Engine;
        try
        {
            App.Update(App.Settings with { ReadCaptures = false }); // l'historique lirait aussi
            var first = new TaskCompletionSource<List<List<TextWord>>>();
            int reads = 0;
            ScreenText.Engine = () => (_ => ++reads == 1 ? first.Task : Task.FromResult<List<List<TextWord>>>([[new("jean.dupont@exemple.fr", new(20, 400, 300, 28))]]), 32000);
            var editor = Screen.Open(Screen.Saved("mail", Screen.Page()));
            var button = Named(editor, Strings.Suggest);
            if (!button.IsEffectivelyVisible) editor.Click(Named(editor, Strings.GroupImage));
            editor.Click(button);
            await Screen.Until(() => reads == 1, "première lecture");
            editor.Press(Key.R, RawInputModifiers.Control);
            first.SetResult([[new("jean.dupont@exemple.fr", new(180, 40, 300, 28))]]);
            await Screen.Until(() => editor.Document.Items.Count > 0, "masque");
            var mask = Assert.IsType<Redaction>(Assert.Single(editor.Document.Items));
            Assert.InRange(mask.From.Y, 180, 200); // là où la seconde lecture, deux fois plus grande, l'a trouvée
            editor.Close();
        }
        finally { ScreenText.Engine = engine; }
    });

    [Fact]
    public Task A_guide_asked_twice_opens_once() => Screen.Run(async () =>
    {
        var id = Guid.NewGuid();
        Screen.Saved("a", Screen.Page(), d => d with { Guide = new(id, "Étape", 1, "") });
        App.OpenGuide(id);
        App.OpenGuide(id);
        await Screen.Until(() => App.Windows.OfType<GuideWindow>().Any(), "guide");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Single(App.Windows.OfType<GuideWindow>()).Close();
        await Screen.Until(() => App.Windows.Count == 0, "guide fermé");
    });

    [Fact]
    public Task A_template_created_twice_makes_one_project() => Screen.Run(async () =>
    {
        foreach (string name in new[] { "a", "b", "c" }) Screen.Saved(name, Screen.Page());
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        var window = new TemplateWindow();
        window.Show(home);
        List<Avalonia.Controls.Primitives.ToggleButton> Cells() => [.. window.All<Avalonia.Controls.Primitives.ToggleButton>().Where(c => c.Tag is string)];
        await Screen.Until(() => Cells().Count == 3, "captures");
        void Press(Button button) { button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
        var create = window.All<Button>().Single(b => b.Content is string s && s == Strings.TemplateCreate);
        Press(Cells()[0]); Press(Cells()[1]);
        Press(create);
        Press(Cells()[2]); // le bouton se rallume
        Press(create);
        await Screen.Until(() => App.Windows.OfType<EditorWindow>().Any(), "projet");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(4, RecentCaptures.List(App.LibraryFolder).Count);
        foreach (var w in App.Windows.OfType<EditorWindow>().ToList()) w.Close();
        home.Close();
    });

    [Fact]
    public Task A_preset_runs_from_the_command_line_and_the_settings() => Screen.Run(async () =>
    {
        App.Update(App.Settings with { Presets = [new("Écran") { Kind = CaptureKind.Screen, Target = CaptureTarget.Clipboard }] });
        App.Receive(CommandLine.Pack(["--preset", "écran"], App.Folder));
        await Screen.Until(() => Screen.Asked.Contains(Strings.PresetCopied), "préréglage");
        App.Receive(CommandLine.Pack(["--preset", "lune"], App.Folder));
        Assert.Equal(Strings.CommandFailed, Screen.Asked[^1]);

        App.ShowSettings();
        var settings = App.Windows.OfType<SettingsWindow>().Single();
        settings.All<Button>().First(b => b.Content is string s && s == Strings.PresetAdd.Replace("_", "")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); // plus bas que l'écran
        Assert.Equal(["Écran", string.Format(Strings.PresetName, 2)], App.Settings.Presets.Select(p => p.Name));
        settings.Keep("reglages-preregalges");
        settings.All<Button>().First(b => b.Content is string s && s == Strings.PresetRemove).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([string.Format(Strings.PresetName, 2)], App.Settings.Presets.Select(p => p.Name));
        settings.Close();
    });

    [Fact]
    public Task The_main_window_starts_without_a_capture() => Screen.Run(async () =>
    {
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        Assert.Contains(home.All<Button>(), b => AutomationProperties.GetName(b) == Strings.ModeScroll);
        home.Press(Key.N, RawInputModifiers.Control);
        var editor = await Editor();
        Assert.Equal((1600, 900), (editor.Document.Crop.Width, editor.Document.Crop.Height));
        editor.Close();
        home.Close();
    });

    [Fact]
    public void A_half_clear_window_is_laid_on_what_is_under() => Assert.Equal(0xFF7F7FFFu, X11.Over(0x80000080, 0xFFFFFFFF));
}
