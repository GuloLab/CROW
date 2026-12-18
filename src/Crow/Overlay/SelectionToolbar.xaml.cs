using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Crow.Overlay;

/// <summary>Barre du sélecteur : les modes qui se choisissent sans tracer. Chaque bouton rappelle sa touche.</summary>
sealed partial class SelectionToolbar : UserControl
{
    readonly SelectionSession session;

    public SelectionToolbar(SelectionSession session)
    {
        this.session = session;
        InitializeComponent();
    }

    public void Show(string hint, bool hasLast, double width)
    {
        (Hint.Text, LastButton.IsEnabled, Visibility) = (hint, hasLast, Visibility.Visible);
        Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(this, Math.Round((width - DesiredSize.Width) / 2));
        Canvas.SetTop(this, 24);
    }

    void OnScreen(object sender, RoutedEventArgs e) => session.Press(Key.E, 0);
    void OnAll(object sender, RoutedEventArgs e) => session.Press(Key.T, 0);
    void OnLast(object sender, RoutedEventArgs e) => session.Press(Key.D, 0);
}
