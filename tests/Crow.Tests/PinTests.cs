using Crow.Capture;
using Crow.Overlay;
using Xunit;

namespace Crow.Tests;

/// <summary>OVL-02 : place et zoom des captures épinglées.</summary>
public sealed class PinTests
{
    static readonly PixelRect Left = new(-2560, 100, 2560, 1440), Main = new(0, 0, 3440, 1440);

    [Fact]
    public void Starts_where_it_was_taken()
    {
        var zone = new PixelRect(-300, 200, 640, 360); // à cheval sur deux écrans
        Assert.Equal(zone, PinWindow.Start(640, 360, zone, Main, [Left, Main]));
    }

    [Fact]
    public void A_whole_screen_is_reduced_and_centered()
    {
        Assert.Equal(new(860, 360, 1720, 720), PinWindow.Start(3440, 1440, Main, Main, [Left, Main]));
        var all = PinWindow.Start(6000, 1540, new(-2560, 0, 6000, 1540), Left, [Left, Main]);
        Assert.Equal(all, all.Intersect(Left));
        Assert.Equal(6000 / 1540.0, (double)all.Width / all.Height, 0.01);
    }

    [Fact]
    public void From_the_editor_it_is_centered_at_its_size()
    {
        Assert.Equal(new(1620, 645, 200, 150), PinWindow.Start(200, 150, null, Main, [Main]));
        Assert.Equal(new(1719, 0, 1, 720), PinWindow.Start(1, 100_000, null, Main, [Main]) with { Y = 0 });
    }

    [Fact]
    public void Zoom_keeps_the_point_under_the_mouse()
    {
        var now = new PixelRect(100, 100, 400, 200);
        Assert.Equal(new(0, 50, 800, 400), PinWindow.Zoomed(now, (200, 150), 2, 400, 200));
        Assert.Equal(now, PinWindow.Zoomed(new(0, 50, 800, 400), (200, 150), 1, 400, 200));
        for (int i = 0; i < 60; i++) now = PinWindow.Zoomed(now, (200, 150), now.Width / 400.0 / 1.1, 400, 200);
        Assert.Equal((48, 24), (now.Width, now.Height)); // toujours assez grande pour être reprise
        Assert.True(now.Contains(200, 150));
        for (int i = 0; i < 90; i++) now = PinWindow.Zoomed(now, (200, 150), now.Width / 400.0 * 1.1, 400, 200);
        Assert.Equal(3200, now.Width);
        Assert.Equal(8192, PinWindow.Zoomed(new(0, 0, 4096, 10), (0, 0), 5, 4096, 10).Width);
        Assert.Equal(20_000, PinWindow.Zoomed(new(0, 0, 10_000, 10), (0, 0), 5, 20_000, 20).Width); // jamais moins que 100 %
        Assert.Equal((10, 10), PinWindow.Zoomed(new(0, 0, 10, 10), (0, 0), 0.1, 10, 10) is var tiny ? (tiny.Width, tiny.Height) : default);
    }
}
