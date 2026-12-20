using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Path = System.IO.Path;

namespace Crow.Library;

/// <summary>Un guide : le titre, puis chaque étape avec son image et son texte (CAP-20). Tout est enregistré dans les captures elles-mêmes.</summary>
sealed partial class GuideWindow : Window
{
    readonly TextBox title;
    readonly StackPanel list = new();
    readonly TextBlock message = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button html, markdown, add;
    bool closing;
    static App App => (App)Application.Current;
    public GuideWindow(Guid id, IReadOnlyList<(string Path, GuideStep Step)> found)
    {
        Id = id;
        steps = [.. found.Select(f => new Entry(f.Path, f.Step))];
        (Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (900, 760, 640, 400, WindowStartupLocation.CenterScreen);
        SetResourceReference(BackgroundProperty, Palette.BackgroundKey);
        title = new TextBox { Text = found.Count > 0 ? found[0].Step.Title : "", MaxLength = GuideStep.MaxTitle, FontSize = 18 };
        title.TextChanged += (_, _) => ShowTitle();
        title.LostKeyboardFocus += (_, _) => Keep();
        Button Button(string text, Action act)
        {
            var b = new Button { Content = text, Margin = new(0, 0, 8, 0) };
            b.Click += (_, _) => act();
            return b;
        }
        html = Button(Strings.GuideHtml, () => Export(Strings.GuideHtmlFilter, ".html", Guides.WriteHtml));
        html.SetResourceReference(StyleProperty, "AccentButtonStyle");
        markdown = Button(Strings.GuideMarkdown, () => Export(Strings.GuideMarkdownFilter, ".md", Guides.WriteMarkdown));
        add = Button(Strings.GuideAdd, async () => { await Keep(); App.RecordSteps(this, new(Id, Named, steps.Count, "")); });
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var bar = new DockPanel { Margin = new(20, 12, 20, 12), Children = { html, markdown, add, message } };
        var head = new StackPanel { Margin = new(20, 16, 20, 12), Children = { new Label { Content = Strings.GuideTitle, Target = title, Padding = new(0, 0, 0, 6) }, title } };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { head, bar, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(20, 0, 20, 0) } } };
        Shell.Foreground.Fit(this);
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        Activated += (_, _) => Look();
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
        if (focus >= 0 && focus < steps.Count) list.Children[focus].MoveFocus(new(System.Windows.Input.FocusNavigationDirection.First)); // le clavier suit l'étape
    }

    Border Card(Entry step, int index)
    {
        string name = string.Format(Strings.GuideStepName, index + 1);
        var number = new Border
        {
            Width = 32, Height = 32, CornerRadius = new(16), Background = Overlay.Mark.Amber, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 0, 14, 0),
            Child = new TextBlock { Text = $"{index + 1}", Foreground = Overlay.Mark.Ink, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        if (step.Image.Parent is Button before) before.Content = null;
        var image = new Button { Content = step.Image, Padding = new(4), ToolTip = Strings.GuideEdit, VerticalAlignment = VerticalAlignment.Top, Width = 316 };
        AutomationProperties.SetName(image, $"{name}, {Strings.GuideEdit}");
        image.Click += (_, _) => App.OpenProject(step.Path, null);
        var text = new TextBox { Text = step.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = GuideStep.MaxText, MinHeight = 90, VerticalAlignment = VerticalAlignment.Top, Margin = new(14, 0, 10, 0) };
        AutomationProperties.SetName(text, $"{name}, {Strings.GuideText}");
        text.TextChanged += (_, _) => step.Text = text.Text;
        text.LostKeyboardFocus += (_, _) => Keep();
        Button Icon(string shape, string tip, bool usable, Action act)
        {
            var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(shape) };
            path.SetResourceReference(StyleProperty, "Icon");
            var b = new Button { Content = path, ToolTip = tip, IsEnabled = usable, Padding = new(8), Margin = new(0, 0, 0, 4), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent };
            AutomationProperties.SetName(b, $"{name}, {tip}");
            b.Click += (_, _) => act();
            return b;
        }
        var tools = new StackPanel
        {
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
        var card = new Border { Padding = new(14), Margin = new(0, 0, 0, 12), CornerRadius = new(8), BorderThickness = new(1), Child = new DockPanel { Children = { number, image, tools, text } } };
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        card.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        return card;
    }

    async void Export(string filter, string extension, Action<string, string, IReadOnlyList<(string, BitmapSource)>> write)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = $"{filter}|*{extension}", DefaultExt = extension, FileName = FileNamed };
        if (dialog.ShowDialog(this) == true) await Export(dialog.FileName, write);
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, App.FreeImages);
    }

    void Say(string text)
    {
        message.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(message)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closing || e.Cancel) return;
        e.Cancel = true; // le temps d'enregistrer les derniers mots
        await Keep();
        closing = true;
        _ = Dispatcher.BeginInvoke(Close);
    }
}
