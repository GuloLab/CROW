using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class ExportTests
{
    const int W = 160, H = 90;
    static readonly Style Red = new(Color.FromRgb(0xE5, 0x39, 0x35), 5);
    static readonly Redaction Mask = new(new(20.5, 10.5), new(120, 60)) { Style = Red };

    /// <summary>Bruit, avec un motif reconnaissable sous le masque.</summary>
    static BitmapSource Source(int seed, bool holes = false)
    {
        var random = new Random(1);
        var secret = new Random(seed);
        var p = new uint[W * H];
        for (int i = 0; i < p.Length; i++)
        {
            bool hidden = i % W is >= 20 and < 120 && i / W is >= 10 and < 60;
            uint noise = (uint)random.Next(0x1000000);
            p[i] = holes && i % W >= 130 ? 0 : 0xFF000000 | (hidden ? (uint)secret.Next(0x1000000) : noise);
        }
#if WINDOWS
        // Image venue d'un fichier bavard : rien de tout cela ne doit sortir.
        var metadata = new BitmapMetadata("png");
        metadata.SetQuery("/tEXt/{str=Comment}", "SECRET");
        var raw = BitmapSource.Create(W, H, 144, 144, PixelFormats.Bgra32, null, p, W * 4);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(raw, raw, metadata, null) } };
        var file = new MemoryStream();
        png.Save(file);
        Assert.Contains("SECRET", Encoding.Latin1.GetString(file.ToArray()));
        file.Position = 0;
        return BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
#else
        return BitmapSource.Create(W, H, 144, 144, PixelFormats.Bgra32, null, p, W * 4);
#endif
    }

    static BitmapSource Flat(BitmapSource source, params Annotation[] items) => DocumentRenderer.Flatten(new(new("", W, H), new(0, 0, W, H), [.. items]), source);

    static uint[] Pixels(BitmapSource image)
    {
        var p = new uint[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(p, image.PixelWidth * 4, 0);
        return p;
    }

    static BitmapSource Read(byte[] file) => BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];

    [Fact]
    public void Png_holds_pixels_only()
    {
        var png = ImageExporter.Png(Flat(Source(1), Mask));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        var chunks = new List<string>();
        int at = 8;
        while (at < png.Length)
        {
            chunks.Add(Encoding.ASCII.GetString(png, at + 4, 4));
            at += 12 + BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
        }
        Assert.Equal(png.Length, at); // rien après la fin
        Assert.Equal("IEND", chunks[^1]);
        Assert.Empty(chunks.Except(["IHDR", "sRGB", "gAMA", "cHRM", "sBIT", "pHYs", "IDAT", "IEND"]));
    }

    [Fact]
    public void Jpeg_holds_pixels_only()
    {
        var jpg = ImageExporter.Jpeg(Flat(Source(1), Mask), 90);
        Assert.Equal([0xFF, 0xD8], jpg[..2]);
        var segments = new List<byte>();
        int at = 2;
        while (jpg[at + 1] != 0xDA) // jusqu'aux pixels
        {
            Assert.Equal(0xFF, jpg[at]);
            segments.Add(jpg[at + 1]);
            if (jpg[at + 1] == 0xE0) Assert.Equal((16, "JFIF\0", 0, 0), (BinaryPrimitives.ReadUInt16BigEndian(jpg.AsSpan(at + 2)), Encoding.ASCII.GetString(jpg, at + 4, 5), jpg[at + 16], jpg[at + 17])); // sans vignette
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpg.AsSpan(at + 2));
        }
        Assert.Empty(segments.Except(new byte[] { 0xE0, 0xDB, 0xC0, 0xC4, 0xDD })); // JFIF, tables, dimensions
        int end = jpg.AsSpan(at).IndexOf([(byte)0xFF, (byte)0xD9]);
        Assert.Equal(jpg.Length, at + end + 2); // rien après la fin
    }

    [Fact]
    public void Png_read_back_equals_the_render()
    {
        var flat = Flat(Source(1, holes: true), new Arrow(new(5, 5), new(150, 80)) { Style = Red }, Mask);
        Assert.Equal(Pixels(flat), Pixels(Read(ImageExporter.Png(flat))));
    }

    /// <summary>Deux captures qui ne diffèrent que sous le masque donnent des fichiers identiques : l'original n'y est donc pas.</summary>
    [Fact]
    public void Nothing_of_the_hidden_original_is_written()
    {
        BitmapSource one = Flat(Source(1), Mask), two = Flat(Source(2), Mask);
        Assert.NotEqual(ImageExporter.Png(Flat(Source(1))), ImageExporter.Png(Flat(Source(2))));
        Assert.Equal(ImageExporter.Png(one), ImageExporter.Png(two));
        Assert.Equal(ImageExporter.Jpeg(one, 90), ImageExporter.Jpeg(two, 90));
        Assert.Equal(Pixels(ImageExporter.OnWhite(one)), Pixels(ImageExporter.OnWhite(two)));
    }

    [Fact]
    public void Jpeg_quality_counts_and_holes_become_white()
    {
        var flat = Flat(Source(1, holes: true));
        Assert.True(ImageExporter.Jpeg(flat, 60).Length < ImageExporter.Jpeg(flat, 95).Length * 0.7);
        var pixels = Pixels(Read(ImageExporter.Jpeg(flat, 95)));
        Assert.All(Enumerable.Range(0, H), y => Assert.Equal(0xFFFFFFFF, pixels[y * W + 155]));
    }

#if WINDOWS
    [Fact]
    public void Clipboard_offers_png_and_image_but_no_cloud()
    {
        var flat = Flat(Source(1), Mask);
        var data = ClipboardWriter.Data(ImageExporter.Png(flat), ClipboardWriter.Dib(flat));
        Assert.Equal(Pixels(flat), Pixels(Read(((MemoryStream)data.GetData("PNG")!).ToArray())));
        Assert.Equal(new byte[4], ((MemoryStream)data.GetData("CanUploadToCloudClipboard")!).ToArray());
        // L'image standard : en-tête de 40 octets, 32 bits par pixel, lignes de bas en haut. Windows en tire les autres formats.
        byte[] dib = ((MemoryStream)data.GetData(DataFormats.Dib, autoConvert: false)!).ToArray();
        Assert.Equal((40, W, H, 32, 0), (BitConverter.ToInt32(dib, 0), BitConverter.ToInt32(dib, 4), BitConverter.ToInt32(dib, 8), BitConverter.ToInt16(dib, 14), BitConverter.ToInt32(dib, 16)));
        var expected = Pixels(ImageExporter.OnWhite(flat));
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) Assert.Equal(expected[y * W + x] & 0xFFFFFF, BitConverter.ToUInt32(dib, 40 + ((H - 1 - y) * W + x) * 4) & 0xFFFFFF);
    }
#endif

    [Fact]
    public void File_is_replaced_whole_or_left_alone()
    {
        string folder = Directory.CreateTempSubdirectory("crow-").FullName, path = Path.Combine(folder, ImageExporter.FileName(new(2026, 12, 19, 8, 5, 9)) + ".png");
        try
        {
            Assert.Equal("CROW_2026-12-19_080509.png", Path.GetFileName(path));
            ImageExporter.Write(path, [1]);
            ImageExporter.Write(path, [2, 3]);
            if (OperatingSystem.IsWindows()) // ailleurs, lire un fichier n'empêche pas de le remplacer
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // ouvert ailleurs
                Assert.ThrowsAny<Exception>(() => ImageExporter.Write(path, [4]));
            Assert.Equal([2, 3], File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(folder)); // aucun reste
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Theory]
    [InlineData("a.PNG", true, false)]
    [InlineData("a.jpeg", true, true)]
    [InlineData("a.JPG", true, true)]
    [InlineData("a.png.bmp", false, false)]
    [InlineData("a", false, false)]
    public void Format_follows_the_name(string name, bool supported, bool jpeg) => Assert.Equal((supported, jpeg), (ImageExporter.IsSupported(name), ImageExporter.IsJpeg(name)));
}
