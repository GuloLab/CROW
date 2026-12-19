using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Write;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;
using Xunit;

namespace Crow.Tests;

/// <summary>CAP-14 : le pointeur est un objet posé sur l'image, jamais fondu dedans.</summary>
public class PointerTests
{
    internal static byte[] Png(int width, int height) => ImageExporter.Png(Solid(width, height, 0xFFFF0000));
    static BitmapSource Solid(int width, int height, uint color) => BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat(color, width * height).ToArray(), width * 4);
    static Pointer At(double x, double y) => new(new(x, y), new(x + 2, y + 2), Png(2, 2)) { Style = new(default, 0) };

    static uint[] Pixels(BitmapSource image)
    {
        var all = new uint[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(all, image.PixelWidth * 4, 0);
        return all;
    }

    [DllImport("user32")] static extern nint LoadCursorW(nint module, nint name);

    /// <summary>Ce que Windows dessine en posant ce pointeur directement sur l'image.</summary>
    static unsafe uint[] Windows(int name, (int X, int Y) at, uint[] under, int side)
    {
        var cursor = (HICON)LoadCursorW(0, name);
        ICONINFO info;
        Assert.True(PInvoke.GetIconInfo(cursor, &info));
        var header = new BITMAPINFO { bmiHeader = new() { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = side, biHeight = -side, biPlanes = 1, biBitCount = 32 } };
        void* bits;
        HDC memory = PInvoke.CreateCompatibleDC(default);
        HBITMAP bitmap = PInvoke.CreateDIBSection(memory, &header, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        PInvoke.SelectObject(memory, (HGDIOBJ)bitmap);
        var target = new Span<uint>(bits, side * side);
        under.CopyTo(target);
        Assert.True(PInvoke.DrawIconEx(memory, at.X - (int)info.xHotspot, at.Y - (int)info.yHotspot, cursor, 0, 0, 0, default, DI_FLAGS.DI_NORMAL));
        PInvoke.GdiFlush();
        var result = target.ToArray();
        PInvoke.DeleteDC(memory);
        PInvoke.DeleteObject((HGDIOBJ)bitmap);
        return result;
    }
    const int Arrow = 32512, Text = 32513;

    [Theory, InlineData(Arrow), InlineData(Text)]
    public void System_pointer_is_drawn_where_it_was_whatever_is_below(int name)
    {
        var cursor = (HCURSOR)LoadCursorW(0, name);
        var shot = PointerShot.Read(cursor, (-100, 50))!;
        Assert.InRange(shot.Place.Width, 3, 256);
        Assert.True(new PixelRect(-100 - 128, 50 - 128, 256, 256).Intersect(shot.Place) == shot.Place);
        if (name == Arrow) Assert.InRange(shot.Place.X, -102, -98); // l'extrémité de la flèche est le point visé
        foreach (uint back in new uint[] { 0x000000, 0xFFFFFF, 0xC02040 })
        {
            using var screen = new FrozenScreen(new(0, "", new(-400, -400, 800, 800), 1, false, 1));
            for (int y = 0; y < 800; y++) screen.Row(y).Fill(back);
            using var desktop = new FrozenDesktop([screen]);
            var seen = Pixels(shot.Over(desktop));
            Assert.Contains(seen, p => p >> 24 > 200 && Distance(p, back) > 100); // visible sur tout fond, même s'il s'inverse
        }
        static int Distance(uint a, uint b) => Enumerable.Range(0, 3).Max(i => Math.Abs((int)(a >> 8 * i & 255) - (int)(b >> 8 * i & 255)));
    }

    /// <summary>Le même dessin que Windows, à un niveau près.</summary>
    [Theory, InlineData(Arrow), InlineData(Text)]
    public void Pointer_matches_windows_drawing(int name)
    {
        var cursor = (HCURSOR)LoadCursorW(0, name);
        using var screen = new FrozenScreen(new(0, "", new(0, 0, 400, 400), 1, false, 1));
        for (int y = 0; y < 400; y++) for (int x = 0; x < 400; x++) screen.Row(y)[x] = (uint)(x * 3 % 256 << 16 | y * 5 % 256 << 8 | (x + y) % 256);
        var before = new uint[400 * 400];
        for (int y = 0; y < 400; y++) screen.Row(y).CopyTo(before.AsSpan(y * 400));
        using var desktop = new FrozenDesktop([screen]);
        var shot = PointerShot.Read(cursor, (200, 200))!;
        var image = desktop.Crop(new(0, 0, 400, 400));
        var pointer = new Pointer(new(shot.Place.X, shot.Place.Y), new(shot.Place.Right, shot.Place.Bottom), ImageExporter.Png(shot.Over(desktop))) { Style = new(default, 0) };
        var ours = Pixels(DocumentRenderer.Flatten(CrowDocument.Of(image, default, pointer), image));
        var theirs = Windows(name, (200, 200), before, 400);
        int worst = 0;
        for (int i = 0; i < ours.Length; i++) for (int c = 0; c < 24; c += 8) worst = Math.Max(worst, Math.Abs((int)(ours[i] >> c & 255) - (int)(theirs[i] >> c & 255)));
        Assert.InRange(worst, 0, 2);
    }

    [Fact]
    public void Pointer_is_a_separate_object()
    {
        var image = Solid(10, 10, 0xFFFFFFFF);
        var document = CrowDocument.Of(image, default, At(3, 4));
        Assert.Equal(0xFFFF0000, Pixels(DocumentRenderer.Flatten(document, image))[4 * 10 + 3]);
        Assert.All(Pixels(DocumentRenderer.Flatten(document with { Items = [] }, image)), p => Assert.Equal(0xFFFFFFFF, p));
        Assert.Same(document.Items[0], document.Hit(new(4, 5), 0));
        var moved = (Pointer)document.Items[0].Move(new(2, 1));
        Assert.Equal((new Point(5, 5), new Point(7, 7)), (moved.From, moved.To));
    }

    [Fact]
    public void Pointer_keeps_its_proportions()
    {
        var pointer = new Pointer(new(10, 10), new(20, 30), Png(1, 2)) { Style = new(default, 0) };
        var bigger = (Pointer)pointer.Resize(0, new(30, 50), constrain: false);
        Assert.Equal((new Point(10, 10), new Point(30, 50)), (bigger.From, bigger.To));
        var smaller = (Pointer)pointer.Grow(new(-1, 0)); // au clavier
        Assert.True(smaller.To.X < 20 && Math.Abs((smaller.To.Y - 10) / (smaller.To.X - 10) - 2) < 1e-9);
        Assert.True(((Pointer)pointer.Resize(0, new(0, 0), constrain: false)).To.X > 10); // jamais retourné ni réduit à rien
    }

    /// <summary>Sans pointeur, un projet reste lisible par la version précédente de CROW.</summary>
    [Fact]
    public void Only_a_pointer_changes_the_format()
    {
        var image = Solid(10, 10, 0xFFFFFFFF);
        Assert.Equal((1, 2), (CrowDocument.Of(image, default).FormatVersion, CrowDocument.Of(image, default, At(0, 0)).FormatVersion));
    }

    [Theory, InlineData(0), InlineData(600)]
    public void Damaged_or_oversized_pointer_is_refused(int side)
    {
        var bad = At(0, 0) with { Png = side == 0 ? [1, 2, 3] : Png(side, 1) };
        Assert.Throws<InvalidDataException>(() => DocumentJson.Read(DocumentJson.Write(CrowDocument.Of(Solid(10, 10, 0), default, bad))));
    }
}
