using Crow.Library;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Write;

/// <summary>Choix d'un modèle et des captures à assembler (WRT-26). Ici, ce que la fenêtre décide sans toucher à un bouton.</summary>
sealed partial class TemplateWindow
{
    const int Offered = 30; // les plus récentes ; pour les autres, la recherche

    static readonly (string Name, string Shape)[] Kinds = // ordre de TemplateKind
    [
        (Strings.TemplateRow, "M1 5 H13 V19 H1 Z M17 5 H29 V19 H17 Z"),
        (Strings.TemplateColumn, "M6 1 H24 V10 H6 Z M6 14 H24 V23 H6 Z"),
        (Strings.TemplateGrid, "M3 1 H13 V10 H3 Z M17 1 H27 V10 H17 Z M3 14 H13 V23 H3 Z M17 14 H27 V23 H17 Z"),
        (Strings.TemplateBeforeAfter, "M1 8 H12 V21 H1 Z M18 8 H29 V21 H18 Z M1 4 H7 M18 4 H24 M13 14.5 H17 M15.5 13 L17 14.5 L15.5 16"),
        (Strings.TemplateSteps, "M3 1 H13 V10 H3 Z M17 1 H27 V10 H17 Z M3 14 H13 V23 H3 Z M17 14 H27 V23 H17 Z M6.8 4 L8.5 3 V8 M20.5 4.2 C21 2.4 23.6 2.8 23.2 4.6 L20.5 8 H23.6"),
    ];

    readonly List<string> chosen = [];
    TemplateKind kind;
    bool composing;

    int Most => kind == TemplateKind.BeforeAfter ? 2 : Templates.MaxImages;
    string Advice => chosen.Count > Most ? string.Format(Strings.TemplateTooMany, Most) : chosen.Count < 2 ? Strings.TemplateHint : string.Format(Strings.TemplateCount, chosen.Count);

    async void Create()
    {
        if (composing) return; // choisir une capture de plus rallume le bouton
        create.IsEnabled = false;
        var (paths, what) = (chosen.ToList(), kind);
        if (!paths.All(App.UpToDate)) { Refresh(); hint.Text = Strings.NotUpToDate; return; }
        composing = true;
        try
        {
            var project = await Task.Run(() => Templates.Compose([.. paths.Select(p => CrowFile.Read(p) is var c ? DocumentRenderer.Final(c.Document, c.Image) : null!)], what, DateTime.Now)); // aplaties : ce qu'un masque cache reste dans la capture d'origine
            App.New(project);
            Close();
        }
        catch (Exception e) when (App.WhyUnreadable(e) is { } problem) { Log.Error("Modèle", e); Refresh(); hint.Text = problem; }
        finally { composing = false; }
    }
}
