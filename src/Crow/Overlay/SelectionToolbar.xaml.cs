using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Overlay;

/// <summary>Barre du sélecteur : que capturer, quand, avec ou sans le pointeur. Que des icônes : le nom, la touche et l'explication sont dans l'infobulle.</summary>
sealed partial class SelectionToolbar : UserControl
{
    readonly SelectionSession session;

    public SelectionToolbar(SelectionSession session)
    {
        this.session = session;
        InitializeComponent();
        foreach (var b in new[] { PhotoButton, VideoButton, PinButton }.Concat(Buttons.Children.OfType<ButtonBase>()))
        {
            var (name, tip) = (AutomationProperties.GetName(b), (string)b.ToolTip);
            b.ToolTip = (b.Tag is string key ? $"{name} ({key})" : name) + (tip == name ? "" : "\n" + tip);
        }
        foreach (int s in Countdown.Choices)
        {
            // 0 s referme la liste : le sélecteur est déjà ouvert.
            var choice = new RadioButton { Style = (Style)FindResource("BarItem"), Content = string.Format(Strings.DelaySeconds, s), IsChecked = s == 0 };
            choice.Click += (_, _) => { if (s == 0) DelayMenu.Visibility = Visibility.Collapsed; else session.Close(delay: s); };
            Delays.Children.Add(choice);
        }
        IsVisibleChanged += (_, _) => (DelayMenu.Visibility, ((RadioButton)Delays.Children[0]).IsChecked) = (Visibility.Collapsed, true);
    }

    /// <param name="hint">Vide, sauf quand une touche reste sans effet visible.</param>
    /// <param name="width">Largeur de l'écran : la barre passe à la ligne sur un écran étroit.</param>
    public void Show(string hint, bool hasLast, bool windowsOnly, double width)
    {
        var before = (Hint.Visibility, SoundButton.Visibility);
        (Hint.Text, Hint.Visibility, LastButton.IsEnabled, Visibility, MaxWidth) = (hint, hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed, hasLast, Visibility.Visible, width - 32);
        (ZoneButton.IsChecked, WindowButton.IsChecked, PointerButton.IsChecked) = (!windowsOnly, windowsOnly, App.Settings.ShowPointer || session.Filming && App.Settings.ShowClicks);
        bool film = session.Filming;
        (PhotoButton.IsChecked, VideoButton.IsChecked, PinButton.IsChecked, VideoButton.IsEnabled) = (!film && !session.Pinning, film, session.Pinning, !App.IsFilming);
        SoundButton.Visibility = MicrophoneButton.Visibility = WebcamButton.Visibility = ClicksButton.Visibility = KeysButton.Visibility = film ? Visibility.Visible : Visibility.Collapsed;
        (WebcamButton.IsChecked, SoundButton.IsChecked, MicrophoneButton.IsChecked, ClicksButton.IsChecked, KeysButton.IsChecked) = (App.Settings.ShowWebcam, App.Settings.RecordSound, App.Settings.RecordMicrophone, App.Settings.ShowClicks, App.Settings.ShowKeys);
        foreach (var button in new[] { ZoneButton, WindowButton, VideoButton }) // rouge : réservé à la vidéo
            (button.Resources["Chosen"], button.Resources["OnChosen"]) = film ? (Mark.Red, Brushes.White) : (FindResource("Chosen"), FindResource("OnChosen"));
        if (before != (Hint.Visibility, SoundButton.Visibility)) UpdateLayout(); // sans cela, la mesure rend l'ancienne largeur
        Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(this, Math.Round((width - DesiredSize.Width) / 2));
        Canvas.SetTop(this, 24);
    }

    void OnKey(object sender, RoutedEventArgs e) => session.Press(Enum.Parse<Key>((string)((ButtonBase)sender).Tag), 0);

    void OnPhoto(object sender, RoutedEventArgs e) => session.Film(false);
    void OnVideo(object sender, RoutedEventArgs e) => session.Film(true);
    void OnPin(object sender, RoutedEventArgs e) => session.Film(false, pin: true);

    void OnDelay(object sender, RoutedEventArgs e)
    {
        DelayMenu.Margin = new(DelayButton.TranslatePoint(default, this).X, 4, 0, 0);
        DelayMenu.Visibility = DelayMenu.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnSettings(object sender, RoutedEventArgs e) { session.Close(); ((App)Application.Current).ShowSettings(); }
    void OnClose(object sender, RoutedEventArgs e) => session.Close();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) => e.Handled = true; // entre deux boutons, un clic ne commence pas une zone
}
