using System.IO.Compression;
using Crow.Write;
using SkiaSharp;

// Skia <dossier> : dessine chaque .crow sans WPF, puis le compare à l'image .wpf.png posée à côté par SkiaReference.
const int Tolerance = 48; // écart admis sur une couleur, au pixel près ou sur un de ses huit voisins
const double Allowed = 0.1; // pour cent de pixels hors tolérance
Console.OutputEncoding = System.Text.Encoding.UTF8;
string folder = args[0];
bool good = true;
Console.WriteLine($"{"scène",-14}{"identiques",12}{"écart > 8",12}{"hors tol.",12}{"ms",6}");
foreach (string file in Directory.GetFiles(folder, "*.crow").Order())
{
    using var zip = ZipFile.OpenRead(file);
    byte[] json = Bytes("document.json");
    var read = DocumentJson.Read(json);
    if (!DocumentJson.Write(read).AsSpan().SequenceEqual(json)) { good = false; Console.WriteLine($"{Path.GetFileName(file)} : réécrit, le document change"); }
    var document = read with { Items = [.. read.Items.Select(i => i is Picture p ? p with { Png = Bytes($"images/{p.Sha256}.png") } : i)] };
    using var source = SKBitmap.Decode(Bytes($"images/{document.Source.Sha256}.png"));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    using var image = DocumentRenderer.Final(document, source);
    long ms = watch.ElapsedMilliseconds;
    string name = Path.ChangeExtension(file, null);
    using (var to = File.Create(name + ".skia.png")) image.Encode(to, SKEncodedImageFormat.Png, 100);
    if (!File.Exists(name + ".wpf.png")) { Console.WriteLine($"{Path.GetFileName(name),-14} dessinée, sans référence"); continue; }
    using var reference = SKBitmap.Decode(name + ".wpf.png");
    if ((reference.Width, reference.Height) != (image.Width, image.Height)) { good = false; Console.WriteLine($"{Path.GetFileName(name)} : tailles différentes"); continue; }

    var (a, b) = (reference.Pixels, image.Pixels);
    int w = image.Width, h = image.Height, same = 0, off = 0, bad = 0;
    var map = new SKColor[a.Length];
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x, gap = Gap(a[i], b[i]);
            if (gap == 0) same++;
            if (gap > 8) off++;
            bool wrong = gap > Tolerance && (!Near(a[i], b, x, y) || !Near(b[i], a, x, y));
            if (wrong) bad++;
            map[i] = wrong ? SKColors.Red : gap > 8 ? new SKColor(255, 176, 0) : new SKColor((byte)(230 + a[i].Red / 10), (byte)(230 + a[i].Green / 10), (byte)(230 + a[i].Blue / 10));
        }
    using (var diff = new SKBitmap(w, h) { Pixels = map }) using (var to = File.Create(name + ".ecart.png")) diff.Encode(to, SKEncodedImageFormat.Png, 100);
    good &= 100.0 * bad / a.Length <= Allowed;
    Console.WriteLine($"{Path.GetFileName(name),-14}{100.0 * same / a.Length,11:F2}%{100.0 * off / a.Length,11:F3}%{100.0 * bad / a.Length,11:F4}%{ms,6}");

    bool Near(SKColor c, SKColor[] other, int x, int y)
    {
        for (int v = Math.Max(0, y - 1); v <= Math.Min(h - 1, y + 1); v++)
            for (int u = Math.Max(0, x - 1); u <= Math.Min(w - 1, x + 1); u++) if (Gap(c, other[v * w + u]) <= Tolerance) return true;
        return false;
    }

    byte[] Bytes(string entry) { using var s = zip.GetEntry(entry)!.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
}
Console.WriteLine(good ? "RÉUSSI" : "ÉCHEC");
return good ? 0 : 1;

static int Gap(SKColor a, SKColor b) => Math.Max(Math.Max(Math.Abs(a.Red - b.Red), Math.Abs(a.Green - b.Green)), Math.Max(Math.Abs(a.Blue - b.Blue), Math.Abs(a.Alpha - b.Alpha)));
