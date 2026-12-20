using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Write;

/// <summary>Choix d'un modèle et des captures à assembler (WRT-26).</summary>
sealed partial class TemplateWindow : Window
{
    readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly WrapPanel captures = new();
    readonly Button create;
    string query = "";
    int asked;

    public TemplateWindow()
    {
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (Strings.TemplateTitle, 860, 640, 600, 440, WindowStartupLocation.CenterOwner);
        var kinds = new WrapPanel { Margin = new(0, 0, 0, 8) };
        foreach (var (i, (name, shape)) in Kinds.Index())
        {
            var icon = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(shape), Width = 30, Height = 24, StrokeThickness = 1.5 }.Tinted(Avalonia.Controls.Shapes.Shape.StrokeProperty, Ui.Text);
            var choice = new RadioButton { Content = Ui.Row(10, icon, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }), IsChecked = i == 0, Margin = new(0, 0, 20, 8), GroupName = "kind" };
            AutomationProperties.SetName(choice, name);
            choice.IsCheckedChanged += (_, _) => { if (choice.IsChecked != true) return; kind = (TemplateKind)i; Refresh(); };
            kinds.Children.Add(choice);
        }
        var search = new TextBox { MaxLength = 200, Margin = new(0, 6, 0, 10), PlaceholderText = Strings.SearchHint };
        AutomationProperties.SetName(search, Strings.SearchHint);
        search.TextChanged += (_, _) => { query = search.Text ?? ""; Fill(); };
        create = new Button { Content = Strings.TemplateCreate, IsDefault = true, MinWidth = 120, Margin = new(16, 0, 0, 0), Classes = { "accent" }, HorizontalContentAlignment = HorizontalAlignment.Center };
        create.Click += (_, _) => Create();
        var bottom = new DockPanel { Margin = new(20, 12, 20, 16) };
        DockPanel.SetDock(create, Dock.Right);
        bottom.Children.Add(create);
        bottom.Children.Add(hint);
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        var head = new StackPanel { Margin = new(20, 16, 20, 0), Children = { kinds, search } };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Children = { head, bottom, new ScrollViewer { Content = captures, Padding = new(20, 0, 12, 0) } } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Fill();
    }

    async void Fill()
    {
        int mine = ++asked;
        string wanted = query;
        var found = await Task.Run(() => App.Index.Find(RecentCaptures.All(App.LibraryFolder), wanted));
        if (mine != asked) return;
        captures.Children.Clear();
        foreach (var file in found.Take(Offered)) captures.Children.Add(Cell(file.Path));
        Refresh();
        foreach (var cell in captures.Children.OfType<ToggleButton>().ToList())
        {
            string path = (string)cell.Tag!;
            var image = await Task.Run(() => CrowFile.Preview(path) is { } preview ? Ui.Bitmap(preview) : null);
            if (mine != asked) { image?.Dispose(); return; }
            ((Image)((Panel)cell.Content!).Children[0]).Source = image;
        }
    }

    ToggleButton Cell(string path)
    {
        var order = new Border { Width = 26, Height = 26, CornerRadius = new(13), Background = Mark.Amber.Screen(), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(4), Child = new TextBlock { Foreground = Mark.Ink.Screen(), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var cell = new ToggleButton { Tag = path, Content = new Panel { Width = 160, Height = 106, Children = { new Image { StretchDirection = StretchDirection.DownOnly }, order } }, Padding = new(4), Margin = new(0, 0, 8, 8) };
        ToolTip.SetTip(cell, RecentCaptures.Title(path));
        cell.Click += (_, _) => { if (!chosen.Remove(path)) chosen.Add(path); Refresh(); };
        return cell;
    }

    void Refresh()
    {
        foreach (var cell in captures.Children.OfType<ToggleButton>())
        {
            string path = (string)cell.Tag!;
            int at = chosen.IndexOf(path);
            cell.IsChecked = at >= 0;
            var order = (Border)((Panel)cell.Content!).Children[1];
            order.IsVisible = at >= 0;
            ((TextBlock)order.Child!).Text = $"{at + 1}";
            AutomationProperties.SetName(cell, at >= 0 ? $"{RecentCaptures.Title(path)}, {at + 1}" : RecentCaptures.Title(path));
        }
        (create.IsEnabled, hint.Text) = (chosen.Count >= 2 && chosen.Count <= Most, Advice);
    }
}
