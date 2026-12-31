using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Crow.Library;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Xunit;

namespace Crow.Tests;

/// <summary>L'historique et la fenêtre de CROW, sur un dossier provisoire.</summary>
public sealed class HistoryViewTests
{
    static HomeWindow Home(double width = 820)
    {
        var home = new HomeWindow();
        home.Show();
        home.Width = width;
        Screen.Jobs();
        return home;
    }
    static List<HistoryCell> Cells(Window w) => [.. w.All<HistoryCell>().Where(c => c.IsEffectivelyVisible)];

    [Fact]
    public Task Captures_appear_by_day_and_follow_the_folder() => Screen.Run(async () =>
    {
        string first = Screen.Saved("a", Screen.Page());
        Screen.Saved("b", Screen.Page(300, 200, 0xFF2E9E44), d => d.Tagged(["facture"]));
        var home = Home();
        await Screen.Until(() => Cells(home).Count == 2, "deux vignettes");
        await Screen.Until(() => Cells(home).All(c => c.All<Image>().Any(i => i.Source is not null)), "images des vignettes");
        home.Keep("historique");
        Screen.Saved("c", Screen.Page());
        await Screen.Until(() => Cells(home).Count == 3, "une capture de plus");
        File.Delete(first);
        await Screen.Until(() => Cells(home).Count == 2, "une capture de moins");

        await Screen.Until(() => App.Index[Path.Combine(App.LibraryFolder, "b.crow")]?.Tags is { Length: 1 }, "étiquettes relevées");
        home.Search.Text = "facture";
        await Screen.Until(() => Cells(home).Count == 1, "une seule capture trouvée");
        home.Search.Text = "introuvable";
        await Screen.Until(() => home.All<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == Strings.SearchNone), "rien trouvé");
        home.Close();
    });

    [Fact]
    public Task The_keyboard_goes_from_one_capture_to_the_next_and_opens_it() => Screen.Run(async () =>
    {
        for (int i = 0; i < 7; i++) Screen.Saved($"c{i}", Screen.Page());
        var home = Home();
        await Screen.Until(() => Cells(home).Count == 7, "sept vignettes");
        string? opened = null;
        home.Captures.Opened += path => opened = path;
        Cells(home)[0].Focus(NavigationMethod.Tab);
        Screen.Jobs();
        home.Press(Key.Right);
        home.Press(Key.Down);
        var focused = Assert.IsType<HistoryCell>(home.FocusManager!.GetFocusedElement());
        Assert.NotEqual(Cells(home)[0], focused);
        home.Press(Key.Enter);
        Assert.Equal(focused.Item.Path, opened);
        await Screen.Until(() => App.EditorOf(opened!) is not null, "éditeur ouvert");
        App.EditorOf(opened!)!.Close();
        home.Close();
    });

    [Fact]
    public Task The_editor_changes_capture_without_losing_the_first() => Screen.Run(async () =>
    {
        string a = Screen.Saved("a", Screen.Page()), b = Screen.Saved("b", Screen.Page(300, 200, 0xFF2E9E44));
        var w = Screen.Open(a);
        await Screen.Until(() => Cells(w).Count == 2, "deux vignettes");
        w.Press(Key.R);
        w.Drag(100, 100, 200, 160);
        w.Click(Cells(w).First(c => c.Item.Path == b));
        await Screen.Until(() => w.ProjectPath == b, "seconde capture montrée");
        Assert.Empty(w.Document.Items);
        Assert.Single(CrowFile.Read(a).Document.Items);
        Assert.True(Cells(w).First(c => c.Item.Path == b).Item.IsCurrent);
        w.Close();
    });

    [Fact]
    public Task A_late_reading_does_not_replace_a_new_capture() => Screen.Run(async () =>
    {
        string a = Screen.Saved("a", Screen.Page()), b = Screen.Saved("b", Screen.Page()), taken = Screen.Saved("c", Screen.Page());
        var w = Screen.Open(a);
        await Screen.Until(() => Cells(w).Count == 3, "trois vignettes");
        w.Click(Cells(w).First(c => c.Item.Path == b)); // sa lecture commence
        await w.TryReplace(CrowFile.Read(taken), taken);
        Assert.Equal(taken, w.ProjectPath);
        w.Replace(CrowFile.Read(b), b); // et finit
        Assert.Equal(taken, w.ProjectPath);
        w.Close();
    });

    [Fact]
    public Task Quitting_keeps_a_capture_that_could_not_be_saved() => Screen.Run(async () =>
    {
        string path = Screen.Saved("a", Screen.Page());
        App.OpenProject(path, null);
        await Screen.Until(() => App.EditorOf(path) is not null, "éditeur");
        var w = App.EditorOf(path)!;
        (w.Width, w.Height) = (1500, 900);
        Screen.Jobs();
        w.Press(Key.R);
        w.Drag(100, 100, 200, 160);
        File.Delete(path);
        Directory.CreateDirectory(path); // rien ne peut s'écrire à sa place
        App.Quit();
        await Screen.Until(() => w.OwnedWindows.Count == 1, "question");
        w.OwnedWindows[0].Press(Key.Escape); // non
        Assert.Contains(w, App.Windows);
        App.Quit();
        await Screen.Until(() => w.OwnedWindows.Count == 1, "question à nouveau");
        w.OwnedWindows[0].Click(w.OwnedWindows[0].All<Button>().First(b => b.Content as string == Strings.Yes));
        await Screen.Until(() => App.Windows.Count == 0, "éditeur fermé");
    });

    [Fact]
    public Task Hiding_the_history_stops_following_the_folder() => Screen.Run(async () =>
    {
        var w = Screen.Open(Screen.Saved("a", Screen.Page()));
        await Screen.Until(() => Cells(w).Count == 1, "vignette");
        double before = w.Canvas.Bounds.Height;
        w.Press(Key.H, RawInputModifiers.Control);
        Assert.Empty(Cells(w));
        Assert.True(w.Canvas.Bounds.Height > before);
        Assert.False(Settings.Load(Path.Combine(App.Folder, "settings.json")).Settings.ShowHistory);
        w.Press(Key.H, RawInputModifiers.Control);
        await Screen.Until(() => Cells(w).Count == 1, "vignette de retour");
        w.Close();
    });

    [Fact]
    public Task Tags_are_ticked_and_written() => Screen.Run(async () =>
    {
        var home = Home();
        var dialog = new TagsDialog(["facture"], ["facture", "recette"]);
        var answer = dialog.ShowDialog<IReadOnlyList<string>?>(home);
        Screen.Jobs();
        Assert.Equal([true, false], dialog.All<CheckBox>().Select(c => c.IsChecked == true));
        dialog.KeyTextInput("Recette, bug");
        dialog.Keep("etiquettes");
        dialog.Click(dialog.All<Button>().First(b => b.IsDefault));
        await Screen.Until(() => answer.IsCompleted, "réponse");
        Assert.Equal(["facture", "recette", "bug"], (await answer)!);
        home.Close();
    });

    [Fact]
    public void The_linux_trash_keeps_the_file_and_where_it_came_from()
    {
        string folder = Directory.CreateTempSubdirectory("crow-trash").FullName, trash = Path.Combine(folder, "Trash");
        try
        {
            string path = Path.Combine(folder, "été 1.crow");
            foreach (string text in new[] { "un", "deux" }) { File.WriteAllText(path, text); Trash.Move(path, trash); Assert.False(File.Exists(path)); }
            Assert.Equal(("un", "deux"), (File.ReadAllText(Path.Combine(trash, "files", "été 1.crow")), File.ReadAllText(Path.Combine(trash, "files", "été 1.2.crow"))));
            string[] note = File.ReadAllLines(Path.Combine(trash, "info", "été 1.2.crow.trashinfo"));
            Assert.Equal("[Trash Info]", note[0]);
            Assert.EndsWith("/%C3%A9t%C3%A9%201.crow", note[1]);
            Assert.Matches(@"^DeletionDate=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$", note[2]);
        }
        finally { Directory.Delete(folder, true); }
    }
}
