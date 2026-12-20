using System.Diagnostics;
using System.Windows.Automation;

namespace Crow.Capture;

/// <summary>Élément d'interface sous un point : bouton, image, panneau (CAP-11).</summary>
static class ElementFinder
{
    const int MaxName = 80; // au-delà, c'est le contenu d'un document et non le nom d'un bouton

    /// <summary>Nom de l'élément à cet endroit, ou null. Bloque : à appeler hors du fil d'interface.</summary>
    public static string? NameAt((int X, int Y) at)
    {
        try
        {
            var now = AutomationElement.FromPoint(new(at.X, at.Y)).Current;
            string name = string.Join(' ', now.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return now.IsPassword || name.Length is 0 or > MaxName || now.ControlType == ControlType.Window || now.ControlType == ControlType.Pane ? null : name;
        }
        catch (Exception e) when (e is ElementNotAvailableException or System.Runtime.InteropServices.COMException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);

    /// <summary>Part de la fenêtre visée, car le point montrerait le sélecteur. Bloque : à appeler hors du fil d'interface.</summary>
    /// <returns>Le plus petit élément trouvé dans le temps imparti ; la fenêtre, à défaut.</returns>
    public static PixelRect Find(WindowInfo window, (int X, int Y) at)
    {
        var best = window.Bounds;
        var watch = Stopwatch.StartNew();
        try
        {
            var places = new CacheRequest { AutomationElementMode = AutomationElementMode.Full };
            places.Add(AutomationElement.BoundingRectangleProperty);
            places.Add(AutomationElement.IsOffscreenProperty);
            var element = AutomationElement.FromHandle(window.Handle);
            while (element is not null && watch.Elapsed < Limit)
            {
                using (places.Activate())
                {
                    var children = element.FindAll(TreeScope.Children, Condition.TrueCondition);
                    element = null;
                    long smallest = long.MaxValue;
                    foreach (AutomationElement child in children)
                    {
                        var r = child.Cached.BoundingRectangle;
                        if (r.IsEmpty || child.Cached.IsOffscreen || !r.Contains(at.X, at.Y)) continue;
                        var place = PixelRect.FromEdges((int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom)).Intersect(window.Bounds);
                        if (place.IsEmpty || (long)place.Width * place.Height >= smallest) continue;
                        (element, smallest) = (child, (long)place.Width * place.Height);
                        best = place.Width < 4 || place.Height < 4 ? best : place;
                    }
                }
            }
        }
        catch (Exception e) when (e is ElementNotAvailableException or System.Runtime.InteropServices.COMException or TimeoutException or InvalidOperationException or UnauthorizedAccessException) { } // fenêtre fermée ou muette : ce qui est déjà trouvé suffit
        return best;
    }
}
