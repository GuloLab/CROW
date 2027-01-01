using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Record;
using Crow.Shell;
using Crow.Write;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

/// <summary>Jalon 5 : guides, reprise d'une image, modèles, données sensibles, ligne de commande.</summary>
public sealed class AutomationTests : IDisposable
{
    static readonly Style Red = new(Colors.Red, 4);
    readonly string folder = Directory.CreateTempSubdirectory("crow-m5").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    static BitmapSource Plain(int w, int h, byte v = 255) { var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, Enumerable.Repeat(v, w * h * 4).ToArray(), w * 4); b.Freeze(); return b; }

    // ---- Guides

    [Fact]
    public void Each_click_is_a_step_and_a_double_click_only_one()
    {
        var down = new HashSet<VIRTUAL_KEY>();
        var at = (X: 110, Y: 220);
        var shots = new List<StepShot>();
        bool pooled = false;
        using var steps = new StepRecorder(shots.Add, z => Plain(z.Width, z.Height), new(k => (down.Contains(k), false), () => at), p => p.X < 0 ? null : new PixelRect(100, 200, 50, 40), p => { pooled |= Thread.CurrentThread.IsThreadPoolThread; return p.X == 110 ? "Enregistrer" : null; });
        double t = 0;
        void Click(VIRTUAL_KEY key = VIRTUAL_KEY.VK_LBUTTON) { down.Add(key); steps.Look(TimeSpan.FromSeconds(t)); steps.Look(TimeSpan.FromSeconds(t + .01)); down.Remove(key); steps.Look(TimeSpan.FromSeconds(t + .02)); }

        down.Add(VIRTUAL_KEY.VK_LBUTTON); // le clic qui a lancé le guide, encore enfoncé
        steps.Look(default);
        down.Clear();
        steps.Look(default);
        Assert.Empty(shots);
        t = 1; Click();
        t = 1.2; Click(); // double-clic
        Assert.Single(shots);
        t = 3; at = (-5, 0); Click(); // la barre de CROW
        Assert.Single(shots);
        t = 5; at = (120, 220); Click(VIRTUAL_KEY.VK_RBUTTON);
        Assert.Equal([new(10, 20), new(20, 20)], shots.Select(s => s.At));
        Assert.Equal(["Cliquez sur « Enregistrer ».", "Cliquez avec le bouton droit à l’endroit indiqué."], shots.Select(Guides.TextOf));
        Assert.False(pooled); // sur un ordinateur chargé, un fil partagé arriverait trop tard et le nom serait perdu
    }

    [Fact]
    public void A_guide_stops_at_the_last_number_a_capture_can_bear()
    {
        var id = Guid.NewGuid();
        var shot = new StepShot(Plain(8, 8), new(4, 4), null, false);
        var png = ImageExporter.Png(shot.Image);
        for (int i = 0; i < GuideStep.MaxSteps + 3; i++) CrowFile.Write(Path.Combine(folder, $"{i:000}.crow"), Guides.Document(shot, DateTime.Now, new(id, "Copies", 7, "")), shot.Image, png);
        Assert.Equal(GuideStep.MaxSteps, Guides.Find(folder, id).Count);
    }

    [Fact]
    public void Eight_steps_become_a_guide_in_order_and_safe_to_open()
    {
        var id = Guid.NewGuid();
        for (int i = 8; i >= 1; i--) // écrits à l'envers : c'est le numéro qui compte
        {
            var shot = new StepShot(Plain(80, 60), new(40, 30), $"Bouton {i}", false);
            CrowFile.Write(Path.Combine(folder, $"{9 - i}.crow"), Guides.Document(shot, DateTime.Now, new(id, "Mon guide", i, "")), shot.Image, ImageExporter.Png(shot.Image));
        }
        CrowFile.Write(Path.Combine(folder, "autre.crow"), CrowDocument.Of(Plain(8, 8), DateTime.Now), Plain(8, 8), ImageExporter.Png(Plain(8, 8)));
        File.WriteAllText(Path.Combine(folder, "abime.crow"), "x");

        var found = Guides.Find(folder, id);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"Cliquez sur « Bouton {i} »."), found.Select(f => f.Step.Text));
        var read = found.Select(f => (f.Step.Text, (BitmapSource)CrowFile.Read(f.Path).Image)).ToList();
        read[0] = ("<script>alert(1)</script>\n\"&\"", read[0].Item2);

        string html = Path.Combine(folder, "g.html"), md = Path.Combine(folder, "mon guide.md");
        Guides.WriteHtml(html, "Titre <b>", read);
        string page = File.ReadAllText(html);
        Assert.Equal(8, page.Split("<li>").Length - 1);
        Assert.Equal(8, page.Split("data:image/png;base64,").Length - 1);
        Assert.DoesNotContain("<script", page);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;<br>&quot;&amp;&quot;", page);
        Assert.Contains("Titre &lt;b&gt;", page);

        Guides.WriteMarkdown(md, "Titre", read);
        string text = File.ReadAllText(md);
        Assert.Contains(@"\<script\>", text);
        Assert.Contains("](mon%20guide-images/etape-08.png)", text);
        Assert.Equal(8, Directory.GetFiles(Path.Combine(folder, "mon guide-images")).Length);
    }

    // ---- Reprendre l'image

    [Fact]
    public void A_new_image_of_the_same_size_keeps_everything()
    {
        var arrow = new Arrow(new(10, 10), new(50, 50)) { Style = Red };
        var old = CrowDocument.Of(Plain(200, 300), DateTime.Now, new Pointer(new(0, 0), new(9, 9), []) { Style = Red });
        old = (old with { Crop = new(5, 5, 100, 100), Items = old.Items.Add(arrow) }).Tagged(["a"]).Without(rows: true, at: 150, size: 40);
        var now = old.On(200, 300);
        Assert.Equal(old.Source.Cuts, now.Source.Cuts);
        Assert.Equal((old.Source.Height, old.Crop, "a"), (now.Source.Height, now.Crop, now.Tags![0]));
        Assert.Equal([arrow], now.Items); // l'ancien pointeur part avec son image

        var image = Plain(200, 300, 90);
        string path = Path.Combine(folder, "r.crow");
        CrowFile.Write(path, now, image, ImageExporter.Png(image));
        Assert.Single(CrowFile.Read(path).Document.Items);
    }

    [Fact]
    public void A_smaller_image_brings_lost_annotations_back()
    {
        var inside = new Shape(ShapeKind.Rectangle, new(10, 10), new(50, 50)) { Style = Red };
        var outside = new Redaction(new(700, 500), new(780, 540)) { Style = Red };
        var now = (CrowDocument.Of(Plain(800, 600), DateTime.Now) with { Items = [inside, outside] }).On(400, 300);
        Assert.Equal(new PixelRect(0, 0, 400, 300), now.Crop);
        Assert.Equal(inside, now.Items[0]);
        Assert.True(new Rect(0, 0, 400, 300).Contains(DocumentRenderer.Outline(now.Items[1]).Bounds));
    }

    // ---- Modèles

    [Theory]
    [InlineData(TemplateKind.Row), InlineData(TemplateKind.Column), InlineData(TemplateKind.Grid), InlineData(TemplateKind.BeforeAfter), InlineData(TemplateKind.Steps)]
    public void Templates_place_every_image_apart_inside_the_canvas(TemplateKind kind)
    {
        Size[] sizes = kind == TemplateKind.BeforeAfter ? [new(1920, 1080), new(800, 1600)] : [new(1920, 1080), new(300, 200), new(800, 1600), new(40, 30), new(5000, 80)];
        var (canvas, places) = Templates.Arrange(sizes, kind);
        Assert.Equal(sizes.Length, places.Length);
        foreach (var (i, r) in places.Index())
        {
            Assert.True(new Rect(canvas).Contains(r), $"{r} hors de {canvas}");
            Assert.True(r.Width <= sizes[i].Width + 1 && r.Height <= sizes[i].Height + 1, "agrandie");
            Assert.All(places.Skip(i + 1), other => Assert.False(Rect.Intersect(r, other) is { IsEmpty: false, Width: > 0, Height: > 0 }));
        }
    }

    [Fact]
    public void A_template_is_a_project_like_any_other()
    {
        var project = Templates.Compose([Plain(300, 200, 10), Plain(300, 200, 200)], TemplateKind.BeforeAfter, DateTime.Now);
        Assert.Equal(2, project.Document.Items.OfType<Picture>().Count());
        Assert.Equal(["Avant", "Après"], project.Document.Items.OfType<TextNote>().Select(t => t.Text));
        string path = Path.Combine(folder, "t.crow");
        CrowFile.Write(path, project.Document, project.Image, ImageExporter.Png(project.Image));
        Assert.Equal(4, CrowFile.Read(path).Document.Items.Count);
    }

    // ---- Données sensibles

    [Theory]
    [InlineData("Écrire à jean.dupont@exemple.fr avant lundi", SensitiveKind.Email, "jean.dupont@exemple.fr")]
    [InlineData("jean @ exemple . fr", SensitiveKind.Email, "jean @ exemple . fr")] // lu avec des espaces
    [InlineData("Tél. 06 12 34 56 78", SensitiveKind.Phone, "06 12 34 56 78")]
    [InlineData("Tél. 07 7O OO 1l 02", SensitiveKind.Phone, "07 7O OO 1l 02")] // lettres lues pour des chiffres
    [InlineData("4970 1012 3456 7892", SensitiveKind.Card, "4970 1012 3456 7892")] // un chiffre mal lu
    [InlineData("Tél. +33 6 12 34 56 78", SensitiveKind.Phone, "+33 6 12 34 56 78")]
    [InlineData("Carte 4111 1111 1111 1111 exp 12/30", SensitiveKind.Card, "4111 1111 1111 1111")]
    [InlineData("FR14 2004 1010 0505 0001 3M02 606", SensitiveKind.Iban, "FR14 2004 1010 0505 0001 3M02 606")]
    [InlineData("IBAN FR76 3000 6000 0112 3456 7890 189 BIC AGRIFRPP", SensitiveKind.Iban, "FR76 3000 6000 0112 3456 7890 189")] // le mot d'à côté
    [InlineData("DE89 3704 0044 0532 0130 00 EUR", SensitiveKind.Iban, "DE89 3704 0044 0532 0130 00")]
    [InlineData("FR14 2004 1010 0505 0001 3M02 607", SensitiveKind.Iban, "FR14 2004 1010 0505 0001 3M02 607")] // un chiffre mal lu
    [InlineData("N° 2 55 08 14 168 025 38", SensitiveKind.SocialNumber, "2 55 08 14 168 025 38")]
    [InlineData("Serveur 192.168.1.20 en ligne", SensitiveKind.Address, "192.168.1.20")]
    [InlineData("Mot de passe : Corbeau!42 noir", SensitiveKind.Secret, "Corbeau!42 noir")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123", SensitiveKind.Secret, "ghp_abcdefghijklmnopqrstuvwxyz0123")]
    public void Sensitive_text_is_recognised(string line, SensitiveKind kind, string expected)
    {
        var (found, from, length) = Assert.Single(SensitiveText.In(line));
        Assert.Equal((kind, expected), (found, line.Substring(from, length)));
    }

    [Theory]
    [InlineData("Version 10.0.26300.1 du 20/12/2026 à 14:05")]
    [InlineData("Commande 4111111111111112")] // clé fausse
    [InlineData("Total 1 234 567,89 € pour 12 articles")]
    [InlineData("999.999.1.1 et 1.2.3")]
    [InlineData("Changer le mot de passe")]
    public void Ordinary_text_is_left_alone(string line) => Assert.Empty(SensitiveText.In(line));

    /// <summary>La recherche entière s'arrêtait sur une adresse écrite en chiffres arabes.</summary>
    [Fact]
    public void Digits_of_other_scripts_are_understood() => Assert.Equal(SensitiveKind.Address, Assert.Single(SensitiveText.In("الخادم ١٩٢.١٦٨.١.٢٠")).Kind);

    [Fact]
    public void A_label_and_its_value_read_apart_are_one_line()
    {
        var (kind, place) = Assert.Single(SensitiveText.Find([[new("Corbeau42", new(300, 11, 80, 12))], [new("Mot", new(0, 10, 30, 12)), new("de", new(35, 10, 20, 12)), new("passe", new(60, 10, 40, 12)), new(":", new(102, 10, 3, 12))], [new("Suite", new(0, 40, 40, 12))]]));
        Assert.Equal((SensitiveKind.Secret, new Rect(new Point(297, 8), new Point(383, 26))), (kind, place));
    }

    [Fact]
    public void A_mask_covers_whole_words_only_where_needed()
    {
        List<TextWord> words = [new("Écrire", new(0, 10, 50, 12)), new("a.b@c.fr", new(60.4, 10, 70, 12)), new("demain", new(140, 10, 50, 12))];
        var (_, place) = Assert.Single(SensitiveText.Find([words]));
        Assert.Equal(new Rect(new Point(57, 7), new Point(134, 25)), place);

        var session = new EditorSession(CrowDocument.Of(Plain(200, 40), DateTime.Now), Red);
        session.Mask([place]);
        Assert.Equal(place, new Rect(((Redaction)Assert.Single(session.Selection)).From, ((Redaction)session.Selection[0]).To));
        session.Undo();
        Assert.Empty(session.Document.Items);
    }

    // ---- Ligne de commande

    [Fact]
    public void A_command_survives_the_trip_to_the_running_instance()
    {
        string work = Path.Combine(Path.GetTempPath(), "travail"); // un dossier complet sur chaque système
        string[] args = ["--capture", "screen", "--output", Path.Combine("images", "a b.webp"), "--pointer", "yes", "--delay", "3"];
        Assert.True(CommandLine.Is(args));
        var command = CommandLine.Unpack(CommandLine.Pack(args, work));
        Assert.Equal(new CaptureRequest(CaptureKind.Screen, CaptureUse.Photo, null, true, CaptureTarget.File, Path.Combine(work, "images", "a b.webp")), command.Request);
        Assert.Equal(3, command.Delay);
        Assert.Equal("Ma zone", CommandLine.Read(["--preset", "Ma zone"]).Preset);
        Assert.Equal(CaptureUse.Pin, CommandLine.Read(["--capture", "last", "--to", "PIN"]).Request!.Use);
    }

    [Theory]
    [InlineData("--capture")]
    [InlineData("--capture", "lune")]
    [InlineData("--delay", "3")]
    [InlineData("--capture", "all", "--delay", "-1")]
    [InlineData("--capture", "all", "--delay", "61")]
    [InlineData("--capture", "all", "--output", @"C:\x.exe")]
    [InlineData("--capture", "all", "--output", @"\\serveur\x.png")] // un partage, pas un fichier
    [InlineData("--capture", "all", "--output", "x.png")] // jamais relatif une fois transmis
    [InlineData("--capture", "all", "--preset", "a")]
    [InlineData("--inconnu")]
    public void A_wrong_command_is_refused(params string[] args) => Assert.Throws<FormatException>(() => CommandLine.Read(args));

    [Fact]
    public void A_project_path_is_not_a_command()
    {
        Assert.False(CommandLine.Is([@"C:\a.crow"]));
        Assert.False(CommandLine.Is([Startup.Argument]));
        Assert.False(CommandLine.Is(@"C:\--capture.crow"));
    }
}
