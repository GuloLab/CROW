using Crow.Capture;
using Crow.Record;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Xunit;

namespace Crow.Tests;

/// <summary>OVL-05, avec une webcam simulée : aucune ne s'allume.</summary>
public sealed class WebcamTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1080)]
    [InlineData(-2560, 300, 1080, 1920)]
    [InlineData(5, 7, 400, 90)]
    [InlineData(0, 0, 90, 800)]
    public void Webcam_stays_inside(int x, int y, int width, int height)
    {
        var content = new PixelRect(x, y, width, height);
        foreach (var corner in Enum.GetValues<WebcamCorner>())
            foreach (var size in Enum.GetValues<WebcamSize>())
                foreach (bool round in new[] { true, false })
                {
                    var r = new WebcamLook(corner, size, round).PlaceIn(content);
                    Assert.Equal(r, r.Intersect(content));
                    Assert.Equal(round ? 1 : 16 / 9.0, (double)r.Width / r.Height, 0.12);
                    Assert.Equal(corner is WebcamCorner.BottomLeft or WebcamCorner.TopLeft, r.X - x < content.Right - r.Right);
                    Assert.Equal(corner is WebcamCorner.TopLeft or WebcamCorner.TopRight, r.Y - y < content.Bottom - r.Bottom);
                }
    }

    [Fact]
    public void Best_format_is_720p_at_30()
    {
        (int, int, double)[] formats = [(1920, 1080, 30), (640, 480, 30), (1280, 720, 60), (1280, 720, 30), (3840, 2160, 30), (1280, 720, 5)];
        Assert.Equal((1280, 720, 30), formats.MinBy(f => Webcam.Penalty(f.Item1, f.Item2, f.Item3)));
        Assert.Equal((640, 480, 30), new[] { (640, 480, 30), (1280, 720, 10) }.MinBy(f => Webcam.Penalty(f.Item1, f.Item2, f.Item3))); // fluide plutôt que fine
    }

    [Fact]
    public void Webcam_is_drawn_in_its_shape()
    {
        const int W = 640, H = 360;
        var device = ScreenCapturer.NewDevice(DeviceCreationFlags.BgraSupport).Item1;
        using var d = device;
        using var compositor = new Compositor(device, W, H);
        using var camera = new Webcam();
        // Gauche et droite rouges, coupées par la forme ronde ; au centre, vert en haut et bleu en bas.
        camera.Put(1280, 720, p => { for (int i = 0; i < p.Length; i += 4) { int x = i / 4 % 1280, y = i / 4 / 1280; (p[i], p[i + 1], p[i + 2], p[i + 3]) = x is < 270 or > 1010 ? ((byte)0, (byte)0, (byte)255, (byte)0) : y < 360 ? ((byte)0, (byte)255, (byte)0, (byte)0) : ((byte)255, (byte)0, (byte)0, (byte)0); } });
        foreach (bool round in new[] { true, false })
        {
            var look = new WebcamLook(Round: round);
            using var layer = new WebcamLayer(device, camera, look);
            var r = look.PlaceIn(new(0, 0, W, H));
            var (image, shape) = layer.Now()!.Value;
            compositor.Draw(null, [], null, (image, new Viewport(r.X, r.Y, r.Width, r.Height), shape));
            var at = Read(device, compositor);
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            Assert.Equal((0x00FF00u, 0x0000FFu), (at(cx, r.Y + r.Height / 4), at(cx, r.Bottom - r.Height / 4)));
            Assert.Equal(0u, at(r.X + 1, r.Y + 1)); // coin arrondi
            Assert.Equal(round ? 0x00FF00u : 0xFF0000u, at(r.X + 5, cy - 4));
            Assert.Equal(0u, at(r.X - 2, cy));
            Assert.True((at(cx, r.Y) & 0xFF) > 90, $"{at(cx, r.Y):X6}"); // liseré clair
        }
        using (var layer = new WebcamLayer(device, camera, new()))
        {
            Assert.NotNull(layer.Now());
            camera.Clear(); // débranchée
            Assert.Null(layer.Now());
            camera.Put(64, 48, _ => { });
            Assert.NotNull(layer.Now());
        }
        camera.Dispose();
        int seen = 0;
        camera.Read(ref seen, (_, _, _) => { });
        camera.Put(64, 48, _ => Assert.Fail("fermée"));
        Assert.False(camera.Read(ref seen, (_, _, _) => { }));
    }

    static unsafe Func<int, int, uint> Read(ID3D11Device device, Compositor compositor)
    {
        var size = compositor.Canvas.Description;
        using var copy = device.CreateTexture2D(size with { Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Read });
        device.ImmediateContext.CopyResource(copy, compositor.Canvas);
        var map = device.ImmediateContext.Map(copy, 0, MapMode.Read);
        var all = new uint[size.Width * size.Height];
        for (int y = 0; y < size.Height; y++) new Span<uint>((byte*)map.DataPointer + y * map.RowPitch, (int)size.Width).CopyTo(all.AsSpan(y * (int)size.Width));
        device.ImmediateContext.Unmap(copy, 0);
        return (x, y) => all[y * size.Width + x] & 0xFFFFFF;
    }
}
