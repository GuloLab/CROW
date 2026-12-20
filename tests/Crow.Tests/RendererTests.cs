using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class RendererTests
{
    static readonly Color Amber = Color.FromRgb(0xFF, 0xB0, 0x00), Glass = Color.FromArgb(0x80, 0xE0, 0x20, 0x20);
    static readonly Style Thick = new(Amber, 6), Thin = new(Colors.Black, 1), Clear = new(Glass, 10), Filled = new(Colors.Navy, 4, Color.FromArgb(0x60, 0, 0xC0, 0xFF));

    /// <summary>Damier d'un pixel et dégradé : le moindre lissage se voit.</summary>
    static BitmapSource Source(int width, int height, double dpi = 96)
    {
        var pixels = new uint[width * height];
        for (int i = 0; i < pixels.Length; i++) { int x = i % width, y = i / width; pixels[i] = 0xFF000000 | (uint)((x + y) % 2 * 24 + 200) << 16 | (uint)(200 + x * 40 / width) << 8 | (uint)(200 + y * 40 / height); }
        return BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    static CrowDocument Document(int width, int height, params Annotation[] items) => new(new("", width, height), new(0, 0, width, height), [.. items]);

    static uint[] Pixels(BitmapSource image)
    {
        var p = new uint[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(p, image.PixelWidth * 4, 0);
        return p;
    }

    static readonly CrowDocument Arrows = Document(320, 200,
        new Arrow(new(20, 180), new(140, 30)) { Style = Thick },
        new Arrow(new(300, 20), new(170, 20)) { Style = Thin },
        new Arrow(new(170, 60), new(300, 60)) { Style = Clear }, // teinte uniforme à la jonction
        new Arrow(new(170, 100), new(182, 100)) { Style = Thick }, // plus courte que sa pointe
        new Arrow(new(250, 100), new(250, 100)) { Style = Thick }, // longueur nulle : rien
        new Arrow(new(240, 120), new(340, 220)) { Style = Thick }); // sort de l'image

    static readonly CrowDocument Shapes = Document(320, 200,
        new Shape(ShapeKind.Line, new(15, 15), new(100, 60)) { Style = Thick },
        new Shape(ShapeKind.Line, new(15, 80.5), new(100, 80.5)) { Style = Thin },
        new Shape(ShapeKind.Rectangle, new(210, 90), new(120, 20)) { Style = Filled }, // tracé à l'envers
        new Shape(ShapeKind.Rectangle, new(230, 20), new(300, 90)) { Style = Clear },
        new Shape(ShapeKind.Ellipse, new(110, 180), new(20, 110)) { Style = Filled },
        new Shape(ShapeKind.Ellipse, new(140, 110), new(290, 180)) { Style = Thick });

    static readonly CrowDocument Texts = Document(320, 200,
        new TextNote(new(15, 10), "Éléphant œuvre ça\nsur deux lignes", "Segoe UI", 20) { Style = Thick },
        new TextNote(new(20, 80), "Fond plein", "Segoe UI", 18) { Style = new(Amber, 4, Amber) },
        new TextNote(new(20, 125), "Fond léger", "Segoe UI", 18) { Style = new(Colors.Navy, 4, Color.FromArgb(0x40, 0, 0, 0x80)) },
        new Step(new(220, 110), 40) { Style = Thick },
        new Step(new(270, 110), 40) { Style = new(Colors.Navy, 4) },
        new Step(new(245, 160), 24) { Style = new(Colors.White, 4) });

    static readonly CrowDocument Strokes = Document(320, 200,
        new TextNote(new(20, 15), "Texte surligné", "Segoe UI", 20) { Style = new(Colors.Black, 4) },
        new Stroke(true, [new(20, 30), new(160, 30)]) { Style = new(Amber, 24) },
        new Stroke(true, [.. Enumerable.Range(0, 60).Select(i => new Point(90 + 60 * Math.Sin(i * 0.2), 125 + 45 * Math.Sin(i * 0.1)))]) { Style = new(Amber, 16) },
        new Stroke(false, [.. Enumerable.Range(0, 100).Select(i => new Point(180 + i * 1.2, 50 + 25 * Math.Sin(i * 0.2)))]) { Style = Filled }, // le fond ne concerne pas un trait
        new Stroke(false, [new(190, 170), new(220, 110), new(225, 175), new(290, 100)]) { Style = Thick }, // angles arrondis
        new Stroke(false, [new(300, 170)]) { Style = new(Colors.Navy, 12) }); // simple clic : un point

    static readonly CrowDocument Effects = Document(320, 200,
        new Redaction(new(230.4, 20.6), new(300, 60)) { Style = new(Color.FromArgb(0x30, 0, 0, 0), 4) }, // opaque malgré sa couleur, et dessus malgré son rang
        new Arrow(new(20, 30), new(300, 180)) { Style = Thick },
        new Effect(EffectKind.Blur, new(20, 20), new(120, 90), 12) { Style = Thick },
        new Effect(EffectKind.Pixelate, new(20, 110), new(125, 185), 12) { Style = Thick },
        new Effect(EffectKind.Blur, new(200, 40), new(280, 100), 16) { Style = Thick }); // déborde du masque

    static readonly CrowDocument Dashed = Document(320, 200,
        new Arrow(new(20, 180), new(140, 100)) { Style = Clear with { Dash = Dash.Dashed } }, // teinte uniforme à la jonction
        new Arrow(new(20, 120), new(140, 40)) { Style = Clear with { Dash = Dash.Dotted } },
        new Arrow(new(20, 20), new(36, 20)) { Style = Thick with { Dash = Dash.Dashed } }, // tout en pointe
        new Shape(ShapeKind.Line, new(60, 20), new(150, 20)) { Style = Thin with { Dash = Dash.Dashed } },
        new Shape(ShapeKind.Rectangle, new(170, 20), new(300, 80)) { Style = Filled with { Dash = Dash.Dashed } },
        new Shape(ShapeKind.Ellipse, new(170, 100), new(300, 150)) { Style = Filled with { Dash = Dash.Dotted } },
        new Stroke(false, [new(170, 190), new(220, 165), new(250, 185), new(300, 165)]) { Style = Thick with { Dash = Dash.Dotted } });

    static readonly Style White = new(Colors.Firebrick, 4, Colors.White);
    static readonly CrowDocument MoreShapes = Document(320, 200,
        new Arrow(new(10, 20), new(100, 20), Both: true) { Style = Clear },
        new Arrow(new(10, 60), new(100, 60), Both: true) { Style = Thick with { Dash = Dash.Dotted } },
        new Arrow(new(20, 90), new(40, 90), Both: true) { Style = Thick }, // tout en pointes
        new Shape(ShapeKind.RoundedRectangle, new(120, 10), new(200, 60)) { Style = Filled },
        new Shape(ShapeKind.Triangle, new(220, 10), new(300, 60)) { Style = Filled },
        new Shape(ShapeKind.Diamond, new(120, 80), new(200, 130)) { Style = Filled with { Dash = Dash.Dashed } },
        new Shape(ShapeKind.Hexagon, new(220, 80), new(300, 130)) { Style = Filled },
        new Shape(ShapeKind.Star, new(100, 190), new(30, 120)) { Style = Filled }, // tracée à l'envers
        new Shape(ShapeKind.Star, new(120, 145), new(300, 190)) { Style = Thick });

    static readonly CrowDocument Bubbles = Document(320, 200,
        new TextNote(new(30, 20), "Bulle\ncentrée", "Segoe UI", 16, Align: TextAlign.Center, Balloon: new(new(20, 110), false)) { Style = White },
        new TextNote(new(130, 30), "Ovale", "Segoe UI", 18, Bold: true, Balloon: new(new(230, 10), true)) { Style = White with { Fill = Glass } },
        new TextNote(new(240, 60), "", "Segoe UI", 18, Balloon: new(new(250, 70), false)) { Style = White }, // vide, pointe à l'intérieur
        new TextNote(new(60, 110), "court\nbien plus long", "Segoe UI", 16, Align: TextAlign.Right) { Style = Thick },
        new TextNote(new(200, 110), "Gras", "Segoe UI", 20, Bold: true) { Style = Thick },
        new TextNote(new(200, 150), "Italique", "Segoe UI", 20, Italic: true) { Style = Thick });

    static readonly CrowDocument Shadows = Document(320, 200, [.. new Annotation[]
    {
        new Arrow(new(20, 60), new(90, 20)) { Style = Thick }, new Arrow(new(20, 100), new(90, 60)) { Style = Thick with { Dash = Dash.Dashed } },
        new Shape(ShapeKind.Rectangle, new(110, 20), new(180, 70)) { Style = White }, new Shape(ShapeKind.Ellipse, new(200, 20), new(290, 70)) { Style = Filled }, // fond transparent : contour seul
        new TextNote(new(20, 110), "Texte", "Segoe UI", 24) { Style = White with { Fill = null } }, new TextNote(new(120, 110), "Fond", "Segoe UI", 24) { Style = White },
        new TextNote(new(210, 100), "Bulle", "Segoe UI", 20, Balloon: new(new(290, 180), false)) { Style = White },
        new Step(new(40, 170), 32) { Style = Thick }, new Stroke(false, [new(80, 170), new(120, 185), new(180, 165)]) { Style = Thick },
    }.Select(a => a with { Style = a.Style with { Shadow = true } })]);

    static readonly CrowDocument Zones = Document(320, 200,
        new Arrow(new(20, 30), new(300, 180)) { Style = Thick }, // au-dessus des zones malgré son rang
        PatchMask.Around(Source(320, 200), new(10, 10), Filled)!,
        PatchMask.Around(Source(320, 200), new(310, 190), Filled)! with { Style = new(Color.FromArgb(0x80, 0, 0, 0xFF), 4) },
        PatchMask.Around(Source(320, 200), new(10, 10), Filled)! with { From = new(120, 130), To = new(200, 180), Style = new(Colors.Navy, 4) }, // réduite
        new Redaction(new(250, 20), new(300, 60)) { Style = Thick });

    static readonly CrowDocument Turned = Document(320, 200, [.. new Annotation[]
    {
        new Shape(ShapeKind.Rectangle, new(20, 20), new(80, 50)) { Style = White with { Shadow = true }, Angle = 30 },
        new Shape(ShapeKind.Triangle, new(100, 20), new(150, 60)) { Style = Thick, Angle = 90 },
        new Shape(ShapeKind.Ellipse, new(170, 20), new(230, 50)) { Style = Filled, Angle = -45 },
        new TextNote(new(20, 90), "De travers", "Segoe UI", 20) { Style = White, Angle = 20 },
        Corner(new(150, 80), new(190, 110)), Corner(new(210, 80), new(290, 140)) with { Mirrored = true }, Corner(new(220, 150), new(260, 180)) with { Angle = 90 }, Corner(new(160, 130), new(180, 145)) with { Angle = 15 },
    }]);

    /// <summary>Quatre coins de couleurs différentes : chaque sens se reconnaît.</summary>
    internal static Picture Corner(Point from, Point to)
    {
        var pixels = Enumerable.Range(0, 40 * 30).Select(i => (i % 40 < 20, i / 40 < 15) switch { (true, true) => 0xFFE53935, (false, true) => 0xFF1E73E8, (true, false) => 0xFF2E9E44, _ => 0xFFFFB000u }).ToArray();
        return Picture.Of(ImageExporter.Png(BitmapSource.Create(40, 30, 96, 96, PixelFormats.Bgra32, null, pixels, 160)), from, to);
    }

    static CrowDocument Named(string name) => name switch { "rotations" => Turned, "zones" => Zones, "formes-suite" => MoreShapes, "bulles" => Bubbles, "ombres" => Shadows, "tirets" => Dashed, "fleches" => Arrows, "formes" => Shapes, "traits" => Strokes, "effets" => Effects, _ => Texts };

    /// <summary>Après un changement voulu : lancer avec CROW_REFERENCES=1, puis regarder les images modifiées.</summary>
    [Theory]
    [InlineData("fleches")]
    [InlineData("formes")]
    [InlineData("textes")]
    [InlineData("traits")]
    [InlineData("effets")]
    [InlineData("tirets")]
    [InlineData("formes-suite")]
    [InlineData("bulles")]
    [InlineData("ombres")]
    [InlineData("zones")]
    [InlineData("rotations")]
    public void Matches_the_reference_image(string name)
    {
        var image = DocumentRenderer.Flatten(Named(name), Source(320, 200));
        // Sans Segoe UI, les textes sont en Selawik : mêmes largeurs, lettres un peu différentes. Ces scènes ont leurs propres images.
        bool other = !DocumentRenderer.InstalledFonts.ContainsKey(DocumentRenderer.DefaultFont) && name is ("textes" or "traits" or "bulles" or "ombres" or "rotations");
        string path = Path.Combine(Folder(), "References", other ? "Selawik" : "", name + ".png");
        if (Environment.GetEnvironmentVariable("CROW_REFERENCES") == "1")
        {
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var f = File.Create(path);
            png.Save(f);
        }
        using var stream = File.OpenRead(path);
        var expected = Pixels(BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0]);
        var actual = Pixels(image);
        Assert.Equal(expected.Length, actual.Length);
#if WINDOWS
        // Deux niveaux de tolérance : les arrondis du lissage peuvent dépendre du processeur.
        Assert.DoesNotContain(expected.Zip(actual), p => Gap(p.First, p.Second) > 2);
#else
        // Dessinée par Skia : un bord peut être lissé autrement, pas déplacé de deux pixels (ARCH § 18.4).
        const int Width = 320;
        static bool Near(uint c, uint[] other, int at) => (from y in (int[])[-1, 0, 1] from x in (int[])[-1, 0, 1]
            let i = at + y * Width + x where i >= 0 && i < other.Length && Math.Abs(i % Width - at % Width) <= 1 select other[i]).Any(o => Gap(c, o) <= 48);
        int wrong = Enumerable.Range(0, actual.Length).Count(i => !Near(expected[i], actual, i) || !Near(actual[i], expected, i));
        Assert.True(wrong <= actual.Length / 1000, $"{name} : {wrong} pixels hors tolérance sur {actual.Length}");
#endif
    }

    static int Gap(uint a, uint b) => Enumerable.Range(0, 4).Max(i => Math.Abs((int)(a >> i * 8 & 255) - (int)(b >> i * 8 & 255)));

    static string Folder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    [Theory]
    [InlineData(96)]
    [InlineData(144)] // ppp du fichier sans effet sur la taille
    public void Image_without_annotation_is_untouched(double dpi)
    {
        var source = Source(320, 200, dpi);
        Assert.Equal(Pixels(source), Pixels(DocumentRenderer.Flatten(Document(320, 200), source)));
    }

    [Fact]
    public void Crop_cuts_the_full_image()
    {
        var full = Pixels(DocumentRenderer.Flatten(Arrows, Source(320, 200)));
        var cut = DocumentRenderer.Flatten(Arrows with { Crop = new(37, 21, 150, 90) }, Source(320, 200));
        Assert.Equal((150, 90), (cut.PixelWidth, cut.PixelHeight));
        var expected = Enumerable.Range(0, 150 * 90).Select(i => full[(i / 150 + 21) * 320 + i % 150 + 37]);
#if WINDOWS
        Assert.Equal(expected, Pixels(cut));
#else
        Assert.DoesNotContain(expected.Zip(Pixels(cut)), p => Gap(p.First, p.Second) > 24); // Skia lisse un bord un peu autrement selon la taille de la toile
#endif
    }

#if WINDOWS // surface de l'éditeur, en WPF
    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    public void Editor_at_100_percent_shows_the_exported_pixels(double scale) => Sta(() =>
    {
        var document = Shapes with { Crop = new(11, 7, 300, 180) };
        var canvas = Canvas(scale, 300, 180);
        canvas.Show(document, Source(320, 200));
        canvas.UpdateLayout();
        var shown = new RenderTargetBitmap(300, 180, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        shown.Render(canvas);
        Assert.Equal(1, canvas.Zoom);
        Assert.Equal(Pixels(DocumentRenderer.Flatten(document, Source(320, 200))), Pixels(shown));
    });

    [Fact]
    public void Zoom_and_pan() => Sta(() =>
    {
        var canvas = Canvas(1, 400, 300);
        canvas.Show(Document(1600, 600), Source(1600, 600));
        Assert.Equal(0.25, canvas.Zoom); // ajusté à la largeur
        Assert.Equal(new(0, 0), canvas.ToImage(new(0, 75))); // centré en hauteur

        var at = new Point(100, 140);
        canvas.SetZoom(0.6, at); // plus grande que la surface : elle n'est plus centrée
        var under = canvas.ToImage(at);
        for (int i = 0; i < 3; i++) canvas.SetZoom(canvas.Zoom * 1.25, at);
        Assert.True((canvas.ToImage(at) - under).Length < 3); // à l'arrondi au pixel près
        canvas.SetZoom(1.004, at);
        Assert.Equal(1, canvas.Zoom);
        canvas.SetZoom(100, at);
        Assert.Equal(EditorCanvas.MaxZoom, canvas.Zoom);

        canvas.Pan(new(1e6, 1e6)); // l'image ne quitte pas la surface
        Assert.Equal(new(0, 0), canvas.ToImage(new(0, 0)));
        canvas.Pan(new(-1e6, -1e6));
        Assert.Equal(new(1600, 600), canvas.ToImage(new(400, 300)));
        canvas.SetZoom(0, at);
        Assert.Equal(EditorCanvas.MinZoom, canvas.Zoom);
        canvas.Fit();
        Assert.Equal(0.25, canvas.Zoom);
    });

    static EditorCanvas Canvas(double scale, int width, int height)
    {
        var canvas = new EditorCanvas();
        VisualTreeHelper.SetRootDpi(canvas, new(scale, scale));
        canvas.Measure(new(width / scale, height / scale));
        canvas.Arrange(new(0, 0, width / scale, height / scale));
        return canvas;
    }

    /// <summary>NFR-09 : 100 annotations sur 3440 × 1440. Fenêtre réelle, sur l'écran principal.</summary>
    [Fact(Explicit = true)]
    public void Speed() => Sta(() =>
    {
        var random = new Random(1);
        Point P() => new(random.Next(3440), random.Next(1440));
        var styles = new[] { Thick, Thin, Clear, Filled };
        var document = Document(3440, 1440, [.. Enumerable.Range(0, 100).Select(i => (Annotation)(i % 4 == 0 ? new Arrow(P(), P()) { Style = styles[i / 4 % 4] } : new Shape((ShapeKind)(i % 4 - 1), P(), P()) { Style = styles[i / 4 % 4] }))]);
        var source = Source(3440, 1440);
        source.Freeze();

        var flat = Times(60, () => DocumentRenderer.Flatten(document, source));
        Report("export (processeur)", flat);

        var canvas = new EditorCanvas();
        var window = new Window { Content = canvas, Width = 3440, Height = 1400, Left = 0, Top = 0, WindowStyle = WindowStyle.None, ShowActivated = false };
        window.Show();
        canvas.Show(document, source);
        foreach (double zoom in new[] { 1, 0.5, 0.75, 3 })
        {
            canvas.SetZoom(zoom, new(900, 700));
            Frames(5, () => { });
            int step = 0;
            Report($"déplacement à {zoom:P0}", Frames(90, () => canvas.Pan(new(step++ % 40 < 20 ? -9 : 9, 3))));
        }
        int n = 0;
        Report("zoom continu", Frames(90, () => canvas.SetZoom(0.5 + n++ % 50 / 50.0, new(900, 700))));
        canvas.Fit();
        n = 0;
        Report("forme modifiée à chaque image", Frames(90, () => canvas.Show(document with { Items = document.Items.SetItem(50, new Shape(ShapeKind.Ellipse, new(100, 100), new(500 + n++ * 5, 900)) { Style = Filled }) }, source)));
        foreach (bool highlighter in new[] { false, true }) // T-113 : tracé en cours, allongé de 10 points par image
        {
            var session = new EditorSession(Document(3440, 1440), Thick, marker: new(Amber, 24)) { Tool = highlighter ? Tool.Highlighter : Tool.Pen };
            IEnumerable<Point> Loop(int from, int count) => Enumerable.Range(from, count).Select(i => new Point(Math.Round(1700 + 1500 * Math.Sin(i * 0.0033)), Math.Round(700 + 600 * Math.Sin(i * 0.0071))));
            session.Press(new(1700, 700), 8);
            session.MoveTo(default, false, Loop(1, 5000));
            n = 5001;
            Report($"tracé de 5 000 points, surligneur {highlighter}", Frames(60, () => { session.MoveTo(default, false, Loop(n, 10)); n += 10; canvas.Show(session.Shown, source); }));
            session.Release();
            Report($"  une fois simplifié ({((Stroke)session.Document.Items[0]).Points.Length} points)", Frames(60, () => canvas.Show(session.Shown, source)));
        }
        foreach (var kind in Enum.GetValues<EffectKind>()) // T-114 : effet redimensionné à chaque image
            foreach (var size in new[] { new Size(800, 300), new Size(3400, 1400) })
            {
                n = 0;
                Report($"{kind} {size}", Frames(60, () => canvas.Show(Document(3440, 1440, new Effect(kind, new(10, 10), new(10 + size.Width + n++ % 20, 10 + size.Height), 24) { Style = Thick }), source)));
            }
        window.Close();

        static void Report(string what, List<double> ms) { ms.Sort(); TestContext.Current.SendDiagnosticMessage($"{what} : p50 {ms[ms.Count / 2]:F1} ms, p95 {ms[(int)(ms.Count * 0.95) - 1]:F1} ms, max {ms[^1]:F1} ms"); Console.WriteLine($"{what} : p50 {ms[ms.Count / 2]:F1} ms, p95 {ms[(int)(ms.Count * 0.95) - 1]:F1} ms, max {ms[^1]:F1} ms"); }
        static List<double> Times(int count, Action act) { act(); return [.. Enumerable.Range(0, count).Select(_ => { var w = Stopwatch.StartNew(); act(); return w.Elapsed.TotalMilliseconds; })]; }
        // Du changement à la fin du rendu : MediaContext ne rend la main qu'une fois l'image précédente présentée.
        static List<double> Frames(int count, Action act)
        {
            var times = new List<double>();
            var frame = new System.Windows.Threading.DispatcherFrame();
            var last = TimeSpan.Zero;
            EventHandler tick = (_, e) =>
            {
                var now = ((RenderingEventArgs)e).RenderingTime;
                if (now == last) return; // appelé plusieurs fois par image
                if (last != TimeSpan.Zero) times.Add((now - last).TotalMilliseconds);
                last = now;
                if (times.Count >= count) frame.Continue = false; else act();
            };
            CompositionTarget.Rendering += tick;
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            CompositionTarget.Rendering -= tick;
            return times;
        }
    });

    /// <summary>Ce que l'écran montre réellement à 100 %, dessiné par la carte graphique, face à l'export.</summary>
    [Fact(Explicit = true)]
    public void On_screen_at_100_percent() => Sta(() =>
    {
        foreach (var display in Crow.Capture.Displays.All())
            foreach (var document in new[] { Document(320, 200), Arrows, Shapes })
            {
                var canvas = new EditorCanvas();
                var window = new Window { Content = canvas, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, Topmost = true, ShowInTaskbar = false };
                window.Show();
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                for (int i = 0; i < 2; i++) SetWindowPos(handle, -1, display.Bounds.X + 200, display.Bounds.Y + 200, 320, 200, 0x10);
                canvas.Show(document, Source(320, 200));
                var frame = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(400), System.Windows.Threading.DispatcherPriority.Normal, (_, _) => frame.Continue = false, window.Dispatcher);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                timer.Stop();
                using var capturer = new Crow.Capture.ScreenCapturer();
                using var desktop = capturer.Freeze([display]);
                var shown = Pixels(desktop.Crop(new(display.Bounds.X + 200, display.Bounds.Y + 200, 320, 200)));
                window.Close();
                var gaps = shown.Zip(Pixels(DocumentRenderer.Flatten(document, Source(320, 200)))).Select(p => Enumerable.Range(0, 3).Max(i => Math.Abs((int)(p.First >> i * 8 & 255) - (int)(p.Second >> i * 8 & 255)))).ToList();
                Console.WriteLine($"écran à {display.Scale:P0}, HDR {display.IsHdr}, {document.Items.Count} annotations, zoom {canvas.Zoom} : {gaps.Count(g => g > 0)} pixels différents sur {gaps.Count}, dont {gaps.Count(g => g > 16)} de plus de 16 niveaux, max {gaps.Max()}");
            }
    });

    [System.Runtime.InteropServices.DllImport("user32")]
    static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    static void Sta(Action test)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var t = new Thread(() => { try { test(); } catch (Exception e) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        error?.Throw();
    }
#endif
}
