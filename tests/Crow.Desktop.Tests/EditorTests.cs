using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Crow.Capture;
using Crow.Library;
using Crow.Resources;
using Crow.Write;
using Xunit;

namespace Crow.Tests;

/// <summary>L'éditeur d'Avalonia, par la souris et le clavier simulés de son bureau sans écran.</summary>
public sealed class EditorTests
{
    const RawInputModifiers Ctrl = RawInputModifiers.Control;
    static Task Run(Func<Task> test) => Screen.Run(test);
    static Task Run(Action test) => Screen.Run(() => { test(); return Task.CompletedTask; });
    static Control Named(EditorWindow w, string name) => w.All<Control>().First(c => c.IsEffectivelyVisible && c.Focusable && AutomationProperties.GetName(c) == name);

    [Fact]
    public Task A_drawn_shape_is_saved_and_undone() => Run(() =>
    {
        string path = Screen.Saved("a", Screen.Page());
        var w = Screen.Open(path);
        w.Press(Key.R);
        w.Drag(100, 100, 200, 160);
        var shape = Assert.IsType<Shape>(Assert.Single(w.Document.Items));
        Assert.Equal((new(100, 100), new(200, 160)), (shape.From, shape.To));
        w.Press(Key.Z, Ctrl);
        Assert.Empty(w.Document.Items);
        w.Press(Key.Y, Ctrl);
        w.Close();
        Screen.Jobs();
        Assert.Equal(shape, Assert.Single(CrowFile.Read(path).Document.Items)); // sans avoir rien demandé
    });

    [Fact]
    public Task The_keyboard_alone_places_moves_and_removes() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        w.Press(Key.E);
        w.Press(Key.Enter);
        var placed = Assert.IsType<Shape>(Assert.Single(w.Document.Items));
        Assert.Equal(ShapeKind.Ellipse, placed.Kind);
        w.Press(Key.Right);
        w.Press(Key.Down, RawInputModifiers.Shift);
        Assert.Equal(placed.From + new System.Windows.Vector(1, 10), ((Shape)w.Document.Items[0]).From);
        w.Press(Key.D, Ctrl);
        Assert.Equal(2, w.Document.Items.Count);
        w.Press(Key.A, Ctrl);
        w.Press(Key.Delete);
        Assert.Empty(w.Document.Items);
        w.Close();
    });

    [Fact]
    public Task Text_is_typed_on_the_image_where_it_will_be_drawn() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        w.Press(Key.T);
        w.Click(w.On(60, 80));
        Assert.True(w.TextEditor.IsFocused);
        w.KeyTextInput("Trop large");
        w.Press(Key.Enter);
        w.KeyTextInput("sur deux lignes");
        Screen.Jobs();
        var typing = Ink(w);
        w.Keep("saisie");
        w.Press(Key.Escape);
        Assert.False(w.TextEditor.IsVisible);
        Assert.Equal("Trop large\nsur deux lignes", Assert.IsType<TextNote>(Assert.Single(w.Document.Items)).Text.ReplaceLineEndings("\n"));
        w.Press(Key.Escape); // sans sa sélection, dont les poignées se verraient
        var drawn = Ink(w);
        w.Keep("texte");
        Assert.True(Math.Abs(typing.Left - drawn.Left) <= 2 && Math.Abs(typing.Top - drawn.Top) <= 2 && Math.Abs(typing.Bottom - drawn.Bottom) <= 2, $"{typing} {drawn}");
        Assert.InRange(typing.Width / drawn.Width, 0.97, 1.03);
        w.Close();

        // Étendue de la couleur du texte autour de là où il a été tapé.
        static Rect Ink(EditorWindow w)
        {
            Screen.Jobs();
            using var frame = w.CaptureRenderedFrame()!;
            var (from, to) = (w.On(62, 84), w.On(395, 170));
            double left = 1e9, top = 1e9, right = 0, bottom = 0;
            for (int y = (int)from.Y; y < to.Y; y++)
                for (int x = (int)from.X; x < to.X; x++)
                    if (Screen.At(frame, x, y) is var c && (c >> 16 & 0xFF) > 180 && (c >> 8 & 0xFF) < 120) (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }
    });

    [Theory, InlineData(1), InlineData(1.5), InlineData(2)]
    public Task At_100_percent_an_image_pixel_is_a_screen_pixel(double scale) => Run(() =>
    {
        var page = Screen.Page();
        string path = Screen.Saved("a", page);
        var w = new EditorWindow(CrowFile.Read(path), path);
        w.Show();
        w.SetRenderScaling(scale);
        (w.Width, w.Height) = (1300, 800);
        Screen.Jobs();
        w.Press(Key.D1, Ctrl);
        Assert.Equal(1, w.Canvas.Zoom);
        using var frame = w.CaptureRenderedFrame()!;
        var at = w.On(20, 20);
        int x = (int)Math.Round(at.X * scale), y = (int)Math.Round(at.Y * scale);
        Assert.Equal([0xFFF4F6FAu, 0xFF1E73E8, 0xFF1E73E8, 0xFFF4F6FA], new[] { Screen.At(frame, x - 1, y), Screen.At(frame, x, y), Screen.At(frame, x + 9, y + 9), Screen.At(frame, x + 10, y + 10) });
        w.Close();
    });

    [Fact]
    public Task The_wheel_scrolls_and_zooms_under_the_pointer() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page(3000, 2000)));
        var at = w.On(1200, 900);
        w.MouseWheel(at, new(0, 2), Ctrl);
        Screen.Jobs();
        Assert.Equal(1.5625, w.Canvas.Zoom, 3);
        Assert.True(Math.Abs(w.On(1200, 900).X - at.X) < 1 && Math.Abs(w.On(1200, 900).Y - at.Y) < 1);
        w.MouseWheel(at, new(0, -1));
        Screen.Jobs();
        Assert.Equal(48, at.Y - w.On(1200, 900).Y, 0.5);
        w.Close();
    });

    [Fact]
    public Task A_mask_hides_on_screen_in_the_copy_and_in_the_file() => Run(async () =>
    {
        const uint mask = 0xFF15181E; // sa couleur habituelle
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        w.Press(Key.M);
        w.Drag(10, 10, 60, 60);
        w.Press(Key.Escape);
        Assert.Equal(mask, w.Seen(w.On(25, 25)));
        w.Press(Key.C, Ctrl);
        Avalonia.Media.Imaging.Bitmap? copy = null;
        for (int i = 0; i < 100 && copy is null; i++) { Screen.Jobs(); copy = await w.Clipboard!.TryGetBitmapAsync(); await Task.Delay(10); }
        Assert.Equal((400, 300), (copy!.PixelSize.Width, copy.PixelSize.Height));
        Assert.Equal((mask, 0xFFF4F6FA), (Screen.At(copy, 25, 25), Screen.At(copy, 80, 80)));
        string png = Path.Combine(App.Folder, "copie.png");
        ImageExporter.Write(png, ImageExporter.Png(DocumentRenderer.Final(w.Document, CrowFile.Read(w.ProjectPath).Image)));
        using var file = new Avalonia.Media.Imaging.Bitmap(png);
        Assert.Equal(mask, Screen.At(file, 25, 25));
        w.Close();
    });

    [Fact]
    public Task A_pasted_picture_joins_the_capture() => Run(async () =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        Assert.True(await App.Copy(w, Screen.Page(50, 40, 0xFF2E9E44)));
        w.Press(Key.V, Ctrl);
        await Screen.Until(() => w.Document.Items.Count == 1, "image collée : " + string.Join(" | ", w.All<TextBlock>().Select(t => t.Text).Where(t => t?.Length > 12)));
        Assert.IsType<Picture>(w.Document.Items[0]);
        w.Close();
    });

    [Theory, InlineData(1800), InlineData(1200), InlineData(800), InlineData(640)]
    public Task Every_tool_stays_in_the_window(double width) => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()), width);
        foreach (var tool in new[] { Key.R, Key.T, Key.P, Key.C, Key.K, Key.Z }) // la largeur du groupe Réglages ne change pas
        {
            w.Press(tool);
            foreach (var group in w.All<ToolGroup>())
            {
                double right = group.TranslatePoint(new(group.Bounds.Width, 0), w)!.Value.X;
                Assert.True(right <= width + 1, $"{group.Header} finit à {right} pour {width}");
            }
        }
        w.Press(Key.Escape);
        w.Press(Key.S);
        w.Keep($"largeur-{width}");
        Assert.Equal(width < 1600, w.All<ToolGroup>().Any(g => g.IsFolded));
        w.Close();
    });

    [Fact]
    public Task A_folded_group_opens_its_tools() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()), 640);
        var shapes = w.All<ToolGroup>().First(g => g.Header == Strings.GroupShapes);
        Assert.True(shapes.IsFolded);
        w.Click(shapes.All<Button>().First(b => b.IsEffectivelyVisible));
        Assert.True(shapes.IsOpen);
        w.Keep("groupe-ouvert");
        shapes.IsOpen = false;
        w.Close();
    });

    [Fact]
    public Task Colors_thickness_and_the_layer_list_follow_the_choice() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()), 1800);
        w.Press(Key.R);
        w.Drag(100, 100, 200, 160);
        w.Click(Named(w, Strings.ColorGreen));
        Assert.Equal(System.Windows.Media.Color.FromRgb(0x2E, 0x9E, 0x44), w.Document.Items[0].Style.Color);
        w.Click(Named(w, Strings.EditorFill));
        w.Click(Named(w, Strings.ColorLightAmber));
        Assert.Equal(System.Windows.Media.Color.FromRgb(0xFF, 0xE9, 0xA8), w.Document.Items[0].Style.Fill);
        var thickness = (ComboBox)Named(w, Strings.EditorThickness);
        thickness.SelectedItem = 12d;
        Screen.Jobs();
        Assert.Equal(12, w.Document.Items[0].Style.Thickness);
        w.Click(Named(w, Strings.Layers));
        w.Press(Key.L);
        w.Drag(50, 250, 300, 250);
        var list = w.All<ListBox>().First(l => AutomationProperties.GetName(l) == Strings.Layers);
        Assert.Equal((2, 1, 0), (list.ItemCount, list.SelectedItems!.Count, list.SelectedIndex));
        w.Keep("calques");
        w.Click(w.All<ListBoxItem>().Last());
        w.Press(Key.Delete);
        Assert.IsType<Shape>(w.Document.Items.Single(a => a.Style.Thickness == 12)); // la liste a le clavier : Suppr reste à elle
        w.Close();
    });

    [Fact]
    public Task Every_button_has_a_name() => Run(() =>
    {
        App.Settings = App.Settings with { ShowLayers = true };
        var w = Screen.Open(Screen.Saved("a", Screen.Page()), 1800);
        w.Press(Key.R);
        w.Drag(100, 100, 200, 160);
        foreach (var c in w.All<Control>().Where(c => c is Button or ComboBox or Slider or TextBox && c.IsEffectivelyVisible && c.TemplatedParent is null))
            Assert.True(AutomationProperties.GetName(c) is { Length: > 0 } || c is ContentControl { Content: string { Length: > 0 } }, $"{c.GetType().Name} sans nom en {c.TranslatePoint(default, w)}");
        w.Close();
    });

    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Texts_are_readable(string theme) => Run(() =>
    {
        Application.Current!.RequestedThemeVariant = theme == "Light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        var w = Screen.Open(Screen.Saved("a", Screen.Page()), 1800);
        int seen = 0;
        foreach (var text in w.All<TextBlock>().Where(t => t.IsEffectivelyVisible && t.IsEffectivelyEnabled && t.Text?.Length > 0 && t.GetVisualAncestors().All(a => a.Opacity == 1)))
        {
            if (text.Foreground is not Avalonia.Media.ISolidColorBrush ink || text.GetVisualAncestors().Select(a => a switch { Border b => b.Background, ContentPresenter p => p.Background, Panel p => p.Background, TemplatedControl c => c.Background, _ => null }).OfType<Avalonia.Media.ISolidColorBrush>().FirstOrDefault(b => b.Color.A == 255) is not { } back) continue;
            double a = Light(ink.Color), b = Light(back.Color), ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
            Assert.True(ratio >= 4.5, $"« {text.Text} » : {ratio:0.0}");
            seen++;
        }
        Assert.InRange(seen, 15, 200);
        w.Close();
        Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;

        static double Light(Avalonia.Media.Color c) { static double L(byte v) => v / 255.0 is var x && x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); return .2126 * L(c.R) + .7152 * L(c.G) + .0722 * L(c.B); }
    });

    [Fact]
    public Task A_crop_is_drawn_then_applied() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        w.Press(Key.C);
        w.Drag(100, 100, 300, 200);
        w.Press(Key.Enter);
        Assert.Equal(new Crow.Capture.PixelRect(100, 100, 200, 100), w.Document.Crop);
        w.Close();
    });

    [Fact]
    public Task Holding_enter_places_only_one_annotation() => Run(() =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        w.Press(Key.R);
        for (int i = 0; i < 5; i++) w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); // une touche tenue se répète sans être relâchée
        w.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Screen.Jobs();
        Assert.Single(w.Document.Items);
        w.Press(Key.Enter);
        Assert.Equal(2, w.Document.Items.Count);
        w.Close();
    });

    [Fact]
    public Task A_mask_takes_the_hidden_text_out_of_the_search() => Screen.Run(async () =>
    {
        var engine = ScreenText.Engine;
        try
        {
            ScreenText.Engine = () => (_ => Task.FromResult<List<List<TextWord>>>([[new("secret", new(40, 40, 120, 28))]]), 32000);
            string path = Screen.Saved("a", Screen.Page());
            string? Known() => App.Index[path]?.Text;
            App.OpenProject(path, null);
            await Screen.Until(() => App.EditorOf(path) is not null, "éditeur");
            var w = App.EditorOf(path)!;
            w.Canvas.SetZoom(1, new(w.Canvas.Bounds.Width / 2, w.Canvas.Bounds.Height / 2));
            Screen.Jobs();
            App.ReadCaptures();
            await Screen.Until(() => Known() == "secret", "texte lu");

            w.Press(Key.R);
            w.Drag(100, 100, 200, 160);
            Assert.Equal("secret", Known()); // une forme ne cache rien : rien n'est relu
            w.Press(Key.M);
            w.Drag(30, 30, 200, 80);
            Assert.Equal("", Known());
            Assert.Empty(CrowFile.Document(path).Items); // pas encore enregistré
            await Task.Delay(300);
            Screen.Jobs();
            Assert.Equal("", Known());

            await w.TryClose();
            await Screen.Until(() => Known() == "secret", "relue à la fermeture"); // le faux lecteur ne voit pas le masque
        }
        finally { ScreenText.Engine = engine; }
    });

    [Fact]
    public Task Looks() => Run(() => // images de la maquette : regardées, pas comparées
    {
        if (Environment.GetEnvironmentVariable("CROW_LOOK") is not { Length: > 0 }) return;
        for (int i = 0; i < 6; i++) Screen.Saved($"c{i}", Screen.Page(900, 560, i switch { 0 => 0xFFF4F6FA, 1 => 0xFFDDEBFF, 2 => 0xFFFFE9A8, 3 => 0xFF23272F, 4 => 0xFFB5E3C1, _ => 0xFFF7B4B4 }));
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            App.Settings = new() { ShowLayers = true };
            var w = Screen.Open(Path.Combine(App.LibraryFolder, theme == Avalonia.Styling.ThemeVariant.Light ? "c0.crow" : "c1.crow"), 1600, 980);
            w.Press(Key.R); w.Drag(90, 90, 330, 230);
            w.Press(Key.F); w.Drag(560, 330, 350, 190);
            w.Press(Key.T); w.Click(w.On(570, 320)); w.KeyTextInput("À corriger"); w.Press(Key.Escape);
            w.Press(Key.N); w.Click(w.On(90, 90));
            w.Press(Key.K); w.Drag(700, 80, 780, 160);
            w.Press(Key.M); w.Drag(90, 300, 300, 330);
            w.Press(Key.B); w.Drag(620, 400, 820, 500); w.KeyTextInput("Depuis la 0.5"); w.Press(Key.Escape);
            w.Press(Key.Escape);
            for (int i = 0; i < 20; i++) { Screen.Jobs(); Thread.Sleep(20); }
            w.Keep($"editeur-{theme}");
            w.Close();
        }
        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    });
}
