using Crow.Capture;

namespace Crow.Overlay;

/// <summary>Point visé et zone choisie, à la souris comme au clavier. Sans appel à Windows, donc testable.</summary>
public sealed class SelectionCursor(IReadOnlyList<PixelRect> screens, (int X, int Y) start)
{
    (int X, int Y)? anchor; // coin fixe de la zone ; l'autre est le point visé
    bool dragging, adjusting;

    /// <summary>Point visé, toujours sur un écran. C'est aussi le coin que déplacent les flèches.</summary>
    public (int X, int Y) At { get; private set; } = Nearest(screens, start);

    public PixelRect Selection => anchor is { } a ? Between(a, At) : default;

    bool TooSmall => Selection is { Width: < 2, Height: < 2 };

    /// <summary>Rectangle entre deux pixels, tous deux compris.</summary>
    public static PixelRect Between((int X, int Y) a, (int X, int Y) b) =>
        PixelRect.FromEdges(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    /// <summary>Déplacement de la souris. Une zone en cours d'ajustement ne la suit que bouton enfoncé.</summary>
    public void To((int X, int Y) point) { if (dragging || !adjusting) At = Nearest(screens, point); }

    /// <summary>Déplacement au clavier, bloqué au bord des écrans.</summary>
    public void Move(int dx, int dy) => At = Nearest(screens, (At.X + dx, At.Y + dy));

    public void Press((int X, int Y) point)
    {
        dragging = true;
        // Ajustement : la souris saisit le coin le plus proche, le coin opposé devient fixe.
        if (adjusting && Selection is var s) anchor = (point.X * 2 < s.X + s.Right ? s.Right - 1 : s.X, point.Y * 2 < s.Y + s.Bottom ? s.Bottom - 1 : s.Y);
        To(point);
        anchor ??= At; // déjà posé si un coin a été fixé avec Entrée
    }

    /// <param name="adjust">Garder la zone à l'écran pour l'ajuster.</param>
    /// <returns>Vrai si la zone est validée.</returns>
    public bool Release((int X, int Y) point, bool adjust)
    {
        if (!dragging) return false;
        To(point);
        dragging = false;
        adjusting = adjust && !TooSmall;
        if (TooSmall) anchor = null; // simple clic : sélection de fenêtre en T-107
        return anchor is not null && !adjusting;
    }

    /// <summary>Touche Entrée : fixe un coin, puis valide.</summary>
    /// <returns>Vrai si la zone est validée.</returns>
    public bool Confirm()
    {
        if (dragging) return false;
        if (anchor is not null) return !TooSmall;
        anchor = At;
        return false;
    }

    /// <summary>Touche Tab : les flèches déplacent l'autre coin.</summary>
    public void SwapCorners() { if (!dragging && anchor is { } a) (anchor, At) = (At, a); }

    /// <summary>Les écrans ne forment pas toujours un rectangle : le point est ramené sur le plus proche.</summary>
    static (int X, int Y) Nearest(IReadOnlyList<PixelRect> screens, (int X, int Y) p) => screens
        .Select(s => (X: Math.Clamp(p.X, s.X, s.Right - 1), Y: Math.Clamp(p.Y, s.Y, s.Bottom - 1)))
        .MinBy(q => Math.Pow(q.X - p.X, 2) + Math.Pow(q.Y - p.Y, 2));
}
