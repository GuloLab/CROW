namespace Crow.Shell;

/// <summary>Lancement à l'ouverture de session : un fichier que lisent tous les bureaux Linux.</summary>
/// <param name="folder">Dossier « autostart » ; null : celui de l'utilisateur.</param>
/// <param name="program">Programme à lancer ; null : celui-ci.</param>
public sealed class Startup(string? folder = null, string? program = null)
{
    /// <summary>Dit à CROW qu'il est lancé par le bureau : il reste alors près de l'horloge, sans ouvrir sa fenêtre.</summary>
    public const string Argument = "--startup";

    static string Config => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } own && Path.IsPathRooted(own) ? own : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    readonly string path = Path.Combine(folder ?? Path.Combine(Config, "autostart"), "crow.desktop");
    readonly string command = $"Exec={Quote(program ?? Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath!)} {Argument}"; // APPIMAGE : le paquet, et non le dossier provisoire où il s'ouvre

    /// <summary>Deux écritures l'une dans l'autre : celle de la commande, entre guillemets, puis celle du fichier, qui double les barres obliques inverses.</summary>
    static string Quote(string path) => '"' + string.Concat(path.Select(c => c is '"' or '`' or '$' or '\\' ? $"\\{c}" : $"{c}")).Replace("\\", "\\\\").Replace("%", "%%") + '"';

    /// <summary>L'écriture lève IOException ou UnauthorizedAccessException si elle est refusée.</summary>
    public bool Enabled
    {
        get
        {
            try { return File.Exists(path) && File.ReadAllLines(path) is var lines && lines.Contains(command) && !lines.Contains("Hidden=true") && !lines.Contains("X-GNOME-Autostart-enabled=false"); } // les deux façons dont un bureau le désactive
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        set
        {
            if (!value) { File.Delete(path); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"[Desktop Entry]\nType=Application\nName=CROW\n{command}\nTerminal=false\n");
        }
    }
}
