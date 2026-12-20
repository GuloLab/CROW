using Crow.Capture;

namespace Crow.Overlay;

/// <summary>Place et taille d'une capture épinglée, communes à Windows et à Avalonia.</summary>
partial class PinWindow
{
    const int Edge = 2; // pixels, autour de l'image : elle se confondrait sinon avec ce qu'elle montre
    const int Longest = 8192; // pixels : au-delà, Windows garderait plus de 100 Mo pour cette seule fenêtre

    /// <summary>Là où elle a été prise. Plus grande qu'un écran, elle est réduite : elle cacherait tout.</summary>
    internal static PixelRect Start(int width, int height, PixelRect? place, PixelRect screen, IReadOnlyList<PixelRect> screens)
    {
        if (place is { } p && !screens.Any(s => s.Intersect(p) == s)) return p;
        double zoom = Math.Min(1, Math.Min(screen.Width * 0.5 / width, screen.Height * 0.5 / height));
        int w = Math.Max(1, (int)Math.Round(width * zoom)), h = Math.Max(1, (int)Math.Round(height * zoom));
        return new(screen.X + (screen.Width - w) / 2, screen.Y + (screen.Height - h) / 2, w, h);
    }

    /// <summary>Le point <paramref name="at"/> de l'image ne bouge pas.</summary>
    internal static PixelRect Zoomed(PixelRect now, (int X, int Y) at, double zoom, int width, int height)
    {
        int longest = Math.Max(width, height);
        zoom = Math.Clamp(zoom, Math.Min(1, 48.0 / longest), Math.Clamp((double)Longest / longest, 1, 8));
        int w = Math.Max(1, (int)Math.Round(width * zoom)), h = Math.Max(1, (int)Math.Round(height * zoom));
        return new(at.X - (int)Math.Round((double)(at.X - now.X) / now.Width * w), at.Y - (int)Math.Round((double)(at.Y - now.Y) / now.Height * h), w, h);
    }
}
