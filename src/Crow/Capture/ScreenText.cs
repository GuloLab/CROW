using System.Windows.Media;
using System.Windows.Media.Imaging;
#if WINDOWS
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
#endif

namespace Crow.Capture;

/// <summary>Texte d'une image, lu sur ce poste par Windows, ou par Tesseract sous Linux (src/Crow.Core/Capture) : rien n'est envoyé (CAP-19).</summary>
public static partial class ScreenText
{
    const int MaxBand = 2400; // une longue page est lue par bandes
    const int Overlap = 60; // une ligne coupée par le bas d'une bande est entière dans la suivante

    /// <returns>Une ligne par ligne lue, vide s'il n'y a pas de texte ; null si rien sur ce poste ne sait lire.</returns>
    public static async Task<string?> Read(BitmapSource image) =>
        await Lines(image) is { } lines ? string.Join(Environment.NewLine, lines.Select(l => string.Join(" ", l.Select(w => w.Text)))) : null;

    /// <summary>Mots, ligne par ligne, de haut en bas.</summary>
    public static async Task<List<List<TextWord>>?> Lines(BitmapSource image)
    {
        if (Engine() is not var (read, largest)) return null;
        var all = new List<List<TextWord>>();
        // Le texte d'écran est petit pour ces moteurs, faits pour des photos ou du papier : agrandi deux fois, il est bien mieux lu.
        double scale = Math.Min(2, Math.Min(largest / image.PixelWidth, largest / MaxBand));
        for (int top = 0; ; top += MaxBand - Overlap)
        {
            int height = Math.Min(MaxBand, image.PixelHeight - top);
            bool last = top + height == image.PixelHeight;
            foreach (var line in await Task.Run(() => read(Large(image, top, height, scale))))
            {
                List<TextWord> words = [.. line.Select(w => new TextWord(w.Text, new(w.Place.X / scale, w.Place.Y / scale + top, w.Place.Width / scale, w.Place.Height / scale)))];
                double middle = words.Average(w => w.Place.Y + w.Place.Height / 2) - top; // dans le recouvrement, chaque ligne est rendue par une seule bande
                if ((top == 0 || middle >= Overlap / 2) && (last || middle < MaxBand - Overlap / 2)) all.Add(words);
            }
            if (last) return all;
        }
    }

    static BitmapSource Large(BitmapSource image, int top, int height, double scale)
    {
        var band = new CroppedBitmap(image, new(0, top, image.PixelWidth, height));
        return new TransformedBitmap(new FormatConvertedBitmap(Write.ImageExporter.OnWhite(band), PixelFormats.Bgra32, null, 0), new ScaleTransform(scale, scale));
    }

#if WINDOWS
    /// <returns>Lit une image, et le plus grand côté qu'il accepte ; null si Windows n'a aucune langue pour lire.</returns>
    static (Func<BitmapSource, Task<List<List<TextWord>>>> Read, double Largest)? Engine() => OcrEngine.TryCreateFromUserProfileLanguages() is not { } engine ? null : (async large =>
    {
        var pixels = new byte[large.PixelWidth * large.PixelHeight * 4];
        large.CopyPixels(pixels, large.PixelWidth * 4, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, large.PixelWidth, large.PixelHeight, BitmapAlphaMode.Ignore);
        return [.. (await engine.RecognizeAsync(bitmap)).Lines.Select(l => l.Words.Select(w => new TextWord(w.Text, new(w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height))).ToList())];
    }, OcrEngine.MaxImageDimension);

    /// <summary>Ce qu'il faut faire quand rien ne sait lire.</summary>
    internal static string Missing => Resources.Strings.TextFailedText;
#endif
}
