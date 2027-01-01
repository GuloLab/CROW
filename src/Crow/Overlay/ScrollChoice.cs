using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Avant une page qui défile : par CROW, ou à la main (CAP-12).</summary>
sealed class ScrollChoice : Window
{
    readonly TaskCompletionSource<bool?> done = new();
    bool? chosen;

    /// <param name="byHand">Choix proposé, celui d'Entrée.</param>
    public ScrollChoice(bool byHand)
    {
        (Title, Width, SizeToContent, ResizeMode, ShowInTaskbar, Topmost, WindowStartupLocation) = (Strings.ModeScroll, 480, SizeToContent.Height, ResizeMode.NoResize, false, true, WindowStartupLocation.CenterScreen);
        SetResourceReference(BackgroundProperty, Palette.BackgroundKey);
        Content = new StackPanel
        {
            Margin = new(20),
            Children =
            {
                new TextBlock { Text = Strings.ScrollAsk, FontSize = 16, FontWeight = FontWeights.SemiBold },
                new UniformGrid { Rows = 1, Margin = new(-4, 14, -4, 14), Children = { Choice("M8 2V14M3.5 9.5L8 14L12.5 9.5", Strings.ScrollAskAuto, Strings.ScrollAskAutoHint, false), Choice("M4.5 5.5A3.5 3.5 0 0 1 11.5 5.5V10.5A3.5 3.5 0 0 1 4.5 10.5ZM8 4.5V7", Strings.ScrollAskHand, Strings.ScrollAskHandHint, true) } },
                new TextBlock { Text = Strings.ScrollAskEnd, TextWrapping = TextWrapping.Wrap },
            },
        };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        Closed += (_, _) => done.TrySetResult(chosen);

        Button Choice(string icon, string name, string hint, bool hand)
        {
            var sign = new Path { Data = Geometry.Parse(icon), LayoutTransform = new ScaleTransform(1.75, 1.75), Margin = new(0, 2, 0, 10) };
            sign.SetResourceReference(StyleProperty, "Icon");
            var label = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var more = new TextBlock { Text = hint, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new(0, 4, 0, 0) };
            var button = new Button { Content = new StackPanel { Children = { sign, label, more } }, Margin = new(4, 0, 4, 0), Padding = new(12), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetHelpText(button, hint);
            button.Click += (_, _) => { chosen = hand; Shell.Foreground.Yield(this); Close(); }; // la page retrouve le clavier : à la main, elle défile aussi par ses touches
            if (hand != byHand) return button;
            button.SetResourceReference(StyleProperty, "AccentButtonStyle");
            Loaded += (_, _) => button.Focus();
            return button;
        }
    }

    /// <summary>Vrai : à la main. Faux : par CROW. null : l'utilisateur renonce.</summary>
    internal Task<bool?> Answer => done.Task;

    public Task<bool?> Ask()
    {
        PInvoke.SetWindowDisplayAffinity((HWND)new WindowInteropHelper(this).EnsureHandle(), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE); // Windows la fait disparaître en fondu : elle serait dans la première image
        Show();
        Shell.Foreground.Take(this);
        return Answer;
    }
}
