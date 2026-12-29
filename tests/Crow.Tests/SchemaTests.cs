using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Library;
using Crow.Write;
using SkiaSharp;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

/// <summary>Calques, tampons, loupe, projecteur, bandes retirées, cadre, thèmes, WebP et PDF (M4).</summary>
public class SchemaTests
{
    static readonly Style Red = new(Colors.Red, 4);
    static Shape Box(double x, double y, double width = 40, double height = 30) => new(ShapeKind.Rectangle, new(x, y), new(x + width, y + height)) { Style = Red };
    static CrowDocument Document(int width, int height, params Annotation[] items) => new(new("", width, height), new(0, 0, width, height), [.. items]);
    static EditorSession Session(params Annotation[] items) => new(Document(400, 300, items), Red) { Tool = Tool.Select };

    /// <summary>Chaque pixel a sa couleur : un décalage d'un seul se voit.</summary>
    static BitmapSource Photo(int width, int height)
    {
        var p = new uint[width * height];
        for (int i = 0; i < p.Length; i++) p[i] = 0xFF000000 | (uint)(i % width * 5 << 16) | (uint)(i / width * 5 << 8) | 0x40;
        return Image(p, width);
    }
    static BitmapSource Image(uint[] pixels, int width) { var b = BitmapSource.Create(width, pixels.Length / width, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4); b.Freeze(); return b; }
    static uint[] Pixels(BitmapSource image)
    {
        var p = new uint[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(p, image.PixelWidth * 4, 0);
        return p;
    }

    [Fact]
    public void Hidden_is_neither_drawn_nor_reached_and_locked_is_only_drawn()
    {
        var photo = Photo(50, 50);
        var mask = new Redaction(new(10, 10), new(30, 30)) { Style = Red };
        Assert.Equal(Pixels(photo), Pixels(DocumentRenderer.Flatten(Document(50, 50, mask with { Hidden = true }), photo)));
        Assert.Equal(Pixels(DocumentRenderer.Flatten(Document(50, 50, mask), photo)), Pixels(DocumentRenderer.Flatten(Document(50, 50, mask with { Locked = true }), photo)));

        var s = Session(Box(10, 10), Box(100, 100));
        var first = s.Document.Items[0].Id;
        s.SelectAll();
        s.SetLayer(first, hidden: false, locked: true);
        Assert.Equal(s.Document.Items[1], s.Selected);
        Assert.Null(s.Document.Hit(new(10, 20), 4));
        s.SelectAll();
        s.Delete();
        Assert.Equal(first, s.Document.Items.Single().Id);
        s.Choose([first]);
        Assert.Empty(s.Selection);
        s.SetLayer(first, hidden: false, locked: false);
        s.Choose([first]);
        Assert.Single(s.Selection);
    }

    [Fact]
    public void Every_stamp_is_placed_by_a_click_and_keeps_its_proportions()
    {
        foreach (var kind in Enum.GetValues<StampKind>())
        {
            var s = Session();
            s.Tool = Tool.Stamp;
            s.SetStamp(kind);
            s.Press(new(100, 100), 8);
            s.Release();
            var stamp = Assert.IsType<Stamp>(s.Selected);
            Assert.Equal((kind, new Point(76, 76), new Point(124, 124)), (stamp.Kind, stamp.From, stamp.To));
            var large = (Stamp)stamp.Resize(7, new(180, 130), constrain: false);
            Assert.Equal(large.To.X - large.From.X, large.To.Y - large.From.Y);
            Assert.NotEqual(0, Pixels(DocumentRenderer.Flatten(s.Document, Photo(400, 300))).Count(p => p == 0xFF000000 + (uint)(stamp.Style.Color.R << 16 | stamp.Style.Color.G << 8 | stamp.Style.Color.B)));
            Assert.True(s.CanUndo);
        }
    }

    [Fact]
    public void A_lens_enlarges_what_it_frames()
    {
        var pixels = Enumerable.Repeat(0xFFFFFFFFu, 200 * 200).ToArray();
        for (int y = 90; y < 110; y++) for (int x = 90; x < 110; x++) pixels[y * 200 + x] = 0xFF0000FF;
        var s = new EditorSession(Document(200, 200), Red);
        s.Tool = Tool.Lens;
        s.SetZoom(3);
        s.Press(new(80, 80), 4);
        s.MoveTo(new(120, 118), false);
        s.Release();
        var lens = Assert.IsType<Lens>(s.Selected);
        Assert.Equal((new Point(100, 100), new Point(40, 40), new Point(160, 160)), (lens.Focus, lens.From, lens.To));
        var flat = Pixels(DocumentRenderer.Flatten(s.Document, Image(pixels, 200)));
        Assert.Equal(0xFF0000FF, flat[75 * 200 + 75]); // le carré bleu fait 60 pixels
        Assert.Equal(0xFFFFFFFF, flat[66 * 200 + 66]);
        s.Press(new(100, 100), 4); // prise par le milieu, elle se déplace ; ce qu'elle montre reste
        s.MoveTo(new(100, 130), false);
        s.Release();
        Assert.Equal((new Point(100, 100), new Point(40, 70)), (((Lens)s.Selected!).Focus, ((Lens)s.Selected).From));
    }

    /// <summary>Un masque posé sur ce qu'elle montre est agrandi avec le reste : pas un pixel caché n'y reparaît, même au bord.</summary>
    [Theory]
    [InlineData(1.5)]
    [InlineData(2)]
    [InlineData(6)]
    public void A_lens_never_shows_what_a_mask_hides(double zoom)
    {
        var pixels = Enumerable.Repeat(0xFF0000FFu, 300 * 200).ToArray(); // bleu, et un secret rouge
        for (int y = 40; y < 60; y++) for (int x = 40; x < 60; x++) pixels[y * 300 + x] = 0xFFFF0000;
        var flat = Pixels(DocumentRenderer.Flatten(Document(300, 200, new Redaction(new(40, 40), new(60, 60)) { Style = new(Colors.Black, 0) }, new Lens(new(150, 50), new(250, 150), new(52.3, 47.7), zoom) { Style = new(Colors.Black, 2) }), Image(pixels, 300)));
        Assert.DoesNotContain(flat, p => (p >> 16 & 255) > (p & 255)); // blanc, bleu et noir ont autant de bleu que de rouge, ou plus
    }

    [Fact]
    public void A_lens_follows_a_new_image_of_the_same_size()
    {
        var d = Document(100, 100, new Lens(new(50, 50), new(90, 90), new(20, 20), 2) { Style = new(Colors.Black, 2) });
        Assert.Contains(0xFFFF0000u, Pixels(DocumentRenderer.Flatten(d, Image([.. Enumerable.Repeat(0xFFFF0000u, 100 * 100)], 100))));
        Assert.DoesNotContain(Pixels(DocumentRenderer.Flatten(d, Image([.. Enumerable.Repeat(0xFF0000FFu, 100 * 100)], 100))), p => (p >> 16 & 255) > (p & 255)); // plus rien de l'ancienne, rouge
    }

    [Fact]
    public void A_spotlight_darkens_the_rest()
    {
        var white = Image(Enumerable.Repeat(0xFFFFFFFFu, 100 * 100).ToArray(), 100);
        Effect Spot(double x) => new(EffectKind.Spotlight, new(x, 20), new(x + 30, 60), 60) { Style = Red };
        var flat = Pixels(DocumentRenderer.Flatten(Document(100, 100, Spot(10), Spot(30)), white));
        Assert.Equal([0xFF666666, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF, 0xFF666666], new[] { 5, 20, 35, 50, 80 }.Select(x => flat[40 * 100 + x])); // deux qui se chevauchent n'en font qu'un
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_band_taken_out_closes_the_gap(bool rows)
    {
        var photo = Photo(50, 40);
        var before = Pixels(photo);
        var d = Document(50, 40).Without(rows, 10, 15);
        uint[] expected = rows ? [.. before[..(10 * 50)], .. before[(25 * 50)..]] : [.. before.Chunk(50).SelectMany(r => r[..10].Concat(r[25..]))];
        Assert.Equal((rows ? 50 : 35, rows ? 25 : 40), (d.Source.Width, d.Source.Height));
        Assert.Equal(expected, Pixels(DocumentRenderer.Flatten(d, photo)));
        foreach (bool flip in new[] { true, false }) // puis tournée : l'image entière suit
        {
            var turned = d.Without(!rows, 3, 4).Turned(flip);
            Assert.Equal(Pixels(DocumentRenderer.Turned(DocumentRenderer.Flatten(d.Without(!rows, 3, 4), photo), flip ? 0 : 1, flip)), Pixels(DocumentRenderer.Flatten(turned, photo)));
        }
    }

    [Fact]
    public void What_is_drawn_follows_a_band_taken_out()
    {
        var patch = new Patch(new(0, 0), new(10, 100), ImageExporter.Png(Image([.. Enumerable.Range(0, 1000).Select(i => i / 10 < 50 ? 0xFFFFFFFFu : 0xFF000000)], 10))) { Style = Red };
        var s = Session(Box(10, 10), Box(100, 35, 40, 10), Box(200, 20, 40, 60), Box(300, 100), new Step(new(350, 110), 20) { Style = Red }, patch, new Redaction(new(10, 45), new(20, 60)) { Style = Red });
        s.Tool = Tool.Strip;
        s.Press(new(50, 30), 4);
        s.MoveTo(new(52, 50), false); // plutôt vertical : des lignes
        Assert.Equal(new Rect(0, 30, 400, 20), s.Marquee);
        s.Release();
        var items = s.Document.Items;
        Assert.Equal(6, items.Count); // la deuxième était toute dans la bande
        Assert.Equal([(10.0, 30.0), (20, 60), (80, 110)], new[] { 0, 1, 2 }.Select(i => (((Span)items[i]).From.Y, ((Span)items[i]).To.Y)));
        Assert.Equal(new(350, 90), ((Step)items[3]).At);
        Assert.Equal((80, true, false), (PatchMask.Of((Patch)items[4]).Height, items[4].Touches(new(5, 29), 0), items[4].Touches(new(5, 31), 0)));
        Assert.Equal((30.0, 40.0), (((Span)items[5]).From.Y, ((Span)items[5]).To.Y)); // le masque couvre toujours ce qu'il reste du secret
        Assert.Equal((400, 280), (s.Document.Source.Width, s.Document.Crop.Height));
        s.Undo();
        Assert.Equal(7, s.Document.Items.Count);
        Assert.Null(s.Document.Source.Cuts);
    }

    [Fact]
    public void A_project_keeps_all_of_it()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".crow");
        var photo = Photo(50, 40);
        var d = Document(50, 40, new Lens(new(5, 5), new(25, 25), new(30, 10), 2) { Style = Red, Locked = true }).Without(true, 5, 10).Turned(flip: false) with { Finish = new(4, Colors.White, true, 2), Tags = ["facture", "2026"] };
        try
        {
            CrowFile.Write(path, d, photo, ImageExporter.Png(photo));
            var back = CrowFile.Read(path);
            Assert.Equal(Pixels(DocumentRenderer.Final(d, photo)), Pixels(DocumentRenderer.Final(back.Document, back.Image)));
            Assert.Equal((7, d.Finish, "facture, 2026"), (back.Document.FormatVersion, back.Document.Finish, string.Join(", ", back.Document.Tags!)));
            Assert.NotNull(CrowFile.Preview(path, out var size));
            Assert.Equal(DocumentRenderer.SizeOf(d), (size.Width, size.Height));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Nonsense_is_refused()
    {
        var d = Document(50, 40);
        foreach (var bad in new[]
        {
            d with { Source = d.Source with { Cuts = [new(true, 41, 5)] } }, d with { Source = d.Source with { Cuts = [new(true, 0, -5)] } }, d with { Source = d.Source with { Cuts = [.. Enumerable.Repeat(new Cut(true, 0, 100_000), 11)] } },
            d with { Source = d.Source with { Width = 2_000_000_000, Height = 2_000_000_000 } }, d with { Source = d.Source with { Width = 20_000, Height = 20_000 } },
            d with { Finish = new(5000, Colors.Red, false, 1) }, d with { Finish = new(0, Colors.Red, false, 1000) }, d with { Tags = [] }, d with { Tags = [new('a', 500)] },
            Document(50, 40, new Lens(new(0, 0), new(9, 9), new(1e300, 0), 2) { Style = Red }), Document(50, 40, new Lens(new(0, 0), new(9, 9), new(5, 5), 1e9) { Style = Red }),
        })
            Assert.Throws<InvalidDataException>(() => DocumentJson.Read(DocumentJson.Write(bad)));
    }

    [Fact]
    public void Frame_shadow_and_size_surround_the_image()
    {
        var photo = Photo(50, 40);
        var d = Document(50, 40) with { Finish = new(5, Colors.Lime, false, 1) };
        var framed = DocumentRenderer.Final(d, photo);
        Assert.Equal((60, 50), (framed.PixelWidth, framed.PixelHeight));
        var pixels = Pixels(framed);
        Assert.Equal([0xFF00FF00, 0xFF00FF00, Pixels(photo)[0]], new[] { pixels[0], pixels[4 * 60 + 4], pixels[5 * 60 + 5] });

        var shaded = DocumentRenderer.Final(d with { Finish = new(0, Colors.Lime, true, 1) }, photo);
        pixels = Pixels(shaded);
        Assert.True(pixels[0] >> 24 < 20 && pixels[^(22 * shaded.PixelWidth + shaded.PixelWidth / 2)] >> 24 > 60); // transparente au loin, sombre au bord
        var half = DocumentRenderer.Final(d with { Finish = new(0, Colors.Lime, false, 0.5) }, photo);
        Assert.Equal((25, 20), (half.PixelWidth, half.PixelHeight));
        Assert.Equal((50, 40), (DocumentRenderer.Flatten(d, photo).PixelWidth, DocumentRenderer.Flatten(d, photo).PixelHeight));

        var s = Session();
        s.SetFinish(new(0, Colors.Lime, false, 1)); // rien de visible : rien à garder
        Assert.Null(s.Document.Finish);
    }

    [Fact]
    public void An_enlarged_frame_stays_readable()
    {
        var small = Document(1920, 7000) with { Crop = new(0, 0, 600, 400) };
        var s = new EditorSession(small, Red);
        s.SetFinish(Finish.None with { Scale = 4 });
        Assert.Equal(4, s.Document.Finish!.Scale);
        s.Tool = Tool.Crop;
        s.ResetFrame();
        Assert.Equal(s.Document.Whole, s.Document.Crop);
        Assert.InRange(s.Document.Finish!.Scale, 1, 3.9);
        Assert.Equal(s.Document.Finish, DocumentJson.Read(DocumentJson.Write(s.Document)).Finish);
        s.Undo();
        Assert.Equal((small.Crop, 4), (s.Document.Crop, s.Document.Finish!.Scale));

        Assert.True(Pixels(small.On(1920, 7000)) <= CrowFile.MaxPixels);
        Assert.True(Pixels((small with { Finish = new(0, Colors.Lime, false, 4) }).On(1900, 7000)) <= CrowFile.MaxPixels); // image reprise, d'une autre taille
        static long Pixels(CrowDocument d) => DocumentRenderer.SizeOf(d) is var (w, h) ? (long)w * h : 0;
    }

    [Theory]
    [InlineData(1920, 7000, 0, 4)] // enregistré par CROW jusqu'à 0.5.7
    [InlineData(20000, 9990, 200, 1)] // le cadre seul dépasse
    public void A_file_whose_output_is_too_large_is_reduced_not_refused(int width, int height, int border, double scale)
    {
        var d = DocumentJson.Read(DocumentJson.Write(Document(width, height) with { Finish = new(border, Colors.Lime, false, scale) }));
        var (w, h) = DocumentRenderer.SizeOf(d);
        Assert.InRange((long)w * h, 1, CrowFile.MaxPixels);
        Assert.Equal((border, Colors.Lime), (d.Finish!.Border, d.Finish.Color));
        Assert.True(d.Finish.Scale > 0.9);
    }

    [Fact]
    public void A_theme_recolours_everything_but_what_has_a_meaning()
    {
        var mask = new Redaction(new(0, 0), new(9, 9)) { Style = Red };
        var s = Session(Box(10, 10) with { Style = new(Color.FromArgb(128, 255, 0, 0), 12, Colors.Yellow) }, Box(50, 10), new TextNote(new(5, 5), "a", "Arial", 24) { Style = Red }, mask, Box(90, 10) with { Locked = true });
        var theme = StyleTheme.BuiltIn[4];
        s.Apply(theme);
        var items = s.Document.Items;
        Assert.Equal(new(Color.FromArgb(128, theme.Line.R, theme.Line.G, theme.Line.B), 4, theme.Fill, Shadow: true), items[0].Style);
        Assert.Null(items[1].Style.Fill);
        Assert.Equal((theme.Ink, theme.Font), (items[2].Style.Color, ((TextNote)items[2]).Font));
        Assert.Equal((mask.Style, Red), (items[3].Style, items[4].Style));
        s.Undo();
        Assert.Equal(Red, s.Document.Items[1].Style);
    }

    [Fact]
    public void Webp_loses_nothing()
    {
        var image = DocumentRenderer.Final(Document(50, 40, Box(5, 5)) with { Finish = new(2, Colors.Lime, true, 1) }, Photo(50, 40));
        using var back = SKBitmap.Decode(ImageExporter.For("a.WEBP", image, 90), new SKImageInfo(image.PixelWidth, image.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        var expected = new byte[image.PixelWidth * image.PixelHeight * 4];
        new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(expected, image.PixelWidth * 4, 0);
        Assert.Equal(expected.Length, back.Bytes.Length);
        Assert.All(expected.Zip(back.Bytes), p => Assert.InRange(p.First - p.Second, -1, 1)); // l'opacité est remultipliée à la lecture
        Assert.Throws<InvalidDataException>(() => ImageExporter.Webp(Image(new uint[17000], 17000)));
    }

#if WINDOWS
    /// <summary>
    /// Dans son propre programme : le lecteur de PDF de Windows garde sa propre carte graphique, et plante ou se bloque à la
    /// fermeture si d'autres essais en ont ouvert une.
    /// </summary>
    public class PdfTests
    {
        [Fact]
        public async Task Pdf_has_a_page_at_the_size_of_the_image()
        {
            const string Alone = "CROW_PDF_ALONE";
            if (Environment.GetEnvironmentVariable(Alone) is null)
            {
                var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, ["-method", $"{typeof(PdfTests).FullName}.{nameof(Pdf_has_a_page_at_the_size_of_the_image)}"]) { RedirectStandardOutput = true, CreateNoWindow = true };
                start.Environment[Alone] = "1";
                using var program = System.Diagnostics.Process.Start(start)!;
                string said = await program.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
                await program.WaitForExitAsync(TestContext.Current.CancellationToken);
                Assert.True(program.ExitCode == 0 && said.Contains("Total: 1, Errors: 0, Failed: 0"), said);
                return;
            }
            var pdf = ImageExporter.For("a.pdf", Image(Enumerable.Repeat(0xFF2E9E44u, 300 * 200).ToArray(), 300), 90);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream)) { writer.WriteBytes(pdf); await writer.StoreAsync(); writer.DetachStream(); }
            var read = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(stream); // le lecteur de Windows
            Assert.Equal(1u, read.PageCount);
            using var page = read.GetPage(0);
            Assert.Equal((300, 200), (Math.Round(page.Size.Width), Math.Round(page.Size.Height)));
            using var shown = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(shown);
            var image = new PngBitmapDecoder(shown.AsStreamForRead(), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(0xFF2E9E44, Pixels(image)[image.PixelHeight / 2 * image.PixelWidth + image.PixelWidth / 2]);
            Assert.DoesNotContain("CreationDate", System.Text.Encoding.Latin1.GetString(pdf));
        }
    }
#endif
}
