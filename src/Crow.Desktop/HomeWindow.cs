using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Crow.Capture;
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
        Search.TextChanged += (_, _) => Captures.Query = Search.Text ?? "";
        var open = new Button();
        open.Click += (_, _) => _ = Video ? App.PickVideo(this) : App.PickFile(this);
        DockPanel.SetDock(open, Dock.Left);
        var create = NewMenu();
        create.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(create, Dock.Left);
        showTab += () =>
        {
            open.Content = Ui.Row(8, Ui.Icon(Video ? "M1.5 4 H10.5 V12 H1.5 Z M10.5 7 L14.5 4.5 V11.5 L10.5 9" : "M1.5 13 V3 H6 L7.5 5 H14.5 V13 Z"), new TextBlock { Text = Video ? Strings.VideoOpen : Strings.OpenFile, VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(open, Video ? Strings.VideoOpen : Strings.OpenFile);
            ToolTip.SetTip(open, Video ? Strings.VideoOpenTip : Strings.OpenFileHint);
            Ui.Describe(Search, Video ? Strings.SearchVideoHint : Strings.SearchHint);
            message.Text = "";
            Captures.Only = Video ? HistoryKind.Videos : HistoryKind.Captures;
            create.IsVisible = !Video;
        };
        var settings = Ui.Flat("M2 4 H8 M11 4 H14 M9.5 2.5 V5.5 M2 8 H4 M7 8 H14 M5.5 6.5 V9.5 M2 12 H9 M12 12 H14 M10.5 10.5 V13.5", Strings.SettingsName, App.ShowSettings);
        settings.Margin = new(8, 0, 0, 0);
        DockPanel.SetDock(settings, Dock.Right);
        DockPanel.SetDock(Search, Dock.Right);
        var top = new DockPanel { Margin = new(16, 12), Children = { open, create, settings, Search, message } };
        DockPanel.SetDock(top, Dock.Top);
        var bottom = new Border { Padding = new(16, 6), Child = count };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var capture = App.Freeze is null ? new Panel() : CapturePanel();
        showTab();
        Follow();
        Activated += (_, _) => Follow(); // le sélecteur change aussi ces choix
        DockPanel.SetDock(capture, Dock.Top);
        Content = new DockPanel { Children = { capture, top, bottom, new Border { Padding = new(8, 4, 0, 0), Child = Captures }.Tinted(Border.BackgroundProperty, Ui.Surface) } };

        Captures.Opened += path => App.OpenProject(path, this);
        Captures.Reported += text => message.Text = text;
        say = text => message.Text = text;
        Captures.Changed += () => count.Text = Video ? Captures.Videos == 1 ? Strings.VideoOne : string.Format(Strings.VideoCount, Captures.Videos) : Captures.Captures == 1 ? Strings.HistoryOne : string.Format(Strings.HistoryCount, Captures.Captures);
        DragDrop.SetAllowDrop(this, true);
        static string[] Given(DragEventArgs e) => [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => PictureImport.IsPicture(p) || p.EndsWith(RecentCaptures.Extension, StringComparison.OrdinalIgnoreCase))];
        DragDrop.AddDragOverHandler(this, (_, e) => e.DragEffects = Given(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, (_, e) => { foreach (string path in Given(e)) App.OpenFile(path, this); });
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.O && e.KeyModifiers == KeyModifiers.Control) _ = Video ? App.PickVideo(this) : App.PickFile(this);
            else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) Search.Focus();
            else if (e.Key == Key.N && e.KeyModifiers == KeyModifiers.Control && !Video) App.New(Templates.Blank());
            else if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control && !Video && e.Source is not TextBox) Paste();
            else if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.Control && App.Freeze is not null) Turn(!Video);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel); // avant Avalonia, qui garde Ctrl+Tab
    }

    Action showTab = () => { }, follow = () => { };
    Action<string> say = _ => { };

    /// <summary>Commencer sans capture : un canevas, une image, des captures assemblées ou un guide.</summary>
    Button NewMenu()
    {
        var button = Ui.Labeled("M8 2.5 V13.5 M2.5 8 H13.5", Strings.New, () => { });
        ToolTip.SetTip(button, Strings.NewTip);
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        void Add(string text, Action act, string? keys = null, string? tip = null, bool usable = true)
        {
            var item = new MenuItem { Header = text, InputGesture = keys is null ? null : KeyGesture.Parse(keys), IsEnabled = usable };
            if (tip is not null) { ToolTip.SetTip(item, tip); ToolTip.SetShowOnDisabled(item, true); }
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        Add(Strings.NewCanvas, () => App.New(Templates.Blank()), "Ctrl+N");
        Add(Strings.NewPaste, Paste, "Ctrl+V");
        Add(Strings.NewFile, () => _ = App.PickFile(this));
        menu.Items.Add(new Separator());
        Add(Strings.NewTemplate, () => new TemplateWindow().Show(this), tip: Strings.NewTemplateTip);
        if (App.Freeze is not null) Add(Strings.NewGuide, () => App.RecordSteps(this), tip: Portal.Needed ? Strings.DeskNoGuide : Strings.NewGuideTip, usable: !Portal.Needed);
        button.Flyout = menu;
        return button;
    }

    async void Paste()
    {
        try { if (await App.Pasted(this) is { } image) App.New(image); else say(Strings.PictureNone); }
        catch (Exception e) { Log.Error("Image collée", e); say(Strings.PictureFailed); }
    }
    /// <summary>L'onglet Vidéos est ouvert.</summary>
    internal bool Video => App.Freeze is not null && App.Settings.VideoTab;

    void Turn(bool video)
    {
        if (video != Video) App.Update(App.Settings with { VideoTab = video });
        showTab();
        Follow();
    }

    /// <summary>Choix qui ont pu changer ailleurs, vidéo en cours ou non.</summary>
    internal void Follow() => follow();

    /// <summary>Deux onglets, une tuile par sorte de capture, et leurs réglages.</summary>
    Control CapturePanel()
    {
        int wait = 0;
        var tab = (string icon, string name, string tip, bool video) =>
        {
            var b = new ToggleButton { Content = Ui.Row(8, Ui.Icon(icon), new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }), Classes = { "tool" }, Padding = new(14, 7) };
            if (video) b.Classes.Add("film");
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => Turn(video);
            return b;
        };
        var images = tab("M1.5 2.5 H14.5 V13.5 H1.5 Z M1.5 11 L5.5 7 L9 10.5 L11 8.5 L14.5 12 M10.2 5.5 A0.8 0.8 0 1 0 11.8 5.5 A0.8 0.8 0 1 0 10.2 5.5 Z", Strings.TabImages, Strings.TabImagesTip, false);
        var videos = tab("M1.5 8 A6.5 6.5 0 1 0 14.5 8 A6.5 6.5 0 1 0 1.5 8 Z M5 8 A3 3 0 1 0 11 8 A3 3 0 1 0 5 8 Z", Strings.TabVideos, Strings.TabVideosTip, true);

        (Button Tile, Avalonia.Controls.Shapes.Path Icon, TextBlock Name, TextBlock Hint) Tile(string icon, string name, string hint, CaptureKind kind, CaptureUse use = CaptureUse.Photo)
        {
            var drawing = Ui.Icon(icon);
            (drawing.Width, drawing.Height, drawing.HorizontalAlignment) = (24, 24, HorizontalAlignment.Left);
            var (title, about) = (new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new(0, 7, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis }, new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis });
            var tile = new Button
            {
                Margin = new(5, 0), Padding = new(15, 14, 8, 14), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Spacing = 3, Children = { drawing, title, about } },
            };
            Say((tile, drawing, title, about), name, hint);
            tile.Click += (_, _) => { if (Video && App.IsFilming) App.Record(); else App.Capture(this, new(kind, Video ? CaptureUse.Video : use), wait); };
            return (tile, drawing, title, about);
        }
        static void Say((Button Tile, Avalonia.Controls.Shapes.Path, TextBlock Name, TextBlock Hint) on, string name, string hint)
        {
            (on.Name.Text, on.Hint.Text) = (name, hint);
            AutomationProperties.SetName(on.Tile, name);
            AutomationProperties.SetHelpText(on.Tile, hint);
        }
        const string Corners = "M2 7 V2 H7 M17 2 H22 V7 M22 17 V22 H17 M7 22 H2 V17";
        var zone = Tile(Corners, Strings.ModeZone, Strings.ModeZoneHint, CaptureKind.Zone);
        var screen = Tile("M2 4 H22 V17 H2 Z M12 17 V21 M7 21 H17", Strings.ModeScreen, Strings.ModeScreenHint, CaptureKind.Screen);
        var all = Tile("M1 5 H12 V16 H1 Z M15 8 H23 V16 H15 Z M4 19.5 H9 M17 19.5 H21", Strings.ModeAll, Strings.ModeAllHint, CaptureKind.AllScreens);
        var scroll = Tile("M4 2.5 H20 V13 M4 2.5 V13 M8 7 H16 M8 11 H12 M12 13.5 V22 M8 18.5 L12 22 L16 18.5", Strings.ModeScroll, Strings.ModeScrollHint, CaptureKind.Zone, CaptureUse.Scroll);
        ToolTip.SetTip(scroll.Tile, Strings.ModeScrollTip);
        var last = Tile("M3 12 A9 9 0 1 0 6 5.3 L3 8 M3 3 V8 H8 M12 7 V12.5 L15.5 14.5", Strings.ModeLast, Strings.ModeLastHint, CaptureKind.LastZone);
        var tiles = new UniformGrid { Rows = 1, Margin = new(11, 10, 11, 0), Children = { zone.Tile, screen.Tile, all.Tile, scroll.Tile, last.Tile } };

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
            ToolTip.SetShowOnDisabled(box, true);
            box.Click += (_, _) => { App.Update(with(box.IsChecked == true)); Follow(); };
            return box;
        }
        bool marks = !Portal.Needed;
        var pointer = Option(Strings.Pointer, Strings.PointerTip, on => App.Settings with { ShowPointer = on });
        var copy = Option(Strings.CopyNow, Strings.CopyNowTip, on => App.Settings with { CopyAfterCapture = on });
        var sound = Option(Strings.SoundShort, Strings.SoundTip, on => App.Settings with { RecordSound = on });
        var microphone = Option(Strings.Microphone, Strings.MicrophoneTip, on => App.Settings with { RecordMicrophone = on });
        var webcam = Option(Strings.Webcam, Strings.WebcamTip, on => App.Settings with { ShowWebcam = on });
        var clicks = Option(Strings.Clicks, marks ? Strings.ClicksTip : Strings.DeskNoMarks, on => App.Settings with { ShowClicks = on });
        var keys = Option(Strings.KeysShort, marks ? Strings.KeysTip : Strings.DeskNoMarks, on => App.Settings with { ShowKeys = on });
        (clicks.IsEnabled, keys.IsEnabled) = (marks, marks);
        follow = () =>
        {
            bool film = Video, stop = film && App.IsFilming;
            (images.IsChecked, videos.IsChecked) = (!film, film);
            zone.Tile.Classes.Set("accent", !film);
            zone.Tile.Classes.Set("film", film); // rouge : réservé à la vidéo
            zone.Icon.Data = Geometry.Parse(stop ? "M4 4 H20 V20 H4 Z" : Corners);
            Say(zone, stop ? Strings.ModeFilmStop : Strings.ModeZone, stop ? "" : Strings.ModeZoneHint);
            Say(all, Strings.ModeAll, film ? Strings.ModeAllFilmHint : Strings.ModeAllHint);
            foreach (var tile in new[] { zone, screen, all, last }) ToolTip.SetTip(tile.Tile, film && !stop ? Strings.TabVideoDelay : null);
            (screen.Tile.IsEnabled, all.Tile.IsEnabled, last.Tile.IsEnabled) = (!stop, !stop, !stop && App.Settings.LastRegion is not null);
            copy.IsVisible = scroll.Tile.IsVisible = !film;
            foreach (var box in new[] { sound, microphone, webcam, clicks, keys }) box.IsVisible = film;
            bool held = film && marks && App.Settings.ShowClicks; // le pointeur va avec ses clics
            (pointer.IsChecked, pointer.IsEnabled, copy.IsChecked) = (App.Settings.ShowPointer || held, !held, App.Settings.CopyAfterCapture);
            ToolTip.SetTip(pointer, held ? Strings.PointerWithClicks : film ? Strings.PointerVideoTip : Strings.PointerTip);
            (sound.IsChecked, microphone.IsChecked, webcam.IsChecked, clicks.IsChecked, keys.IsChecked) = (App.Settings.RecordSound, App.Settings.RecordMicrophone, App.Settings.ShowWebcam, marks && App.Settings.ShowClicks, marks && App.Settings.ShowKeys);
        };
        var tabs = Ui.Row(4, images, videos);
        tabs.Margin = new(15, 10, 15, 0);
        return new StackPanel { Children = { tabs, tiles, new WrapPanel { Margin = new(16, 10, 16, 0), Children = { new TextBlock { Text = Strings.Delay, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) }, delays, pointer, copy, sound, microphone, webcam, clicks, keys } } } };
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
