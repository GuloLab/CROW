using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Crow.Capture;
using Crow.Overlay;
using Crow.Record;
using Crow.Write;

namespace Crow.Shell;

/// <summary>Réglages de l'utilisateur. Chaque tâche ajoute ici les siens, avec leur valeur par défaut.</summary>
public sealed partial record Settings
{
    public AppTheme Theme { get; init; }

    /// <summary>Dernier onglet ouvert dans la fenêtre de CROW.</summary>
    public bool VideoTab { get; init; }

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
}
