using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Crow.Capture;
using Crow.Overlay;
using Crow.Write;

namespace Crow.Shell;

/// <summary>Réglages de l'utilisateur. Chaque tâche ajoute ici les siens, avec leur valeur par défaut.</summary>
public sealed partial record Settings
{
    public AppTheme Theme { get; init; }
}
