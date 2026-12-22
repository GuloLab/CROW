using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Crow.Overlay;
using Crow.Write;
using Crow.Resources;
using Crow.Shell;
using BitmapSource = System.Windows.Media.Imaging.BitmapSource;

namespace Crow.Library;

/// <summary>Un guide : le titre, puis chaque étape avec son image et son texte (CAP-20). Tout est enregistré dans les captures elles-mêmes.</summary>
sealed partial class GuideWindow : Window
{
    readonly TextBox title;
    readonly StackPanel list = new() { Spacing = 12 };
    readonly TextBlock message = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button html, markdown, add;
    bool closing;

    public GuideWindow(Guid id, IReadOnlyList<(string Path, GuideStep Step)> found)
    {
        Id = id;
        steps = [.. found.Select(f => new Entry(f.Path, f.Step))];
        (Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (900, 760, 640, 400, WindowStartupLocation.CenterScreen);
        title = new TextBox { Text = found.Count > 0 ? found[0].Step.Title : "", MaxLength = GuideStep.MaxTitle, FontSize = 18 };
        AutomationProperties.SetName(title, Strings.GuideTitle);
        title.TextChanged += (_, _) => ShowTitle();
        title.LostFocus += (_, _) => Keep();
        Button Act(string text, Action act, bool accent = false)
        {
            var b = new Button { Content = text, Margin = new(0, 0, 8, 0) };
            if (accent) b.Classes.Add("accent");
            b.Click += (_, _) => act();
            return b;
        }
        html = Act(Strings.GuideHtml, () => Export(Strings.GuideHtmlFilter, ".html", Guides.WriteHtml), accent: true);
        markdown = Act(Strings.GuideMarkdown, () => Export(Strings.GuideMarkdownFilter, ".md", Guides.WriteMarkdown));
        add = Act(Strings.GuideAdd, async () => { await Keep(); App.RecordSteps(this, new(Id, Named, steps.Count, "")); });
        add.IsVisible = App.Freeze is not null && !Capture.Portal.Needed; // Wayland ne dit pas où sont les clics
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(20, 12), Children = { html, markdown, add, message } };
        var head = new StackPanel { Margin = new(20, 16, 20, 12), Spacing = 6, Children = { new TextBlock { Text = Strings.GuideTitle }, title } };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { head, bar, new ScrollViewer { Content = list, Padding = new(20, 0) } } };
        Activated += (_, _) => Look();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        ShowTitle();
        Fill();
        Look();
    }

    void ShowTitle() => Title = $"{Named} — {Strings.AppName}";

    void Fill(int focus = -1)
    {
        list.Children.Clear();
        foreach (var (i, step) in steps.Index()) list.Children.Add(Card(step, i));
        if (steps.Count == 0) list.Children.Add(new TextBlock { Text = Strings.GuideEmpty, Margin = new(0, 24, 0, 0) });
        (html.IsEnabled, markdown.IsEnabled, add.IsEnabled) = (steps.Count > 0, steps.Count > 0, steps.Count < GuideStep.MaxSteps);
        if (focus >= 0 && focus < steps.Count) Dispatcher.UIThread.Post(() => { if ((list.Children[focus] as Border)?.Child is DockPanel card) card.Children.OfType<TextBox>().FirstOrDefault()?.Focus(); }); // le clavier suit l'étape
    }

    Border Card(Entry step, int index)
    {
        string name = string.Format(Strings.GuideStepName, index + 1);
        var number = new Border
        {
            Width = 32, Height = 32, CornerRadius = new(16), Background = Mark.Amber.Screen(), VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 0, 14, 0),
            Child = new TextBlock { Text = $"{index + 1}", Foreground = Mark.Ink.Screen(), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        if (step.Image.Parent is Button before) before.Content = null;
        var image = new Button { Content = step.Image, Padding = new(4), VerticalAlignment = VerticalAlignment.Top, Width = 316 };
        ToolTip.SetTip(image, Strings.GuideEdit);
        AutomationProperties.SetName(image, $"{name}, {Strings.GuideEdit}");
        image.Click += (_, _) => App.OpenProject(step.Path, null);
        var text = new TextBox { Text = step.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = GuideStep.MaxText, MinHeight = 90, VerticalAlignment = VerticalAlignment.Top, Margin = new(14, 0, 10, 0) };
        AutomationProperties.SetName(text, $"{name}, {Strings.GuideText}");
        text.TextChanged += (_, _) => step.Text = text.Text ?? "";
        text.LostFocus += (_, _) => Keep();
        Button Icon(string shape, string tip, bool usable, Action act)
        {
            var b = Ui.Flat(shape, $"{name}, {tip}", act);
            ToolTip.SetTip(b, tip);
            b.IsEnabled = usable;
            return b;
        }
        var tools = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Icon("M3 10 L8 5 L13 10", Strings.GuideUp, index > 0, () => Move(index, -1)),
                Icon("M3 6 L8 11 L13 6", Strings.GuideDown, index < steps.Count - 1, () => Move(index, 1)),
                Icon("M3.5 3.5 L12.5 12.5 M12.5 3.5 L3.5 12.5", Strings.GuideRemove, true, () => Remove(index)),
            },
        };
        DockPanel.SetDock(number, Dock.Left);
        DockPanel.SetDock(image, Dock.Left);
        DockPanel.SetDock(tools, Dock.Right);
        return new Border { Padding = new(14), CornerRadius = new(8), BorderThickness = new(1), Child = new DockPanel { Children = { number, image, tools, text } } }.Tinted(Border.BorderBrushProperty, Ui.Text).Tinted(Border.BackgroundProperty, Ui.Surface);
    }

    async void Export(string filter, string extension, Action<string, string, IReadOnlyList<(string, BitmapSource)>> write)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = FileNamed + extension, DefaultExtension = extension, FileTypeChoices = [new(filter) { Patterns = ["*" + extension] }] });
        if (file?.TryGetLocalPath() is { } path) await Export(path, write);
    }

    void Say(string text) => message.Text = text;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (closing || e.Cancel) return;
        e.Cancel = true; // le temps d'enregistrer les derniers mots
        _ = Finish();
    }

    /// <summary>Enregistre, puis ferme.</summary>
    internal async Task Finish()
    {
        await Keep();
        closing = true;
        Close();
    }
}
