using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Library;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

[Collection(typeof(TimedTests))]
public sealed class LibraryTests : IDisposable
{
    const int W = 120, H = 80;
    static readonly Style Red = new(Colors.Red, 4);
    readonly string folder = Directory.CreateTempSubdirectory("crow-").FullName;
    string At(string name) => Path.Combine(folder, name);
    public void Dispose() => Directory.Delete(folder, recursive: true);

    static BitmapSource Noise(int seed)
    {
        var random = new Random(seed);
        uint[] p = [.. Enumerable.Range(0, W * H).Select(i => i % W > 110 ? 0 : 0xFF000000 | (uint)random.Next(0x1000000))]; // un vide transparent à droite
        var image = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, p, W * 4);
        image.Freeze();
        return image;
    }

    static readonly CrowDocument Full = new(new("", W, H), new(5, 5, 100, 60), [
        new TextNote(new(10, 10), "mot de passe", "Segoe UI", 12) { Style = Red },
        new Redaction(new(8, 8), new(90, 30)) { Style = Red },
        new Arrow(new(20, 40), new(60, 60)) { Style = Red }]) { Captured = new(2026, 12, 19, 1, 2, 3) };

    static uint[] Pixels(BitmapSource image)
    {
        var p = new uint[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(p, image.PixelWidth * 4, 0);
        return p;
    }

    string Saved(string name = "a.crow") { CrowFile.Write(At(name), Full, Noise(1), ImageExporter.Png(Noise(1))); return At(name); }

    [Fact]
    public void Project_comes_back_identical()
    {
        var back = CrowFile.Read(Saved());
        Assert.Equal((Full.Crop, Full.Captured), (back.Document.Crop, back.Document.Captured));
        Assert.Equal(Full.Items.AsEnumerable(), back.Document.Items);
        Assert.Equal(Pixels(Noise(1)), Pixels(back.Image));
        Assert.Equal(Pixels(DocumentRenderer.Flatten(Full, Noise(1))), Pixels(DocumentRenderer.Flatten(back.Document, back.Image)));
        using var zip = ZipFile.OpenRead(At("a.crow"));
        Assert.Equal(["document.json", $"images/{back.Document.Source.Sha256}.png", "preview.png"], zip.Entries.Select(e => e.FullName));
    }

    [Fact]
    public void Preview_is_flat_and_small()
    {
        var one = CrowFile.Preview(Saved(), out var frame)!;
        Assert.Equal((Full.Crop.Width, Full.Crop.Height), (frame.Width, frame.Height));
        Assert.Equal((100, 60), (one.PixelWidth, one.PixelHeight)); // le cadre, pas l'image entière
        Assert.Equal(0xFFFF0000, Pixels(one)[10 * 100 + 20]); // sous le masque
        var wide = new CrowDocument(new("", 4000, 3), new(0, 0, 4000, 3), []);
        var image = BitmapSource.Create(4000, 3, 96, 96, PixelFormats.Bgr32, null, new byte[4000 * 3 * 4], 16000);
        CrowFile.Write(At("b.crow"), wide, image, ImageExporter.Png(image));
        var small = CrowFile.Preview(At("b.crow"))!;
        Assert.Equal((320, 1), (small.PixelWidth, small.PixelHeight));
    }

    /// <summary>Réécrit une entrée du projet, sans rien changer d'autre.</summary>
    string Altered(string name, Func<byte[], byte[]> change)
    {
        string path = Saved($"{Guid.NewGuid():N}.crow");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.Entries.Single(e => e.FullName.StartsWith(name, StringComparison.Ordinal));
        var content = new MemoryStream();
        using (var s = entry.Open()) s.CopyTo(content);
        string full = entry.FullName;
        entry.Delete();
        using var to = zip.CreateEntry(full).Open();
        to.Write(change(content.ToArray()));
        return path;
    }

    static byte[] Replace(byte[] json, string from, string to)
    {
        string text = Encoding.UTF8.GetString(json);
        Assert.Contains(from, text);
        return Encoding.UTF8.GetBytes(text.Replace(from, to));
    }

    [Fact]
    public void Damaged_files_are_refused()
    {
        byte[] whole = File.ReadAllBytes(Saved());
        for (int length = 0; length < whole.Length; length += 997) // tronqué n'importe où
        {
            File.WriteAllBytes(At("t.crow"), whole[..length]);
            Assert.Throws<InvalidDataException>(() => CrowFile.Read(At("t.crow")));
            Assert.Null(CrowFile.Preview(At("t.crow")));
        }
        string hash = CrowFile.Read(At("a.crow")).Document.Source.Sha256;
        Assert.Throws<InvalidDataException>(() => CrowFile.Read(Altered("images/", p => { p[^20] ^= 1; return p; }))); // un bit changé
        Assert.Throws<InvalidDataException>(() => CrowFile.Read(Altered("document.json", j => Replace(j, hash, "../../secret"))));
        Assert.Throws<InvalidDataException>(() => CrowFile.Read(Altered("document.json", j => Replace(j, "\"width\":120", "\"width\":121"))));
        Assert.Throws<InvalidDataException>(() => CrowFile.Read(Altered("document.json", _ => new byte[(50 << 20) + 1]))); // quelques kilo-octets une fois compressé
        Assert.Throws<FileNotFoundException>(() => CrowFile.Read(At("absent.crow")));
    }

    [Fact]
    public void Newer_version_is_told_apart() =>
        Assert.Throws<NotSupportedException>(() => CrowFile.Read(Altered("document.json", j => Replace(j, "\"formatVersion\":1", "\"formatVersion\":99"))));

    [Fact]
    public void Added_images_share_one_limit_in_bytes()
    {
        byte[] a = ImageExporter.Png(Noise(3)), b = ImageExporter.Png(Noise(4));
        var d = Full with { Items = [Picture.Of(a, new(0, 0), new(9, 9)), Picture.Of(b, new(0, 0), new(9, 9)), Picture.Of(a, new(5, 5), new(9, 9))] };
        CrowFile.Write(At("i.crow"), d, Noise(1), ImageExporter.Png(Noise(1)));
        Assert.Equal(3, CrowFile.Read(At("i.crow"), a.Length + b.Length).Document.Items.Count); // la même deux fois ne compte qu'une
        Assert.Throws<InvalidDataException>(() => CrowFile.Read(At("i.crow"), a.Length + b.Length - 1));
    }

    [Fact]
    public void Giant_image_is_refused_before_decoding()
    {
        var png = ImageExporter.Png(Noise(1));
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), 30000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), 30000);
        CrowFile.Write(At("g.crow"), Full, Noise(1), png); // 900 mégapixels annoncés
        Assert.Contains("trop grande", Assert.Throws<InvalidDataException>(() => CrowFile.Read(At("g.crow"))).Message);
    }

    [Fact]
    public void A_new_image_is_written_even_if_the_document_is_the_same() => Sta(() =>
    {
        string path = RecentCaptures.NewPath(folder, Full.Captured);
        BitmapSource before = Noise(1), after = Noise(2);
        var now = CrowDocument.Of(before, Full.Captured);
        var save = new AutoSave(path, new(now, before, null), () => now, _ => { });
        Assert.True(save.SaveNow());
        now = CrowDocument.Of(after, Full.Captured);
        Assert.True(save.Replace(now, after));
        Assert.Equal(Pixels(after), Pixels(CrowFile.Read(path).Image));
        save.Release();
    });

    [Fact]
    public void Saves_soon_after_a_change_and_purges_for_good() => Sta(() =>
    {
        string path = RecentCaptures.NewPath(folder, Full.Captured);
        Assert.Equal("CROW_2026-12-19_010203.crow", Path.GetFileName(path));
        var source = Noise(1);
        var now = Full with { Items = [] };
        var reports = new List<bool>();
        var save = new AutoSave(path, new(now, source, null), () => now, reports.Add);
        Assert.Equal("CROW_2026-12-19_010203_2.crow", Path.GetFileName(RecentCaptures.NewPath(folder, Full.Captured))); // nom déjà réservé
        Pump(() => reports.Count == 1);
        Assert.Empty(CrowFile.Read(path).Document.Items); // écrit dès l'ouverture, sans annotation

        var watch = Stopwatch.StartNew();
        Pump(() => { now = Full with { Crop = new(0, 0, 100, 10 + (int)watch.ElapsedMilliseconds / 100) }; save.Changed(); return reports.Count == 2; }); // modifications incessantes
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.5, 3);
        Assert.Equal(3, CrowFile.Read(path).Document.Items.Count);
        now = Full;
        Assert.True(save.SaveNow());

        Assert.Equal([path], RecentCaptures.Interrupted(folder)); // marqueur présent : arrêt brutal
        Assert.Empty(RecentCaptures.Interrupted(folder));

        now = Full with { Crop = new(0, 0, 10, 10) };
        if (OperatingSystem.IsWindows()) // ailleurs, lire un fichier n'empêche pas de le remplacer
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // fichier tenu par un autre programme
        {
            Assert.False(save.SaveNow());
            Assert.False(save.Replace(now, DocumentRenderer.Flatten(now, source)));
        }
        Assert.Equal(Full.Crop, CrowFile.Read(path).Document.Crop);
        Assert.True(save.SaveNow());
        Assert.Equal(now.Crop, CrowFile.Read(path).Document.Crop);
        Assert.Equal(Pixels(source), Pixels(CrowFile.Read(path).Image)); // la purge manquée n'a rien remplacé

        now = Full;
        Assert.True(save.SaveNow());
        string old = CrowFile.Read(path).Document.Source.Sha256;
        var flat = DocumentRenderer.Flatten(Full, source);
        now = CrowDocument.Of(flat, Full.Captured);
        Assert.True(save.Replace(now, flat));
        save.Release();
        using (var zip = ZipFile.OpenRead(path)) Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains(old));
        var purged = CrowFile.Read(path);
        Assert.Equal(Pixels(flat), Pixels(purged.Image));
        Assert.Empty(purged.Document.Items); // « mot de passe » compris
        Assert.Equal([path], Directory.GetFiles(folder)); // ni marqueur, ni reste

        File.Delete(path); // capture supprimée pendant qu'elle était ouverte
        now = Full;
        save.Changed();
        Assert.True(save.SaveNow());
        Assert.Empty(Directory.GetFiles(folder));
    });

    /// <summary>L'historique relit les vignettes pendant que l'éditeur enregistre.</summary>
    [Fact]
    public async Task Reading_a_preview_never_blocks_a_save()
    {
        string path = Saved();
        var png = ImageExporter.Png(Noise(1));
        using var stop = new CancellationTokenSource();
        int read = 0;
        var reader = Task.Run(() => { while (!stop.IsCancellationRequested) { if (CrowFile.Preview(path) is not null) Interlocked.Increment(ref read); Thread.Sleep(10); } }, TestContext.Current.CancellationToken);
        for (int i = 0; i < 60 || i < 2000 && Volatile.Read(ref read) <= 5; i++) CrowFile.Write(path, Full, Noise(1), png); // le lecteur peut démarrer tard
        await stop.CancelAsync();
        await reader;
        Assert.True(read > 5);
    }

    [Fact]
    public void History_follows_the_folder_without_rebuilding()
    {
        Assert.Empty(RecentCaptures.All(At("absent")));
        string[] names = ["CROW_2026-12-18_090000", "CROW_2026-12-19_080000", "CROW_2026-12-19_080000_2", "CROW_2026-12-19_070000"];
        foreach (string name in names) File.WriteAllBytes(At(name + ".crow"), []);
        File.WriteAllBytes(At("Facture.crow"), []);
        File.SetLastWriteTime(At("Facture.crow"), new DateTime(2026, 12, 18, 12, 0, 0));
        string[] Found() => [.. RecentCaptures.All(folder).Select(c => Path.GetFileNameWithoutExtension(c.Path))];
        Assert.Equal([names[2], names[1], names[3], "Facture", names[0]], Found()); // par date de capture ; renommée, par date du fichier

#if WINDOWS
        var items = new System.Collections.ObjectModel.ObservableCollection<HistoryItem>();
        HistoryView.Merge(items, RecentCaptures.All(folder));
        var before = items.ToArray();
        File.Delete(At(names[1] + ".crow"));
        File.WriteAllBytes(At("CROW_2026-12-19_090000.crow"), []);
        File.SetLastWriteTimeUtc(At(names[3] + ".crow"), DateTime.UtcNow.AddMinutes(1)); // annotée
        int changes = 0;
        items.CollectionChanged += (_, _) => changes++;
        HistoryView.Merge(items, RecentCaptures.All(folder));
        Assert.Equal(Found(), items.Select(i => Path.GetFileNameWithoutExtension(i.Path)));
        Assert.Equal(3, changes); // une retirée, une ajoutée, une relue
        Assert.Same(before[0], items[1]);
        Assert.NotSame(before[2], items[2]);

        var random = new Random(1); // n'importe quel ordre vers n'importe quel autre
        for (int i = 0; i < 200; i++)
        {
            SavedCapture[] next = [.. Enumerable.Range(0, 8).Where(_ => random.Next(2) == 0).OrderBy(_ => random.Next()).Select(n => new SavedCapture($"{n}", default, false, new(random.Next(2))))];
            HistoryView.Merge(items, next);
            Assert.Equal(next, items.Select(x => x.File));
        }
#endif
    }

#if WINDOWS
    [Fact]
    public void History_shows_videos_with_the_captures()
    {
        string films = At("films");
        File.WriteAllBytes(At("CROW_2026-12-19_080000.crow"), []);
        Assert.Single(RecentCaptures.All(folder, films)); // dossier des vidéos pas encore créé
        Directory.CreateDirectory(films);
        foreach (string name in new[] { "CROW_2026-12-19_090000.mp4", "CROW_2026-12-19_090000_coupée.mp4", "CROW_2026-12-19_070000.MP4", "CROW_2026-12-19_100000.part.mp4", "CROW_2026-12-19_100000.tmp.mp4", "CROW_2026-12-19_090000_coupée.mp4.tmp.mp4", "CROW_2026-12-19_090000.gif" })
            File.WriteAllBytes(Path.Combine(films, name), []);
        HistoryItem[] items = [.. RecentCaptures.All(folder, films).Select(c => new HistoryItem(c))];
        Assert.Equal(["CROW_2026-12-19_090000_coupée.mp4", "CROW_2026-12-19_090000.mp4", "CROW_2026-12-19_080000.crow", "CROW_2026-12-19_070000.MP4"], items.Select(i => Path.GetFileName(i.Path)));
        Assert.Equal([true, true, false, true], items.Select(i => i.IsVideo));
        string[] Of(HistoryKind only, string query = "") => [.. App.Index.Find(HistoryView.Saved(only, folder, films), query).Select(c => Path.GetFileName(c.Path))];
        Assert.Equal(["CROW_2026-12-19_080000.crow"], Of(HistoryKind.Captures)); // un onglet chacune
        Assert.Equal(items.Where(i => i.IsVideo).Select(i => Path.GetFileName(i.Path)), Of(HistoryKind.Videos));
        Assert.Equal(4, Of(HistoryKind.All).Length); // le bandeau de l'éditeur montre tout
        Assert.Equal(["CROW_2026-12-19_090000_coupée.mp4"], Of(HistoryKind.Videos, "coupée"));
        Assert.Empty(Of(HistoryKind.Captures, "coupée"));
        Assert.Equal(new DateTime(2026, 12, 19, 9, 0, 0).ToString("t") + ", coupée", items[0].Time); // distinguée de l'originale
    }
#endif

#if WINDOWS
    [Fact]
    public void History_is_arranged_by_day_and_walked_with_the_keys()
    {
        var today = new DateTime(2026, 12, 19);
        HistoryItem Item(int days, int hour) => new(new($"{days}-{hour}", today.AddDays(-days).AddHours(hour), true, default));
        List<HistoryItem> items = [.. new[] { 12, 11, 10, 9, 8 }.Select(h => Item(0, h)), Item(1, 23), Item(3, 10), Item(3, 9)];
        var rows = new System.Collections.ObjectModel.ObservableCollection<HistoryRow>();
        void Arrange(int columns, DateTime? now = null) => HistoryView.Arrange(rows, items, columns, now ?? today);
        Arrange(3);
        Assert.Equal([3, 2, 1, 2], rows.Select(r => r.Items.Count));
        Assert.Equal(["Aujourd'hui", null, "Hier", "Mercredi 16 décembre 2026"], rows.Select(r => r.Day));
        Assert.Equal(items, rows.SelectMany(r => r.Items));

        HistoryItem? Go(int from, System.Windows.Input.Key key) => HistoryView.Next(rows, items[from], key);
        Assert.Equal((items[3], items[2], items[0], items[7]), (Go(2, System.Windows.Input.Key.Right), Go(3, System.Windows.Input.Key.Left), Go(0, System.Windows.Input.Key.Left), Go(7, System.Windows.Input.Key.Right)));
        Assert.Equal((items[4], items[5], items[3], items[6]), (Go(2, System.Windows.Input.Key.Down), Go(4, System.Windows.Input.Key.Down), Go(5, System.Windows.Input.Key.Up), Go(0, System.Windows.Input.Key.PageDown)));
        Assert.Equal((items[0], items[7], null), (Go(5, System.Windows.Input.Key.Home), Go(1, System.Windows.Input.Key.End), Go(1, System.Windows.Input.Key.A)));

        int changes = 0;
        rows.CollectionChanged += (_, _) => changes++;
        Arrange(3);
        Assert.Equal(0, changes);
        items.Insert(0, Item(0, 13));
        Arrange(3);
        Assert.Equal(2, changes); // les jours passés n'ont pas bougé
        Arrange(3, today.AddDays(1));
        Assert.Equal(["Hier", null, "Vendredi 18 décembre 2026", "Mercredi 16 décembre 2026"], rows.Select(r => r.Day));
        items.Clear();
        Arrange(3);
        Assert.Empty(rows);
    }
#endif

    [Fact]
    public void Recent_lists_the_last_ten()
    {
        Assert.Empty(RecentCaptures.List(At("absent")));
        for (int i = 0; i < 12; i++)
        {
            File.WriteAllBytes(At($"CROW_2026-12-19_0000{i:00}.crow"), []);
            File.SetLastWriteTimeUtc(At($"CROW_2026-12-19_0000{i:00}.crow"), new DateTime(2026, 1, 1).AddMinutes(i));
        }
        File.WriteAllBytes(At("x.crow.open"), []);
        File.WriteAllBytes(At("y.crow.1234.tmp"), []);
        Assert.Equal(Enumerable.Range(2, 10).Reverse().Select(i => At($"CROW_2026-12-19_0000{i:00}.crow")), RecentCaptures.List(folder));
        Assert.Empty(RecentCaptures.Interrupted(folder)); // marqueur sans projet
        Assert.Equal(12, Directory.GetFiles(folder).Length);
        Assert.Equal(new DateTime(2026, 12, 19, 1, 2, 3).ToString("g"), RecentCaptures.Title(At("CROW_2026-12-19_010203_2.crow")));
        Assert.Equal(new DateTime(2026, 12, 19, 1, 2, 3).ToString("g") + ", coupée 2", RecentCaptures.Title(At("CROW_2026-12-19_010203_coupée_2.mp4")));
        Assert.Equal("Facture", RecentCaptures.Title(At("Facture.crow")));
    }

    [Fact]
    public void Text_being_typed_is_saved_too()
    {
        var s = new EditorSession(Full with { Items = [] }, Red) { Tool = Tool.Text };
        s.Type(new(new(5, 5), "", "Segoe UI", 12) { Style = Red });
        Assert.Same(s.Document, s.Latest);
        s.SetText("en cours");
        Assert.Equal("en cours", ((TextNote)Assert.Single(s.Latest.Items)).Text);
        Assert.Empty(s.Document.Items);
        s.Commit();
        Assert.Same(s.Document, s.Latest);
        s.Restart(Full);
        Assert.Equal((Full, false, false), (s.Document, s.CanUndo, s.CanRedo));
    }

#if WINDOWS
    [Fact]
    public void Windows_fit_their_screen() => Sta(() =>
    {
        static (double, double) Size(double scale)
        {
            var w = new System.Windows.Window { Width = 900, Height = 760 }; // celle d'un guide
            Crow.Shell.Foreground.Fit(w, new(0, "ESSAI", new(0, 0, 1920, 1080), scale, false, 1));
            return (w.Width, Math.Round(w.Height));
        }
        Assert.Equal((900, 760), Size(1));
        Assert.Equal((900, 634), Size(1.5));
        Assert.Equal((900, 475), Size(2)); // 540 moins la barre des tâches
    });

    /// <summary>Fil d'interface d'essai.</summary>
    static void Sta(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try { test(); } catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        error?.Throw();
    }

    static void Pump(Func<bool> until)
    {
        var limit = Stopwatch.StartNew();
        while (!until())
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
            Assert.True(limit.Elapsed.TotalSeconds < 10, "Attente trop longue");
        }
    }
#else
    static readonly System.Collections.Concurrent.ConcurrentQueue<Action> calls = new();
    sealed class Loop : SynchronizationContext { public override void Post(SendOrPostCallback call, object? state) => calls.Enqueue(() => call(state)); }

    static void Sta(Action test)
    {
        var before = SynchronizationContext.Current;
        calls.Clear();
        SynchronizationContext.SetSynchronizationContext(new Loop());
        try { test(); } finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    static void Pump(Func<bool> until)
    {
        var limit = Stopwatch.StartNew();
        while (!until())
        {
            while (calls.TryDequeue(out var call)) call();
            Thread.Sleep(5);
            Assert.True(limit.Elapsed.TotalSeconds < 10, "Attente trop longue");
        }
    }
#endif
}

/// <summary>Essais qui limitent une durée réelle : à part, une fois les autres finis, sinon un petit ordinateur chargé, ou dont tous les fils partagés sont pris, la dépasse.</summary>
[CollectionDefinition(DisableParallelization = true)]
public class TimedTests;
