#if WINDOWS
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Trigger;
using Crow.Write;
#endif

namespace Crow.Overlay;

public enum CaptureKind { Zone, Screen, AllScreens, LastZone, Window }

/// <summary>Ce que l'on fait de la zone choisie. Text : copier le texte qu'elle contient. Measure : seulement la mesurer. Même ordre que les boutons du sélecteur.</summary>
public enum CaptureUse { Photo, Video, Pin, Scroll, Text, Measure }

/// <summary>Où va l'image. Dans tous les cas, elle est gardée dans l'historique.</summary>
public enum CaptureTarget { Editor, Clipboard, File }

/// <summary>Une demande de capture.</summary>
/// <param name="Pointer">Avec ou sans le pointeur ; null : selon les réglages.</param>
/// <param name="Output">Fichier où enregistrer l'image ; null : dans le dossier des images.</param>
sealed record CaptureRequest(CaptureKind Kind, CaptureUse Use = CaptureUse.Photo, ZoneShape? Shape = null, bool? Pointer = null, CaptureTarget Target = CaptureTarget.Editor, string? Output = null);

#if WINDOWS
/// <summary>Capture préparée d'avance, avec son raccourci (CAP-16).</summary>
public sealed record Preset(string Name)
{
    public const int Max = 5;

    public CaptureKind Kind { get; init; }
    public CaptureUse Use { get; init; }
    public ZoneShape? Shape { get; init; }
    public bool Pointer { get; init; }
    public CaptureTarget Target { get; init; }
    public Hotkey? Hotkey { get; init; }

    internal CaptureRequest Request => new(Kind, Use, Kind == CaptureKind.Zone && Shape?.IsValid == true ? Shape : null, Pointer, Target);
}

/// <param name="Zone">Où l'image a été prise.</param>
/// <param name="At">Point visé à la validation.</param>
sealed record Shot(BitmapSource Image, Pointer? Pointer, CaptureIssue Issue, PixelRect Zone, (int X, int Y) At, CaptureRequest Request);
#endif
