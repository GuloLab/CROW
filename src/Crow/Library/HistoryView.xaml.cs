using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Overlay;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <summary>Ce que le menu d'une vignette propose.</summary>
sealed partial class HistoryItem
{
    public Visibility ForGuide => App.Index[Path]?.Guide is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ForCapture => IsVideo ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>Vignette lue hors du fil d'interface, et seulement quand elle arrive à l'écran.</summary>
sealed class Thumbnail : Image
{
    volatile HistoryItem? wanted;
    public Thumbnail() => DataContextChanged += (_, e) => Load(e.OldValue as HistoryItem, e.NewValue as HistoryItem);

    async void Load(HistoryItem? before, HistoryItem? item)
    {
        wanted = item;
        if (before?.Path != item?.Path) Source = null; // même capture modifiée : l'ancienne image reste jusqu'à la nouvelle
        if (item is null) return;
        if (item.IsVideo)
        {
            await Task.Delay(50); // déjà repartie en défilant vite
            if (wanted != item) return;
            var video = await VideoPreview.Read(item.Path);
            if (wanted != item) return;
            Source = video.Image;
            if (video.Length > TimeSpan.Zero) (item.Size, item.Length) = ($"{video.Width} × {video.Height}", RecordingBar.Clock(video.Length));
            return;
        }
        var (image, size) = await Task.Run(() => wanted == item ? (CrowFile.Preview(item.Path, out var size), size) : default); // déjà repartie en défilant vite
        if (wanted != item) return;
        Source = image;
        if (!size.IsEmpty) item.Size = $"{size.Width} × {size.Height}";
    }
}


/// <summary>Historique en vignettes. Il lit les dossiers des captures et des vidéos et les suit, seulement tant qu'il est visible.</summary>
sealed partial class HistoryView : UserControl
{
    readonly ObservableCollection<HistoryItem> items = [];
    readonly ObservableCollection<HistoryRow> rows = [];
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(300) }; // une écriture provoque plusieurs signaux
    readonly Dictionary<string, FileSystemWatcher> watchers = []; // par dossier
    HistoryItem? pressed;
    Point from;
    int turn;

    public HistoryView() : this(false) { }

    /// <param name="days">Plusieurs rangées classées par jour, au lieu d'un bandeau.</param>
    public HistoryView(bool days)
    {
        Days = days;
        var cell = days ? new Size(176, 117) : new Size(138, 92);
        var shape = new RectangleGeometry(new(cell), 4, 4);
        shape.Freeze(); // partagée : modifiable, elle retiendrait toutes les vignettes déjà défilées
        (Resources["CellWidth"], Resources["CellHeight"], Resources["CellShape"]) = (cell.Width, cell.Height, shape); // lus par le XAML
        InitializeComponent();
        List.Style = (System.Windows.Style)Resources[days ? "Rows" : "Strip"];
        List.ItemsSource = days ? rows : items;
        settle.Tick += (_, _) => Read();
        List.LostMouseCapture += (_, _) => pressed = null;
        IsVisibleChanged += (_, _) => { if (IsVisible) Start(); else Stop(); };
    }

    public bool Days { get; }
    public int Captures => items.Count(i => !i.IsVideo);
    public int Videos => items.Count(i => i.IsVideo);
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

    /// <summary>Captures, vidéos, ou les deux.</summary>
    public HistoryKind Only { get; set { if (field == value) return; field = value; Read(); } }

    void Mark()
    {
        foreach (var item in items) item.IsCurrent = item.Path == Current;
        if (Days || items.FirstOrDefault(i => i.IsCurrent) is not { } current) return;
        List.SelectedItem = current; // le clavier entre dans la liste par elle
        List.ScrollIntoView(current);
    }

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
            Dispatcher.BeginInvoke(() => { if (IsVisible) settle.Start(); });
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
        var (query, only) = (Query, Only);
        var found = await Task.Run(() => App.Index.Find(Saved(only, App.LibraryFolder, App.VideoFolder), query));
        if (mine != turn) return;
        bool first = items.Count == 0;
        int at = List.IsKeyboardFocusWithin && Focused is { } focused ? items.IndexOf(focused) : -1;
        Merge(items, found);
        Arrange();
        if (first) Mark();
        else foreach (var item in items) item.IsCurrent = item.Path == Current; // sans ramener en arrière qui fait défiler
        if (Days && at >= 0 && items.Count > 0 && Focused is null) Focus(items[Math.Min(at, items.Count - 1)]); // sa rangée a été refaite
        Nothing.Visibility = query != "" && items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = only == HistoryKind.Videos ? Strings.VideoEmpty : Strings.HistoryEmpty;
        Empty.Visibility = Days && query == "" && items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
        App.ReadCaptures();
    }

    static HistoryItem? Focused => (Keyboard.FocusedElement as FrameworkElement)?.DataContext as HistoryItem;

    void OnSize(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) Arrange(); }

    /// <summary>Remet les captures en rangées, selon la largeur et la date du jour.</summary>
    public void Arrange()
    {
        double cell = (double)Resources["CellWidth"] + 14; // marges et anneau
        if (Days && List.ActualWidth > 0) Arrange(rows, items, Math.Max(1, (int)((List.ActualWidth - SystemParameters.VerticalScrollBarWidth) / cell)), DateTime.Today);
    }

    // D'une rangée à l'autre : WPF ne connaît que celles qui sont à l'écran.
    void OnStep(object sender, KeyEventArgs e)
    {
        if (!Days || Keyboard.Modifiers != ModifierKeys.None || Focused is not { } from || Next(rows, from, e.Key) is not { } to) return;
        Focus(to);
        e.Handled = true;
    }

    void Focus(HistoryItem item)
    {
        if (rows.FirstOrDefault(r => r.Items.Contains(item)) is not { } row) return;
        List.ScrollIntoView(row);
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromItem(row) is not { } container || Inner(container) is not { } line) return;
        line.UpdateLayout();
        (line.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();

        static ListBox? Inner(DependencyObject at)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
                if (VisualTreeHelper.GetChild(at, i) is var child && (child as ListBox ?? Inner(child)) is { } found) return found;
            return null;
        }
    }

    static HistoryItem Of(object sender) => (HistoryItem)((FrameworkElement)sender).DataContext;
    void OnOpen(object sender, RoutedEventArgs e) => Open(Of(sender));
    void OnCopy(object sender, RoutedEventArgs e) => Copy(Of(sender).Path);
    void OnDelete(object sender, RoutedEventArgs e) => Delete(Of(sender));
    void OnFolder(object sender, RoutedEventArgs e) => App.Reveal(Of(sender).Path);

    async void OnGuide(object sender, RoutedEventArgs e)
    {
        try { if ((await App.Document(Of(sender).Path)).Guide is { } step) ((App)Application.Current).OpenGuide(step.Id); }
        catch (Exception x) when (App.WhyUnreadable(x) is { } problem) { Log.Error("Guide", x); Reported?.Invoke(problem); }
    }

    async void OnTags(object sender, RoutedEventArgs e)
    {
        string path = Of(sender).Path;
        try
        {
            var now = await App.Document(path);
            var dialog = new TagsDialog(now.Tags ?? [], App.Index.Tags()) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true) await App.Note(path, d => d.Tagged(dialog.Chosen));
        }
        catch (Exception x) when (App.WhyUnreadable(x) is { } problem) { Log.Error("Étiquettes", x); Reported?.Invoke(problem); }
    }

    void Open(HistoryItem item) { if (item.IsVideo) ((App)Application.Current).OpenVideo(item.Path); else Opened?.Invoke(item.Path); }

    void OnKey(object sender, KeyEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not HistoryItem item) return;
        switch (Keyboard.Modifiers, e.Key)
        {
            case (ModifierKeys.None, Key.Enter): Open(item); break;
            case (ModifierKeys.Control, Key.C): Copy(item.Path); break;
            case (ModifierKeys.None, Key.Delete): Delete(item); break;
            default: return;
        }
        e.Handled = true; // sans quoi l'éditeur agirait aussi sur son image
    }

    static (BitmapSource Image, DateTime Taken) Flat(string path)
    {
        var project = CrowFile.Read(path);
        return (DocumentRenderer.Final(project.Document, project.Image), project.Document.Captured);
    }

    async void Copy(string path)
    {
        if (RecentCaptures.IsVideo(path)) { Reported?.Invoke(ClipboardWriter.CopyFile(path) ? Strings.VideoCopied : Strings.ClipboardBusyText); return; }
        if (!App.UpToDate(path)) { Reported?.Invoke(Strings.NotUpToDate); return; }
        try
        {
            var (image, _) = await Task.Run(() => Flat(path));
            Reported?.Invoke(await ClipboardWriter.Copy(image) ? Strings.EditorCopied : Strings.ClipboardBusyText);
        }
        catch (Exception e) when (App.WhyUnreadable(e) is { } problem) { Log.Error("Copie depuis l'historique", e); Reported?.Invoke(problem); }
    }

    void Delete(HistoryItem item)
    {
        if (MessageBox.Show(Window.GetWindow(this)!, string.Format(item.IsVideo ? Strings.VideoDeleteConfirm : Strings.HistoryDeleteConfirm, item.Title), Strings.EditorDelete, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool gone = App.Recycle(item.Path);
        Reported?.Invoke(item.IsVideo ? gone ? Strings.VideoDeleted : Strings.VideoDeleteFailed : gone ? Strings.HistoryDeleted : Strings.HistoryDeleteFailed);
    }

    /// <summary>Vignette sous la souris, sauf sur ses boutons.</summary>
    HistoryItem? Under(MouseEventArgs e)
    {
        for (var up = List.InputHitTest(e.GetPosition(List)) as DependencyObject; up is not null and not ButtonBase; up = VisualTreeHelper.GetParent(up))
            if (up is ListBoxItem { DataContext: HistoryItem item }) return item;
        return null;
    }

    // La souris ne prend pas le clavier : après un glisser, Ctrl+C et Suppr visent toujours l'image de l'éditeur.
    void OnPress(object sender, MouseButtonEventArgs e)
    {
        (pressed, from) = (Under(e), e.GetPosition(this));
        if (pressed is not null) e.Handled = List.CaptureMouse();
    }

    void OnReleased(object sender, MouseButtonEventArgs e)
    {
        var item = pressed;
        List.ReleaseMouseCapture();
        if (item is not null && Under(e)?.Path == item.Path) Open(item);
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (pressed is not { } item || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(this) - from;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        List.ReleaseMouseCapture();
        e.Handled = true;
        if (item.IsVideo) { DragDrop.DoDragDrop(List, ClipboardWriter.File(item.Path), DragDropEffects.Copy); return; }
        if (!App.UpToDate(item.Path)) { Reported?.Invoke(Strings.NotUpToDate); return; }
        try
        {
            var (image, taken) = Flat(item.Path);
            ImageExporter.Drag(List, image, taken);
        }
        catch (Exception x) when (App.WhyUnreadable(x) is { } problem) { Log.Error("Glisser depuis l'historique", x); Reported?.Invoke(problem); }
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var scroll = (ScrollViewer)sender;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }
}
