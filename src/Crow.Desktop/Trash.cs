using System.Globalization;
using System.Runtime.InteropServices;

namespace Crow.Library;

/// <summary>Corbeille de macOS et de Linux.</summary>
static partial class Trash
{
    public static void Take(string path)
    {
        if (OperatingSystem.IsMacOS()) Mac(path);
        else if (OperatingSystem.IsLinux()) Move(path, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Trash"));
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

    /// <summary>[NSFileManager.defaultManager trashItemAtURL:resultingItemURL:error:]. L'appelant vérifie que le fichier est parti.</summary>
    static void Mac(string path)
    {
        static nint Class(string name) => objc_getClass(name);
        static nint Name(string name) => sel_registerName(name);
        nint text = SendText(Class("NSString"), Name("stringWithUTF8String:"), path);
        nint url = Send(Class("NSURL"), Name("fileURLWithPath:"), text);
        Send(Send(Class("NSFileManager"), Name("defaultManager")), Name("trashItemAtURL:resultingItemURL:error:"), url, 0, 0);
    }

    const string Objc = "/usr/lib/libobjc.A.dylib";
    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass(string name);
    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName(string name);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] private static partial nint Send(nint on, nint message);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] private static partial nint Send(nint on, nint message, nint a);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] private static partial nint Send(nint on, nint message, nint a, nint b, nint c);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)] private static partial nint SendText(nint on, nint message, string text);
}
