using Microsoft.Win32;

namespace Crow.Shell;

/// <summary>Lancement à l'ouverture de session, pour cet utilisateur seulement.</summary>
public sealed class Startup(string root = @"Software\Microsoft\Windows\CurrentVersion")
{
    const string Name = "CROW";
    readonly string run = root + @"\Run", approved = root + @"\Explorer\StartupApproved\Run"; // approved : choix fait dans le Gestionnaire des tâches
    /// <summary>Dit à CROW qu'il est lancé par Windows : il reste alors près de l'horloge, sans ouvrir sa fenêtre.</summary>
    public const string Argument = "--startup";
    readonly string command = $"\"{Environment.ProcessPath}\" {Argument}";

    /// <summary>L'écriture lève UnauthorizedAccessException, SecurityException ou IOException si Windows la refuse.</summary>
    public bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(run);
            using var choice = Registry.CurrentUser.OpenSubKey(approved);
            bool disabled = choice?.GetValue(Name) is byte[] { Length: > 0 } state && (state[0] & 1) != 0; // impair : désactivé
            return !disabled && string.Equals(key?.GetValue(Name) as string, command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(run);
            if (value) key.SetValue(Name, command); else key.DeleteValue(Name, throwOnMissingValue: false);
            // Sinon, un ancien refus du Gestionnaire des tâches l'emporterait sur le choix fait ici.
            using var choice = Registry.CurrentUser.OpenSubKey(approved, writable: true);
            choice?.DeleteValue(Name, throwOnMissingValue: false);
        }
    }
}
