using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Crow.Resources;
using Crow.Trigger;

namespace Crow.Shell;

public partial class SettingsWindow : Window
{
    readonly HotkeyService hotkeys;
    readonly Startup startup = new();
    readonly Dictionary<HotkeyAction, Button> fields = [];
    readonly PresetsView presets;
    HotkeyAction? recording;

    public SettingsWindow(HotkeyService hotkeys)
    {
        this.hotkeys = hotkeys;
        InitializeComponent();
        Shell.Foreground.Fit(this);
        VersionText.Text = string.Format(Strings.SettingsVersion, typeof(App).Assembly.GetName().Version?.ToString(3));
        ThemeBox.ItemsSource = new[] { Strings.ThemeAuto, Strings.ThemePlume, Strings.ThemeInk, Strings.ThemeAmber, Strings.ThemeMonoInk, Strings.ThemeMonoWhite }; // ordre d'AppTheme
        ThemeBox.SelectedIndex = (int)App.Settings.Theme;
        JpegBox.ItemsSource = new[] { 60, 70, 80, 90, 95, 100 }.Append(App.Settings.JpegQuality).Distinct().Order().ToArray();
        JpegBox.SelectedItem = App.Settings.JpegQuality;
        FpsBox.ItemsSource = new[] { 30, 60 };
        FpsBox.SelectedItem = App.Settings.VideoFps;
        QualityBox.ItemsSource = new[] { Strings.VideoLight, Strings.VideoNormal, Strings.VideoHigh }; // ordre de VideoQuality
        QualityBox.SelectedIndex = (int)App.Settings.VideoQuality;
        // Ordres de WebcamCorner et de WebcamSize.
        (CornerBox.ItemsSource, SizeBox.ItemsSource, ShapeBox.ItemsSource) = (new[] { Strings.WebcamBottomRight, Strings.WebcamBottomLeft, Strings.WebcamTopRight, Strings.WebcamTopLeft }, new[] { Strings.WebcamSmall, Strings.WebcamMedium, Strings.WebcamLarge }, new[] { Strings.WebcamRound, Strings.WebcamRectangle });
        (CornerBox.SelectedIndex, SizeBox.SelectedIndex, ShapeBox.SelectedIndex) = ((int)App.Settings.Webcam.Corner, (int)App.Settings.Webcam.Size, App.Settings.Webcam.Round ? 0 : 1);
        Loaded += (_, _) => ListCameras();
        VideoFolderText.Text = string.Format(Strings.SettingsVideoFolder, App.VideoFolder);
        ShowLogo();
        PrepareUpdates();
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        foreach (var action in Enum.GetValues<HotkeyAction>()) if (action < HotkeyAction.Preset1) AddRow(action);
        PresetsHost.Content = presets = new PresetsView(HotkeyField, ShowPresets);
        ShowPresets();
        Activated += (_, _) => // ils peuvent changer ailleurs
        {
            StartupBox.IsChecked = startup.Enabled;
            CopyBox.IsChecked = App.Settings.CopyAfterCapture;
            PointerBox.IsChecked = App.Settings.ShowPointer;
            UpdateBox.IsChecked = App.Settings.CheckUpdates;
            ReadBox.IsChecked = App.Settings.ReadCaptures;
            (SoundBox.IsChecked, MicrophoneBox.IsChecked) = (App.Settings.RecordSound, App.Settings.RecordMicrophone);
            (ClicksBox.IsChecked, KeysBox.IsChecked) = (App.Settings.ShowClicks, App.Settings.ShowKeys);
            WebcamChoices.IsEnabled = (WebcamBox.IsChecked = App.Settings.ShowWebcam) == true;
            RelayText.Text = RelayLink.IsRunning ? Strings.RelayActive : Strings.RelayAbsent;
            foreach (var action in fields.Keys) if (action != recording) ShowHotkey(action);
        };
        Deactivated += (_, _) => StopRecording();
        Closed += (_, _) => StopRecording();
    }

    void OnCopy(object sender, RoutedEventArgs e) => App.Update(App.Settings with { CopyAfterCapture = CopyBox.IsChecked == true });

    void OnRead(object sender, RoutedEventArgs e) { App.Update(App.Settings with { ReadCaptures = ReadBox.IsChecked == true }); App.ReadCaptures(); }
    void OnPointer(object sender, RoutedEventArgs e) => App.Update(App.Settings with { ShowPointer = PointerBox.IsChecked == true });

    void OnSound(object sender, RoutedEventArgs e) => App.Update(App.Settings with { RecordSound = SoundBox.IsChecked == true, RecordMicrophone = MicrophoneBox.IsChecked == true });

    /// <summary>Seuls les noms sont lus : aucune webcam ne s'allume.</summary>
    async void ListCameras()
    {
        try
        {
            var all = (await Record.Webcam.All()).Select(c => new { c.Id, c.Name }).ToList();
            CameraBox.ItemsSource = all;
            CameraBox.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            CameraBox.SelectedValue = (all.Find(c => c.Id == App.Settings.WebcamId) ?? all.FirstOrDefault())?.Id;
        }
        catch (Exception e) { Log.Error("Liste des webcams", e); }
        listing = false;
    }

    bool listing = true;

    void OnWebcam(object sender, RoutedEventArgs e)
    {
        if (listing) return; // pas encore remplies
        var now = App.Settings with { ShowWebcam = WebcamBox.IsChecked == true, WebcamId = CameraBox.SelectedValue as string ?? App.Settings.WebcamId, Webcam = new((Record.WebcamCorner)CornerBox.SelectedIndex, (Record.WebcamSize)SizeBox.SelectedIndex, ShapeBox.SelectedIndex == 0) };
        WebcamChoices.IsEnabled = now.ShowWebcam;
        if (now != App.Settings) App.Update(now);
    }

    void OnMarks(object sender, RoutedEventArgs e) => App.Update(App.Settings with { ShowClicks = ClicksBox.IsChecked == true, ShowKeys = KeysBox.IsChecked == true });

    void OnJpeg(object sender, SelectionChangedEventArgs e) { if (JpegBox.SelectedItem is int quality && quality != App.Settings.JpegQuality) App.Update(App.Settings with { JpegQuality = quality }); }

    void OnVideo(object sender, SelectionChangedEventArgs e)
    {
        if (FpsBox.SelectedItem is not int fps || QualityBox.SelectedIndex < 0) return; // pas encore remplies
        var now = App.Settings with { VideoFps = fps, VideoQuality = (Record.VideoQuality)QualityBox.SelectedIndex };
        if (now != App.Settings) App.Update(now);
    }

    void ShowPresets()
    {
        StopRecording();
        foreach (var gone in fields.Keys.Where(a => a >= HotkeyAction.Preset1).ToList()) fields.Remove(gone);
        presets.Refresh();
    }

    public static string NameOf(HotkeyAction action) => action switch { >= HotkeyAction.Preset1 => App.Settings.Presets.ElementAtOrDefault(action - HotkeyAction.Preset1)?.Name ?? Strings.SettingsPresets, HotkeyAction.Capture => Strings.ActionCapture, HotkeyAction.LastRegion => Strings.ActionLastRegion, HotkeyAction.Draw => Strings.ActionDraw, HotkeyAction.Pins => Strings.ActionPins, HotkeyAction.Pause => Strings.ActionPause, _ => Strings.ActionRecord };

    void AddRow(HotkeyAction action)
    {
        int row = HotkeyGrid.RowDefinitions.Count;
        HotkeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var (field, clear) = Fields(action);
        (field.Margin, clear.Margin) = (new(0, 4, 8, 4), new(0, 4, 0, 4));
        UIElement[] cells = [new TextBlock { Text = NameOf(action), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, field, clear];
        for (int column = 0; column < cells.Length; column++)
        {
            Grid.SetRow(cells[column], row);
            Grid.SetColumn(cells[column], column);
            HotkeyGrid.Children.Add(cells[column]);
        }
    }

    (Button Field, Button Clear) Fields(HotkeyAction action)
    {
        var field = fields[action] = new Button { MinWidth = 200 };
        var clear = new Button { Content = Strings.HotkeyClear };
        AutomationProperties.SetName(clear, string.Format(Strings.HotkeyClearFor, NameOf(action)));
        field.Click += (_, _) => StartRecording(action);
        field.PreviewKeyDown += OnFieldKey;
        field.LostKeyboardFocus += (_, _) => { if (recording == action) StopRecording(); };
        clear.Click += (_, _) => Choose(action, null);
        ShowHotkey(action);
        return (field, clear);
    }

    StackPanel HotkeyField(HotkeyAction action)
    {
        var (field, clear) = Fields(action);
        clear.Margin = new(8, 0, 0, 0);
        return new() { Orientation = Orientation.Horizontal, Children = { field, clear } };
    }

    void ShowHotkey(HotkeyAction action)
    {
        string text = hotkeys[action]?.Display() ?? Strings.HotkeyNone;
        fields[action].Content = text;
        AutomationProperties.SetName(fields[action], $"{NameOf(action)}, {text}");
    }

    void StartRecording(HotkeyAction action)
    {
        StopRecording();
        recording = action;
        HotkeyMessage.Text = "";
        fields[action].Content = Strings.HotkeyPress;
        AutomationProperties.SetName(fields[action], Strings.HotkeyPress);
        hotkeys.Recorder = h => Choose(action, h); // Impr. écran et les raccourcis déjà actifs n'arrivent pas jusqu'à la fenêtre
    }

    void StopRecording()
    {
        if (recording is not { } action) return;
        recording = null;
        hotkeys.Recorder = null;
        ShowHotkey(action);
    }

    void OnFieldKey(object sender, KeyEventArgs e)
    {
        if (recording is not { } action) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return; // changer de champ annule la saisie
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin || e.IsRepeat) return;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) StopRecording();
        else Choose(action, new Hotkey(Keyboard.Modifiers, key));
    }

    void Choose(HotkeyAction action, Hotkey? hotkey)
    {
        var result = hotkeys.Set(action, hotkey);
        string name = hotkey?.Display() ?? "";
        HotkeyMessage.Text = result switch
        {
            HotkeyResult.Ok => App.Update(App.Settings.With(action, hotkey)) ? "" : Strings.SettingsSaveError,
            HotkeyResult.Unusable => string.Format(Strings.HotkeyUnusable, name),
            HotkeyResult.ReservedByWindows => string.Format(Strings.HotkeyReserved, name),
            HotkeyResult.UsedByCrow => string.Format(Strings.HotkeyUsedByCrow, name, NameOf(hotkeys.Owner(hotkey!.Value)!.Value)),
            _ => string.Format(Strings.HotkeyUsedElsewhere, name),
        };
        StopRecording();
        ShowHotkey(action);
    }

    void OnTheme(object sender, SelectionChangedEventArgs e)
    {
        var theme = (AppTheme)ThemeBox.SelectedIndex;
        if (theme == App.Settings.Theme) return;
        Palette.Apply(theme);
        bool saved = App.Update(App.Settings with { Theme = theme });
        ShowLogo();
        if (!saved) MessageBox.Show(this, Strings.SettingsSaveError, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void OnStartup(object sender, RoutedEventArgs e)
    {
        try { startup.Enabled = StartupBox.IsChecked == true; }
        catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Error("Lancement au démarrage", x);
            StartupBox.IsChecked = startup.Enabled;
            MessageBox.Show(this, Strings.StartupError, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void ShowLogo()
    {
        bool mono = App.Settings.Theme is AppTheme.MonoInk or AppTheme.MonoWhite;
        AppLogo.Visibility = mono ? Visibility.Collapsed : Visibility.Visible;
        MonoLogo.Visibility = mono ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnClose(object sender, RoutedEventArgs e) => Close();

    void OnSupport(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception x) { Log.Error("Messagerie", x); } // aucune messagerie : l'adresse reste lisible
    }

    void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(App.LogFolder);
        Process.Start(new ProcessStartInfo(App.LogFolder) { UseShellExecute = true })?.Dispose();
    }
}
