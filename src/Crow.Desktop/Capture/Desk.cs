using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Capture;

/// <summary>Le bureau à l'instant de la demande, en pixels.</summary>
/// <param name="Image">Tous les écrans, d'un seul tenant.</param>
/// <param name="Bounds">Place de cette image.</param>
/// <param name="Screens">L'écran principal d'abord.</param>
/// <param name="Windows">Cadres des fenêtres, de la plus haute à la plus basse ; vide si le système ne les donne pas.</param>
/// <param name="Pointer">Pointeur de la souris ; null s'il est invisible, ou déjà dans l'image.</param>
/// <param name="Mouse">Point visé par la souris.</param>
sealed record Desk(BitmapSource Image, PixelRect Bounds, IReadOnlyList<PixelRect> Screens, IReadOnlyList<PixelRect> Windows, (PixelRect Place, BitmapSource Image)? Pointer, (int X, int Y) Mouse)
{
    /// <summary>Déplace la souris avec les flèches ; null si le système ne le permet pas.</summary>
    public Action<int, int>? MoveMouse { get; init; }

    /// <summary>Identifiants des <see cref="Windows"/>, dans le même ordre ; vide si rien ne permet de les filmer seules.</summary>
    public IReadOnlyList<nuint> Handles { get; init; } = [];
    /// <summary>Choisir une fenêtre à filmer revient au bureau.</summary>
    public static readonly nuint Ask = nuint.MaxValue;
    public bool Asks { get; init; }

    /// <summary>Cherche le bouton, l'image ou le panneau sous un point ; null si le système n'en dit rien.</summary>
    public Func<(int X, int Y), Task<PixelRect?>>? ElementAt { get; init; }

    /// <summary>Pixels de l'image par pixel où se placent les fenêtres : plus de 1 sous Wayland, quand un écran est agrandi.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Une image de tout le bureau, dont les écrans ne sont connus qu'à l'échelle des fenêtres. Le système ne dit alors ni où sont les fenêtres, ni où est le pointeur.</summary>
    public static Desk Of(BitmapSource image, IReadOnlyList<PixelRect> screens, (int X, int Y) mouse)
    {
        var all = screens.Aggregate((a, b) => a.Union(b));
        double scale = (double)image.PixelWidth / all.Width;
        int At(int v) => (int)Math.Round(v * scale);
        var bounds = new PixelRect(At(all.X), At(all.Y), image.PixelWidth, image.PixelHeight);
        return new(image, bounds, [.. screens.Select(s => PixelRect.FromEdges(At(s.X), At(s.Y), At(s.Right), At(s.Bottom)).Intersect(bounds))], [], null, (At(mouse.X), At(mouse.Y))) { Scale = scale };
    }

    /// <summary>Partie du bureau ; ce qu'aucun écran ne montre est noir.</summary>
    public BitmapSource Crop(PixelRect zone)
    {
        zone = zone.Intersect(Bounds);
        var pixels = new uint[zone.Width * zone.Height];
        Image.CopyPixels(new Int32Rect(zone.X - Bounds.X, zone.Y - Bounds.Y, zone.Width, zone.Height), pixels, zone.Width * 4, 0);
        return BitmapSource.Create(zone.Width, zone.Height, 96, 96, PixelFormats.Bgra32, null, pixels, zone.Width * 4);
    }

    /// <summary>Le pointeur, s'il est dans cette zone, comme une annotation que l'on peut déplacer ou retirer.</summary>
    public Write.Pointer? PointerIn(PixelRect zone) => Pointer is not var (p, look) || p.Intersect(zone).IsEmpty ? null
        : new(new(p.X - zone.X, p.Y - zone.Y), new(p.Right - zone.X, p.Bottom - zone.Y), Write.ImageExporter.Png(look)) { Style = new(default, 0) };

    public PixelRect ScreenAt((int X, int Y) at) => Screens.FirstOrDefault(s => s.Contains(at.X, at.Y), Screens[0]);

    /// <summary>Identifiant de la fenêtre sous ce point ; 0 sur le bureau.</summary>
    public nuint HandleAt((int X, int Y) at) => Windows.Zip(Handles).FirstOrDefault(w => w.First.Contains(at.X, at.Y)).Second;

    /// <summary>Fenêtre sous ce point, réduite à sa partie à l'écran ; sur le bureau, l'écran entier.</summary>
    public PixelRect Under((int X, int Y) at) => Windows.FirstOrDefault(w => w.Contains(at.X, at.Y)) is { IsEmpty: false } window ? window.Intersect(Bounds) : ScreenAt(at);
}
