using System.Collections.ObjectModel;
using System.ComponentModel;
using Crow.Resources;
#if WINDOWS
using System.Windows.Input;
#else
using Avalonia.Input;
#endif

namespace Crow.Library;

/// <summary>Une capture ou une vidéo de l'historique.</summary>
sealed partial class HistoryItem(SavedCapture file) : INotifyPropertyChanged
{
    public SavedCapture File => file;
    public string Path => file.Path;
    public bool IsVideo { get; } = RecentCaptures.IsVideo(file.Path);
    public string Title { get; } = RecentCaptures.Title(file.Path);
    /// <summary>L'heure suffit pour aujourd'hui.</summary>
    public string Label => file.Taken.Date == DateTime.Today ? Time : Title;
    /// <summary>Sous son jour, l'heure suffit toujours ; un fichier renommé garde son nom.</summary>
    public string Time => RecentCaptures.Title(file.Path, "t");
    /// <summary>Connue une fois la vignette lue.</summary>
    public string? Size { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(null)); } }
    /// <summary>Durée d'une vidéo, connue en même temps.</summary>
    public string? Length { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(null)); } }
    public string Spoken => IsVideo ? $"{Strings.ModeVideo}, {Title}{(Length is null ? "" : ", " + Length)}" : IsCurrent ? string.Format(Strings.HistoryCurrent, Title) : Title;

    /// <summary>Nom et étiquettes.</summary>
    public string About => App.Index[file.Path]?.Tags is { Length: > 0 } tags ? $"{Title}\n{string.Join(", ", tags)}" : Title;
    /// <summary>Ouverte dans la fenêtre qui montre l'historique.</summary>
    public bool IsCurrent { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(null)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Captures côte à côte, sous le nom de leur jour pour la première rangée.</summary>
sealed record HistoryRow(string? Day, IReadOnlyList<HistoryItem> Items)
{
    public override string ToString() => Day ?? ""; // dit par les lecteurs d'écran
}

/// <summary>Ce que montre un historique.</summary>
enum HistoryKind { All, Captures, Videos }

/// <summary>Ordre de l'historique et façon de s'y déplacer : le même code sert à Windows et à Avalonia (src/Crow.Desktop).</summary>
sealed partial class HistoryView
{
    /// <summary>Dossiers lus : celui des vidéos n'est pas ouvert pour rien.</summary>
    internal static IReadOnlyList<SavedCapture> Saved(HistoryKind only, string library, string videos) => only switch
    {
        HistoryKind.Captures => RecentCaptures.All(library),
        HistoryKind.Videos => [.. RecentCaptures.All(library, videos).Where(c => RecentCaptures.IsVideo(c.Path))],
        _ => RecentCaptures.All(library, videos),
    };

    /// <summary>Capture voisine, pour prendre la place de celle qu'on supprime.</summary>
    public string? Neighbour(string path)
    {
        var captures = items.Where(x => !x.IsVideo).ToList();
        int i = captures.FindIndex(x => x.Path == path);
        return i < 0 ? null : captures.ElementAtOrDefault(i + 1)?.Path ?? captures.ElementAtOrDefault(i - 1)?.Path;
    }

    /// <summary>Ne remplace que les rangées qui changent.</summary>
    internal static void Arrange(ObservableCollection<HistoryRow> rows, IEnumerable<HistoryItem> items, int columns, DateTime today)
    {
        int n = 0;
        foreach (var day in items.GroupBy(i => i.File.Taken.Date))
            foreach (var (i, cells) in day.Chunk(columns).Index())
            {
                string? name = i > 0 ? null : day.Key == today ? Strings.Today : day.Key == today.AddDays(-1) ? Strings.Yesterday : day.Key.ToString("D");
                if (name is not null) name = char.ToUpper(name[0]) + name[1..];
                if (n == rows.Count) rows.Add(new(name, cells));
                else if (rows[n].Day != name || !rows[n].Items.SequenceEqual(cells)) rows[n] = new(name, cells);
                n++;
            }
        while (rows.Count > n) rows.RemoveAt(rows.Count - 1);
    }

    /// <summary>Capture atteinte par cette touche, ou null si la touche ne sert pas à se déplacer.</summary>
    internal static HistoryItem? Next(IReadOnlyList<HistoryRow> rows, HistoryItem from, Key key)
    {
        int r = rows.ToList().FindIndex(x => x.Items.Contains(from));
        if (r < 0) return null;
        int c = rows[r].Items.ToList().IndexOf(from);
        HistoryItem At(int row) => rows[row = Math.Clamp(row, 0, rows.Count - 1)].Items[Math.Min(c, rows[row].Items.Count - 1)];
        return key switch
        {
            Key.Left => c > 0 ? rows[r].Items[c - 1] : r > 0 ? rows[r - 1].Items[^1] : from,
            Key.Right => c + 1 < rows[r].Items.Count ? rows[r].Items[c + 1] : r + 1 < rows.Count ? rows[r + 1].Items[0] : from,
            Key.Up => At(r - 1),
            Key.Down => At(r + 1),
            Key.PageUp => At(r - 3),
            Key.PageDown => At(r + 3),
            Key.Home => rows[0].Items[0],
            Key.End => rows[^1].Items[^1],
            _ => null,
        };
    }

    /// <summary>Ne touche que ce qui a changé : le défilement et le clavier restent où ils sont.</summary>
    internal static void Merge(ObservableCollection<HistoryItem> items, IReadOnlyList<SavedCapture> found)
    {
        var paths = found.Select(f => f.Path).ToHashSet();
        for (int i = items.Count - 1; i >= 0; i--) if (!paths.Contains(items[i].Path)) items.RemoveAt(i);
        for (int i = 0; i < found.Count; i++)
        {
            if (i >= items.Count || items[i].Path != found[i].Path) items.Insert(i, new(found[i]));
            else if (items[i].File != found[i]) items[i] = new(found[i]);
        }
        while (items.Count > found.Count) items.RemoveAt(items.Count - 1);
    }
}
