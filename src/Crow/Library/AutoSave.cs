using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <summary>Enregistre un projet ouvert deux secondes après une modification. Un fichier marqueur le signale ouvert : présent au démarrage, il trahit un arrêt brutal.</summary>
sealed class AutoSave
{
    readonly string path;
    readonly Func<CrowDocument> latest;
    readonly Action<bool> report;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Lock gate = new();
    BitmapSource image;
    byte[]? png;
    CrowDocument? written;
    int asked, done;
    bool released;

    /// <param name="latest">État à enregistrer, demandé depuis le fil d'interface.</param>
    /// <param name="report">Réussite ou échec d'un enregistrement.</param>
    public AutoSave(string path, Project project, Func<CrowDocument> latest, Action<bool> report)
    {
        (this.path, image, png, this.latest, this.report) = (path, project.Image, project.Png, latest, report);
        if (png is not null) written = project.Document; // ouvert depuis ce fichier
        timer.Tick += (_, _) => Save();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(RecentCaptures.MarkerOf(path), []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Marqueur de session", e); }
        if (written is null) Save();
    }

    /// <summary>Le délai court depuis la première modification, pas la dernière : annoter sans pause n'empêche pas d'enregistrer.</summary>
    public void Changed() { if (!released && !timer.IsEnabled && latest() != written) timer.Start(); }

    async void Save()
    {
        timer.Stop();
        var document = latest();
        int turn = ++asked;
        bool ok = await Task.Run(() => Write(document, turn));
        if (released) return;
        if (!ok) timer.Start(); // nouvel essai
        report(ok);
    }

    /// <summary>Attend la fin de l'écriture. Faux si elle a échoué.</summary>
    public bool SaveNow() { timer.Stop(); return Write(latest(), ++asked); }

    /// <summary>Remplace aussi l'image d'origine. En cas d'échec, le fichier garde l'ancienne.</summary>
    public bool Replace(CrowDocument document, BitmapSource flat)
    {
        lock (gate)
        {
            var old = (image, png, written);
            (image, png, written) = (flat, null, null); // à écrire même si le document est égal : lui ne dit pas que l'image a changé
            if (Write(document, ++asked)) return true;
            (image, png, written) = old;
            return false;
        }
    }

    /// <summary>Le projet n'est plus ouvert.</summary>
    public void Release()
    {
        timer.Stop();
        released = true;
        try { File.Delete(RecentCaptures.MarkerOf(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Marqueur de session", e); }
    }

    bool Write(CrowDocument document, int turn)
    {
        lock (gate)
        {
            if (turn < done || released) return true; // un état plus récent est déjà passé, ou le projet est fermé
            done = turn;
            if (document == written) return true;
            try
            {
                CrowFile.Write(path, document, image, png ??= ImageExporter.Png(image));
                written = document;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Sauvegarde automatique", e); return false; }
        }
    }
}
