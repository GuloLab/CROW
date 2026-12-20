using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Resources;
using Crow.Write;

namespace Crow.Library;

/// <summary>Guides d'étapes (CAP-20) : les captures qui portent le même identifiant, dans l'ordre de leur numéro.</summary>
static class Guides
{
    /// <summary>Captures de ce guide. Lit tous les projets du dossier : hors du fil d'interface.</summary>
    public static List<(string Path, GuideStep Step)> Find(string folder, Guid id)
    {
        var steps = new List<(string Path, GuideStep Step)>();
        foreach (var file in RecentCaptures.All(folder))
            try { if (CrowFile.Document(file.Path).Guide is { } step && step.Id == id) steps.Add((file.Path, step)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { } // une capture abîmée n'empêche pas les autres
        return [.. steps.OrderBy(s => s.Step.Number).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase).Take(GuideStep.MaxSteps)]; // au-delà, leur nouveau numéro rendrait les captures illisibles
    }

    /// <summary>Capture d'une étape : le clic y est entouré, d'un cercle que l'éditeur peut déplacer ou supprimer.</summary>
    public static CrowDocument Document(StepShot shot, DateTime taken, GuideStep step)
    {
        Vector reach = new(24, 24);
        var ring = new Shape(ShapeKind.Ellipse, shot.At - reach, shot.At + reach) { Style = new(Color.FromRgb(0xFF, 0xB0, 0x00), 6) { Shadow = true } };
        return CrowDocument.Of(shot.Image, taken) with { Items = [ring], Guide = step with { Text = TextOf(shot) } };
    }

    internal static string TextOf(StepShot shot) => shot.Target is null ? shot.Right ? Strings.GuideRightHere : Strings.GuideClickHere : string.Format(shot.Right ? Strings.GuideRight : Strings.GuideClick, shot.Target);

    /// <summary>Page unique, images comprises : elle s'envoie et s'ouvre sans rien d'autre.</summary>
    public static void WriteHtml(string path, string title, IReadOnlyList<(string Text, BitmapSource Image)> steps)
    {
        static string Safe(string text) => WebUtility.HtmlEncode(text).ReplaceLineEndings("<br>");
        var page = new StringBuilder();
        page.Append($$"""
            <!DOCTYPE html>
            <html lang="fr">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{Safe(title)}}</title>
            <style>
            :root { color-scheme: light dark; --fond: #f6f7f9; --texte: #15181e; --carte: #fff; }
            @media (prefers-color-scheme: dark) { :root { --fond: #15181e; --texte: #f6f7f9; --carte: #242830; } }
            body { margin: 0; background: var(--fond); color: var(--texte); font: 17px/1.5 "Segoe UI", system-ui, sans-serif; }
            main { max-width: 960px; margin: 0 auto; padding: 32px 20px; }
            h1 { font-size: 30px; line-height: 1.2; overflow-wrap: anywhere; }
            ol { list-style: none; margin: 0; padding: 0; }
            li { background: var(--carte); border-radius: 10px; padding: 20px; margin: 0 0 24px; break-inside: avoid; }
            li p { display: flex; gap: 14px; margin: 0 0 16px; }
            li p b { flex: none; width: 32px; height: 32px; border-radius: 50%; background: #ffb000; color: #15181e; text-align: center; line-height: 32px; }
            li p span { min-width: 0; overflow-wrap: anywhere; }
            img { display: block; max-width: 100%; height: auto; margin: 0 auto; border-radius: 4px; }
            </style>
            </head>
            <body>
            <main>
            <h1>{{Safe(title)}}</h1>
            <ol>

            """);
        foreach (var (i, (text, image)) in steps.Index())
            page.Append($"<li><p><b>{i + 1}</b><span>{Safe(text)}</span></p><img alt=\"{Safe(string.Format(Strings.GuideStepName, i + 1))}\" width=\"{image.PixelWidth}\" height=\"{image.PixelHeight}\" src=\"data:image/png;base64,{Convert.ToBase64String(ImageExporter.Png(image))}\"></li>\n");
        page.Append("</ol>\n</main>\n</body>\n</html>\n");
        ImageExporter.Write(path, Encoding.UTF8.GetBytes(page.ToString()));
    }

    /// <summary>Texte, et les images dans un dossier du même nom, posé à côté.</summary>
    public static void WriteMarkdown(string path, string title, IReadOnlyList<(string Text, BitmapSource Image)> steps)
    {
        string name = Path.GetFileNameWithoutExtension(path) + "-images", folder = Path.Combine(Path.GetDirectoryName(path)!, name);
        Directory.CreateDirectory(folder);
        var text = new StringBuilder($"# {Plain(title.ReplaceLineEndings(" "))}\n");
        foreach (var (i, step) in steps.Index())
        {
            string image = $"etape-{i + 1:00}.png", heading = string.Format(Strings.GuideStepName, i + 1);
            ImageExporter.Write(Path.Combine(folder, image), ImageExporter.Png(step.Image));
            text.Append($"\n## {heading}\n\n{Plain(step.Text).ReplaceLineEndings("  \n")}\n\n![{heading}]({Uri.EscapeDataString(name)}/{image})\n");
        }
        ImageExporter.Write(path, Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>Un nom de bouton peut contenir des signes que Markdown prendrait pour de la mise en forme.</summary>
    static string Plain(string text) => string.Concat(text.Select(c => c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '#' or '|' ? $"\\{c}" : c.ToString()));
}
