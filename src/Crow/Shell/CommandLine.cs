using System.Globalization;
using System.IO;
using Crow.Overlay;
using Crow.Resources;
using Crow.Write;
#if WINDOWS
using Windows.Win32;
#endif

namespace Crow.Shell;

/// <summary>Ordre donné par un programme ou un script (TRG-07).</summary>
/// <param name="Request">Capture à lancer.</param>
/// <param name="Delay">Secondes avant la capture.</param>
/// <param name="Preset">Ou préréglage à lancer, par son nom ou son rang.</param>
sealed record Command(CaptureRequest? Request, int Delay = 0, string? Preset = null);

/// <summary>Ligne de commande. Elle est relue telle quelle par l'instance de CROW qui la reçoit : rien n'y est cru sur parole.</summary>
static class CommandLine
{
    const int MaxDelay = 60;
    /// <summary>Entre deux arguments transmis. Windows l'interdit dans un chemin.</summary>
    const char Between = '\n';

    public static bool Is(string[] args) => args is [['-', '-', ..], ..] and not [Startup.Argument];
    public static bool Is(string message) => message.StartsWith("--", StringComparison.Ordinal);

    /// <param name="folder">Celui d'où la commande est lancée : un chemin y est relatif.</param>
    public static string Pack(string[] args, string folder) => string.Join(Between, args.Select((a, i) => i > 0 && args[i - 1] == "--output" && a.Length > 0 ? Path.GetFullPath(a, folder) : a));
    public static Command Unpack(string message) => Read(message.Split(Between));

    /// <exception cref="FormatException">Le message dit ce qui ne va pas.</exception>
    public static Command Read(string[] args)
    {
        var request = new CaptureRequest(CaptureKind.Zone);
        string? preset = null;
        int delay = 0;
        bool capture = false;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            string Value() => ++i < args.Length && args[i].Length > 0 && !args[i].Contains(Between) ? args[i] : throw new FormatException(string.Format(Strings.CommandValue, name));
            T One<T>(params (string Word, T Meaning)[] words)
            {
                string given = Value();
                foreach (var (word, meaning) in words) if (word.Equals(given, StringComparison.OrdinalIgnoreCase)) return meaning;
                throw new FormatException(string.Format(Strings.CommandChoice, name, string.Join(", ", words.Select(w => w.Word))));
            }
            switch (name)
            {
                case "--capture":
                    request = request with { Kind = One(("zone", CaptureKind.Zone), ("window", CaptureKind.Window), ("screen", CaptureKind.Screen), ("all", CaptureKind.AllScreens), ("last", CaptureKind.LastZone)) };
                    capture = true;
                    break;
                case "--to":
                    var (use, target) = One(("editor", (CaptureUse.Photo, CaptureTarget.Editor)), ("clipboard", (CaptureUse.Photo, CaptureTarget.Clipboard)), ("file", (CaptureUse.Photo, CaptureTarget.File)), ("pin", (CaptureUse.Pin, CaptureTarget.Editor)));
                    request = request with { Use = use, Target = target };
                    break;
                case "--output":
                    string path = Value();
                    if (!Path.IsPathFullyQualified(path) || Path.GetDirectoryName(path) is null || !ImageExporter.Formats.Contains(Path.GetExtension(path).ToLowerInvariant())) throw new FormatException(string.Format(Strings.CommandOutput, string.Join(", ", ImageExporter.Formats)));
                    request = request with { Use = CaptureUse.Photo, Target = CaptureTarget.File, Output = path };
                    break;
                case "--pointer": request = request with { Pointer = One(("yes", true), ("no", false)) }; break;
                case "--delay":
                    if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out delay) || delay > MaxDelay) throw new FormatException(string.Format(Strings.CommandDelay, MaxDelay));
                    break;
                case "--preset": preset = Value(); break;
                default: throw new FormatException(string.Format(Strings.CommandUnknown, name));
            }
        }
        if (capture == (preset is not null) || preset is not null && args.Length != 2) throw new FormatException(Strings.CommandNothing);
        return new(preset is null ? request : null, delay, preset);
    }

    /// <summary>Écrit dans la console d'où CROW est lancé, s'il y en a une.</summary>
    public static void Tell(string text)
    {
#if WINDOWS
        PInvoke.AttachConsole(PInvoke.ATTACH_PARENT_PROCESS);
#endif
        using var output = new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding);
        output.WriteLine();
        output.WriteLine(text);
    }
}
