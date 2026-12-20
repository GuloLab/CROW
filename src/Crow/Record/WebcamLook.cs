using Crow.Capture;

namespace Crow.Record;

public enum WebcamCorner { BottomRight, BottomLeft, TopRight, TopLeft }

public enum WebcamSize { Small, Medium, Large }

/// <summary>Place, taille et forme de la webcam dans la vidéo (OVL-05).</summary>
public sealed record WebcamLook(WebcamCorner Corner = WebcamCorner.BottomRight, WebcamSize Size = WebcamSize.Medium, bool Round = true)
{
    /// <summary>Largeur pour une hauteur de 1.</summary>
    public double Aspect => Round ? 1 : 16 / 9.0;

    /// <summary>Arrondi des coins, pour une hauteur de 1.</summary>
    public double Radius => Round ? 0.5 : 0.08;

    /// <summary>Place dans ce qui est filmé, aux mêmes coordonnées.</summary>
    public PixelRect PlaceIn(PixelRect content)
    {
        double side = Math.Min(content.Width, content.Height), height = side * Size switch { WebcamSize.Small => 0.2, WebcamSize.Medium => 0.28, _ => 0.4 };
        height = Math.Min(height, content.Width * 0.45 / Aspect);
        int w = (int)Math.Round(height * Aspect), h = (int)Math.Round(height), margin = (int)Math.Round(side * 0.03);
        return new(Corner is WebcamCorner.BottomLeft or WebcamCorner.TopLeft ? content.X + margin : content.Right - margin - w,
            Corner is WebcamCorner.TopLeft or WebcamCorner.TopRight ? content.Y + margin : content.Bottom - margin - h, w, h);
    }

    /// <summary>Part de l'image de la webcam gardée en largeur et en hauteur : elle remplit la forme, sans être déformée.</summary>
    public (double X, double Y) Kept(int width, int height)
    {
        double aspect = (double)width / height;
        return aspect > Aspect ? (Aspect / aspect, 1) : (1, aspect / Aspect);
    }
}
