using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <summary>Une vignette : l'image est lue hors du fil d'interface, et seulement quand elle arrive à l'écran.</summary>
sealed class HistoryCell : Border
{
    readonly Image picture = new() { StretchDirection = StretchDirection.DownOnly };
    readonly Border ring = new() { BorderThickness = new(3), CornerRadius = new(6) }, actions;
    readonly TextBlock label = new() { Classes = { "small" }, TextTrimming = TextTrimming.CharacterEllipsis }, size = new() { Classes = { "small" }, Margin = new(8, 0, 0, 0) };
    readonly bool days;
    bool shown;

    public HistoryCell(HistoryItem item, HistoryView owner, Size cell)
    {
        (Item, days) = (item, owner.Days);
        (Focusable, Background, Margin) = (true, Brushes.Transparent, new(3, 3, 5, 3));
        RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.HighQuality);
        var buttons = Ui.Row(0, Small("M2 2 H10 V10 H2 Z M6 10 V14 H14 V6 H10", Strings.EditorCopy, () => owner.Copy(item.Path)), Small("M1.5 13 V3 H6 L7.5 5 H14.5 V13 Z", Strings.TrayOpenFolder, () => App.Reveal(item.Path)),
            Small("M2 4 H14 M6 4 V2 H10 V4 M3.5 4 L4.5 14.5 H11.5 L12.5 4 M6.5 7 V12 M9.5 7 V12", Strings.EditorDelete, () => owner.Delete(item)));
        actions = Tag(buttons, new(0));
        (actions.IsVisible, actions.HorizontalAlignment, actions.VerticalAlignment) = (false, HorizontalAlignment.Right, VerticalAlignment.Top);
        var film = Tag(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0 0 L7 4.5 L0 9 Z") }.Tinted(Avalonia.Controls.Shapes.Shape.FillProperty, Ui.Text), new(6, 4));
        (film.IsVisible, film.HorizontalAlignment, film.VerticalAlignment) = (item.IsVideo, HorizontalAlignment.Left, VerticalAlignment.Bottom);
        ring.Child = new Border
        {
            Width = cell.Width, Height = cell.Height, CornerRadius = new(4), ClipToBounds = true,
            Child = new Panel { Children = { picture, new Border { BorderThickness = new(1), CornerRadius = new(4), Opacity = 0.25 }.Tinted(BorderBrushProperty, Ui.Text), film, actions } },
        }.Tinted(BackgroundProperty, Ui.Background);
        DockPanel.SetDock(size, Dock.Right);
        size.IsVisible = days;
        Child = new StackPanel { Children = { ring, new DockPanel { Width = cell.Width, Margin = new(4, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Children = { size, label } } } };

        PointerEntered += (_, _) => actions.IsVisible = true;
        PointerExited += (_, _) => actions.IsVisible = false;
        ContextMenu = Menu(owner);
        Follow(null, new(null));

        static Border Tag(Control child, Thickness padding) => new Border { Margin = new(4), CornerRadius = new(4), BorderThickness = new(1), Padding = padding, Child = child }.Tinted(BackgroundProperty, Ui.Background).Tinted(BorderBrushProperty, Ui.Text);
        // Au survol, à la souris seulement : le clavier a les mêmes actions dans le menu.
        static Button Small(string icon, string name, Action click) { var button = Ui.Flat(icon, name, click); (button.Padding, button.Focusable) = (new(5), false); return button; }
    }

    public HistoryItem Item { get; }

    ContextMenu Menu(HistoryView owner)
    {
        var menu = new ContextMenu();
        void Add(string text, Action act, KeyGesture? keys = null) { var entry = new MenuItem { Header = text, InputGesture = keys }; entry.Click += (_, _) => act(); menu.Items.Add(entry); }
        Add(Strings.HistoryOpen, () => owner.Open(Item), new(Key.Enter));
        Add(Strings.EditorCopy, () => owner.Copy(Item.Path), new(Key.C, Ui.Command));
        Add(Strings.TrayOpenFolder, () => App.Reveal(Item.Path));
        if (!Item.IsVideo) Add(Strings.TagsMenu, () => owner.Tag(Item.Path));
        if (!Item.IsVideo)
        {
            Add(Strings.GuideOpen, () => owner.OpenGuide(Item.Path));
            var guide = (MenuItem)menu.Items[^1]!;
            menu.Opening += (_, _) => guide.IsVisible = App.Index[Item.Path]?.Guide is not null;
        }
        menu.Items.Add(new Separator());
        Add(Strings.EditorDelete, () => owner.Delete(Item), new(Key.Delete));
        return menu;
    }

    void Follow(object? sender, PropertyChangedEventArgs e)
    {
        label.Text = days ? Item.Time : Item.Label;
        size.Text = Item.Size;
        AutomationProperties.SetName(this, Item.Spoken);
        Dye();
    }

    /// <summary>Anneau de la capture ouverte, ou de celle que vise le clavier.</summary>
    void Dye()
    {
        if (IsKeyboardFocusWithin) ring.Tinted(BorderBrushProperty, Ui.Text);
        else if (Item.IsCurrent) ring.Tinted(BorderBrushProperty, Ui.Marked);
        else ring.BorderBrush = Brushes.Transparent;
    }
    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); Dye(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); Dye(); }
    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); ToolTip.SetTip(this, Item.About); }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        shown = true;
        Item.PropertyChanged += Follow;
        Follow(null, new(null));
        if (Item.IsVideo)
        {
            await Task.Delay(50); // déjà repartie en défilant vite
            if (!shown) return;
            var video = await VideoPreview.Read(Item.Path);
            if (!shown || video.Image is null) return;
            picture.Source = Ui.Bitmap(video.Image);
            (Item.Size, Item.Length) = ($"{video.Width} × {video.Height}", Overlay.RecordingBar.Clock(video.Length));
            return;
        }
        var (image, size) = await Task.Run(() => Volatile.Read(ref shown) && CrowFile.Preview(Item.Path, out var size) is { } preview ? (Ui.Bitmap(preview), size) : default); // déjà repartie en défilant vite
        if (!shown || image is null) { image?.Dispose(); return; }
        picture.Source = image;
        if (!size.IsEmpty) Item.Size = $"{size.Width} × {size.Height}";
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        shown = false;
        Item.PropertyChanged -= Follow;
        var old = picture.Source as IDisposable;
        picture.Source = null;
        old?.Dispose();
    }
}

/// <summary>Historique en vignettes. Il lit les dossiers des captures et des vidéos et les suit, seulement tant qu'il est à l'écran.</summary>
sealed partial class HistoryView : UserControl
{
    readonly ObservableCollection<HistoryItem> items = [];
    readonly ObservableCollection<HistoryRow> rows = [];
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(300) }; // une écriture provoque plusieurs signaux
    readonly Dictionary<string, FileSystemWatcher> watchers = []; // par dossier
    readonly Size cell;
    readonly ItemsControl list;
    readonly ScrollViewer scroll;
    readonly TextBlock nothing = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 48, 0, 0) };
    (HistoryItem Item, Point From, PointerPressedEventArgs Press)? pressed;
    int turn;

    /// <param name="days">Plusieurs rangées classées par jour, au lieu d'un bandeau.</param>
    public HistoryView(bool days)
    {
        // Une vignette retirée redemande son modèle, sans donnée.
        Days = days;
        cell = days ? new(176, 117) : new(138, 92);
        list = new ItemsControl
        {
            ItemsSource = days ? rows : items,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = days ? Orientation.Vertical : Orientation.Horizontal }),
            ItemTemplate = days ? new FuncDataTemplate<HistoryRow>((row, _) => row is null ? null : Line(row)) : new FuncDataTemplate<HistoryItem>((item, _) => item is null ? null : new HistoryCell(item, this, cell)),
        };
        AutomationProperties.SetName(list, Strings.History);
        AutomationProperties.SetLiveSetting(nothing, AutomationLiveSetting.Polite);
        scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = days ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = days ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Content = new Panel { Children = { nothing, scroll } };

        settle.Tick += (_, _) => Read();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        scroll.AddHandler(PointerPressedEvent, OnPress, RoutingStrategies.Tunnel);
        scroll.AddHandler(PointerMovedEvent, OnMove, RoutingStrategies.Tunnel);
        scroll.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        if (!days) scroll.AddHandler(PointerWheelChangedEvent, (_, e) => { scroll.Offset = new(scroll.Offset.X - (e.Delta.X + e.Delta.Y) * 120, 0); e.Handled = true; }, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => { if (e.WidthChanged) Arrange(); };
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && this.IsAttachedToVisualTree()) { if (IsVisible) Start(); else Stop(); } };
    }

    Control Line(HistoryRow row)
    {
        var line = new StackPanel { Margin = new(0, 0, 0, 8) };
        if (row.Day is not null) line.Children.Add(new TextBlock { Text = row.Day, FontSize = 13, Margin = new(8, 4, 0, 4) });
        line.Children.Add(Ui.Row(0, [.. row.Items.Select(item => new HistoryCell(item, this, cell))]));
        return line;
    }

    public bool Days { get; }
    public int Captures => items.Count(i => !i.IsVideo);
    public int Videos => items.Count(i => i.IsVideo);
    /// <summary>Captures, vidéos, ou les deux.</summary>
    public HistoryKind Only { get; set { if (field == value) return; field = value; Read(); } }
    /// <summary>Le dossier a été relu.</summary>
    public event Action? Changed;
    /// <summary>L'utilisateur veut ouvrir cette capture.</summary>
    public event Action<string>? Opened;
    /// <summary>Résultat d'une action, à montrer.</summary>
    public event Action<string>? Reported;

    /// <summary>Capture ouverte dans la fenêtre.</summary>
    public string? Current { get; set { field = value; Mark(); } }

    /// <summary>Mots cherchés ; vide : tout l'historique (LIB-04).</summary>
    public string Query { get; set { if (field == value) return; field = value; settle.Stop(); settle.Start(); } } = "";

    void Mark()
    {
        foreach (var item in items) item.IsCurrent = item.Path == Current;
        if (!Days && items.FirstOrDefault(i => i.IsCurrent) is { } current) list.ScrollIntoView(items.IndexOf(current));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); if (IsVisible) Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); Stop(); }

    void Start()
    {
        try { Directory.CreateDirectory(App.LibraryFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Dossier de l'historique", e); }
        Read();
    }

    /// <summary>Suit un dossier, s'il existe : celui des vidéos n'est créé qu'à la première.</summary>
    void Watch(string folder, string extension)
    {
        if (watchers.ContainsKey(folder) || !Directory.Exists(folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder, "*" + extension) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            watcher.Created += Signal;
            watcher.Deleted += Signal;
            watcher.Changed += Signal;
            watcher.Renamed += Signal;
            watcher.Error += Signal; // trop de signaux à la fois : tout relire
            watcher.EnableRaisingEvents = true;
            watchers[folder] = watcher;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Log.Error("Suivi de l'historique", e); }

        void Signal(object sender, EventArgs e)
        {
            if (e is FileSystemEventArgs { Name: { } name } && LostVideos.IsWork(name)) return; // écrit sans cesse pendant une vidéo
            Dispatcher.UIThread.Post(() => { if (IsVisible) settle.Start(); });
        }
    }

    void Stop()
    {
        settle.Stop();
        foreach (var watcher in watchers.Values) watcher.Dispose();
        watchers.Clear();
        turn++;
        items.Clear(); // rend les vignettes
        rows.Clear();
    }

    /// <summary>Relit les dossiers. Sans effet si l'historique n'est pas visible.</summary>
    public async void Read()
    {
        settle.Stop();
        if (!IsVisible) return;
        Watch(App.LibraryFolder, RecentCaptures.Extension);
        Watch(App.VideoFolder, LostVideos.Extension);
        int mine = ++turn;
        var (query, index, library, videos, only) = (Query, App.Index, App.LibraryFolder, App.VideoFolder, Only);
        var found = await Task.Run(() => index.Find(Saved(only, library, videos), query));
        if (mine != turn) return;
        bool first = items.Count == 0;
        int at = Focused is { } focused ? items.IndexOf(focused) : -1;
        Merge(items, found);
        Arrange();
        if (first) Mark();
        else foreach (var item in items) item.IsCurrent = item.Path == Current; // sans ramener en arrière qui fait défiler
        if (at >= 0 && items.Count > 0 && Focused is null) Focus(items[Math.Min(at, items.Count - 1)]); // sa vignette a été refaite
        nothing.Text = query != "" ? Strings.SearchNone : only == HistoryKind.Videos ? Strings.VideoEmpty : Strings.HistoryEmpty;
        nothing.IsVisible = items.Count == 0 && (Days || query != "");
        Changed?.Invoke();
        App.ReadCaptures();
    }

    HistoryItem? Focused => (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as HistoryCell)?.Item;

    /// <summary>Remet les captures en rangées, selon la largeur et la date du jour.</summary>
    void Arrange() { if (Days && Bounds.Width > 0) Arrange(rows, items, Math.Max(1, (int)((Bounds.Width - 18) / (cell.Width + 14))), DateTime.Today); }

    internal void Focus(HistoryItem item)
    {
        int at = Days ? rows.ToList().FindIndex(r => r.Items.Contains(item)) : items.IndexOf(item);
        if (at < 0) return;
        list.ScrollIntoView(at);
        UpdateLayout();
        list.GetVisualDescendants().OfType<HistoryCell>().FirstOrDefault(c => c.Item == item)?.Focus(NavigationMethod.Directional);
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (Focused is not { } item) return;
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) Open(item);
        else if (e.Key == Key.C && e.KeyModifiers == Ui.Command) Copy(item.Path);
        else if ((e.Key == Key.Delete || (Ui.Mac && e.Key == Key.Back)) && e.KeyModifiers == KeyModifiers.None) Delete(item);
        else if (e.KeyModifiers == KeyModifiers.None && Next(Days ? rows : [new(null, items)], item, e.Key) is { } to) Focus(to);
        else return;
        e.Handled = true; // sans quoi l'éditeur agirait aussi sur son image
    }

    internal void Open(HistoryItem item)
    {
        if (item.IsVideo) App.OpenVideo(item.Path);
        else Opened?.Invoke(item.Path);
    }

    static (System.Windows.Media.Imaging.BitmapSource Image, DateTime Taken) Flat(string path)
    {
        var project = CrowFile.Read(path);
        return (DocumentRenderer.Final(project.Document, project.Image), project.Document.Captured);
    }

    Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    internal async void Copy(string path)
    {
        try
        {
            if (RecentCaptures.IsVideo(path))
            {
                if (await Owner.StorageProvider.TryGetFileFromPathAsync(path) is { } file) await Avalonia.Input.Platform.ClipboardExtensions.SetFileAsync(Owner.Clipboard!, file);
                Reported?.Invoke(Strings.VideoCopied);
                return;
            }
            if (!App.UpToDate(path)) { Reported?.Invoke(Strings.NotUpToDate); return; }
            var (image, _) = await Task.Run(() => Flat(path));
            Reported?.Invoke(await App.Copy(Owner, image) ? Strings.EditorCopied : Strings.ClipboardBusyText);
        }
        catch (Exception e) when (App.WhyUnreadable(e) is { } problem) { Log.Error("Copie depuis l'historique", e); Reported?.Invoke(problem); }
    }

    internal async void Delete(HistoryItem item)
    {
        if (!await Ui.Ask(Owner, Strings.EditorDelete, string.Format(item.IsVideo ? Strings.VideoDeleteConfirm : Strings.HistoryDeleteConfirm, item.Title))) return;
        bool gone = App.Recycle(item.Path);
        Reported?.Invoke(item.IsVideo ? gone ? Strings.VideoDeleted : Strings.VideoDeleteFailed : gone ? Strings.HistoryDeleted : Strings.HistoryDeleteFailed);
    }

    internal async void OpenGuide(string path)
    {
        try { if ((await App.Document(path)).Guide is { } step) App.OpenGuide(step.Id); }
        catch (Exception x) when (App.WhyUnreadable(x) is { } problem) { Log.Error("Guide", x); Reported?.Invoke(problem); }
    }

    internal new async void Tag(string path)
    {
        try
        {
            var now = await App.Document(path);
            var dialog = new TagsDialog(now.Tags ?? [], App.Index.Tags());
            if (await dialog.ShowDialog<IReadOnlyList<string>?>(Owner) is { } chosen) await App.Note(path, d => d.Tagged(chosen));
        }
        catch (Exception x) when (App.WhyUnreadable(x) is { } problem) { Log.Error("Étiquettes", x); Reported?.Invoke(problem); }
    }

    // La souris ne prend pas le clavier : après un glisser, Ctrl+C et Suppr visent toujours l'image de l'éditeur.
    void OnPress(object? sender, PointerPressedEventArgs e)
    {
        pressed = null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Under(e) is not { } item) return;
        pressed = (item, e.GetPosition(this), e);
        e.Handled = true;
    }

    static HistoryItem? Under(RoutedEventArgs e) => e.Source is Visual at && at.FindAncestorOfType<Button>(includeSelf: true) is null ? at.FindAncestorOfType<HistoryCell>(includeSelf: true)?.Item : null;

    void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (pressed is not { } p) return;
        pressed = null;
        if (new Rect(Bounds.Size).Contains(e.GetPosition(this))) Open(p.Item);
    }

    async void OnMove(object? sender, PointerEventArgs e)
    {
        if (pressed is not { } p) return;
        var moved = e.GetPosition(this) - p.From;
        if (Math.Abs(moved.X) < 4 && Math.Abs(moved.Y) < 4) return;
        pressed = null;
        e.Handled = true;
        if (p.Item.IsVideo) { await App.Drag(p.Press, Owner, p.Item.Path); return; }
        if (!App.UpToDate(p.Item.Path)) { Reported?.Invoke(Strings.NotUpToDate); return; }
        try
        {
            var (image, taken) = await Task.Run(() => Flat(p.Item.Path));
            await App.Drag(p.Press, Owner, image, taken);
        }
        catch (Exception x) when (App.WhyUnreadable(x) is { } problem) { Log.Error("Glisser depuis l'historique", x); Reported?.Invoke(problem); }
    }
}
