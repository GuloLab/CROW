using Crow.Record;

namespace Crow.Shell;

/// <summary>Réglages de la vidéo, communs à Windows et à Linux.</summary>
public sealed partial record Settings
{
    /// <summary>30 ou 60 images par seconde.</summary>
    public int VideoFps { get; init; } = 60;
    public VideoQuality VideoQuality { get; init; } = VideoQuality.Normal;

    /// <summary>Son de l'ordinateur dans la vidéo ; la touche S du sélecteur change ce choix.</summary>
    public bool RecordSound { get; init; } = true;

    /// <summary>Micro dans la vidéo : jamais sans que l'utilisateur l'ait demandé. Touche C du sélecteur.</summary>
    public bool RecordMicrophone { get; init; }

    /// <summary>Marquer les clics et entourer le pointeur dans la vidéo. Touche L du sélecteur.</summary>
    public bool ShowClicks { get; init; }

    /// <summary>Afficher les raccourcis dans la vidéo. Touche K du sélecteur.</summary>
    public bool ShowKeys { get; init; }

    /// <summary>Webcam dans la vidéo : jamais sans que l'utilisateur l'ait demandé. Touche W du sélecteur.</summary>
    public bool ShowWebcam { get; init; }

    /// <summary>Webcam choisie ; null, ou absente : la première trouvée.</summary>
    public string? WebcamId { get; init; }
    public WebcamLook Webcam { get; init; } = new();

    /// <summary>Derniers réglages d'export ; null tant qu'aucun export n'a été réglé : une découpe suit alors <see cref="VideoQuality"/>.</summary>
    public VideoExportOptions? VideoExport { get; init; }

    /// <summary>Dernier onglet ouvert dans la fenêtre de CROW.</summary>
    public bool VideoTab { get; init; }
#if !WINDOWS

    /// <summary>Accord déjà donné au bureau Wayland pour filmer ces écrans.</summary>
    public string? ScreenCastToken { get; init; }
#endif
}
