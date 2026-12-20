using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Write;

namespace Crow.Library;

/// <param name="Png">Fichier de l'image d'origine, s'il existe déjà.</param>
public sealed record Project(CrowDocument Document, BitmapSource Image, byte[]? Png);

/// <summary>Projet .crow (ARCH § 9.1). Il peut venir d'ailleurs : seules les entrées attendues sont lues, en mémoire et avec des limites.</summary>
public static class CrowFile
{
    const int MaxDocument = 50 << 20, MaxImage = 1 << 30, MaxPreview = 4 << 20, PreviewSide = 320;
    /// <summary>De l'image d'origine, et de toutes les images ajoutées réunies.</summary>
    internal const int MaxPixels = 200_000_000;
    internal const int MaxSide = 32768;

    /// <param name="png">Image d'origine : elle contient ce que les masques cachent.</param>
    public static void Write(string path, CrowDocument document, BitmapSource image, byte[] png)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(png));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "document.json", DocumentJson.Write(document with { Source = document.Source with { Sha256 = hash } }), CompressionLevel.Fastest);
            Add(zip, $"images/{hash}.png", png, CompressionLevel.NoCompression);
            foreach (var picture in document.Items.OfType<Picture>().DistinctBy(p => p.Sha256).Where(p => p.Sha256 != hash)) Add(zip, $"images/{picture.Sha256}.png", picture.Png, CompressionLevel.NoCompression);
            // Aplatie en taille réelle avant d'être réduite : rien ne filtre au bord d'un masque.
            Add(zip, "preview.png", ImageExporter.Png(Reduced(DocumentRenderer.Final(document, image))), CompressionLevel.NoCompression);
        }
        ImageExporter.Write(path, stream.ToArray());
    }

    static void Add(ZipArchive zip, string name, byte[] content, CompressionLevel level)
    {
        using var entry = zip.CreateEntry(name, level).Open();
        entry.Write(content);
    }

    static BitmapSource Reduced(BitmapSource image)
    {
        double scale = Math.Min(1, (double)PreviewSide / Math.Max(image.PixelWidth, image.PixelHeight));
        var small = new TransformedBitmap(image, new ScaleTransform(Math.Max(scale, 1.0 / image.PixelWidth), Math.Max(scale, 1.0 / image.PixelHeight)));
        small.Freeze();
        return small;
    }

    /// <exception cref="NotSupportedException">Écrit par une version plus récente de CROW.</exception>
    /// <exception cref="InvalidDataException">Contenu illisible ou incohérent.</exception>
    /// <exception cref="IOException">Fichier absent ou tenu par un autre programme.</exception>
    public static Project Read(string path) => Read(path, MaxImage);

    /// <param name="maxAdded">Octets de toutes les images ajoutées réunies : un pixel peut en cacher un milliard.</param>
    internal static Project Read(string path, int maxAdded)
    {
        using var file = File.OpenRead(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var document = DocumentJson.Read(Entry(zip, "document.json", MaxDocument));
        byte[] png = ImageEntry(zip, document.Source.Sha256, MaxImage);
        var image = Decode(png, MaxSide, MaxPixels);
        var (width, height) = document.Source.Uncut;
        if ((image.PixelWidth, image.PixelHeight) != (document.Source.Turns % 2 == 1 ? (height, width) : (width, height))) throw new InvalidDataException("Dimensions incohérentes.");

        var pictures = new Dictionary<string, byte[]> { [document.Source.Sha256] = png }; // une même image ajoutée dix fois n'est lue qu'une
        long pixels = 0;
        var items = document.Items;
        foreach (var (i, picture) in document.Items.Index().Where(a => a.Item is Picture).Select(a => (a.Index, (Picture)a.Item)))
        {
            bool known = pictures.TryGetValue(picture.Sha256, out var content);
            var full = picture with { Png = content ?? (pictures[picture.Sha256] = ImageEntry(zip, picture.Sha256, maxAdded)) };
            if (!known) maxAdded -= full.Png.Length;
            if (!known && (pixels += PixelsOf(full)) > MaxPixels) throw new InvalidDataException("Trop d'images.");
            items = items.SetItem(i, full);
        }
        return new(document with { Items = items }, image, png);
    }

    /// <summary>Document seul, sans ses images. Lève les mêmes exceptions que <see cref="Read"/>.</summary>
    internal static CrowDocument Document(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        return DocumentJson.Read(Entry(zip, "document.json", MaxDocument));
    }

    internal static long PixelsOf(Picture p) => DocumentRenderer.ImageOf(p) is var image ? (long)image.PixelWidth * image.PixelHeight : 0;

    static byte[] ImageEntry(ZipArchive zip, string hash, int max)
    {
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower)) throw new InvalidDataException("Empreinte invalide.");
        byte[] png = Entry(zip, $"images/{hash}.png", max);
        return Convert.ToHexStringLower(SHA256.HashData(png)) == hash ? png : throw new InvalidDataException("Image modifiée.");
    }

    /// <summary>Vignette, ou null si elle est illisible.</summary>
    public static BitmapSource? Preview(string path) => Preview(path, out _);

    /// <param name="size">Taille de l'image finale ; vide s'il est illisible.</param>
    public static BitmapSource? Preview(string path, out PixelRect size)
    {
        size = default;
        try
        {
            byte[] preview, document;
            using (var file = File.OpenRead(path)) // refermé avant de décoder : l'éditeur ne peut pas enregistrer entre-temps
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                (preview, document) = (Entry(zip, "preview.png", MaxPreview), Entry(zip, "document.json", MaxDocument));
            var image = Decode(preview, PreviewSide, PreviewSide * PreviewSide);
            try { var (width, height) = DocumentRenderer.SizeOf(DocumentJson.Read(document)); size = new(0, 0, width, height); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException) { } // la vignette, elle, est bonne
            return image;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    static byte[] Entry(ZipArchive zip, string name, int max)
    {
        try
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"{name} absent.");
            using var from = entry.Open();
            using var to = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = from.Read(buffer)) > 0;) // la taille annoncée peut mentir
            {
                if (to.Length + n > max) throw new InvalidDataException($"{name} trop gros.");
                to.Write(buffer, 0, n);
            }
            return to.ToArray();
        }
        catch (NotSupportedException e) { throw new InvalidDataException("Compression inconnue.", e); } // à ne pas confondre avec une version plus récente
    }

    /// <summary>Dimensions lues dans l'en-tête avant de décoder : quelques octets peuvent annoncer une image de plusieurs gigaoctets.</summary>
    internal static BitmapSource Decode(byte[] png, int maxSide, int maxPixels)
    {
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw new InvalidDataException("Image illisible.");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)), height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));
        if (width == 0 || height == 0 || width > maxSide || height > maxSide || (long)width * height > maxPixels) throw new InvalidDataException("Image trop grande.");
        try { return new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0]; }
        catch (Exception e) { throw new InvalidDataException("Image illisible.", e); } // WPF lève des exceptions très diverses
    }
}
