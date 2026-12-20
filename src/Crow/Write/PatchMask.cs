using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Write;

/// <summary>Pixels d'un <see cref="Patch"/>, un bit chacun.</summary>
sealed record PatchMask(int Width, int Height, byte[] Bits)
{
    // ponytail: écart fixe ; un réglage si des images très compressées laissent trop de trous.
    const int Tolerance = 32;
    static readonly ConditionalWeakTable<byte[], PatchMask> masks = new();
    static readonly ConditionalWeakTable<Patch, BitmapSource> images = new();

    int Stride => Math.Max(1, (Width + 7) / 8);
    bool this[int x, int y] => (Bits[y * Stride + x / 8] & 0x80 >> x % 8) != 0;

    /// <exception cref="InvalidDataException">Illisible, ou plus grand que l'image qu'il recouvre.</exception>
    public static PatchMask Of(Patch patch, int maxWidth = 32768, int maxHeight = 32768) => masks.GetValue(patch.Png, png =>
    {
        var image = new FormatConvertedBitmap(Library.CrowFile.Decode(png, Math.Max(maxWidth, maxHeight), (int)Math.Min(int.MaxValue, (long)maxWidth * maxHeight)), PixelFormats.BlackWhite, null, 0);
        var mask = new PatchMask(image.PixelWidth, image.PixelHeight, new byte[(image.PixelWidth + 7) / 8 * image.PixelHeight]);
        image.CopyPixels(mask.Bits, mask.Stride, 0);
        return mask;
    });

    byte[] Png() => ImageExporter.Png(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.BlackWhite, null, Bits, Stride));

    /// <summary>Les mêmes pixels, retournés ou tournés d'un quart de tour vers la droite.</summary>
    public static byte[] Turned(Patch patch, bool flip)
    {
        var old = Of(patch);
        var now = flip ? old with { Bits = new byte[old.Bits.Length] } : new PatchMask(old.Height, old.Width, new byte[Math.Max(1, (old.Height + 7) / 8) * old.Width]);
        for (int y = 0; y < old.Height; y++)
            for (int x = 0; x < old.Width; x++)
            {
                if (!old[x, y]) continue;
                var (i, j) = flip ? (old.Width - 1 - x, y) : (old.Height - 1 - y, x);
                now.Bits[j * now.Stride + i / 8] |= (byte)(0x80 >> i % 8);
            }
        return now.Png();
    }

    /// <summary>Les mêmes pixels, sans ceux d'une bande retirée de l'image.</summary>
    public static byte[] Without(Patch patch, bool rows, int at, int size)
    {
        var old = Of(patch);
        var box = new Rect(patch.From, patch.To);
        int Scaled(double v) => (int)Math.Round(rows ? Math.Clamp((v - box.Y) / box.Height, 0, 1) * old.Height : Math.Clamp((v - box.X) / box.Width, 0, 1) * old.Width); // elle a pu être redimensionnée
        int from = Scaled(at), gone = Scaled(at + size) - from;
        if (gone <= 0) return patch.Png;
        var now = new PatchMask(Math.Max(1, old.Width - (rows ? 0 : gone)), Math.Max(1, old.Height - (rows ? gone : 0)), []);
        now = now with { Bits = new byte[now.Stride * now.Height] };
        for (int y = 0; y < now.Height; y++)
            for (int x = 0; x < now.Width; x++)
            {
                var (i, j) = (rows || x < from ? x : x + gone, !rows || y < from ? y : y + gone);
                if (i < old.Width && j < old.Height && old[i, j]) now.Bits[y * now.Stride + x / 8] |= (byte)(0x80 >> x % 8);
            }
        return now.Png();
    }

    /// <summary>Un bit par pixel jusqu'au dessin : une grande zone pèse moins d'un mégaoctet.</summary>
    public static BitmapSource ImageOf(Patch patch) => images.GetValue(patch, static p =>
    {
        var mask = Of(p);
        var image = BitmapSource.Create(mask.Width, mask.Height, 96, 96, PixelFormats.Indexed1, new BitmapPalette([Colors.Transparent, p.Style.Color]), mask.Bits, mask.Stride);
        image.Freeze();
        return image;
    });

    /// <summary>Ce point de l'image est recouvert.</summary>
    public static bool Covers(Patch patch, Point at)
    {
        var mask = Of(patch);
        var box = new Rect(patch.From, patch.To);
        if (box.Width == 0 || box.Height == 0 || !box.Contains(at)) return false;
        return mask[Math.Min(mask.Width - 1, (int)((at.X - box.X) / box.Width * mask.Width)), Math.Min(mask.Height - 1, (int)((at.Y - box.Y) / box.Height * mask.Height))];
    }

    /// <summary>Zone d'un seul tenant dont la couleur est proche de celle de ce point. Null hors de l'image.</summary>
    public static Patch? Around(BitmapSource source, Point at, Style style)
    {
        int width = source.PixelWidth, height = source.PixelHeight, x = (int)Math.Floor(at.X), y = (int)Math.Floor(at.Y);
        if (x < 0 || y < 0 || x >= width || y >= height) return null;
        var pixels = new uint[width * height];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        uint wanted = pixels[y * width + x];
        var done = new bool[pixels.Length];
        int left = x, right = x, top = y, bottom = y;
        var rows = new Stack<(int X, int Y)>([(x, y)]); // ligne par ligne : un pixel à la fois serait dix fois plus long
        while (rows.TryPop(out var p))
        {
            int row = p.Y * width, from = p.X, to = p.X;
            if (!Free(row + from)) continue;
            while (from > 0 && Free(row + from - 1)) from--;
            while (to < width - 1 && Free(row + to + 1)) to++;
            done.AsSpan(row + from, to - from + 1).Fill(true);
            (left, right, top, bottom) = (Math.Min(left, from), Math.Max(right, to), Math.Min(top, p.Y), Math.Max(bottom, p.Y));
            foreach (int next in (ReadOnlySpan<int>)[p.Y - 1, p.Y + 1])
            {
                if (next < 0 || next >= height) continue;
                for (int i = from; i <= to; i++)
                    if (Free(next * width + i) && (i == from || !Free(next * width + i - 1))) rows.Push((i, next)); // une fois par suite de pixels
            }
        }

        var mask = new PatchMask(right - left + 1, bottom - top + 1, []);
        var bits = new byte[mask.Stride * mask.Height];
        for (int j = 0; j < mask.Height; j++)
            for (int i = 0; i < mask.Width; i++)
                if (done[(top + j) * width + left + i]) bits[j * mask.Stride + i / 8] |= (byte)(0x80 >> i % 8);
        return new(new(left, top), new(right + 1, bottom + 1), (mask with { Bits = bits }).Png()) { Style = style };

        bool Free(int i)
        {
            if (done[i]) return false;
            uint c = pixels[i];
            for (int shift = 0; shift < 32; shift += 8)
                if (Math.Abs((int)(c >> shift & 255) - (int)(wanted >> shift & 255)) > Tolerance) return false;
            return true;
        }
    }
}
