using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Crow.Capture;
using Crow.Overlay;
using Crow.Library;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using PixelRect = Crow.Capture.PixelRect;
using Pointer = Crow.Write.Pointer;
using Xunit;

namespace Crow.Tests;

public class CaptureTests
{
    /// <summary>Ouvre le sélecteur sur le bureau fabriqué, agit, puis donne la zone choisie.</summary>
    static async Task<(PixelRect? Zone, bool Pointer, int Again, CaptureUse Use, nuint Window)> Choose(CaptureRequest request, Action<SelectorWindow, SelectorWindow> act, Desk? desk = null)
    {
        var result = Selector.Choose(desk ?? Screen.Desk(), request);
        Screen.Jobs();
        var windows = Selector.Current!.Windows;
        Assert.Equal(2, windows.Count);
        act(windows[0], windows[1]);
        await Screen.Until(() => result.IsCompleted, "zone choisie");
        Assert.DoesNotContain(windows, w => w.IsVisible); // plus rien à l'écran
        return await result;
    }
    static void Drag(Window w, double x, double y, double toX, double toY, RawInputModifiers keys = default)
    {
        w.MouseMove(new(x, y));
        w.MouseDown(new(x, y), MouseButton.Left);
        w.MouseMove(new(toX, toY), keys | RawInputModifiers.LeftMouseButton);
        Screen.Jobs();
    }

    [Fact]
    public Task Dragging_gives_the_zone_even_across_screens() => Screen.Run(async () =>
    {
        var chosen = await Choose(new(CaptureKind.Zone), (w, _) =>
        {
            w.Keep("selecteur");
            Drag(w, 1200, 100, 1599, 399);
            w.Keep("selecteur-trace");
            w.MouseUp(new(1599, 399), MouseButton.Left);
        });
        Assert.Equal(new PixelRect(1200, 100, 400, 300), chosen.Zone);
        Assert.Equal(chosen.Zone, App.Settings.LastRegion);
        Assert.Equal(chosen.Zone, (await Selector.Choose(Screen.Desk(), new(CaptureKind.LastZone))).Zone); // sans rien montrer
    });

    [Fact]
    public Task A_click_takes_the_window_on_top_or_the_screen() => Screen.Run(async () =>
    {
        Assert.Equal(new PixelRect(300, 200, 400, 300), (await Choose(new(CaptureKind.Zone), (w, _) => w.Click(new Avalonia.Point(650, 400)))).Zone);
        Assert.Equal(new PixelRect(600, 300, 400, 400), (await Choose(new(CaptureKind.Window), (w, _) => w.Click(new Avalonia.Point(800, 600)))).Zone);
        Assert.Equal(new PixelRect(1400, 0, 1000, 800), (await Choose(new(CaptureKind.Zone), (_, second) => second.Click(new Avalonia.Point(500, 500)))).Zone);
    });

    [Fact]
    public Task The_keyboard_is_enough_and_the_mouse_follows() => Screen.Run(async () =>
    {
        var moves = new List<(int, int)>();
        var desk = Screen.Desk() with { MoveMouse = (x, y) => moves.Add((x, y)) };
        var chosen = await Choose(new(CaptureKind.Zone), (w, _) =>
        {
            w.Press(Key.Enter);
            for (int i = 0; i < 5; i++) { w.Press(Key.Right, RawInputModifiers.Shift); w.MouseMove(new(500, 400)); } // écho en retard de la souris
            w.Press(Key.Down, RawInputModifiers.Shift);
            w.Press(Key.Up);
            w.Keep("selecteur-clavier");
            w.Press(Key.Enter);
        }, desk);
        Assert.Equal(new PixelRect(500, 400, 51, 10), chosen.Zone);
        Assert.Equal((550, 409), moves[^1]);
        Assert.Equal(new PixelRect(0, 0, 1400, 800), (await Choose(new(CaptureKind.Zone), (w, _) => w.Press(Key.E))).Zone);
        Assert.Equal(new PixelRect(0, 0, 2400, 800), (await Choose(new(CaptureKind.Zone), (w, _) => w.Press(Key.T))).Zone);
        Assert.Null((await Choose(new(CaptureKind.Zone), (w, _) => w.Press(Key.Escape))).Zone);
        Assert.Null((await Choose(new(CaptureKind.Zone), (w, _) => { w.MouseDown(new(400, 400), MouseButton.Right); w.MouseUp(new(400, 400), MouseButton.Right); })).Zone);
    });

    [Fact]
    public Task An_enlarged_screen_keeps_all_its_pixels() => Screen.Run(async () =>
    {
        // Wayland : l'image a deux fois plus de pixels que la place donnée aux fenêtres.
        var desk = Desk.Of(Screen.Desk().Image, [new(0, 0, 700, 400), new(700, 0, 500, 400)], (100, 50));
        Assert.Equal((2.0, (200, 100)), (desk.Scale, desk.Mouse));
        var chosen = await Choose(new(CaptureKind.Zone), (w, second) =>
        {
            Assert.Equal((700, 400, 700), (w.Width, w.Height, second.Position.X));
            Drag(w, 100, 100, 299.5, 199.5);
            w.Keep("selecteur-double");
            w.MouseUp(new(299.5, 199.5), MouseButton.Left);
        }, desk);
        Assert.Equal(new PixelRect(200, 200, 400, 200), chosen.Zone);
    });

    [Fact]
    public Task Measuring_captures_nothing() => Screen.Run(async () =>
    {
        var chosen = await Choose(new(CaptureKind.Zone), (w, _) =>
        {
            w.Press(Key.G);
            Drag(w, 100, 100, 399, 299);
            w.MouseUp(new(399, 299), MouseButton.Left);
            Screen.Jobs();
            w.Keep("selecteur-mesure");
            Assert.True(w.IsVisible); // la mesure reste à l'écran
            w.Press(Key.Escape);
        });
        Assert.Null(chosen.Zone);
        Assert.Null(App.Settings.LastRegion);
    });

    [Fact]
    public Task The_pointer_shows_in_the_frozen_picture_only_if_wanted() => Screen.Run(async () =>
    {
        App.Settings = App.Settings with { ShowPointer = false, ShowMagnifier = false };
        var chosen = await Choose(new(CaptureKind.Zone), (w, _) =>
        {
            Drag(w, 450, 350, 560, 450);
            Assert.Equal(0xFFF4F6FA, w.Seen(new(505, 405)));
            w.MouseUp(new(560, 450), MouseButton.Left, RawInputModifiers.Alt); // garde la zone à l'écran
            w.Press(Key.P);
            Assert.Equal(0xFFE03030, w.Seen(new(505, 405)));
            w.Press(Key.Enter);
        });
        Assert.True(chosen.Pointer);
        Assert.True(App.Settings.ShowPointer);
    });

    [Fact]
    public Task A_preset_does_not_change_the_usual_pointer() => Screen.Run(async () =>
    {
        App.Settings = App.Settings with { ShowPointer = false };
        var chosen = await Choose(new(CaptureKind.Zone, Pointer: false), (w, _) => { w.Press(Key.P); w.Press(Key.E); });
        Assert.True(chosen.Pointer);
        Assert.False(App.Settings.ShowPointer);
    });

    [Fact]
    public Task Capturing_from_the_main_window_opens_the_picture() => Screen.Run(async () =>
    {
        App.Settings = App.Settings with { ShowPointer = true };
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        (home.Width, home.Height) = (1000, 700);
        Screen.Jobs();
        home.Keep("accueil-capture");
        home.Click(home.All<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == Strings.ModeZone));
        Assert.False(home.IsVisible); // CROW ne se photographie pas
        await Screen.Until(() => Selector.Current is not null, "sélecteur");
        Selector.Current!.Windows[0].Click(new Avalonia.Point(400, 350));
        EditorWindow? editor = null;
        await Screen.Until(() => (editor = App.Windows.OfType<EditorWindow>().SingleOrDefault()) is not null, "éditeur");
        Assert.True(home.IsVisible);
        Assert.Equal((400, 300), (editor!.Document.Crop.Width, editor.Document.Crop.Height));
        var pointer = Assert.IsType<Pointer>(Assert.Single(editor.Document.Items));
        Assert.Equal((200, 200), (pointer.From.X, pointer.From.Y));

        // Depuis l'éditeur : la même fenêtre sert à la suite.
        string first = editor.ProjectPath;
        editor.Click(editor.All<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == Strings.ActionCapture));
        await Screen.Until(() => Selector.Current is not null, "sélecteur");
        Selector.Current!.Windows[0].Press(Key.Escape);
        await Screen.Until(() => editor.IsVisible, "éditeur revenu");
        Assert.Equal(first, editor.ProjectPath); // renoncer ne change rien
        editor.Click(editor.All<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == Strings.ActionCapture));
        await Screen.Until(() => Selector.Current is not null, "sélecteur");
        Selector.Current!.Windows[0].Click(new Avalonia.Point(900, 600));
        await Screen.Until(() => editor.ProjectPath != first, "nouvelle capture");
        Assert.Equal((400, 400), (editor!.Document.Crop.Width, editor.Document.Crop.Height));
        Assert.True(File.Exists(first));
        editor.Close();
        home.Close();
    });

    /// <summary>Des captures au raccourci, l'une après l'autre : l'éditeur ouvert montre la dernière, les autres restent dans l'historique.</summary>
    [Fact]
    public Task Captures_in_a_row_share_one_editor() => Screen.Run(async () =>
    {
        App.Capture(null, new(CaptureKind.AllScreens));
        await Screen.Until(() => App.Windows.OfType<EditorWindow>().Any(), "éditeur");
        var editor = App.Windows.OfType<EditorWindow>().Single();
        string first = editor.ProjectPath;
        editor.WindowState = WindowState.Minimized;
        App.Capture(null, new(CaptureKind.AllScreens));
        await Screen.Until(() => editor.ProjectPath != first, "deuxième capture");
        Assert.Same(editor, App.Windows.OfType<EditorWindow>().Single());
        Assert.Equal(WindowState.Normal, editor.WindowState);
        Assert.True(File.Exists(first));

        // Deux éditeurs ouverts : le dernier utilisé.
        App.OpenProject(first, null);
        await Screen.Until(() => App.Windows.OfType<EditorWindow>().Count() == 2, "deuxième éditeur");
        var other = App.Windows.OfType<EditorWindow>().Single(w => w != editor);
        string second = editor.ProjectPath;
        editor.Activate();
        App.Capture(null, new(CaptureKind.AllScreens));
        await Screen.Until(() => editor.ProjectPath != second, "troisième capture");
        Assert.Equal((first, 2), (other.ProjectPath, App.Windows.OfType<EditorWindow>().Count()));
        other.Close();

        // Il attend une réponse : elle ne doit pas porter sur une autre capture.
        string third = editor.ProjectPath;
        var question = Ui.Ask(editor, "question", "question");
        App.Capture(null, new(CaptureKind.AllScreens));
        await Screen.Until(() => App.Windows.OfType<EditorWindow>().Count() == 2, "nouvel éditeur");
        Assert.Equal(third, editor.ProjectPath);
        editor.OwnedWindows[0].Close();
        await question;
        foreach (var w in App.Windows.OfType<EditorWindow>().ToList()) w.Close();
    });

    [Fact]
    public Task A_refused_capture_says_so_and_gives_the_window_back() => Screen.Run(async () =>
    {
        App.ShowMain();
        var home = App.Windows.OfType<HomeWindow>().Single();
        App.Freeze = () => throw new InvalidOperationException("refus fabriqué");
        App.Capture(home, new(CaptureKind.AllScreens));
        await Screen.Until(() => home.OwnedWindows.Count == 1, "message");
        Assert.True(home.IsVisible);
        home.OwnedWindows[0].Close();
        home.Close();
    });

    [Theory]
    [InlineData(0xFF8000, 0xFF0000, 255)]
    [InlineData(0xFF8000, 0x00FF00, 128)]
    [InlineData(0x3FF00000, 0x3FF00000, 255)] // 10 bits par couleur
    [InlineData(0x20000000, 0x3FF00000, 127)]
    [InlineData(1, 0, 0)]
    public void Channels_come_back_to_eight_bits(uint pixel, uint mask, uint expected) => Assert.Equal(expected, X11.Channel(pixel, mask));
}
