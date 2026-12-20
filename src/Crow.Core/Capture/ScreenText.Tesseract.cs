using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Shell;

namespace Crow.Capture;

// Tesseract est un programme du système, lancé à chaque lecture : il n'est pas livré avec CROW, et ses langues s'installent à part.
partial class ScreenText
{
    /// <summary>Lit une image, et le plus grand côté qu'il accepte ; null si rien ne sait lire. Les essais le remplacent.</summary>
    internal static Func<(Func<BitmapSource, Task<List<List<TextWord>>>> Read, double Largest)?> Engine { get; set; } = () => Languages() is { } known ? (image => See(image, known), 32000) : null;
    internal static string Missing => Resources.Strings.DeskTextMissing;

    static string? languages; // absente, elle est cherchée à chaque fois : l'utilisateur peut l'installer entre-temps

    /// <summary>Langues à lire, parmi celles qui sont installées : celle de l'utilisateur, le français et l'anglais.</summary>
    static string? Languages()
    {
        if (languages is not null) return languages;
        try
        {
            using var process = Process.Start(Order(["--list-langs"]))!;
            process.StandardInput.Close();
            _ = process.StandardError.ReadToEndAsync();
            return languages = Pick(process.StandardOutput.ReadToEnd(), CultureInfo.CurrentUICulture.ThreeLetterISOLanguageName);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { return null; } // pas installé
    }

    internal static string? Pick(string listed, string mine)
    {
        var installed = listed.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Skip(1).Except(["osd", "equ"]).ToList(); // ceux-là ne lisent pas ; la première ligne est un titre
        var wanted = new[] { mine, "fra", "eng" }.Distinct().Where(installed.Contains).ToList();
        return installed.Count == 0 ? null : wanted.Count > 0 ? string.Join('+', wanted) : installed[0];
    }

    static ProcessStartInfo Order(IEnumerable<string> arguments) => new("tesseract", arguments)
    {
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
        Environment = { ["OMP_THREAD_LIMIT"] = "1" }, // plusieurs fils ne vont pas plus vite, et occuperaient l'ordinateur pendant la lecture des captures
    };

    static async Task<List<List<TextWord>>> See(BitmapSource image, string known)
    {
        byte[] gray = Gray(image);
        foreach (string layout in (string[])["3", "11"]) // une page, avec ses colonnes ; à défaut, quelques mots épars
            if (Words(await Run(gray, known, layout).ConfigureAwait(false)) is { Count: > 0 } lines) return lines;
        return [];
    }

    static async Task<string> Run(byte[] image, string known, string layout)
    {
        using var process = Process.Start(Order(["stdin", "stdout", "-l", known, "--psm", layout, "tsv"]))!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try
        {
            var (text, errors) = (process.StandardOutput.ReadToEndAsync(limit.Token), process.StandardError.ReadToEndAsync(limit.Token));
            try { await process.StandardInput.BaseStream.WriteAsync(image, limit.Token).ConfigureAwait(false); process.StandardInput.Close(); }
            catch (IOException) { } // il a renoncé avant d'avoir tout lu : son code de retour le dira
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? await text.ConfigureAwait(false) : throw new InvalidOperationException($"Tesseract : {(await errors.ConfigureAwait(false)).Trim()}");
        }
        catch (OperationCanceledException) { process.Kill(); throw new TimeoutException("Tesseract ne répond pas."); }
    }

    /// <summary>L'image en gris, au format PGM : sans rien à compresser ni à décoder.</summary>
    static byte[] Gray(BitmapSource image)
    {
        int count = image.PixelWidth * image.PixelHeight;
        var pixels = new uint[count];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, image.PixelWidth * 4, 0);
        byte[] head = Encoding.ASCII.GetBytes($"P5\n{image.PixelWidth} {image.PixelHeight}\n255\n"), all = new byte[head.Length + count];
        head.CopyTo(all, 0);
        for (int i = 0; i < count; i++) all[head.Length + i] = (byte)(((pixels[i] >> 16 & 255) * 77 + (pixels[i] >> 8 & 255) * 150 + (pixels[i] & 255) * 29) >> 8);
        return all;
    }

    /// <summary>Les mots, regroupés par ligne. Colonnes de Tesseract : niveau, page, bloc, paragraphe, ligne, mot, gauche, haut, largeur, hauteur, confiance, texte.</summary>
    internal static List<List<TextWord>> Words(string table)
    {
        var lines = new List<List<TextWord>>();
        string? line = null;
        foreach (string row in table.Split('\n'))
        {
            if (row.TrimEnd('\r').Split('\t') is not ["5", var page, var block, var paragraph, var number, _, var left, var top, var width, var height, var sure, var text] || string.IsNullOrWhiteSpace(text)) continue;
            if (double.Parse(sure, CultureInfo.InvariantCulture) < 20) continue; // une icône prise pour des lettres
            string at = $"{page}/{block}/{paragraph}/{number}";
            if (at != line) { lines.Add([]); line = at; }
            lines[^1].Add(new(text.Trim(), new(int.Parse(left), int.Parse(top), int.Parse(width), int.Parse(height))));
        }
        return lines;
    }
}
