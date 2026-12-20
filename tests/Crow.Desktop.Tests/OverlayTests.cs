using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Write;
using PixelRect = Crow.Capture.PixelRect;
using Xunit;

namespace Crow.Tests;

/// <summary>Captures épinglées et dessin en direct.</summary>
public class OverlayTests
{
    [Fact]
    public Task The_selector_pins_the_zone_where_it_was() => Screen.Run(async () =>
    {
        App.Capture(null, new(CaptureKind.Zone));
        await Screen.Until(() => Selector.Current is not null, "sélecteur");
        var w = Selector.Current!.Windows[0];
        w.Press(Key.A);
        w.Keep("selecteur-epingler");
        w.Click(new Point(650, 400)); // la fenêtre du dessus
        await Screen.Until(() => PinWindow.All.Count == 1 && RecentCaptures.List(App.LibraryFolder).Count == 1, "épingle");
        var pin = PinWindow.All[0];
        Assert.Equal(new PixelRect(300, 200, 400, 300), pin.Shown);
        Assert.Equal((new PixelPoint(298, 198), 404, 304), (pin.Position, (int)pin.Width, (int)pin.Height));
        Assert.Equal((0xFFFFB000, 0xFFF4F6FA), (pin.Seen(new(1, 150)), pin.Seen(new(40, 40))));
        pin.Keep("epingle");
        pin.Press(Key.Enter);
        await Screen.Until(() => App.Windows.OfType<EditorWindow>().Any(), "éditeur");
        pin.Activate(); // l'éditeur vient de prendre le clavier
        pin.Press(Key.Escape);
        Assert.Empty(PinWindow.All);
        App.Windows[0].Close();
    });

    [Fact]
    public Task A_pin_zooms_moves_and_lets_clicks_through() => Screen.Run(() =>
    {
        App.Pin(Screen.Page(), "x.crow");
        var pin = PinWindow.All[0];
        Screen.Jobs();
        Assert.Equal(new PixelRect(500, 250, 400, 300), pin.Shown); // au centre de l'écran de la souris
        pin.MouseWheel(new(102, 102), new(0, 1));
        Assert.Equal(new PixelRect(490, 240, 440, 330), pin.Shown); // le point visé n'a pas bougé
        pin.Press(Key.D1, RawInputModifiers.Control);
        Assert.Equal((400, 300), (pin.Shown.Width, pin.Shown.Height));
        var before = pin.Shown;
        pin.Press(Key.Right, RawInputModifiers.Shift);
        pin.Press(Key.Up);
        Assert.Equal(before with { X = before.X + 10, Y = before.Y - 1 }, pin.Shown);

        App.Pin(Screen.Page(), "x.crow");
        Assert.NotEqual((500, 250), (PinWindow.All[1].Shown.X - before.X + 500, PinWindow.All[1].Shown.Y - before.Y + 250)); // elles ne se cachent pas
        PinWindow.ToggleThrough();
        Assert.All(PinWindow.All, p => Assert.True(p.Through));
        Assert.Equal(0xFFF6F7F9, pin.Seen(new(1, 150))); // le bord change de couleur
        PinWindow.ToggleThrough();
        Assert.Equal(["traverser True", "traverser True", "traverser False", "traverser False"], Screen.Asked);
        PinWindow.CloseAll();
        Assert.Empty(PinWindow.All);
        return Task.CompletedTask;
    });

    static void Stroke(DrawWindow w, double x, double y, double toX, double toY)
    {
        w.MouseMove(new(x, y));
        w.MouseDown(new(x, y), MouseButton.Left);
        w.MouseMove(new((x + toX) / 2, (y + toY) / 2), RawInputModifiers.LeftMouseButton);
        w.MouseMove(new(toX, toY), RawInputModifiers.LeftMouseButton);
        w.MouseUp(new(toX, toY), MouseButton.Left);
        Screen.Jobs();
    }

    [Fact]
    public Task Drawing_stays_while_the_mouse_goes_back_to_the_applications() => Screen.Run(async () =>
    {
        App.Draw();
        await Screen.Until(() => DrawWindow.All is [{ Bar.IsVisible: true }], "dessin");
        var w = DrawWindow.All[0];
        Assert.Equal(new PixelRect(0, 0, 1400, 800), w.Screen);
        w.Press(Key.R);
        Stroke(w, 200, 200, 500, 400);
        w.Press(Key.L);
        Stroke(w, 600, 300, 900, 300);
        w.Keep("dessin");
        w.Bar.Keep("dessin-barre");
        uint red = 0xFFE53935;
        Assert.Equal((red, red), (w.Seen(new(200, 300)), w.Seen(new(750, 300))));
        w.Press(Key.Z, RawInputModifiers.Control);
        Assert.NotEqual(red, w.Seen(new(750, 300)));

        App.Draw(); // une seconde fois : la souris est rendue, le trait reste
        Assert.True(w.Through);
        Assert.Equal(["traverser True", "clavier 42"], Screen.Asked);
        Stroke(w, 600, 500, 900, 500);
        Assert.Equal((red, false), (w.Seen(new(200, 300)), w.Seen(new(750, 500)) == red));

        App.Capture(null, new(CaptureKind.Screen)); // la barre quitte l'image, pas le dessin
        await Screen.Until(() => App.Windows.Count == 1, "capture");
        Assert.True(w.IsVisible && w.Bar.IsVisible);
        App.Windows[0].Close();

        App.Draw();
        Assert.False(w.Through);
        w.Press(Key.Delete);
        Assert.True(w.IsBlank);
        App.Draw(); // vide : rien à garder
        Assert.Empty(DrawWindow.All);
        Assert.False(w.Bar.IsVisible);
    });

    [Fact]
    public Task Without_transparency_drawing_is_on_a_frozen_image() => Screen.Run(async () =>
    {
        var screens = Screen.Desk().Screens;
        App.Layout = () => (screens, screens[1], false);
        App.Draw();
        await Screen.Until(() => DrawWindow.All.Count == 1, "dessin");
        var w = DrawWindow.All[0];
        Screen.Jobs();
        Assert.Equal(0xFF8C5A3A, w.Seen(new(600, 600)));
        w.Press(Key.Space);
        Assert.False(w.Through);
        w.Press(Key.Escape);
        Assert.Empty(DrawWindow.All);
    });
}
