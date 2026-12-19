using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <summary>Une capture de l'historique.</summary>
sealed class HistoryItem(SavedCapture file) : INotifyPropertyChanged
{
    public SavedCapture File => file;
    public string Path => file.Path;
    public string Title { get; } = RecentCaptures.Title(file.Path);
    /// <summary>L'heure suffit pour aujourd'hui.</summary>
    public string Label => file.Named && file.Taken.Date == DateTime.Today ? file.Taken.ToString("t") : Title;
    public string Spoken => IsCurrent ? string.Format(Strings.HistoryCurrent, Title) : Title;

    /// <summary>Ouverte dans la fenêtre qui montre l'historique.</summary>
    public bool IsCurrent { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(null)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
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
        var image = await Task.Run(() => wanted == item ? CrowFile.Preview(item.Path) : null); // déjà repartie en défilant vite
        if (wanted == item) Source = image;
    }
}

/// <summary>Historique en vignettes. Il lit le dossier des captures et le suit, seulement tant qu'il est visible.</summary>
sealed partial class HistoryView : UserControl
{
    readonly ObservableCollection<HistoryItem> items = [];
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(300) }; // une écriture provoque plusieurs signaux
    FileSystemWatcher? watcher;
    HistoryItem? pressed;
    Point from;
    int turn;

    public HistoryView()
    {
        InitializeComponent();
        List.ItemsSource = items;
        settle.Tick += (_, _) => Read();
        List.LostMouseCapture += (_, _) => pressed = null;
        IsVisibleChanged += (_, _) => { if (IsVisible) Start(); else Stop(); };
    }

    /// <summary>L'utilisateur veut ouvrir cette capture.</summary>
    public event Action<string>? Opened;
    /// <summary>Résultat d'une action, à montrer.</summary>
    public event Action<string>? Reported;

    /// <summary>Capture ouverte dans la fenêtre.</summary>
    public string? Current { get; set { field = value; Mark(); } }

    void Mark()
    {
        foreach (var item in items) item.IsCurrent = item.Path == Current;
        if (items.FirstOrDefault(i => i.IsCurrent) is not { } current) return;
        List.SelectedItem = current; // le clavier entre dans la liste par elle
        List.ScrollIntoView(current);
    }

    /// <summary>Capture voisine, pour prendre la place de celle qu'on supprime.</summary>
    public string? Neighbour(string path)
    {
        int i = items.ToList().FindIndex(x => x.Path == path);
        return i < 0 ? null : items.ElementAtOrDefault(i + 1)?.Path ?? items.ElementAtOrDefault(i - 1)?.Path;
    }

    void Start()
    {
        try
        {
            Directory.CreateDirectory(App.LibraryFolder);
            watcher = new(App.LibraryFolder, "*" + RecentCaptures.Extension) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            watcher.Created += Signal;
            watcher.Deleted += Signal;
            watcher.Changed += Signal;
            watcher.Renamed += Signal;
            watcher.Error += Signal; // trop de signaux à la fois : tout relire
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Suivi de l'historique", e); }
        Read();

        void Signal(object sender, EventArgs e) => Dispatcher.BeginInvoke(() => { if (IsVisible) settle.Start(); });
    }

    void Stop()
    {
        settle.Stop();
        watcher?.Dispose();
        watcher = null;
        turn++;
        items.Clear(); // rend les vignettes
    }

    async void Read()
    {
        settle.Stop();
        int mine = ++turn;
        var found = await Task.Run(() => RecentCaptures.All(App.LibraryFolder));
        if (mine != turn) return;
        bool first = items.Count == 0;
        Merge(items, found);
        if (first) Mark();
        else foreach (var item in items) item.IsCurrent = item.Path == Current; // sans ramener en arrière qui fait défiler
    }

    /// <summary>Ne touche que ce qui a changé : le défilement et le clavier restent où ils sont.</summary>
    internal static void Merge(ObservableCollection<HistoryItem> items, IReadOnlyList<SavedCapture> found)
    {
        var paths = found.Select(f => f.Path).ToHashSet();
        for (int i = items.Count - 1; i >= 0; i--) if (!paths.Contains(items[i].Path)) items.RemoveAt(i);
        for (int i = 0; i < found.Count; i++)
        {
            if (i >= items.Count || items[i].Path != found[i].Path) items.Insert(i, new(found[i]));
            else if (items[i].File != found[i]) items[i] = new(found[i]);
        }
        while (items.Count > found.Count) items.RemoveAt(items.Count - 1);
    }

    static HistoryItem Of(object sender) => (HistoryItem)((FrameworkElement)sender).DataContext;
    void OnOpen(object sender, RoutedEventArgs e) => Opened?.Invoke(Of(sender).Path);
    void OnCopy(object sender, RoutedEventArgs e) => Copy(Of(sender).Path);
    void OnDelete(object sender, RoutedEventArgs e) => Delete(Of(sender));
    void OnFolder(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"/select,\"{Of(sender).Path}\"").Dispose();

    void OnKey(object sender, KeyEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not HistoryItem item) return;
        switch (Keyboard.Modifiers, e.Key)
        {
            case (ModifierKeys.None, Key.Enter): Opened?.Invoke(item.Path); break;
            case (ModifierKeys.Control, Key.C): Copy(item.Path); break;
            case (ModifierKeys.None, Key.Delete): Delete(item); break;
            default: return;
        }
        e.Handled = true; // sans quoi l'éditeur agirait aussi sur son image
    }

    static (BitmapSource Image, DateTime Taken) Flat(string path)
    {
        var project = CrowFile.Read(path);
        return (DocumentRenderer.Flatten(project.Document, project.Image), project.Document.Captured);
    }

    async void Copy(string path)
    {
        App.EditorOf(path)?.Rescue(); // avec ses dernières annotations
        try
        {
            var (image, _) = await Task.Run(() => Flat(path));
            Reported?.Invoke(await ClipboardWriter.Copy(image) ? Strings.EditorCopied : Strings.ClipboardBusyText);
        }
        catch (Exception e) when (App.WhyUnreadable(e) is { } problem) { Log.Error("Copie depuis l'historique", e); Reported?.Invoke(problem); }
    }

    void Delete(HistoryItem item)
    {
        if (MessageBox.Show(Window.GetWindow(this)!, string.Format(Strings.HistoryDeleteConfirm, item.Title), Strings.EditorDelete, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Reported?.Invoke(App.Recycle(item.Path) ? Strings.HistoryDeleted : Strings.HistoryDeleteFailed);
    }

    /// <summary>Vignette sous la souris, sauf sur ses boutons.</summary>
    HistoryItem? Under(MouseEventArgs e)
    {
        if (List.InputHitTest(e.GetPosition(List)) is not DependencyObject at || ItemsControl.ContainerFromElement(List, at) is not ListBoxItem container) return null;
        for (DependencyObject? up = at; up is not null && up != container; up = System.Windows.Media.VisualTreeHelper.GetParent(up)) if (up is ButtonBase) return null;
        return container.DataContext as HistoryItem;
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
        if (item is not null && Under(e)?.Path == item.Path) Opened?.Invoke(item.Path);
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (pressed is not { } item || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(this) - from;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        List.ReleaseMouseCapture();
        e.Handled = true;
        App.EditorOf(item.Path)?.Rescue();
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
