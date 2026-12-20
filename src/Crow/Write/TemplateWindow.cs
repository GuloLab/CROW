using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Crow.Library;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Write;

/// <summary>Choix d'un modèle et des captures à assembler (WRT-26).</summary>
sealed class TemplateWindow : Window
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
    readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly WrapPanel captures = new();
    readonly Button create;
    TemplateKind kind;
    string query = "";

    static App App => (App)Application.Current;

    public TemplateWindow()
    {
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (Strings.TemplateTitle, 860, 640, 600, 440, WindowStartupLocation.CenterOwner);
        SetResourceReference(BackgroundProperty, Palette.BackgroundKey);
        var kinds = new WrapPanel { Margin = new(0, 0, 0, 8) };
        foreach (var (i, (name, shape)) in Kinds.Index())
        {
            var icon = new System.Windows.Shapes.Path { Data = Geometry.Parse(shape), Width = 30, Height = 24, StrokeThickness = 1.5 };
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorPrimaryBrush");
            var choice = new RadioButton { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = name, Margin = new(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } }, IsChecked = i == 0, Margin = new(0, 0, 20, 8) };
            AutomationProperties.SetName(choice, name);
            choice.Checked += (_, _) => { kind = (TemplateKind)i; Refresh(); };
            kinds.Children.Add(choice);
        }
        var search = new TextBox { MaxLength = 200, Margin = new(0, 6, 0, 10) };
        search.TextChanged += (_, _) => { query = search.Text; Fill(); };
        create = new Button { Content = Strings.TemplateCreate, IsDefault = true, MinWidth = 120, Margin = new(16, 0, 0, 0) };
        create.SetResourceReference(StyleProperty, "AccentButtonStyle");
        create.Click += (_, _) => Create();
        var bottom = new DockPanel { Margin = new(20, 12, 20, 16) };
        DockPanel.SetDock(create, Dock.Right);
        bottom.Children.Add(create);
        bottom.Children.Add(hint);
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        var head = new StackPanel { Margin = new(20, 16, 20, 0), Children = { kinds, new Label { Content = Strings.SearchHint, Target = search, Padding = new(0) }, search } };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Children = { head, bottom, new ScrollViewer { Content = captures, Padding = new(20, 0, 12, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        Shell.Foreground.Fit(this);
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Fill();
    }

    int Most => kind == TemplateKind.BeforeAfter ? 2 : Templates.MaxImages;

    int asked;
    async void Fill()
    {
        int mine = ++asked;
        string wanted = query;
        var found = await Task.Run(() => App.Index.Find(RecentCaptures.All(App.LibraryFolder), wanted));
        if (mine != asked) return;
        captures.Children.Clear();
        foreach (var file in found.Take(Offered)) captures.Children.Add(Cell(file.Path));
        Refresh();
        foreach (ToggleButton cell in captures.Children)
        {
            string path = (string)cell.Tag;
            var image = await Task.Run(() => CrowFile.Preview(path));
            if (mine != asked) return;
            ((Image)((Grid)cell.Content).Children[0]).Source = image;
        }
    }

    ToggleButton Cell(string path)
    {
        var order = new Border { Width = 26, Height = 26, CornerRadius = new(13), Background = Overlay.Mark.Amber, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(4), Child = new TextBlock { Foreground = Overlay.Mark.Ink, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var cell = new ToggleButton { Tag = path, Content = new Grid { Width = 160, Height = 106, Children = { new Image { StretchDirection = StretchDirection.DownOnly }, order } }, Padding = new(4), Margin = new(0, 0, 8, 8), ToolTip = RecentCaptures.Title(path) };
        cell.Click += (_, _) => { if (!chosen.Remove(path)) chosen.Add(path); Refresh(); };
        return cell;
    }

    void Refresh()
    {
        foreach (ToggleButton cell in captures.Children)
        {
            int at = chosen.IndexOf((string)cell.Tag);
            cell.IsChecked = at >= 0;
            var order = (Border)((Grid)cell.Content).Children[1];
            order.Visibility = at >= 0 ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)order.Child).Text = $"{at + 1}";
            AutomationProperties.SetName(cell, at >= 0 ? $"{RecentCaptures.Title((string)cell.Tag)}, {at + 1}" : RecentCaptures.Title((string)cell.Tag));
        }
        create.IsEnabled = chosen.Count >= 2 && chosen.Count <= Most;
        hint.Text = chosen.Count > Most ? string.Format(Strings.TemplateTooMany, Most) : chosen.Count < 2 ? Strings.TemplateHint : string.Format(Strings.TemplateCount, chosen.Count);
    }

    async void Create()
    {
        create.IsEnabled = false;
        var (paths, what) = (chosen.ToList(), kind);
        if (!paths.All(App.UpToDate)) { Refresh(); hint.Text = Strings.NotUpToDate; return; }
        try
        {
            var project = await Task.Run(() => Templates.Compose([.. paths.Select(p => CrowFile.Read(p) is var c ? DocumentRenderer.Final(c.Document, c.Image) : null!)], what, DateTime.Now)); // aplaties : ce qu'un masque cache reste dans la capture d'origine
            App.New(project);
            Close();
        }
        catch (Exception e) when (App.WhyUnreadable(e) is { } problem) { Log.Error("Modèle", e); Refresh(); hint.Text = problem; }
    }
}
