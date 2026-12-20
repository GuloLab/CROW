using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Crow.Write;

/// <summary>Image → fichier, pixels seuls : ni vignette, ni texte, ni date. Pour sortir de CROW, l'image est toujours aplatie (WRT-06) ; l'original ne va que dans le projet.</summary>
public static class ImageExporter
{
    public static string FileName(DateTime captured) => $"CROW_{captured:yyyy-MM-dd_HHmmss}";
    public static bool IsJpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";
    public static readonly string[] Formats = [".png", ".jpg", ".webp", ".pdf"]; // ordre du filtre de « Enregistrer »
    public static bool IsSupported(string path) => IsJpeg(path) || Formats.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Au format que demande l'extension.</summary>
    /// <param name="quality">Pour un JPG, de 1 à 100.</param>
    public static byte[] For(string path, BitmapSource image, int quality) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => Jpeg(image, quality), ".webp" => Webp(image), ".pdf" => Pdf([image]), _ => Png(image),
    };

    /// <param name="image">Image figée (<see cref="Freezable.Freeze()"/>) : utilisable hors du fil d'interface.</param>
    public static byte[] Png(BitmapSource image) => Encode(new PngBitmapEncoder(), image);
    public static byte[] Jpeg(BitmapSource image, int quality) => Encode(new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) }, OnWhite(image));

    /// <summary>Sans perte : les images qui en admettent ont le JPG.</summary>
    /// <exception cref="InvalidDataException">Plus de 16 383 pixels de côté, limite du format.</exception>
    public static byte[] Webp(BitmapSource image)
    {
        using var skia = Skia(image);
        using var pixels = skia.PeekPixels();
        using var data = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 60)) ?? throw new InvalidDataException("Image trop grande pour le WebP.");
        return data.ToArray();
    }

    /// <summary>Une page par image, à sa taille, sans perte.</summary>
    public static byte[] Pdf(IEnumerable<BitmapSource> images)
    {
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream))
        {
            foreach (var image in images)
            {
                float scale = Math.Min(0.75f, 14400f / Math.Max(image.PixelWidth, image.PixelHeight)); // 96 pixels par pouce ; une page ne dépasse pas 200 pouces
                using var skia = Skia(OnWhite(image));
                using var page = document.BeginPage(image.PixelWidth * scale, image.PixelHeight * scale);
                page.Scale(scale);
                page.DrawImage(skia, 0, 0, SKSamplingOptions.Default);
                document.EndPage();
            }
            document.Close();
        }
        return stream.ToArray();
    }

    static SKImage Skia(BitmapSource image)
    {
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, stride, 0);
        return SKImage.FromPixelCopy(new SKImageInfo(image.PixelWidth, image.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul), pixels, stride);
    }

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

#if WINDOWS // le reste de ce fichier sert aussi à src/Crow.Core
    /// <summary>Glisse l'image vers une autre application, dans un fichier PNG provisoire.</summary>
    public static void Drag(DependencyObject from, BitmapSource image, DateTime captured)
    {
        string folder = Path.Combine(App.TempFolder, Guid.NewGuid().ToString("N")), file = Path.Combine(folder, FileName(captured) + ".png"); // un dossier par geste : le fichier précédent peut être en cours de lecture
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(file, Png(image));
        if (DragDrop.DoDragDrop(from, new DataObject(DataFormats.FileDrop, new[] { file }), DragDropEffects.Copy) == DragDropEffects.None) Directory.Delete(folder, recursive: true);
    }
#endif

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
