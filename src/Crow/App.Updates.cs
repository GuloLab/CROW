using Crow.Record;
using Crow.Resources;
using Crow.Shell;

namespace Crow;

public partial class App
{
    /// <summary>Une vidéo se filme ou s'exporte : remplacer CROW maintenant l'interromprait.</summary>
    internal static bool IsWritingVideo => IsFilming || Current.Windows.OfType<VideoWindow>().Any(w => w.IsExporting);

    /// <summary>Si l'utilisateur l'a activé, cherche une nouvelle version et l'annonce ; pendant une vidéo, elle n'apparaît que dans les réglages.</summary>
    async void LookForUpdate()
    {
        if (await Updates.AtStart(() => Settings, s => Update(s), Updates.Current, DateOnly.FromDateTime(DateTime.Today)) is { } version && !IsFilming)
            tray?.Notify(string.Format(Strings.UpdateFound, version), Strings.UpdateNotice, ShowSettings);
    }
}
