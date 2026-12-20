using System.Globalization;

namespace Crow.Library;

/// <summary>Corbeille de Linux.</summary>
static class Trash
{
    public static void Take(string path)
    {
        if (OperatingSystem.IsLinux()) Move(path, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Trash"));
        else throw new PlatformNotSupportedException();
    }

    /// <summary>Corbeille du dossier personnel, selon freedesktop.org : le fichier d'un côté, son origine de l'autre.</summary>
    // ponytail: un fichier d'un autre disque est copié puis effacé ; la corbeille propre à chaque disque si quelqu'un déplace sa bibliothèque.
    internal static void Move(string path, string trash)
    {
        string files = Path.Combine(trash, "files"), info = Path.Combine(trash, "info"), name = Path.GetFileName(path);
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        for (int i = 1; ; i++)
        {
            string kept = i == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)}.{i}{Path.GetExtension(name)}", note = Path.Combine(info, kept + ".trashinfo");
            if (File.Exists(note) || File.Exists(Path.Combine(files, kept))) continue;
            string origin = string.Join('/', Path.GetFullPath(path).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
            File.WriteAllText(note, $"[Trash Info]\nPath={origin}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)}\n");
            try { File.Move(path, Path.Combine(files, kept)); return; }
            catch { File.Delete(note); throw; }
        }
    }
}
