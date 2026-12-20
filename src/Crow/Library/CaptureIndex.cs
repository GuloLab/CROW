using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <summary>Ce que l'on sait d'une capture sans la rouvrir.</summary>
/// <param name="Written">Date du fichier lu : une autre date, et il faut le relire.</param>
/// <param name="Text">Texte de l'image finale : ce qu'un masque cache n'y est pas. Null s'il n'a pas été lu.</param>
sealed record IndexEntry(DateTime Written, string[] Tags, string? Guide, string? Text)
{
    string? folded;
    /// <summary>Prêt pour la recherche.</summary>
    internal string Folded => folded ??= CaptureIndex.Fold($"{string.Join(' ', Tags)} {Guide} {Text}");
}

/// <summary>Recherche dans les captures (LIB-04, LIB-05). Les fichiers font foi : l'index se refait s'il est perdu.</summary>
/// <param name="cache">Fichier de l'index, d'une fois sur l'autre.</param>
/// <param name="readText">Lit le texte d'une image.</param>
sealed class CaptureIndex(string folder, string cache, Func<BitmapSource, Task<string?>>? readText = null)
{
    const int Version = 1, MaxText = 20_000, MaxCache = 100 << 20;
    sealed record Saved(int Version, Dictionary<string, IndexEntry> Captures);

    readonly Func<BitmapSource, Task<string?>> readText = readText ?? ScreenText.Read;
    readonly Lock gate = new();
    Dictionary<string, IndexEntry>? entries; // par nom de fichier
    bool running, again;

    /// <summary>Une capture de plus est connue. Hors du fil d'interface.</summary>
    public event Action? Changed;

    /// <summary>Met l'index à jour, une seule fois à la fois. À appeler hors du fil d'interface.</summary>
    /// <param name="busy">Attendre : une vidéo ou une capture est en cours.</param>
    /// <param name="withText">Lire aussi le texte des images.</param>
    public async Task Refresh(Func<bool>? busy = null, bool withText = true)
    {
        lock (gate) { if (running) { again = true; return; } running = true; }
        try
        {
            do
            {
                lock (gate) again = false;
                await Update(busy, withText).ConfigureAwait(false);
                lock (gate) if (!again) { running = false; return; }
            } while (true);
        }
        catch { lock (gate) running = false; throw; }
    }

    async Task Update(Func<bool>? busy, bool withText)
    {
        var known = Entries();
        var found = RecentCaptures.All(folder);
        var names = found.Select(f => Path.GetFileName(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        lock (gate) foreach (string gone in known.Keys.Where(k => !names.Contains(k)).ToList()) changed |= known.Remove(gone);
        if (!withText)
            lock (gate)
                foreach (var (name, e) in known.Where(k => !string.IsNullOrEmpty(k.Value.Text)).ToList()) (known[name], changed) = (new(e.Written, e.Tags, e.Guide, null), true); // l'utilisateur n'en veut plus
        int unsaved = 0;
        foreach (var file in found) // les plus récentes d'abord
        {
            string name = Path.GetFileName(file.Path);
            IndexEntry? before;
            lock (gate) known.TryGetValue(name, out before);
            if (before?.Written == file.Written && (before.Text is not null || !withText)) continue;
            while (busy?.Invoke() == true) await Task.Delay(1000).ConfigureAwait(false);
            if (await Read(file, withText).ConfigureAwait(false) is not { } entry) continue;
            lock (gate) known[name] = entry;
            changed = true;
            Changed?.Invoke();
            if (++unsaved % 25 == 0) Save();
        }
        if (changed) Save();
    }

    async Task<IndexEntry?> Read(SavedCapture file, bool withText)
    {
        try
        {
            var project = CrowFile.Read(file.Path);
            var d = project.Document;
            string? text = null;
            if (withText)
                try { text = await readText(DocumentRenderer.Final(d, project.Image)).ConfigureAwait(false) ?? ""; }
                catch (Exception e) { Log.Error("Texte d'une capture", e); text = ""; } // retentée seulement si elle change
            return new(file.Written, [.. d.Tags ?? []], d.Guide is { } g ? $"{g.Title} {g.Text}".Trim() : null, text?[..Math.Min(text.Length, MaxText)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // tenu par l'éditeur : au prochain passage
        catch (Exception e) when (e is InvalidDataException or NotSupportedException) { return new(file.Written, [], null, ""); }
    }

    Dictionary<string, IndexEntry> Entries()
    {
        lock (gate)
        {
            if (entries is not null) return entries;
            try
            {
                if (new FileInfo(cache) is { Exists: true, Length: < MaxCache } && JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(cache)) is { Version: Version, Captures: { } saved } && saved.Values.All(e => e is { Tags: not null }))
                    return entries = new(saved, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { Log.Error("Index des captures refait", e); }
            return entries = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    void Save()
    {
        byte[] json;
        lock (gate) json = JsonSerializer.SerializeToUtf8Bytes(new Saved(Version, entries!));
        try { ImageExporter.Write(cache, json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Index des captures", e); }
    }

    public IndexEntry? this[string path]
    {
        get { var known = Entries(); lock (gate) return known.GetValueOrDefault(Path.GetFileName(path)); }
    }

    /// <summary>Étiquettes déjà données, les plus courantes d'abord.</summary>
    public IReadOnlyList<string> Tags()
    {
        var known = Entries();
        lock (gate) return [.. known.Values.SelectMany(e => e.Tags).GroupBy(t => t, StringComparer.CurrentCultureIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g => g.Key)];
    }

    /// <summary>Captures qui contiennent tous ces mots, dans leur nom, leur date, leurs étiquettes ou leur texte.</summary>
    public IReadOnlyList<SavedCapture> Find(IReadOnlyList<SavedCapture> all, string query)
    {
        string[] words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? all : [.. all.Where(f =>
        {
            string name = Fold($"{RecentCaptures.Title(f.Path)} {f.Taken:D}"), text = this[f.Path]?.Folded ?? "";
            return words.All(w => name.Contains(w, StringComparison.Ordinal) || text.Contains(w, StringComparison.Ordinal));
        })];
    }

    /// <summary>Sans accents ni majuscules, pour chercher « reseau » et trouver « Réseau ».</summary>
    internal static string Fold(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.IsWhiteSpace(c) ? ' ' : char.ToLowerInvariant(c));
        return plain.Replace("œ", "oe").Replace("æ", "ae").Replace('’', '\'').ToString();
    }
}
