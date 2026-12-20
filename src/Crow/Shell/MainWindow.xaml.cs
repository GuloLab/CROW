using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Record;
using Crow.Resources;
using Windows.Win32;
using PictureImport = Crow.Write.PictureImport;

namespace Crow.Shell;

/// <summary>Fenêtre de CROW : chaque mode capture aussitôt, et l'historique est rangé par jour.</summary>
sealed partial class MainWindow : Window
{
    readonly HistoryView captures = new(days: true);
    bool Video => Tabs.SelectedItem == VideoTab;
    internal HistoryView Captures => captures;
    const double Share = 0.8; // part de l'écran au-delà de laquelle l'historique défile
    bool chosen; // hauteur réglée à la main : gardée tant que l'historique reste montré
    bool placed; // centrée sur sa première hauteur, elle ne bouge plus que pour rester à l'écran
    double before; // hauteur au début d'un geste sur le bord

    static App App => (App)Application.Current;

    public MainWindow()
    {
        InitializeComponent();
        Tabs.SelectedItem = App.Settings.VideoTab ? VideoTab : ImageTab;
        Tabs.SelectionChanged += OnTab; // après coup : le premier onglet, choisi d'office, effacerait celui retenu
        ShowTab();
        Host.Child = captures;
        foreach (int s in Countdown.Choices)
        {
            var choice = new RadioButton { Style = (Style)Resources["Delay"], Content = s == 0 ? Strings.DelayNone : string.Format(Strings.DelaySeconds, s), Tag = s, IsChecked = s == 0 };
            AutomationProperties.SetName(choice, $"{Strings.Delay} : {choice.Content}");
            Delays.Children.Add(choice);
        }
        captures.Opened += path => App.OpenProject(path, null);
        captures.Reported += Say;
        captures.Changed += () => CountText.Text = string.Join(", ", new[] { Many(captures.Captures, Strings.HistoryOne, Strings.HistoryCount), Many(captures.Videos, Strings.VideoOne, Strings.VideoCount) }.Where(t => t != ""));
        captures.Changed += () =>
        {
            Fit();
            if (!placed) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => placed = true);
        };
        SourceInitialized += (_, _) =>
        {
            Palette.PaintTitleBar(this);
            HwndSource.FromHwnd(Handle)!.AddHook(OnMessage);
        };
        StateChanged += (_, _) => { Sink(); Fit(); };
        Activated += (_, _) => Follow();
        Deactivated += (_, _) => Message.Text = "";
        ShowHistory(App.Settings.ShowDays);
        Follow();
        Loaded += (_, _) => { Fit(); ZoneButton.Focus(); };
    }

    static string Many(int count, string one, string many) => count switch { 0 => "", 1 => one, _ => string.Format(many, count) };

    /// <summary>Choix qui ont pu changer ailleurs, vidéo en cours ou non, et jours : « Aujourd'hui » ne l'est plus après minuit.</summary>
    internal void Follow()
    {
        CopyBox.IsChecked = App.Settings.CopyAfterCapture;
        bool film = Video, stop = film && App.IsFilming;
        AutomationProperties.SetName(ZoneButton, stop ? Strings.ModeFilmStop : Strings.ModeZone);
        AutomationProperties.SetHelpText(ZoneButton, (film ? App.Settings.RecordHotkey : App.Settings.CaptureHotkey)?.Display() ?? (stop ? "" : Strings.ModeZoneHint));
        AutomationProperties.SetHelpText(LastButton, (film ? null : App.Settings.LastRegionHotkey)?.Display() ?? Strings.ModeLastHint);
        AutomationProperties.SetHelpText(AllButton, film ? Strings.ModeAllFilmHint : Strings.ModeAllHint);
        ZoneIcon.Data = Geometry.Parse(stop ? "M4 4 H20 V20 H4 Z" : "M2 7 V2 H7 M17 2 H22 V7 M22 17 V22 H17 M7 22 H2 V17");
        foreach (Button tile in Tiles.Children) tile.ToolTip = film && !App.IsFilming ? Strings.TabVideoDelay : tile == ScrollButton ? Strings.ModeScrollTip : null;
        ScreenButton.IsEnabled = AllButton.IsEnabled = LastButton.IsEnabled = !stop;
        bool red = film && !SystemParameters.HighContrast; // rouge : réservé à la vidéo, comme dans le sélecteur
        if (red) (ZoneButton.Background, ZoneButton.Foreground, VideoTab.Background, VideoTab.Tag) = (Mark.Red, Brushes.White, Mark.Red, Brushes.White);
        foreach (Control lit in red ? [ImageTab] : new Control[] { ZoneButton, ImageTab, VideoTab })
        {
            lit.SetResourceReference(BackgroundProperty, "AccentFillColorDefaultBrush");
            lit.SetResourceReference(lit is TabItem ? TagProperty : ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        }
        PointerButton.IsChecked = App.Settings.ShowPointer || film && App.Settings.ShowClicks;
        (SoundButton.IsChecked, MicrophoneButton.IsChecked, WebcamButton.IsChecked, ClicksButton.IsChecked, KeysButton.IsChecked) = (App.Settings.RecordSound, App.Settings.RecordMicrophone, App.Settings.ShowWebcam, App.Settings.ShowClicks, App.Settings.ShowKeys);
        captures.Arrange();
    }

    void OnTab(object sender, SelectionChangedEventArgs e)
    {
        if (App.Settings.VideoTab != Video) App.Update(App.Settings with { VideoTab = Video });
        ShowTab();
        Follow();
    }

    /// <summary>Ce qui n'a de sens que pour l'un des deux onglets.</summary>
    void ShowTab()
    {
        Visibility image = Video ? Visibility.Collapsed : Visibility.Visible, video = Video ? Visibility.Visible : Visibility.Collapsed;
        ScrollButton.Visibility = CopyBox.Visibility = NewButton.Visibility = image;
        SoundButton.Visibility = MicrophoneButton.Visibility = WebcamButton.Visibility = ClicksButton.Visibility = KeysButton.Visibility = VideoButton.Visibility = video;
        PointerButton.ToolTip = Video ? Strings.PointerVideoTip : Strings.PointerTip;
        FolderButton.ToolTip = Video ? Strings.VideoFolderTip : Strings.HistoryFolderTip;
        SearchPrompt.Text = Video ? Strings.SearchVideoHint : Strings.SearchHint;
        AutomationProperties.SetHelpText(SearchBox, SearchPrompt.Text);
        Message.Text = "";
        captures.Only = Video ? HistoryKind.Videos : HistoryKind.Captures;
    }

    /// <summary>L'historique des captures, d'où que vienne la demande.</summary>
    public void ShowImages() => Tabs.SelectedItem = ImageTab;

    void Capture(CaptureKind mode, CaptureUse? use = null) => App.Capture(this, mode, (int)Delays.Children.Cast<RadioButton>().First(d => d.IsChecked == true).Tag, use ?? (Video ? CaptureUse.Video : CaptureUse.Photo));
    void OnZone(object sender, RoutedEventArgs e) { if (Video && App.IsFilming) App.Record(); else Capture(CaptureKind.Zone); }
    void OnScreen(object sender, RoutedEventArgs e) => Capture(CaptureKind.Screen);
    void OnAll(object sender, RoutedEventArgs e) => Capture(CaptureKind.AllScreens);
    void OnScroll(object sender, RoutedEventArgs e) => Capture(CaptureKind.Zone, CaptureUse.Scroll);
    void OnLast(object sender, RoutedEventArgs e) => Capture(CaptureKind.LastZone);

    void OnCopy(object sender, RoutedEventArgs e) => App.Update(App.Settings with { CopyAfterCapture = CopyBox.IsChecked == true });
    void OnPointer(object sender, RoutedEventArgs e)
    {
        if (Video && App.Settings.ShowClicks) { PointerButton.IsChecked = true; Say(Strings.PointerWithClicks); }
        else App.Update(App.Settings with { ShowPointer = PointerButton.IsChecked == true });
    }

    /// <summary>Les mêmes choix que dans le sélecteur et les réglages. Rien ne s'allume : seule la présence d'une webcam est lue.</summary>
    async void OnOption(object sender, RoutedEventArgs e)
    {
        App.Update(App.Settings with { RecordSound = SoundButton.IsChecked == true, RecordMicrophone = MicrophoneButton.IsChecked == true, ShowWebcam = WebcamButton.IsChecked == true, ShowClicks = ClicksButton.IsChecked == true, ShowKeys = KeysButton.IsChecked == true });
        Follow();
        Message.Text = "";
        if (sender == MicrophoneButton && App.Settings.RecordMicrophone && !SoundSource.HasMicrophone) Say(Strings.MicrophoneNone);
        else if (sender == WebcamButton && App.Settings.ShowWebcam && (await System.Threading.Tasks.Task.Run(Webcam.All)).Count == 0) Say(Strings.WebcamNone);
    }
    void OnSettings(object sender, RoutedEventArgs e) => App.ShowSettings();
    void OnFolder(object sender, RoutedEventArgs e)
    {
        string folder = Video ? App.VideoFolder : App.LibraryFolder;
        try
        {
            Directory.CreateDirectory(folder); // celui des vidéos n'existe pas avant la première
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Log.Error("Dossier", x); Say(Strings.OpenUnreachable); }
    }
    void OnVideo(object sender, RoutedEventArgs e)
    {
        var choice = new Microsoft.Win32.OpenFileDialog { Filter = Strings.VideoFilter + "|*.mp4", InitialDirectory = Directory.Exists(App.VideoFolder) ? App.VideoFolder : "" };
        if (choice.ShowDialog(this) == true) App.OpenVideo(choice.FileName);
    }

    void OnNew(object sender, RoutedEventArgs e)
    {
        NewButton.ContextMenu.PlacementTarget = NewButton;
        NewButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        NewButton.ContextMenu.IsOpen = true;
    }
    void OnTemplate(object sender, RoutedEventArgs e) => new Write.TemplateWindow { Owner = this }.Show();
    void OnGuide(object sender, RoutedEventArgs e) => App.RecordSteps(this);
    void OnCanvas(object sender, RoutedEventArgs e) => App.New(Write.Templates.Blank(1600, 900));
    void OnPaste(object sender, RoutedEventArgs e) => New(() => PictureImport.FromClipboard(PictureImport.Whole));
    void OnOpenImage(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"{Strings.PictureFilter}|{string.Join(";", PictureImport.Extensions.Select(x => "*" + x))}" };
        if (dialog.ShowDialog(this) == true) New(() => PictureImport.Open(dialog.FileName, PictureImport.Whole));
    }

    void New(Func<System.Windows.Media.Imaging.BitmapSource?> read)
    {
        try { if (read() is { } image) App.New(image); else Say(Strings.PictureNone); }
        catch (System.Runtime.InteropServices.COMException e) { Log.Error("Presse-papiers", e); Say(Strings.ClipboardBusyText); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Error("Nouvelle image", e); Say(Strings.PictureFailed); }
    }

    void OnSearch(object sender, TextChangedEventArgs e)
    {
        captures.Query = SearchBox.Text.Trim();
        SearchPrompt.Visibility = SearchBox.Text == "" ? Visibility.Visible : Visibility.Collapsed;
    }
    void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SearchBox.Text == "") return;
        SearchBox.Clear();
        e.Handled = true;
    }

    void OnHistory(object sender, RoutedEventArgs e) => ToggleHistory();

    void ToggleHistory()
    {
        App.Update(App.Settings with { ShowDays = !App.Settings.ShowDays });
        ShowHistory(App.Settings.ShowDays);
    }

    /// <summary>Masqué, il reste là sans hauteur : le nombre de captures continue de suivre le dossier.</summary>
    public void ShowHistory(bool shown)
    {
        if (shown != captures.IsEnabled) chosen = false;
        captures.IsEnabled = shown;
        captures.Height = shown ? double.NaN : 0;
        FolderButton.Visibility = SearchPanel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        HistoryArrow.Data = Geometry.Parse(shown ? "M4 6 L8 10 L12 6" : "M4 10 L8 6 L12 10");
        HistoryText.Text = shown ? Strings.Hide : Strings.Show;
        AutomationProperties.SetName(HistoryButton, shown ? Strings.HistoryHide : Strings.HistoryShow);
        MinHeight = shown ? 420 : 0;
        Fit();
    }

    /// <summary>Hauteur de la fenêtre selon l'historique, jusqu'à une part de l'écran. Agrandie, ancrée à un bord ou réglée à la main, elle garde la sienne.</summary>
    /// <remarks>Pas de SizeToContent : il défait l'ancrage et l'agrandissement faits par Windows.</remarks>
    void Fit()
    {
        if (!IsLoaded || WindowState != WindowState.Normal || PInvoke.IsWindowArranged(new(Handle)) || captures.IsEnabled && (chosen || captures.Query != "")) return; // une recherche ne fait pas sauter la fenêtre à chaque lettre
        UpdateLayout(); // sans quoi la mesure rendrait l'ancienne hauteur
        var root = (FrameworkElement)Content;
        double frame = ActualHeight - root.ActualHeight;
        var screen = Screen;
        root.Measure(new(root.ActualWidth, screen.Height * Share - frame));
        double height = Math.Max(MinHeight, root.DesiredSize.Height + frame);
        (VisualTreeHelper.GetParent(root) as UIElement)?.InvalidateMeasure(); // mesuré de nouveau à la taille réelle
        Height = height;
        if (!placed) Top = screen.Top + (screen.Height - height) / 2;
        else if (Top + height > screen.Bottom) Top = Math.Max(screen.Top, screen.Bottom - height);
    }

    nint Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Écran de la fenêtre, sans la barre des tâches.</summary>
    Rect Screen
    {
        get
        {
            if (Displays.WorkArea(Handle) is not { } area) return SystemParameters.WorkArea;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            return new(area.X / scale, area.Y / scale, area.Width / scale, area.Height / scale);
        }
    }

    nint OnMessage(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message == PInvoke.WM_ENTERSIZEMOVE) (placed, before) = (true, PInvoke.IsWindowArranged(new(window)) ? double.NaN : ActualHeight); // quitter un bord n'est pas choisir une hauteur
        else if (message == PInvoke.WM_EXITSIZEMOVE)
        {
            chosen |= captures.IsEnabled && WindowState == WindowState.Normal && !PInvoke.IsWindowArranged(new(window)) && Math.Abs(ActualHeight - before) >= 1;
            Fit(); // en largeur seule, la hauteur continue de suivre
        }
        return 0;
    }

    /// <summary>Agrandie, une fenêtre dépasse de l'écran de chaque côté : son contenu rentre d'autant.</summary>
    void Sink()
    {
        double over = 0;
        if (WindowState == WindowState.Maximized && PInvoke.GetWindowRect(new(Handle), out var r)) over = Math.Max(0, Screen.Top - r.top / VisualTreeHelper.GetDpi(this).DpiScaleY);
        double side = Math.Max(0, over - SystemParameters.WindowNonClientFrameThickness.Left);
        Root.Margin = new(side, over, side, side);
        Under.Height = over > 0 ? 9 : 7;
    }

    void Say(string text)
    {
        Message.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(Message).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // lecteur d'écran
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.Control) { Tabs.SelectedItem = Video ? ImageTab : VideoTab; e.Handled = true; }
        base.OnKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.H) ToggleHistory();
        else if (e.Key == Key.F) { if (!captures.IsEnabled) ToggleHistory(); SearchBox.Focus(); SearchBox.SelectAll(); }
        else if (e.Key == Key.N) OnCanvas(this, e);
        else if (e.Key == Key.V) OnPaste(this, e);
        else return;
        e.Handled = true;
    }
}
