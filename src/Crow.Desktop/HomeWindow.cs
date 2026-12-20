using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Crow.Library;
using Crow.Resources;
using Crow.Write;

namespace Crow.Shell;

/// <summary>Fenêtre de CROW : toutes les captures, par jour. Les tuiles de capture viendront avec elle (lot 3).</summary>
sealed class HomeWindow : Window
{
    internal readonly HistoryView Captures = new(days: true);
    internal readonly TextBox Search = new() { Width = 320, PlaceholderText = Strings.Search };

    public HomeWindow()
    {
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (Strings.AppName, 820, 640, 480, 360, WindowStartupLocation.CenterScreen);
        var message = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(16, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        Ui.Describe(Search, Strings.SearchHint);
        Search.TextChanged += (_, _) => Captures.Query = Search.Text ?? "";
        var open = Ui.Labeled("M1.5 13 V3 H6 L7.5 5 H14.5 V13 Z", Strings.OpenFile, () => _ = App.PickFile(this));
        ToolTip.SetTip(open, Strings.OpenFileHint);
        DockPanel.SetDock(open, Dock.Left);
        DockPanel.SetDock(Search, Dock.Right);
        var top = new DockPanel { Margin = new(16, 12), Children = { open, Search, message } };
        DockPanel.SetDock(top, Dock.Top);
        var bottom = new Border { Padding = new(16, 6), Child = count };
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Children = { top, bottom, new Border { Padding = new(8, 4, 0, 0), Child = Captures }.Tinted(Border.BackgroundProperty, Ui.Surface) } };

        Captures.Opened += path => App.OpenProject(path, this);
        Captures.Reported += text => message.Text = text;
        Captures.Changed += () => count.Text = Captures.Captures == 1 ? Strings.HistoryOne : string.Format(Strings.HistoryCount, Captures.Captures);
        DragDrop.SetAllowDrop(this, true);
        static string[] Given(DragEventArgs e) => [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => PictureImport.IsPicture(p) || p.EndsWith(RecentCaptures.Extension, StringComparison.OrdinalIgnoreCase))];
        DragDrop.AddDragOverHandler(this, (_, e) => e.DragEffects = Given(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, (_, e) => { foreach (string path in Given(e)) App.OpenFile(path, this); });
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.O && e.KeyModifiers == Ui.Command) _ = App.PickFile(this);
            else if (e.Key == Key.F && e.KeyModifiers == Ui.Command) Search.Focus();
            else return;
            e.Handled = true;
        };
    }
}

/// <summary>Étiquettes d'une capture : celles déjà données ailleurs se cochent, une nouvelle s'écrit (LIB-04). Rend null si l'utilisateur renonce.</summary>
sealed class TagsDialog : Window
{
    /// <param name="known">Étiquettes déjà employées, les plus courantes d'abord.</param>
    public TagsDialog(IReadOnlyList<string> now, IReadOnlyList<string> known)
    {
        (Title, Width, SizeToContent, CanResize, ShowInTaskbar, WindowStartupLocation) = (Strings.Tags, 440, SizeToContent.Height, false, false, WindowStartupLocation.CenterOwner);
        var chips = new WrapPanel();
        void Add(string tag, bool on)
        {
            var same = chips.Children.Cast<CheckBox>().FirstOrDefault(c => string.Equals((string)c.Tag!, tag, StringComparison.CurrentCultureIgnoreCase));
            if (same is not null) same.IsChecked = true;
            else chips.Children.Add(new CheckBox { Content = new TextBlock { Text = tag }, Tag = tag, IsChecked = on, Margin = new(0, 0, 18, 4), MinWidth = 0 });
        }
        foreach (string tag in now) Add(tag, true);
        foreach (string tag in known.Take(30)) if (!now.Contains(tag, StringComparer.CurrentCultureIgnoreCase)) Add(tag, false);

        var box = new TextBox { MaxLength = CrowDocument.MaxTag };
        void Take() { foreach (string tag in (box.Text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) Add(tag, true); box.Clear(); }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(box.Text)) { Take(); e.Handled = true; } };
        AutomationProperties.SetName(box, Strings.TagNew.Replace("_", ""));
        AutomationProperties.SetHelpText(box, Strings.TagHint);
        var ok = new Button { Classes = { "accent" }, Content = Strings.TagSave, IsDefault = true, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => { Take(); Close((string[])[.. chips.Children.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!)]); };
        var cancel = new Button { Content = Strings.TagCancel, IsCancel = true, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close(null);
        var buttons = Ui.Row(8, ok, cancel);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new StackPanel { Margin = new(20), Spacing = 8, Children = { chips, new TextBlock { Text = Strings.TagNew.Replace("_", "") }, box, new TextBlock { Text = Strings.TagHint, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) }, buttons } };
        Opened += (_, _) => box.Focus();
    }
}
