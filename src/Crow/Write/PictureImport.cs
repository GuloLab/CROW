using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Crow.Write;

/// <summary>Image venue d'ailleurs → PNG du projet : pixels seuls, sans le lieu ni l'appareil d'une photo.</summary>
static class PictureImport
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp"];
    /// <summary>Une photo de 48 mégapixels n'apporte rien de plus, posée sur une capture.</summary>
    const int MaxSide = 4096;
    /// <summary>Pour une image qui devient elle-même une capture.</summary>
    internal const int Whole = 32768;

    /// <exception cref="InvalidDataException">Illisible ou démesurée.</exception>
    /// <exception cref="IOException">Absente ou tenue par un autre programme.</exception>
    public static byte[] FromFile(string path) => ImageExporter.Png(Open(path));
    internal static BitmapSource Open(string path, int maxSide = MaxSide) { using var file = File.OpenRead(path); return Read(file, maxSide); }

#if WINDOWS // le reste de ce fichier sert aussi à src/Crow.Core
    /// <summary>Image du presse-papiers, depuis le fil d'interface. Null s'il n'en contient pas.</summary>
    public static BitmapSource? FromClipboard(int maxSide = MaxSide)
    {
        if (Clipboard.GetDataObject() is not { } data) return null;
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream png) return Read(png, maxSide); // le seul qui garde la transparence
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.FirstOrDefault(IsPicture) is { } path) return Open(path, maxSide);
        return Clipboard.ContainsImage() && Clipboard.GetImage() is { } image ? Fitted(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0), 0, maxSide) : null; // son opacité est souvent à zéro par erreur
    }
#endif

    public static bool IsPicture(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    internal static BitmapSource Read(Stream stream, int maxSide = MaxSide)
    {
        try
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > Library.CrowFile.MaxPixels) throw new InvalidDataException("Image trop grande."); // avant de décoder
            return Fitted(frame, TurnsOf(frame), maxSide);
        }
        catch (Exception e) when (e is not IOException) { throw new InvalidDataException("Image illisible.", e); } // WPF lève des exceptions très diverses
    }

    static BitmapSource Fitted(BitmapSource image, int turns, int maxSide)
    {
        double scale = Math.Min(1, (double)maxSide / Math.Max(image.PixelWidth, image.PixelHeight));
        if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(Math.Max(scale, 1.0 / image.PixelWidth), Math.Max(scale, 1.0 / image.PixelHeight)));
        return DocumentRenderer.Turned(new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0), turns, mirrored: false);
    }

    /// <summary>Un téléphone enregistre ses photos couchées et note ici comment les redresser.</summary>
    static int TurnsOf(BitmapFrame frame)
    {
        try { return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") switch { (ushort)6 => 1, (ushort)3 => 2, (ushort)8 => 3, _ => 0 }; }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException) { return 0; } // format sans métadonnées
    }
}
