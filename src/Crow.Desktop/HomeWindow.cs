using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Write;

namespace Crow.Shell;

/// <summary>Fenêtre de CROW : capturer, puis toutes les captures, par jour.</summary>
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
        var settings = Ui.Flat("M2 4 H8 M11 4 H14 M9.5 2.5 V5.5 M2 8 H4 M7 8 H14 M5.5 6.5 V9.5 M2 12 H9 M12 12 H14 M10.5 10.5 V13.5", Strings.SettingsName, App.ShowSettings);
        settings.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(settings, Dock.Right);
        DockPanel.SetDock(Search, Dock.Right);
        var top = new DockPanel { Margin = new(16, 12), Children = { open, settings, Search, message } };
        DockPanel.SetDock(top, Dock.Top);
        var bottom = new Border { Padding = new(16, 6), Child = count };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var capture = App.Freeze is null ? new Panel() : CapturePanel();
        DockPanel.SetDock(capture, Dock.Top);
        Content = new DockPanel { Children = { capture, top, bottom, new Border { Padding = new(8, 4, 0, 0), Child = Captures }.Tinted(Border.BackgroundProperty, Ui.Surface) } };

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

    /// <summary>Une tuile par sorte de capture, et leurs réglages.</summary>
    Control CapturePanel()
    {
        int wait = 0;
        void Take(CaptureKind kind) => App.Capture(this, new(kind), wait);
        Button Tile(string icon, string name, string hint, CaptureKind kind)
        {
            var drawing = Ui.Icon(icon);
            (drawing.Width, drawing.Height, drawing.HorizontalAlignment) = (24, 24, HorizontalAlignment.Left);
            var tile = new Button
            {
                Margin = new(5, 0), Padding = new(15, 14, 8, 14), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Spacing = 3, Children = { drawing, new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new(0, 7, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis }, new TextBlock { Text = hint, TextTrimming = TextTrimming.CharacterEllipsis } } },
            };
            AutomationProperties.SetName(tile, name);
            AutomationProperties.SetHelpText(tile, hint);
            tile.Click += (_, _) => Take(kind);
            return tile;
        }
        var zone = Tile("M2 7 V2 H7 M17 2 H22 V7 M22 17 V22 H17 M7 22 H2 V17", Strings.ModeZone, Strings.ModeZoneHint, CaptureKind.Zone);
        zone.Classes.Add("accent");
        var last = Tile("M3 12 A9 9 0 1 0 6 5.3 L3 8 M3 3 V8 H8 M12 7 V12.5 L15.5 14.5", Strings.ModeLast, Strings.ModeLastHint, CaptureKind.LastZone);
        var tiles = new UniformGrid { Rows = 1, Margin = new(11, 12, 11, 0), Children = { zone, Tile("M2 4 H22 V17 H2 Z M12 17 V21 M7 21 H17", Strings.ModeScreen, Strings.ModeScreenHint, CaptureKind.Screen), Tile("M1 5 H12 V16 H1 Z M15 8 H23 V16 H15 Z M4 19.5 H9 M17 19.5 H21", Strings.ModeAll, Strings.ModeAllHint, CaptureKind.AllScreens), last } };

        var delays = Ui.Row(0);
        foreach (int s in Countdown.Choices)
        {
            string text = s == 0 ? Strings.DelayNone : string.Format(Strings.DelaySeconds, s);
            var choice = new RadioButton { Content = text, IsChecked = s == 0, MinWidth = 0, Margin = new(0, 0, 12, 0) };
            AutomationProperties.SetName(choice, $"{Strings.Delay} : {text}");
            choice.Click += (_, _) => wait = s;
            delays.Children.Add(choice);
        }
        CheckBox Option(string text, string tip, Func<bool, Settings> with)
        {
            var box = new CheckBox { Content = text.Replace("_", ""), MinWidth = 0, Margin = new(0, 0, 16, 0) };
            ToolTip.SetTip(box, tip);
            box.Click += (_, _) => App.Update(with(box.IsChecked == true));
            return box;
        }
        var pointer = Option(Strings.Pointer, Strings.PointerTip, on => App.Settings with { ShowPointer = on });
        var copy = Option(Strings.CopyNow, Strings.CopyNowTip, on => App.Settings with { CopyAfterCapture = on });
        void Follow() => (pointer.IsChecked, copy.IsChecked, last.IsEnabled) = (App.Settings.ShowPointer, App.Settings.CopyAfterCapture, App.Settings.LastRegion is not null);
        Follow();
        Activated += (_, _) => Follow(); // le sélecteur change aussi ces choix
        return new StackPanel { Children = { tiles, new WrapPanel { Margin = new(16, 10, 16, 0), Children = { new TextBlock { Text = Strings.Delay, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) }, delays, pointer, copy } } } };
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
