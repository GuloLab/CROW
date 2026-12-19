using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Capture;

/// <summary>Pointeur de la souris à un instant : sa place à l'écran et son dessin, réduit à ce qui se voit.</summary>
/// <param name="pixels">Couleurs prémultipliées.</param>
/// <param name="inverts">Pixels qui inversent ce qu'ils couvrent, comme le trait de saisie d'un texte.</param>
public sealed unsafe class PointerShot(PixelRect place, uint[] pixels, bool[] inverts)
{
    public PixelRect Place => place;

    /// <returns>null si aucun pointeur n'est visible : jeu, vidéo, écran tactile.</returns>
    public static PointerShot? Take()
    {
        CURSORINFO now = new() { cbSize = (uint)sizeof(CURSORINFO) };
        return PInvoke.GetCursorInfo(&now) && now.flags == CURSORINFO_FLAGS.CURSOR_SHOWING ? Read(now.hCursor, (now.ptScreenPos.X, now.ptScreenPos.Y)) : null;
    }

    /// <param name="at">Point visé par ce pointeur.</param>
    internal static PointerShot? Read(HCURSOR cursor, (int X, int Y) at)
    {
        ICONINFO info;
        if (!PInvoke.GetIconInfo((HICON)cursor.Value, &info)) return null; // détruit par son application entre-temps
        BITMAP size;
        bool sized = PInvoke.GetObject((HGDIOBJ)info.hbmMask, sizeof(BITMAP), &size) != 0;
        int width = size.bmWidth, height = info.hbmColor.IsNull ? size.bmHeight / 2 : size.bmHeight; // en noir et blanc, deux masques l'un sous l'autre
        PInvoke.DeleteObject((HGDIOBJ)info.hbmMask);
        if (!info.hbmColor.IsNull) PInvoke.DeleteObject((HGDIOBJ)info.hbmColor);
        // Dessiné par Windows sur du noir puis sur du blanc : l'écart entre les deux donne la transparence, quel que soit le type de pointeur.
        if (!sized || Draw(cursor, width, height, 0) is not { } onBlack || Draw(cursor, width, height, 0xFFFFFF) is not { } onWhite) return null;

        var (pixels, inverts, seen) = (new uint[width * height], new bool[width * height], default(PixelRect));
        for (int i = 0; i < pixels.Length; i++)
        {
            var (b, w) = (onBlack[i] & 0xFFFFFF, onWhite[i] & 0xFFFFFF);
            int dark = (int)(b >> 8 & 255), light = (int)(w >> 8 & 255), alpha = Math.Clamp(255 - light + dark, 0, 255);
            inverts[i] = light < dark;
            if (inverts[i]) pixels[i] = b;
            else if (alpha > 0) pixels[i] = (uint)alpha << 24 | Math.Min(b >> 16, (uint)alpha) << 16 | Math.Min(b >> 8 & 255, (uint)alpha) << 8 | Math.Min(b & 255, (uint)alpha);
            if (pixels[i] != 0) seen = seen.Union(new(i % width, i / width, 1, 1));
        }
        if (seen.IsEmpty) return null;
        T[] Trim<T>(T[] all) => [.. Enumerable.Range(seen.Y, seen.Height).SelectMany(y => all.AsSpan(y * width + seen.X, seen.Width).ToArray())];
        return new(seen with { X = at.X - (int)info.xHotspot + seen.X, Y = at.Y - (int)info.yHotspot + seen.Y }, Trim(pixels), Trim(inverts));
    }

    static uint[]? Draw(HCURSOR cursor, int width, int height, uint back)
    {
        var header = new BITMAPINFO { bmiHeader = new() { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 } };
        HDC memory = PInvoke.CreateCompatibleDC(default);
        void* bits;
        HBITMAP bitmap = PInvoke.CreateDIBSection(memory, &header, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        if (bitmap.IsNull) { PInvoke.DeleteDC(memory); return null; }
        HGDIOBJ old = PInvoke.SelectObject(memory, (HGDIOBJ)bitmap);
        var target = new Span<uint>(bits, width * height);
        target.Fill(back);
        bool drawn = PInvoke.DrawIconEx(memory, 0, 0, (HICON)cursor.Value, width, height, 0, default, DI_FLAGS.DI_NORMAL);
        PInvoke.GdiFlush();
        uint[]? result = drawn ? target.ToArray() : null;
        PInvoke.SelectObject(memory, old);
        PInvoke.DeleteObject((HGDIOBJ)bitmap);
        PInvoke.DeleteDC(memory);
        return result;
    }

    /// <summary>Image du pointeur ; ses pixels inversés sont calculés d'après ce qu'ils couvrent ici.</summary>
    public BitmapSource Over(FrozenDesktop desktop)
    {
        var result = (uint[])pixels.Clone();
        for (int i = 0; i < result.Length; i++)
        {
            if (!inverts[i]) continue;
            int x = place.X + i % place.Width, y = place.Y + i / place.Width;
            var screen = desktop.Screens.FirstOrDefault(s => s.Display.Bounds.Contains(x, y));
            result[i] = screen is null ? 0 : 0xFF000000 | (screen.Row(y - screen.Display.Bounds.Y)[x - screen.Display.Bounds.X] ^ pixels[i]) & 0xFFFFFF;
        }
        var image = BitmapSource.Create(place.Width, place.Height, 96, 96, PixelFormats.Pbgra32, null, result, place.Width * 4);
        image.Freeze();
        return image;
    }
}
