using System.Globalization;
using System.IO;

namespace Crow.Shell;

/// <summary>Journal local : 5 fichiers de 1 Mo. Jamais de titre de fenêtre, de chemin, de texte ni d'image.</summary>
public static class Log
{
    const int Files = 5;
    static readonly Lock Gate = new();
    static string? file;
    static long limit;

    public static void Start(string folder, long maxBytes = 1 << 20)
    {
        lock (Gate) { file = Path.Combine(folder, "crow.log"); limit = maxBytes; }
    }

    public static void Info(string text) => Write("INFO", text);

    /// <summary>Le message de l'exception est omis : il contient souvent un chemin ou un nom de document.</summary>
    public static void Error(string what, Exception e)
    {
        string text = what;
        for (Exception? x = e; x is not null; x = x.InnerException) text += $"{Environment.NewLine}{x.GetType().FullName} 0x{x.HResult:X8}{Environment.NewLine}{x.StackTrace}";
        Write("ERREUR", text);
    }

    static void Write(string level, string text)
    {
        lock (Gate)
        {
            if (file is null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (new FileInfo(file) is { Exists: true } info && info.Length >= limit) Rotate(file);
                File.AppendAllText(file, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {text}{Environment.NewLine}"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // un journal indisponible ne doit jamais arrêter CROW
        }
    }

    static void Rotate(string current)
    {
        string Old(int i) => i == 0 ? current : Path.ChangeExtension(current, $"{i}.log");
        for (int i = Files - 1; i > 0; i--)
            if (File.Exists(Old(i - 1))) File.Move(Old(i - 1), Old(i), overwrite: true);
    }
}
