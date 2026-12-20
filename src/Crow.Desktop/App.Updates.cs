using System.Diagnostics;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;

namespace Crow;

partial class App
{
    /// <summary>AppImage d'où CROW s'est ouvert ; null pour le paquet Debian, que seul le gestionnaire de paquets remplace.</summary>
    internal static string? AppImage { get; } = Environment.GetEnvironmentVariable("APPIMAGE") is { } path && File.Exists(path) ? path : null;

    /// <summary>Une vidéo se filme ou s'exporte : remplacer CROW maintenant l'interromprait.</summary>
    internal static bool IsWritingVideo => IsFilming || windows.OfType<VideoWindow>().Any(w => w.IsExporting);

    /// <summary>Si l'utilisateur l'a activé, cherche une nouvelle version et l'annonce ; pendant une vidéo, elle n'apparaît que dans les réglages.</summary>
    static async void LookForUpdate()
    {
        if (await Updates.AtStart(() => Settings, s => Update(s), Updates.Current, DateOnly.FromDateTime(DateTime.Today)) is { } version && !IsFilming)
            Tell(string.Format(Strings.UpdateFound, version), Strings.DeskUpdateNotice);
    }

    /// <summary>Quitte CROW, puis rouvre l'AppImage : ouverte avant, elle confierait son ouverture à ce CROW-ci.</summary>
    internal static void Restart(string appImage)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (string a in (string[])["-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; exec \"$2\"", "crow", Environment.ProcessId.ToString(), appImage]) start.ArgumentList.Add(a);
        foreach (string name in (string[])["APPDIR", "APPIMAGE", "ARGV0", "OWD"]) start.Environment.Remove(name); // posées à nouveau par la nouvelle AppImage
        try { Process.Start(start)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { Log.Error("Réouverture après la mise à jour", e); }
        Quit();
    }
}
