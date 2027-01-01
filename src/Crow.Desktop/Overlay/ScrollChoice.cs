using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Overlay;

/// <summary>Avant une page qui défile : par CROW, ou à la main (CAP-12).</summary>
sealed class ScrollChoice : Window
{
    /// <summary>La question à l'écran.</summary>
    internal static ScrollChoice? Current { get; private set; }
    bool? chosen;

    /// <param name="byHand">Choix proposé, celui d'Entrée.</param>
    ScrollChoice(bool byHand)
    {
        (Title, Width, SizeToContent, CanResize, ShowInTaskbar, Topmost, WindowStartupLocation) = (Strings.ModeScroll, 480, SizeToContent.Height, false, false, true, WindowStartupLocation.CenterScreen);
        Content = new StackPanel
        {
            Margin = new(20), Spacing = 14,
            Children =
            {
                new TextBlock { Text = Strings.ScrollAsk, FontSize = 16, FontWeight = FontWeight.SemiBold },
                new UniformGrid { Rows = 1, ColumnSpacing = 8, Children = { Choice("M8 2V14M3.5 9.5L8 14L12.5 9.5", Strings.ScrollAskAuto, Strings.ScrollAskAutoHint, false), Choice("M4.5 5.5A3.5 3.5 0 0 1 11.5 5.5V10.5A3.5 3.5 0 0 1 4.5 10.5ZM8 4.5V7", Strings.ScrollAskHand, Strings.ScrollAskHandHint, true) } },
                new TextBlock { Text = Strings.ScrollAskEnd, TextWrapping = TextWrapping.Wrap },
            },
        };
        XYFocus.SetNavigationModes(this, XYFocusNavigationModes.Keyboard); // les flèches passent d'un choix à l'autre
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };

        Button Choice(string icon, string name, string hint, bool hand)
        {
            var sign = new LayoutTransformControl { Child = Ui.Icon(icon), LayoutTransform = new ScaleTransform(1.75, 1.75), HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 2, 0, 10) };
            var label = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var more = new TextBlock { Text = hint, Classes = { "small" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new(0, 4, 0, 0) };
            var button = new Button { Content = new StackPanel { Children = { sign, label, more } }, Padding = new(12), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetHelpText(button, hint);
            button.Click += (_, _) => { chosen = hand; Close(); };
            if (hand != byHand) return button;
            button.Classes.Add("accent");
            Opened += (_, _) => button.Focus();
            return button;
        }
    }

    /// <summary>Vrai : à la main. Faux : par CROW. null : l'utilisateur renonce.</summary>
    public static Task<bool?> Ask(bool byHand)
    {
        var done = new TaskCompletionSource<bool?>();
        var window = Current = new ScrollChoice(byHand);
        window.Closed += (_, _) => { Current = null; done.TrySetResult(window.chosen); };
        window.Show();
        window.Activate();
        return done.Task;
    }
}
