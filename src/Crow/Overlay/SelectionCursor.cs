using Crow.Capture;

namespace Crow.Overlay;

/// <summary>Point visé et zone choisie, à la souris comme au clavier. Sans appel à Windows, donc testable.</summary>
/// <param name="under">Fenêtre ou écran proposé sous un point.</param>
public sealed class SelectionCursor(IReadOnlyList<PixelRect> screens, (int X, int Y) start, Func<(int X, int Y), PixelRect> under)
{
    const int ClickSize = 5; // une main tremble de quelques pixels en cliquant
    (int X, int Y)? anchor; // coin fixe de la zone ; l'autre est le point visé
    bool dragging, adjusting, fresh; // fresh : aucun coin n'était posé à l'appui, un simple clic choisit donc la fenêtre

    /// <summary>Ne choisir que des fenêtres : appuyer puis glisser ne trace rien. Une zone déjà commencée est abandonnée.</summary>
    public bool WindowsOnly { get; set { if (dragging) return; (field, anchor, adjusting) = (value, null, false); } }

    /// <summary>Largeur divisée par hauteur, imposée à la zone tracée ; null : libre.</summary>
    public double? Ratio { get; set; }

    /// <summary>Point visé, toujours sur un écran. C'est aussi le coin que déplacent les flèches.</summary>
    public (int X, int Y) At { get; private set; } = Nearest(screens, start);

    /// <summary>Faux tant que rien n'est tracé : la sélection est alors la fenêtre survolée.</summary>
    public bool Drawing => anchor is not null && !Clicking;

    public bool Dragging => dragging;

    public PixelRect Selection => Drawing ? Zone : under(At);

    /// <summary>Point cliqué, si la zone est une fenêtre ou un écran choisi d'un clic, et non tracée.</summary>
    public (int X, int Y)? Picked { get; private set; }

    PixelRect Zone => anchor is { } a ? Between(a, Far(a)) : default;

    /// <summary>Coin opposé au coin fixe : le point visé, ramené aux proportions imposées sans quitter l'écran.</summary>
    (int X, int Y) Far((int X, int Y) a)
    {
        if (Ratio is not { } ratio) return At;
        var on = Nearest(screens, a); // le coin d'une fenêtre qui dépasse n'est sur aucun écran
        var screen = screens.First(s => s.Contains(on.X, on.Y));
        var (right, down) = (At.X >= a.X, At.Y >= a.Y);
        double width = Math.Max(Math.Abs(At.X - a.X) + 1, (Math.Abs(At.Y - a.Y) + 1) * ratio);
        width = Math.Min(width, Math.Min(right ? screen.Right - a.X : a.X - screen.X + 1, (down ? screen.Bottom - a.Y : a.Y - screen.Y + 1) * ratio));
        int w = Math.Max(1, (int)Math.Round(width)), h = Math.Max(1, (int)Math.Round(width / ratio));
        return (right ? a.X + w - 1 : a.X - w + 1, down ? a.Y + h - 1 : a.Y - h + 1);
    }
    bool Clicking => dragging && fresh && (WindowsOnly || Zone is { Width: < ClickSize, Height: < ClickSize });
    bool SinglePixel => Zone is { Width: < 2, Height: < 2 };

    /// <summary>Rectangle entre deux pixels, tous deux compris.</summary>
    public static PixelRect Between((int X, int Y) a, (int X, int Y) b) =>
        PixelRect.FromEdges(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    /// <summary>Déplacement de la souris. Une zone en cours d'ajustement ne la suit que bouton enfoncé.</summary>
    public void To((int X, int Y) point) { if (dragging || !adjusting) At = Nearest(screens, point); }

    /// <summary>Déplacement au clavier, bloqué au bord des écrans.</summary>
    public void Move(int dx, int dy) => (At, Picked) = (Nearest(screens, (At.X + dx, At.Y + dy)), null);

    public void Press((int X, int Y) point)
    {
        (dragging, fresh, Picked) = (true, anchor is null, null);
        // Ajustement : la souris saisit le coin le plus proche, le coin opposé devient fixe.
        if (adjusting && Zone is var z) anchor = (point.X * 2 < z.X + z.Right ? z.Right - 1 : z.X, point.Y * 2 < z.Y + z.Bottom ? z.Bottom - 1 : z.Y);
        To(point);
        anchor ??= At; // déjà posé si un coin a été fixé avec Entrée
    }

    /// <param name="adjust">Garder la zone à l'écran pour l'ajuster.</param>
    /// <returns>Vrai si la zone est validée.</returns>
    public bool Release((int X, int Y) point, bool adjust)
    {
        if (!dragging) return false;
        To(point);
        if (Clicking) TakeUnder();
        dragging = false;
        if (SinglePixel) return false;
        adjusting = adjust;
        return !adjust;
    }

    /// <summary>Touche Entrée : fixe un coin, puis valide. Deux fois sur place : comme un clic.</summary>
    /// <returns>Vrai si la zone est validée.</returns>
    public bool Confirm()
    {
        if (dragging) return false;
        if (anchor is null && WindowsOnly) { TakeUnder(); return true; }
        if (anchor is null) { anchor = At; return false; }
        if (SinglePixel && !adjusting) TakeUnder();
        return true;
    }

    void TakeUnder()
    {
        Picked = At;
        var r = under(At);
        (anchor, At) = ((r.X, r.Y), (r.Right - 1, r.Bottom - 1));
    }

    /// <summary>Touche Tab : les flèches déplacent l'autre coin.</summary>
    public void SwapCorners() { if (!dragging && anchor is { } a) (anchor, At) = (Far(a), a); }

    /// <summary>Les écrans ne forment pas toujours un rectangle : le point est ramené sur le plus proche.</summary>
    static (int X, int Y) Nearest(IReadOnlyList<PixelRect> screens, (int X, int Y) p) => screens
        .Select(s => (X: Math.Clamp(p.X, s.X, s.Right - 1), Y: Math.Clamp(p.Y, s.Y, s.Bottom - 1)))
        .MinBy(q => Math.Pow(q.X - p.X, 2) + Math.Pow(q.Y - p.Y, 2));
}
