using System.Windows.Media.Imaging;
using Crow.Library;
using Crow.Write;

// Reference dessine <dossier> : écrit à côté de chaque .crow l'image qu'en tire Crow.Core.
// Reference relit <dossier>   : ouvre chaque .crow écrit par Rust et compare document et image à ceux du même nom dans <dossier>/..
string folder = args[1];
int wrong = 0;
foreach (string path in Directory.GetFiles(folder, "*.crow").Order())
{
    string name = Path.GetFileNameWithoutExtension(path);
    try
    {
        var project = CrowFile.Read(path);
        if (args[0] == "dessine") { File.WriteAllBytes(Path.ChangeExtension(path, ".core.png"), ImageExporter.Png(DocumentRenderer.Final(project.Document, project.Image))); continue; }
        var original = CrowFile.Read(Path.Combine(folder, "..", name + ".crow"));
        bool same = DocumentJson.Write(project.Document).AsSpan().SequenceEqual(DocumentJson.Write(original.Document)) && Pixels(DocumentRenderer.Final(project.Document, project.Image)).AsSpan().SequenceEqual(Pixels(DocumentRenderer.Final(original.Document, original.Image))) && CrowFile.Preview(path) is not null;
        Console.WriteLine($"{name} : {(same ? "identique" : "DIFFÉRENT")}");
        if (!same) wrong++;
    }
    catch (Exception e) { Console.WriteLine($"{name} : REFUSÉ, {e.GetType().Name} {e.Message}"); wrong++; }
}
return wrong;

static byte[] Pixels(BitmapSource image) { var p = new byte[image.PixelWidth * image.PixelHeight * 4]; new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(p, image.PixelWidth * 4, 0); return p; }
