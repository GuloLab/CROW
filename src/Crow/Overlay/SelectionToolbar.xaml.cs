using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Overlay;

/// <summary>Barre du sélecteur : que capturer, quand, avec ou sans le pointeur. Chaque bouton rappelle sa touche.</summary>
sealed partial class SelectionToolbar : UserControl
{
    readonly SelectionSession session;

    public SelectionToolbar(SelectionSession session)
    {
        this.session = session;
        InitializeComponent();
        foreach (int s in Countdown.Choices)
        {
            // « Aucun » referme la liste : le sélecteur est déjà ouvert.
            var choice = new RadioButton { Style = (Style)Resources["Item"], Content = s == 0 ? Strings.DelayNone : string.Format(Strings.DelaySeconds, s), IsChecked = s == 0 };
            choice.Click += (_, _) => { if (s == 0) DelayMenu.Visibility = Visibility.Collapsed; else session.Close(delay: s); };
            Delays.Children.Add(choice);
        }
        IsVisibleChanged += (_, _) => (DelayMenu.Visibility, ((RadioButton)Delays.Children[0]).IsChecked) = (Visibility.Collapsed, true);
    }

    /// <param name="width">Largeur de l'écran : la barre passe à la ligne sur un écran étroit.</param>
    public void Show(string hint, bool hasLast, bool windowsOnly, double width)
    {
        (Hint.Text, LastButton.IsEnabled, Visibility, MaxWidth) = (hint, hasLast, Visibility.Visible, width - 32);
        (ZoneButton.IsChecked, WindowButton.IsChecked, PointerButton.IsChecked) = (!windowsOnly, windowsOnly, App.Settings.ShowPointer);
        Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(this, Math.Round((width - DesiredSize.Width) / 2));
        Canvas.SetTop(this, 24);
    }

    void OnKey(object sender, RoutedEventArgs e) => session.Press(Enum.Parse<Key>((string)((ButtonBase)sender).Tag), 0);

    void OnDelay(object sender, RoutedEventArgs e)
    {
        DelayMenu.Margin = new(DelayButton.TranslatePoint(default, this).X, 4, 0, 0);
        DelayMenu.Visibility = DelayMenu.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnSettings(object sender, RoutedEventArgs e) { session.Close(); ((App)Application.Current).ShowSettings(); }
    void OnClose(object sender, RoutedEventArgs e) => session.Close();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) => e.Handled = true; // entre deux boutons, un clic ne commence pas une zone
}
