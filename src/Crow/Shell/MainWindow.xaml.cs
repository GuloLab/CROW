using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;

namespace Crow.Shell;

/// <summary>Fenêtre de CROW : chaque mode capture aussitôt, et l'historique est rangé par jour.</summary>
sealed partial class MainWindow : Window
{
    readonly HistoryView captures = new(days: true);
    double full = 640; // hauteur avec l'historique

    static App App => (App)Application.Current;

    public MainWindow()
    {
        InitializeComponent();
        Host.Child = captures;
        foreach (int s in Countdown.Choices)
        {
            var choice = new RadioButton { Style = (Style)Resources["Delay"], Content = s == 0 ? Strings.DelayNone : string.Format(Strings.DelaySeconds, s), Tag = s, IsChecked = s == 0 };
            AutomationProperties.SetName(choice, $"{Strings.Delay} : {choice.Content}");
            Delays.Children.Add(choice);
        }
        captures.Opened += path => App.OpenProject(path, null);
        captures.Reported += Say;
        captures.Changed += () => CountText.Text = captures.Count switch { 0 => "", 1 => Strings.HistoryOne, _ => string.Format(Strings.HistoryCount, captures.Count) };
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        Activated += (_, _) => Follow();
        Deactivated += (_, _) => Message.Text = "";
        ShowHistory(App.Settings.ShowDays);
        Follow();
        Loaded += (_, _) => ZoneButton.Focus();
    }

    /// <summary>Choix qui ont pu changer ailleurs, et jours : « Aujourd'hui » ne l'est plus après minuit.</summary>
    void Follow()
    {
        CopyBox.IsChecked = App.Settings.CopyAfterCapture;
        PointerButton.IsChecked = App.Settings.ShowPointer;
        AutomationProperties.SetHelpText(ZoneButton, App.Settings.CaptureHotkey?.Display() ?? Strings.ModeZoneHint);
        AutomationProperties.SetHelpText(LastButton, App.Settings.LastRegionHotkey?.Display() ?? Strings.ModeLastHint);
        captures.Arrange();
    }

    void Capture(CaptureKind mode) => App.Capture(this, mode, (int)Delays.Children.Cast<RadioButton>().First(d => d.IsChecked == true).Tag);
    void OnZone(object sender, RoutedEventArgs e) => Capture(CaptureKind.Zone);
    void OnScreen(object sender, RoutedEventArgs e) => Capture(CaptureKind.Screen);
    void OnAll(object sender, RoutedEventArgs e) => Capture(CaptureKind.AllScreens);
    void OnLast(object sender, RoutedEventArgs e) => Capture(CaptureKind.LastZone);

    void OnCopy(object sender, RoutedEventArgs e) => App.Update(App.Settings with { CopyAfterCapture = CopyBox.IsChecked == true });
    void OnPointer(object sender, RoutedEventArgs e) => App.Update(App.Settings with { ShowPointer = PointerButton.IsChecked == true });
    void OnSettings(object sender, RoutedEventArgs e) => App.ShowSettings();
    void OnFolder(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(App.LibraryFolder) { UseShellExecute = true })?.Dispose();
    void OnVideo(object sender, RoutedEventArgs e)
    {
        var choice = new Microsoft.Win32.OpenFileDialog { Filter = Strings.VideoFilter + "|*.mp4", InitialDirectory = Directory.Exists(App.VideoFolder) ? App.VideoFolder : "" };
        if (choice.ShowDialog(this) == true) App.OpenVideo(choice.FileName);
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
        if (!shown && IsLoaded && captures.IsEnabled && WindowState == WindowState.Normal) full = ActualHeight;
        captures.IsEnabled = shown;
        captures.Height = shown ? double.NaN : 0;
        FolderButton.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        HistoryArrow.Data = Geometry.Parse(shown ? "M4 6 L8 10 L12 6" : "M4 10 L8 6 L12 10");
        HistoryText.Text = shown ? Strings.Hide : Strings.Show;
        AutomationProperties.SetName(HistoryButton, shown ? Strings.HistoryHide : Strings.HistoryShow);
        MinHeight = shown ? 420 : 0;
        SizeToContent = shown ? SizeToContent.Manual : SizeToContent.Height;
        if (shown) Height = full;
    }

    void Say(string text)
    {
        Message.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(Message).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // lecteur d'écran
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || (Keyboard.Modifiers, e.Key) != (ModifierKeys.Control, Key.H)) return;
        ToggleHistory();
        e.Handled = true;
    }
}
