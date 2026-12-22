using System.IO;
using System.Windows.Media.Imaging;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
#if WINDOWS
using System.Windows.Controls;
using Picture = System.Windows.Controls.Image;
#else
using Avalonia.Media;
using Picture = Avalonia.Controls.Image;
#endif

namespace Crow.Library;

/// <summary>Un guide : le titre, puis chaque étape avec son image et son texte (CAP-20). Tout est enregistré dans les captures elles-mêmes. Ici, ce que la fenêtre décide sans toucher à un bouton.</summary>
sealed partial class GuideWindow
{
    sealed class Entry(string path, GuideStep saved)
    {
        public string Path => path;
        public GuideStep Saved = saved; // tel qu'il est dans le fichier
        public string Text = saved.Text;
        public DateTime Seen;
        public readonly Picture Image = new() { MaxWidth = 300, MaxHeight = 190, StretchDirection = StretchDirection.DownOnly };
    }

    readonly List<Entry> steps;
    Task keeping = Task.CompletedTask;

    internal Guid Id { get; }
    string Named => title.Text?.Trim() is { Length: > 0 } t ? t : Strings.Guide;
    string FileNamed => string.Concat(Named.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim(' ', '.') is { Length: > 0 } name ? name : Strings.Guide;

#if WINDOWS
    static BitmapSource Show(BitmapSource image) => image;
#else
    static IImage Show(BitmapSource image) => Ui.Bitmap(image);
#endif

    void Move(int from, int by)
    {
        (steps[from], steps[from + by]) = (steps[from + by], steps[from]);
        Fill(from + by);
        Keep();
    }

    async void Remove(int index)
    {
        var step = steps[index];
        steps.RemoveAt(index);
        Fill(Math.Min(index, steps.Count - 1));
        await keeping;
        if (await Change(step, d => d with { Guide = null })) Say(Strings.GuideRemoved);
        await Keep();
    }

    /// <summary>Enregistre dans les captures ce qui a changé, l'une après l'autre.</summary>
    internal Task Keep()
    {
        var wanted = steps.Select((s, i) => (Step: s, Guide: new GuideStep(Id, Named, i + 1, s.Text))).ToList();
        return keeping = After(keeping);
        async Task After(Task before)
        {
            await before;
            foreach (var (step, guide) in wanted)
                if (step.Saved != guide && await Change(step, d => d with { Guide = guide })) step.Saved = guide;
        }
    }

    async Task<bool> Change(Entry step, Func<CrowDocument, CrowDocument> change)
    {
        try { await App.Note(step.Path, change); return true; }
        catch (Exception e) when (App.WhyUnreadable(e) is { } problem) { Log.Error("Étape non enregistrée", e); Say(problem); return false; }
    }

    /// <summary>Retire les captures supprimées ailleurs, et relit les images modifiées.</summary>
    async void Look()
    {
        if (steps.RemoveAll(s => !File.Exists(s.Path)) > 0) { Fill(); await Keep(); }
        foreach (var step in steps.ToList())
        {
            var written = File.GetLastWriteTimeUtc(step.Path);
            if (step.Seen == written) continue;
            step.Seen = written;
            if (await Task.Run(() => CrowFile.Preview(step.Path)) is { } image) step.Image.Source = Show(image);
        }
    }

    internal async Task Export(string file, Action<string, string, IReadOnlyList<(string, BitmapSource)>> write)
    {
        await Keep();
        Say(Strings.GuideExporting);
        if (!steps.All(s => App.UpToDate(s.Path))) { Say(Strings.NotUpToDate); return; }
        var (named, all) = (Named, steps.Select(s => (s.Path, s.Text)).ToList());
        try
        {
            await Task.Run(() => write(file, named, [.. all.Select(s => { var p = CrowFile.Read(s.Path); return (s.Text, DocumentRenderer.Final(p.Document, p.Image)); })]));
            Say(string.Format(Strings.GuideExported, Path.GetFileName(file)));
        }
        catch (Exception e) when (App.WhyUnreadable(e) is not null) { Log.Error("Guide non exporté", e); Say(Strings.GuideExportFailed); }
    }
}
