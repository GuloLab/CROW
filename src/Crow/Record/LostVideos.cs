using System.Buffers.Binary;
using System.IO;
using Crow.Shell;
#if WINDOWS
using Windows.Win32;
#endif

namespace Crow.Record;

/// <summary>Mise en place des vidéos finies, et reprise de celles qu'un arrêt brutal a laissées en .part.mp4 (REC-06).</summary>
static class LostVideos
{
    /// <summary>Place laissée à Windows et aux autres programmes : en dessous, on ne filme plus.</summary>
    public const long Reserve = 500_000_000;
    const int Smallest = 100_000; // octets ; plus gros, un fichier illisible est gardé
    public const string Part = ".part.mp4";
    const string Copy = ".tmp.mp4";
    public const string Extension = ".mp4";

    /// <summary>Fichier en cours d'écriture : enregistrement, copie finale ou export.</summary>
    public static bool IsWork(string path) => path.EndsWith(Part, StringComparison.OrdinalIgnoreCase) || path.EndsWith(Copy, StringComparison.OrdinalIgnoreCase);

    public enum Outcome { Recovered, Damaged, Empty, Waiting }

    /// <summary>Octets libres pour l'utilisateur dans un dossier, même en réseau ; le maximum si Windows ne sait pas. Remplaçable dans les tests.</summary>
    internal static Func<string, long> Free = folder => Available(folder);

#if WINDOWS
    static long Available(string folder) => PInvoke.GetDiskFreeSpaceEx(folder, out ulong free, out _, out _) ? (long)free : long.MaxValue;
#else
    static long Available(string folder) { try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue; } }
#endif

    /// <summary>L'erreur dit que le disque est plein, qu'elle vienne de .NET ou de Media Foundation.</summary>
    public static bool IsFull(Exception e) => (uint)e.HResult is 0x80070070 or 0x80070027;

    public static IOException Full() => new("Disque presque plein.", unchecked((int)0x80070070));

    public static string PartOf(string path) => Path.ChangeExtension(path, Part);

    /// <summary>MP4 ordinaire à la place du fragmenté. Le nom final n'apparaît qu'une fois la copie relue, et l'original ne part qu'après.</summary>
    /// <exception cref="Exception">L'original est intact.</exception>
    public static void Settle(string part, string path)
    {
        string copy = Path.ChangeExtension(path, Copy);
        if (Free(Path.GetDirectoryName(path)!) - new FileInfo(part).Length < Reserve) throw Full();
        try
        {
            VideoFile.Remux(part, copy);
            File.Move(copy, path);
        }
        catch { Delete(copy); throw; }
        Delete(part); // retenu par un antivirus, il sera reconnu au prochain démarrage
    }

    public static IReadOnlyList<string> Find(string folder)
    {
        try { return Directory.Exists(folder) ? [.. Directory.GetFiles(folder, "*" + Part).Order()] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Recherche des vidéos interrompues", e); return []; }
    }

    /// <summary>Remet une vidéo interrompue en état de lecture.</summary>
    /// <returns>Waiting : à reprendre au prochain démarrage, faute de place ou d'accès. Le chemin est celui du fichier qui reste.</returns>
    public static (Outcome Outcome, string Path, TimeSpan Length) Recover(string part)
    {
        string name = part[..^Part.Length], path = name + ".mp4";
        try
        {
            TrimZeros(part); // refusé si on y filme encore
            Delete(name + Copy);
            if (new FileInfo(part).Length < Smallest && !HasImage(part)) { File.Delete(part); return (Outcome.Empty, part, default); } // arrêtée avant la première image
            if (File.Exists(path))
            {
                if (VideoFile.Same(part, path)) { File.Delete(part); return Recovered(path); } // il ne manquait que le ménage
                path = Unused(name);
            }
            Settle(part, path);
            return Recovered(path);
        }
        catch (Exception e)
        {
            Log.Error("Reprise d'une vidéo interrompue", e);
            if (IsDamage(e))
                try { path = Unused(name + "_abîmée"); File.Move(part, path); return (Outcome.Damaged, path, default); } // gardée, mais plus essayée à chaque démarrage
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Error("Vidéo abîmée", x); }
            return (Outcome.Waiting, part, default);
        }
    }

    static (Outcome, string, TimeSpan) Recovered(string path) => (Outcome.Recovered, path, TimeSpan.FromTicks(VideoFile.Length(path).End));

    /// <summary>Le contenu est en cause, et non le disque ou l'accès au fichier : recommencer ne servirait à rien.</summary>
    static bool IsDamage(Exception e) => e is InvalidDataException
#if WINDOWS
        || e is SharpGen.Runtime.SharpGenException && (uint)e.HResult >> 16 != 0x8007
#endif
        ;

    static bool HasImage(string path)
    {
        try { return VideoFile.Length(path).Frames > 0; }
        catch (Exception e) when (IsDamage(e)) { return false; }
    }

    /// <summary>Après une coupure de courant, la fin du fichier peut n'être que des zéros, et Windows refuse alors de tout lire : coupe avant le dernier fragment entamé, soit moins d'une demi-seconde perdue.</summary>
    static void TrimZeros(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); // un antivirus peut lire ; si un autre écrit, refus
        Span<byte> head = stackalloc byte[16]; // taille sur 4 octets, nom sur 4, puis taille sur 8 si la première vaut 1
        long at = 0, fragment = 0;
        while (at + head.Length <= file.Length)
        {
            file.Position = at;
            file.ReadExactly(head);
            if (!head[..8].ContainsAnyExcept((byte)0))
            {
                if (!OnlyZeros(file, at)) return; // des images suivent peut-être : rien n'est coupé
                Log.Info($"Fin de vidéo vide : {file.Length - fragment} octets coupés");
                file.SetLength(fragment);
                return;
            }
            if (head[4..8].SequenceEqual("moof"u8)) fragment = at;
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size == 1) size = BinaryPrimitives.ReadInt64BigEndian(head[8..]);
            if (size < 8) return; // inconnu : laissé à Windows
            at += size;
        }
    }

    static bool OnlyZeros(FileStream file, long from)
    {
        file.Position = from;
        var block = new byte[1 << 20];
        for (int read; (read = file.Read(block)) > 0;)
            if (block.AsSpan(0, read).ContainsAnyExcept((byte)0)) return false;
        return true;
    }

    /// <param name="name">Chemin sans extension ; un numéro le suit si le fichier existe déjà.</param>
    internal static string Unused(string name, string extension = ".mp4")
    {
        string path = name + extension;
        for (int n = 2; File.Exists(path); n++) path = $"{name}_{n}{extension}";
        return path;
    }

    static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Fichier vidéo de travail", e); }
    }
}
