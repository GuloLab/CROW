using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Capture;

/// <summary>Image figée d'un écran. Mémoire native : rendue dès la fermeture du sélecteur, sans attendre le ramasse-miettes.</summary>
public sealed unsafe class FrozenScreen(Display display) : IDisposable
{
    uint* pixels = (uint*)NativeMemory.Alloc((nuint)display.Bounds.Width * (nuint)display.Bounds.Height, sizeof(uint));

    public Display Display => display;

    /// <summary>Première ligne ; pixels <see cref="PixelFormats.Bgr32"/>, lignes contiguës. L'octet alpha n'a pas de sens.</summary>
    public nint Pixels
    {
        get
        {
            ObjectDisposedException.ThrowIf(pixels is null, this);
            return (nint)pixels;
        }
    }

    /// <summary>Copies affichables sur tout fil : l'image, et la même à moitié couverte d'encre.</summary>
    public BitmapSource? Image { get; private set; }
    public BitmapSource? Veiled { get; private set; }

    /// <summary>Le voile est calculé ici, en parallèle des autres écrans : dessiné par WPF, il ralentirait l'ouverture du sélecteur (NFR-01).</summary>
    public void PrepareImages()
    {
        var (width, height) = (display.Bounds.Width, display.Bounds.Height);
        WriteableBitmap image = new(width, height, 96, 96, PixelFormats.Bgr32, null), veiled = new(width, height, 96, 96, PixelFormats.Bgr32, null);
        image.Lock();
        veiled.Lock();
        var (to, dark, stride) = (image.BackBuffer, veiled.BackBuffer, image.BackBufferStride); // lus ici : ces objets n'acceptent que leur fil
        Parallel.For(0, height, y =>
        {
            Row(y).CopyTo(new((byte*)to + (nint)y * stride, width));
            Veil(Row(y), new((byte*)dark + (nint)y * stride, width));
        });
        foreach (var bitmap in new[] { image, veiled })
        {
            bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
            bitmap.Unlock();
            bitmap.Freeze();
        }
        (Image, Veiled) = (image, veiled);
    }

    const uint Ink = 0x15181E; // charte

    /// <summary>Moyenne de chaque couleur avec l'encre, plusieurs pixels à la fois.</summary>
    internal static void Veil(ReadOnlySpan<uint> from, Span<uint> to)
    {
        const uint HalfInk = Ink >> 1 & 0x7F7F7F;
        int x = 0;
        for (; x <= from.Length - Vector<uint>.Count; x += Vector<uint>.Count)
            ((new Vector<uint>(from[x..]) >>> 1 & new Vector<uint>(0x7F7F7F)) + new Vector<uint>(HalfInk)).CopyTo(to[x..]);
        for (; x < from.Length; x++) to[x] = (from[x] >> 1 & 0x7F7F7F) + HalfInk;
    }

    public Span<uint> Row(int y)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)y, (uint)display.Bounds.Height);
        return new((uint*)Pixels + (nint)y * display.Bounds.Width, display.Bounds.Width);
    }

    public void Dispose()
    {
        NativeMemory.Free(pixels);
        pixels = null;
        GC.SuppressFinalize(this);
    }

    ~FrozenScreen() => NativeMemory.Free(pixels);
}

/// <summary>Image figée de tous les écrans, au même instant.</summary>
public sealed class FrozenDesktop(IReadOnlyList<FrozenScreen> screens) : IDisposable
{
    public IReadOnlyList<FrozenScreen> Screens => screens;

    public PixelRect Bounds => screens.Aggregate(default(PixelRect), (all, s) => all.Union(s.Display.Bounds));

    /// <summary>Découpe une zone, au besoin à cheval sur plusieurs écrans. Ce qui n'est sur aucun écran est transparent.</summary>
    /// <returns>Une image indépendante de celle-ci, utilisable sur tout fil.</returns>
    public unsafe BitmapSource Crop(PixelRect area)
    {
        area = area.Intersect(Bounds);
        if (area.IsEmpty) throw new ArgumentException("Zone hors des écrans.", nameof(area));
        var image = new WriteableBitmap(area.Width, area.Height, 96, 96, PixelFormats.Bgra32, null);
        image.Lock();
        try
        {
            byte* start = (byte*)image.BackBuffer;
            Span<uint> Line(int y) => new(start + (nint)y * image.BackBufferStride, area.Width);
            for (int y = 0; y < area.Height; y++) Line(y).Clear();
            foreach (var screen in screens)
            {
                var from = screen.Display.Bounds;
                var part = area.Intersect(from);
                for (int y = part.Y; y < part.Bottom; y++)
                {
                    var source = screen.Row(y - from.Y).Slice(part.X - from.X, part.Width);
                    var target = Line(y - area.Y).Slice(part.X - area.X, part.Width);
                    for (int x = 0; x < source.Length; x++) target[x] = source[x] | 0xFF000000;
                }
            }
            image.AddDirtyRect(new Int32Rect(0, 0, area.Width, area.Height));
        }
        finally { image.Unlock(); }
        image.Freeze();
        return image;
    }

    public void Dispose()
    {
        foreach (var screen in screens) screen.Dispose();
    }
}
