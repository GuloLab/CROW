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
        foreach (var b in Uses.Children.OfType<ButtonBase>().Concat(Buttons.Children.OfType<ButtonBase>()))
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
        foreach (var shape in ZoneShape.Choices.Prepend(null))
        {
            var choice = new RadioButton { Style = (Style)FindResource("BarItem"), Content = shape?.Display() ?? Strings.ShapeFree, Tag = shape };
            choice.Click += (_, _) => { ShapeMenu.Visibility = Visibility.Collapsed; session.Constrain(shape); };
            Shapes.Children.Add(choice);
        }
        IsVisibleChanged += (_, _) => (DelayMenu.Visibility, ShapeMenu.Visibility, ((RadioButton)Delays.Children[0]).IsChecked) = (Visibility.Collapsed, Visibility.Collapsed, true);
    }

    /// <param name="hint">Vide, sauf quand une touche reste sans effet visible.</param>
    /// <param name="width">Largeur de l'écran : la barre passe à la ligne sur un écran étroit.</param>
    public void Show(string hint, bool hasLast, double width)
    {
        var before = (Hint.Visibility, SoundButton.Visibility, ShapeText.Text);
        (Hint.Text, Hint.Visibility, LastButton.IsEnabled, Visibility, MaxWidth) = (hint, hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed, hasLast, Visibility.Visible, width - 32);
        (ZoneButton.IsChecked, WindowButton.IsChecked, ElementButton.IsChecked, PointerButton.IsChecked) = (session.Aim == Aim.Zone, session.Aim == Aim.Window, session.Aim == Aim.Element, session.ShowPointer || session.Filming && App.Settings.ShowClicks);
        foreach (RadioButton shape in Shapes.Children) shape.IsChecked = Equals(shape.Tag, session.Shape);
        ShapeText.Text = session.Shape?.Display();
        ShapeText.Visibility = session.Shape is null ? Visibility.Collapsed : Visibility.Visible;
        bool film = session.Filming;
        for (int i = 0; i < Uses.Children.Count; i++) ((RadioButton)Uses.Children[i]).IsChecked = i == (int)session.Use; // même ordre que CaptureUse
        VideoButton.IsEnabled = !App.IsFilming;
        SoundButton.Visibility = MicrophoneButton.Visibility = WebcamButton.Visibility = ClicksButton.Visibility = KeysButton.Visibility = film ? Visibility.Visible : Visibility.Collapsed;
        (WebcamButton.IsChecked, SoundButton.IsChecked, MicrophoneButton.IsChecked, ClicksButton.IsChecked, KeysButton.IsChecked) = (App.Settings.ShowWebcam, App.Settings.RecordSound, App.Settings.RecordMicrophone, App.Settings.ShowClicks, App.Settings.ShowKeys);
        foreach (var button in new[] { ZoneButton, WindowButton, VideoButton }) // rouge : réservé à la vidéo
            (button.Resources["Chosen"], button.Resources["OnChosen"]) = film ? (Mark.Red, Brushes.White) : (FindResource("Chosen"), FindResource("OnChosen"));
        if (before != (Hint.Visibility, SoundButton.Visibility, ShapeText.Text)) UpdateLayout(); // sans cela, la mesure rend l'ancienne largeur
        Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(this, Math.Round((width - DesiredSize.Width) / 2));
        Canvas.SetTop(this, 24);
    }

    void OnKey(object sender, RoutedEventArgs e) => session.Press(Enum.Parse<Key>((string)((ButtonBase)sender).Tag), 0);

    void OnUse(object sender, RoutedEventArgs e) => session.UseFor((CaptureUse)Uses.Children.IndexOf((UIElement)sender));

    void OnDelay(object sender, RoutedEventArgs e) => Unfold(DelayMenu, DelayButton);
    void OnShape(object sender, RoutedEventArgs e) => Unfold(ShapeMenu, ShapeButton);

    void Unfold(Border menu, UIElement under)
    {
        bool open = menu.Visibility == Visibility.Visible;
        DelayMenu.Visibility = ShapeMenu.Visibility = Visibility.Collapsed;
        menu.Margin = new(under.TranslatePoint(default, this).X, 4, 0, 0);
        if (!open) menu.Visibility = Visibility.Visible;
    }

    void OnSettings(object sender, RoutedEventArgs e) { session.Close(); ((App)Application.Current).ShowSettings(); }
    void OnClose(object sender, RoutedEventArgs e) => session.Close();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) => e.Handled = true; // entre deux boutons, un clic ne commence pas une zone
}
