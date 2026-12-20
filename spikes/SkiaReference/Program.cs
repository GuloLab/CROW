using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Library;
using Crow.Write;
using Style = Crow.Write.Style;

// SkiaReference <dossier> : une scène par famille d'annotations, sur une image fabriquée. N'ouvre aucune fenêtre.
var thread = new Thread(() => Scenes(args[0]));
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();

static void Scenes(string folder)
{
    Directory.CreateDirectory(folder);
    Color red = C(0xFFE53935), ink = C(0xFF15181E), amber = C(0xFFFFB000), blue = C(0xFF1E73E8), white = C(0xFFFFFFFF), pale = C(0x66FFE0A0);
    var page = Page(960, 600);
    byte[] png = Png(page);
    Style line = new(red, 5), full = new(ink, 3, amber), shade = new(blue, 4, white, Shadow: true);

    var kinds = Enum.GetValues<ShapeKind>();
    Save("01-formes", [.. kinds.SelectMany((k, i) => new Annotation[]
    {
        new Shape(k, new(30 + 115 * i, 40), new(120 + 115 * i, 120)) { Style = line },
        new Shape(k, new(30 + 115 * i, 160.5), new(120 + 115 * i, 240.5)) { Style = full },
        new Shape(k, new(30 + 115 * i, 290), new(120 + 115 * i, 370)) { Style = line with { Fill = pale, Thickness = 2 }, Angle = k == ShapeKind.Line ? 0 : 25 },
    })]);
    Save("02-tirets", [.. kinds.SelectMany((k, i) => new Annotation[]
    {
        new Shape(k, new(30 + 115 * i, 40), new(120 + 115 * i, 140)) { Style = line with { Dash = Dash.Dashed } },
        new Shape(k, new(30 + 115 * i, 180), new(120 + 115 * i, 280)) { Style = line with { Dash = Dash.Dotted } },
    })]);
    Save("03-fleches", [.. Enum.GetValues<Dash>().SelectMany(d => new Annotation[]
    {
        new Arrow(new(40, 60 + 170 * (int)d), new(300, 150 + 170 * (int)d)) { Style = line with { Dash = d } },
        new Arrow(new(360, 150 + 170 * (int)d), new(620, 60 + 170 * (int)d), true) { Style = line with { Dash = d, Thickness = 9, Color = blue } },
        new Arrow(new(700, 100 + 170 * (int)d), new(900, 100 + 170 * (int)d)) { Style = line with { Dash = d, Thickness = 2, Shadow = true } },
    })]);
    const string sample = "Vérifier l'accès\nAVEC Type, Würde €";
    Save("04-textes",
        new TextNote(new(40, 30), sample, "Segoe UI", 28) { Style = new(ink, 1) },
        new TextNote(new(40, 140), sample, "Segoe UI", 28, Bold: true) { Style = new(red, 1, white) },
        new TextNote(new(40, 400), sample, "Consolas", 24, Align: TextAlign.Right) { Style = new(ink, 1, pale), Angle = 12 },
        new TextNote(new(500, 30), sample, "Georgia", 34) { Style = new(ink, 1, white, Shadow: true) },
        new TextNote(new(500, 170), sample, "Arial", 15) { Style = new(ink, 1) },
        new TextNote(new(500, 250), sample, "Times New Roman", 50, Bold: true, Italic: true) { Style = new(red, 1, Shadow: true) });
    Save("15-italique",
        new TextNote(new(40, 270), sample, "Segoe UI", 28, Italic: true, Align: TextAlign.Center) { Style = new(blue, 1, blue) });
    Save("05-bulles",
        new TextNote(new(80, 60), "Ici", "Segoe UI", 30, Balloon: new(new(300, 220), false)) { Style = full },
        new TextNote(new(420, 60), "Cliquez sur\nEnregistrer", "Segoe UI", 30, Align: TextAlign.Center, Balloon: new(new(400, 300), true)) { Style = shade },
        new TextNote(new(120, 380), "Sans fond", "Segoe UI", 40, Balloon: new(new(60, 320), false)) { Style = line });
    var wave = Enumerable.Range(0, 60).Select(i => new Point(40 + i * 6, 120 + 60 * Math.Sin(i / 6.0))).ToImmutableArray();
    Save("06-dessin",
        new Stroke(false, wave) { Style = line },
        new Stroke(false, [.. wave.Select(p => p + new Vector(450, 0))]) { Style = line with { Dash = Dash.Dashed, Shadow = true } },
        new Stroke(true, [new(40, 300), new(400, 300), new(60, 320), new(380, 280)]) { Style = new(amber, 24) },
        new Stroke(false, [new(500, 320)]) { Style = line with { Thickness = 18 } });
    Save("07-etapes", [.. Enumerable.Range(0, 12).Select(i => new Step(new(60 + 75 * i, 100), 24 + 4 * i) { Style = new(i % 2 == 0 ? red : amber, 1, Shadow: i > 5) }),
        .. Enum.GetValues<StampKind>().Select((k, i) => new Stamp(k, new(30 + 115 * i, 250), new(120 + 115 * i, 340)) { Style = new(i % 2 == 0 ? blue : amber, 1, Shadow: i % 3 == 0), Angle = i > 4 ? 15 : 0 })]);
    Save("08-effets",
        new Effect(EffectKind.Blur, new(40, 40), new(400, 240), 16) { Style = line },
        new Effect(EffectKind.Pixelate, new(450, 40), new(900, 240), 14) { Style = line },
        new Redaction(new(100.4, 100.4), new(240.6, 140.6)) { Style = new(ink, 0) },
        new Redaction(new(60, 400), new(500, 440)) { Style = new(C(0x00000000), 0) });
    Save("09-projecteur",
        new Effect(EffectKind.Spotlight, new(100, 100), new(400, 300), 60) { Style = line },
        new Effect(EffectKind.Spotlight, new(350, 200), new(700, 400), 60) { Style = line });
    Save("10-loupes",
        new Redaction(new(150, 150), new(230, 180)) { Style = new(ink, 0) },
        Lens.Over(new(180, 120), new(280, 220), 2, new(amber, 5)),
        new Lens(new(550, 150), new(850, 450), new(420, 480), 3) { Style = new(red, 5, Shadow: true) });
    byte[] added = Png(Page(200, 120)), dot = Png(Page(32, 32)), mask = Mask(120, 80);
    Save("11-images",
        Picture.Of(added, new(40, 40), new(240, 160)),
        Picture.Of(added, new(300, 40), new(620, 232)) with { Mirrored = true },
        Picture.Of(added, new(680, 60), new(860, 168)) with { Angle = 20 },
        new Pointer(new(100, 300), new(132, 332), dot) { Style = line },
        new Patch(new(300, 300), new(420, 380), mask) { Style = new(amber, 0) });
    SaveAs("12-cadre", d => d with { Crop = new(40, 30, 700, 400), Finish = new(12, ink, true, 1) }, page, png, [new Arrow(new(100, 100), new(300, 200)) { Style = line }]);
    SaveAs("13-reduite", d => d with { Finish = new(0, ink, false, 0.5) }, page, png, [new TextNote(new(80, 60), sample, "Segoe UI", 40) { Style = new(red, 1) }]);
    SaveAs("14-tournee", d => d with { Source = d.Source with { Width = 600, Height = 900, Turns = 1, Mirrored = true, Cuts = [new(true, 200, 60)] }, Crop = new(0, 0, 600, 900) }, page, png, [new Redaction(new(50, 60), new(300, 100)) { Style = new(ink, 0) }]);

    void Save(string name, params ReadOnlySpan<Annotation> items) => SaveAs(name, d => d, page, png, [.. items]);
    void SaveAs(string name, Func<CrowDocument, CrowDocument> change, BitmapSource image, byte[] file, ImmutableList<Annotation> items)
    {
        var document = change(CrowDocument.Of(image, new(2026, 12, 20)) with { Items = items });
        string path = Path.Combine(folder, name);
        CrowFile.Write(path + ".crow", document, image, file);
        File.WriteAllBytes(path + ".wpf.png", Png(DocumentRenderer.Final(document, image)));
    }
}

static Color C(uint c) => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
static byte[] Png(BitmapSource image) => ImageExporter.Png(image);

// Blocs, dégradé et damier : des bords nets, et de quoi voir un décalage d'un pixel.
static BitmapSource Page(int width, int height)
{
    var p = new uint[width * height];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            uint g = (uint)(235 + 20 * x / width);
            p[y * width + x] = 0xFF000000 | g << 16 | g << 8 | 0xF8;
            if (y % 60 is > 20 and < 32 && x % 160 is > 20 and < 120 && (x / 3 + y / 5) % 3 != 0) p[y * width + x] = 0xFF3A4250; // lignes d'écriture
            if (x > width * 3 / 4 && y > height * 3 / 4) p[y * width + x] = (x + y) % 2 == 0 ? 0xFF1E73E8 : 0xFFFFFFFF;
        }
    var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, p, width * 4);
    image.Freeze();
    return image;
}

static byte[] Mask(int width, int height)
{
    var p = new byte[width * height];
    for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) p[y * width + x] = (byte)(Math.Pow(x - width / 2, 2) / 3600 + Math.Pow(y - height / 2, 2) / 1600 < 1 ? 255 : 0);
    return Png(new FormatConvertedBitmap(BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, p, width), PixelFormats.BlackWhite, null, 0));
}
