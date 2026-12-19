using System.Globalization;
using System.IO;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <param name="Taken">Date de la capture ; à défaut, celle du fichier.</param>
/// <param name="Named">La date vient du nom du fichier.</param>
/// <param name="Written">Change à chaque enregistrement.</param>
sealed record SavedCapture(string Path, DateTime Taken, bool Named, DateTime Written);

/// <summary>Projets du dossier de CROW. Les fichiers font foi : aucune liste n'est tenue à part.</summary>
static class RecentCaptures
{
    public const string Extension = ".crow";
    const string Marker = ".open";
    public static string MarkerOf(string path) => path + Marker;

    /// <summary>Nom libre pour une nouvelle capture.</summary>
    public static string NewPath(string folder, DateTime captured)
    {
        string name = Path.Combine(folder, ImageExporter.FileName(captured));
        for (int i = 1; ; i++)
        {
            string path = (i == 1 ? name : $"{name}_{i}") + Extension;
            if (!File.Exists(path) && !File.Exists(MarkerOf(path))) return path;
        }
    }

    /// <summary>Les dix derniers projets modifiés, du plus récent au plus ancien.</summary>
    public static IReadOnlyList<string> List(string folder) => Read(folder, files => files.OrderByDescending(f => f.LastWriteTimeUtc).Take(10).Select(f => f.FullName));

    /// <summary>Tous les projets, de la capture la plus récente à la plus ancienne : en annoter une ne la déplace pas.</summary>
    public static IReadOnlyList<SavedCapture> All(string folder) => Read(folder, files => files
        .Select(f => { var date = DateOf(f.FullName); return new SavedCapture(f.FullName, date ?? f.LastWriteTime, date is not null, f.LastWriteTimeUtc); })
        .OrderByDescending(c => c.Taken).ThenByDescending(c => c.Path, StringComparer.OrdinalIgnoreCase));

    static IReadOnlyList<T> Read<T>(string folder, Func<IEnumerable<FileInfo>, IEnumerable<T>> pick)
    {
        try { return [.. pick(new DirectoryInfo(folder).EnumerateFiles("*" + Extension))]; }
        catch (DirectoryNotFoundException) { return []; } // aucune capture encore
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Captures récentes", e); return []; }
    }

    /// <summary>Date de la capture, lue dans le nom du fichier ; le nom lui-même si l'utilisateur l'a changé.</summary>
    public static string Title(string path) => DateOf(path)?.ToString("g", CultureInfo.CurrentCulture) ?? Path.GetFileNameWithoutExtension(path);

    static DateTime? DateOf(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return name.Length >= 22 && DateTime.TryParseExact(name[..22], "'CROW_'yyyy-MM-dd'_'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    /// <summary>Projets ouverts lors d'un arrêt brutal. À n'appeler qu'au démarrage : efface les marqueurs et les écritures inachevées.</summary>
    public static IReadOnlyList<string> Interrupted(string folder)
    {
        var found = new List<string>();
        try
        {
            if (!Directory.Exists(folder)) return found;
            foreach (string marker in Directory.GetFiles(folder, "*" + Extension + Marker))
            {
                if (File.Exists(marker[..^Marker.Length])) found.Add(marker[..^Marker.Length]);
                File.Delete(marker);
            }
            foreach (string rest in Directory.GetFiles(folder, "*" + Extension + ".*.tmp")) File.Delete(rest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Reprise", e); }
        return found;
    }
}
