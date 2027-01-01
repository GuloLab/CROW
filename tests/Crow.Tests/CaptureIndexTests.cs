using System.Diagnostics;
using System.IO;
using Xunit;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Library;
using Crow.Write;

namespace Crow.Tests;

[Collection(typeof(TimedTests))]
public sealed class CaptureIndexTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("crow-index").FullName;
    string Cache => Path.Combine(folder, "index.json");
    public void Dispose() => Directory.Delete(folder, true);

    static BitmapSource White(int w = 60, int h = 30) { var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, Enumerable.Repeat((byte)255, w * h * 4).ToArray(), w * 4); b.Freeze(); return b; }

    string Capture(string name, params string[] tags)
    {
        var image = White();
        string path = Path.Combine(folder, name + RecentCaptures.Extension);
        CrowFile.Write(path, CrowDocument.Of(image, DateTime.Now).Tagged(tags), image, ImageExporter.Png(image));
        return path;
    }

    IEnumerable<string> Find(CaptureIndex index, string query) => index.Find(RecentCaptures.All(folder), query).Select(f => Path.GetFileNameWithoutExtension(f.Path)).Order();

    [Fact]
    public async Task Words_tags_names_and_dates_are_found()
    {
        Capture("facture", " Comptabilité ", "comptabilité", "");
        Capture("CROW_2026-03-14_101500");
        Capture("plan");
        var texts = new Queue<string>(["Réseau local", "Œuvre", "Écran"]);
        var index = new CaptureIndex(folder, Cache, _ => Task.FromResult<string?>(texts.Dequeue()));
        await index.Refresh();

        Assert.Single(Find(index, "reseau LOCAL"));
        Assert.Single(Find(index, "oeuvre"));
        Assert.Equal(["facture"], Find(index, "compta"));
        Assert.Equal(["CROW_2026-03-14_101500"], Find(index, "mars 2026"));
        Assert.Equal(["plan"], Find(index, "plan"));
        Assert.Empty(Find(index, "reseau oeuvre")); // tous les mots, dans la même capture
        Assert.Equal(3, Find(index, "  ").Count());
        Assert.Equal(["Comptabilité"], index.Tags());
    }

    [Fact]
    public async Task A_file_from_elsewhere_neither_breaks_the_search_nor_holds_the_index()
    {
        Capture("piège", "a\ufffeb");
        var image = White();
        var lenses = Enumerable.Range(0, 101).Select(i => (Annotation)new Lens(new(0, 0), new(9, 9), new(5, 5), 2) { Style = new(Colors.Red, 1) });
        CrowFile.Write(Path.Combine(folder, "lourd.crow"), CrowDocument.Of(image, DateTime.Now) with { Items = [.. lenses] }, image, ImageExporter.Png(image));
        Capture("mémoire");
        Capture("bon");
        int read = 0;
        var index = new CaptureIndex(folder, Cache, _ => ++read == 1 ? throw new OutOfMemoryException() : Task.FromResult<string?>("mot"));
        await index.Refresh();
        Assert.Equal(3, read); // jamais « lourd »
        Assert.Equal(2, Find(index, "mot").Count());
        Assert.Single(Find(index, "piege"));
        await index.Refresh();
        Assert.Equal(3, read); // rien n'est repris
    }

    [Fact]
    public async Task Turning_text_off_stops_the_reading_under_way()
    {
        foreach (string name in new[] { "a", "b", "c" }) Capture(name);
        int read = 0;
        CaptureIndex? index = null;
        index = new(folder, Cache, image => { read++; var off = index!.Refresh(withText: false); Assert.True(off.IsCompleted); return Task.FromResult<string?>("secret"); });
        await index.Refresh();
        Assert.Equal(1, read);
        Assert.Empty(Find(index, "secret"));
        Assert.DoesNotContain("secret", File.ReadAllText(Cache));
    }

    [Fact]
    public async Task Only_new_or_changed_captures_are_read_again()
    {
        string a = Capture("a"), b = Capture("b");
        int read = 0;
        Task<string?> Reader(BitmapSource _) { read++; return Task.FromResult<string?>("mot"); }
        await new CaptureIndex(folder, Cache, Reader).Refresh();
        Assert.Equal(2, read);

        var again = new CaptureIndex(folder, Cache, Reader); // au lancement suivant
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        File.Delete(b);
        await again.Refresh();
        Assert.Equal(3, read);
        Assert.Null(again[b]);

        File.WriteAllText(Cache, "{ abîmé"); // l'index se refait
        var lost = new CaptureIndex(folder, Cache, Reader);
        await lost.Refresh();
        Assert.Single(Find(lost, "mot"));
    }

    /// <summary>L'éditeur enregistre sans cesse : relire l'image à chaque fois occuperait le poste pour rien.</summary>
    [Fact]
    public async Task An_open_capture_is_read_once_until_it_is_closed()
    {
        string a = Capture("a", "avant");
        int read = 0;
        var index = new CaptureIndex(folder, Cache, _ => Task.FromResult<string?>($"texte{++read}"));
        await index.Refresh(open: [a]);
        Assert.Equal(1, read); // une capture neuve se cherche tout de suite
        for (int i = 1; i <= 3; i++)
        {
            Capture("a", "avant", $"note{i}");
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(i));
            await index.Refresh(open: [a]);
            Assert.Single(Find(index, $"note{i} texte1")); // ses étiquettes suivent
        }
        Assert.Equal(1, read);
        await index.Refresh();
        Assert.Equal(2, read);
        Assert.Single(Find(index, "note3 texte2"));
    }

    /// <summary>L'éditeur n'écrit un masque que deux secondes plus tard : une lecture faite entre-temps retrouverait ce qu'il cache.</summary>
    [Fact]
    public async Task Masked_text_leaves_the_index_before_the_file_is_written()
    {
        string a = Capture("a", "note");
        string text = "secret";
        int read = 0;
        var index = new CaptureIndex(folder, Cache, _ => { read++; return Task.FromResult<string?>(text); });
        await index.Refresh(open: [a]);
        Assert.Single(Find(index, "secret"));

        index.Forget(a);
        Assert.Empty(Find(index, "secret"));
        Assert.Single(Find(index, "note"));
        await index.Refresh(open: [a]); // le fichier est encore l'ancien
        Assert.Empty(Find(index, "secret"));
        Assert.DoesNotContain("secret", File.ReadAllText(Cache));

        Capture("a", "suite");
        await index.Refresh(open: [a]);
        Assert.Single(Find(index, "suite"));
        Assert.Equal(1, read); // aucune relecture tant que l'éditeur est ouvert

        text = "public";
        await index.Refresh();
        Assert.Equal(2, read);
        Assert.Single(Find(index, "suite public"));
    }

    [Fact]
    public async Task A_mask_put_during_the_first_reading_wins()
    {
        string a = Capture("a");
        CaptureIndex? index = null;
        index = new(folder, Cache, _ => { index!.Forget(a); return Task.FromResult<string?>("secret"); });
        await index.Refresh(); // l'éditeur s'est ouvert depuis : cette lecture ne le sait pas
        Assert.Empty(Find(index, "secret"));
        Assert.DoesNotContain("secret", File.ReadAllText(Cache));

        var next = new CaptureIndex(folder, Cache, _ => Task.FromResult<string?>("public")); // CROW arrêté avant la fermeture : relue au lancement
        await next.Refresh();
        Assert.Single(Find(next, "public"));
    }

    [Fact]
    public async Task Text_is_forgotten_when_the_user_refuses()
    {
        Capture("a", "note");
        await new CaptureIndex(folder, Cache, _ => Task.FromResult<string?>("secret")).Refresh();
        var index = new CaptureIndex(folder, Cache, _ => throw new InvalidOperationException());
        Assert.Single(Find(index, "secret"));
        await index.Refresh(withText: false);
        Assert.Empty(Find(index, "secret"));
        Assert.Single(Find(index, "note"));
        Assert.DoesNotContain("secret", File.ReadAllText(Cache));
    }

    [Fact]
    public async Task Masked_text_never_reaches_the_index()
    {
        var image = White();
        var mask = new Redaction(new(0, 0), new(60, 30)) { Style = new(Colors.Black, 0) };
        CrowFile.Write(Path.Combine(folder, "m.crow"), CrowDocument.Of(image, DateTime.Now) with { Items = [mask] }, image, ImageExporter.Png(image));
        var pixel = new byte[4];
        await new CaptureIndex(folder, Cache, seen => { new FormatConvertedBitmap(seen, PixelFormats.Bgr32, null, 0).CopyPixels(new(30, 15, 1, 1), pixel, 4, 0); return Task.FromResult<string?>(""); }).Refresh();
        Assert.Equal(0, pixel[0]);
    }

    [Fact]
    public void A_word_is_found_among_a_thousand_captures_at_once()
    {
        var all = Enumerable.Range(0, 1000).Select(i => new SavedCapture(Path.Combine(folder, $"{i}.crow"), DateTime.Today.AddDays(-i), false, DateTime.UnixEpoch)).ToList();
        string page = string.Concat(Enumerable.Repeat("mot de passe oublié sur la page ", 60));
        var saved = all.ToDictionary(f => Path.GetFileName(f.Path), f => new { Written = DateTime.UnixEpoch, Tags = Array.Empty<string>(), Guide = (string?)null, Text = page + (Path.GetFileName(f.Path) == "712.crow" ? "perroquet" : "") });
        File.WriteAllText(Cache, System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Captures = saved }));
        var watch = Stopwatch.StartNew();
        Assert.Equal("712.crow", Path.GetFileName(Assert.Single(new CaptureIndex(folder, Cache).Find(all, "Perroquet")).Path));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString()); // NFR : dix secondes, chargement de l'index compris
    }
}
