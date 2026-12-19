using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Write;

/// <summary>Image → fichier, pixels seuls : ni vignette, ni texte, ni date. Pour sortir de CROW, l'image est toujours aplatie (WRT-06) ; l'original ne va que dans le projet.</summary>
public static class ImageExporter
{
    public static string FileName(DateTime captured) => $"CROW_{captured:yyyy-MM-dd_HHmmss}";
    public static bool IsJpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";
    public static bool IsSupported(string path) => IsJpeg(path) || Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase);

    /// <param name="image">Image figée (<see cref="Freezable.Freeze()"/>) : utilisable hors du fil d'interface.</param>
    public static byte[] Png(BitmapSource image) => Encode(new PngBitmapEncoder(), image);
    public static byte[] Jpeg(BitmapSource image, int quality) => Encode(new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) }, OnWhite(image));

    internal static byte[] Encode(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image, null, null, null)); // sans vignette, métadonnée ni profil
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Les vides entre deux écrans sont transparents ; là où la transparence n'existe pas, ils seraient noirs.</summary>
    public static BitmapSource OnWhite(BitmapSource image)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        var pixels = new uint[width * height];
        new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        for (int i = 0; i < pixels.Length; i++)
        {
            uint rest = 255 - (pixels[i] >> 24);
            if (rest > 0) pixels[i] += rest * 0x01010101; // couleurs déjà multipliées par l'opacité : aucun débordement
        }
        var opaque = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        opaque.Freeze();
        return opaque;
    }

    /// <summary>Glisse l'image vers une autre application, dans un fichier PNG provisoire.</summary>
    public static void Drag(DependencyObject from, BitmapSource image, DateTime captured)
    {
        string folder = Path.Combine(App.TempFolder, Guid.NewGuid().ToString("N")), file = Path.Combine(folder, FileName(captured) + ".png"); // un dossier par geste : le fichier précédent peut être en cours de lecture
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(file, Png(image));
        if (DragDrop.DoDragDrop(from, new DataObject(DataFormats.FileDrop, new[] { file }), DragDropEffects.Copy) == DragDropEffects.None) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Écrit à côté puis remplace : une coupure laisse l'ancien fichier ou le nouveau, jamais un fichier tronqué.</summary>
    public static void Write(string path, byte[] content)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew))
            {
                f.Write(content);
                f.Flush(flushToDisk: true);
            }
            for (int tries = 0; ; tries++)
                try { File.Move(temp, path, overwrite: true); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 10) { Thread.Sleep(20); } // lu un instant par l'historique ou un antivirus
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
