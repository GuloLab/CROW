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

    /// <summary>Copie affichable sur tout fil, faite au premier appel.</summary>
    public BitmapSource Image
    {
        get
        {
            if (field is not null) return field;
            var (width, height) = (display.Bounds.Width, display.Bounds.Height);
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, Pixels, width * height * 4, width * 4);
            image.Freeze();
            return field = image;
        }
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
