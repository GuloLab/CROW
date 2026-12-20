using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Crow.Capture;

/// <param name="Place">En pixels de l'image.</param>
public sealed record TextWord(string Text, Rect Place);

/// <summary>Texte d'une image, lu par Windows sur ce poste : rien n'est envoyé (CAP-19).</summary>
public static class ScreenText
{
    const int MaxBand = 2400; // une longue page est lue par bandes
    const int Overlap = 60; // une ligne coupée par le bas d'une bande est entière dans la suivante

    /// <returns>Une ligne par ligne lue, vide s'il n'y a pas de texte ; null si Windows n'a aucune langue pour lire.</returns>
    public static async Task<string?> Read(BitmapSource image) =>
        await Lines(image) is { } lines ? string.Join(Environment.NewLine, lines.Select(l => string.Join(" ", l.Select(w => w.Text)))) : null;

    /// <summary>Mots, ligne par ligne, de haut en bas.</summary>
    public static async Task<List<List<TextWord>>?> Lines(BitmapSource image)
    {
        if (OcrEngine.TryCreateFromUserProfileLanguages() is not { } engine) return null;
        var all = new List<List<TextWord>>();
        // Le texte d'écran est petit pour ce moteur, fait pour des photos : agrandi deux fois, il est bien mieux lu.
        double scale = Math.Min(2, Math.Min((double)OcrEngine.MaxImageDimension / image.PixelWidth, 1.0 * OcrEngine.MaxImageDimension / MaxBand));
        for (int top = 0; ; top += MaxBand - Overlap)
        {
            int height = Math.Min(MaxBand, image.PixelHeight - top);
            bool last = top + height == image.PixelHeight;
            using var bitmap = await Task.Run(() => Bitmap(image, top, height, scale));
            foreach (var line in (await engine.RecognizeAsync(bitmap)).Lines)
            {
                List<TextWord> words = [.. line.Words.Select(w => new TextWord(w.Text, new(w.BoundingRect.X / scale, w.BoundingRect.Y / scale + top, w.BoundingRect.Width / scale, w.BoundingRect.Height / scale)))];
                double middle = words.Average(w => w.Place.Y + w.Place.Height / 2) - top; // dans le recouvrement, chaque ligne est rendue par une seule bande
                if ((top == 0 || middle >= Overlap / 2) && (last || middle < MaxBand - Overlap / 2)) all.Add(words);
            }
            if (last) return all;
        }
    }

    static SoftwareBitmap Bitmap(BitmapSource image, int top, int height, double scale)
    {
        var band = new CroppedBitmap(image, new(0, top, image.PixelWidth, height));
        var large = new TransformedBitmap(new FormatConvertedBitmap(Write.ImageExporter.OnWhite(band), PixelFormats.Bgra32, null, 0), new ScaleTransform(scale, scale));
        var pixels = new byte[large.PixelWidth * large.PixelHeight * 4];
        large.CopyPixels(pixels, large.PixelWidth * 4, 0);
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, large.PixelWidth, large.PixelHeight, BitmapAlphaMode.Ignore);
    }
}
