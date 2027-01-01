using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Crow.Resources;

namespace Crow.Shell;

/// <summary>Message ou question aux couleurs de CROW : la boîte de Windows ne suit pas son thème.</summary>
sealed class Dialog : Window
{
    /// <param name="yes">Réponse proposée, celle d'Entrée. Échap ou la croix valent toujours non.</param>
    internal Dialog(string title, string text, bool question, bool yes = false)
    {
        (Title, Width, SizeToContent, ResizeMode) = (title, 460, SizeToContent.Height, ResizeMode.NoResize);
        SetResourceReference(BackgroundProperty, Palette.BackgroundKey);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string name, bool answer, bool first)
        {
            var button = new Button { Content = name, MinWidth = 100, Margin = new(8, 0, 0, 0), IsDefault = first, IsCancel = !answer };
            button.Click += (_, _) => DialogResult = answer;
            buttons.Children.Add(button);
            if (!first) return;
            button.SetResourceReference(StyleProperty, "AccentButtonStyle");
            AutomationProperties.SetHelpText(button, text); // lu avec le bouton, le premier à recevoir le clavier
            Loaded += (_, _) => button.Focus();
        }
        if (question) Add(Strings.Yes, true, yes);
        Add(question ? Strings.No : Strings.Ok, false, !yes);
        Content = new StackPanel { Margin = new(20), Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 20) }, buttons } };
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
    }

    public static bool Ask(Window? owner, string title, string text, bool yes = false) => Open(owner, new(title, text, question: true, yes));
    public static void Tell(Window? owner, string title, string text) => Open(owner, new(title, text, question: false));

    /// <param name="owner">null : la fenêtre de CROW qui a le clavier ; sinon, au milieu de l'écran.</param>
    static bool Open(Window? owner, Dialog dialog)
    {
        owner ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        (dialog.ShowInTaskbar, dialog.WindowStartupLocation) = (owner is null, owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner);
        if (owner is null) dialog.Loaded += (_, _) => Shell.Foreground.Take(dialog);
        else (dialog.Owner, dialog.Topmost) = (owner, owner.Topmost);
        return dialog.ShowDialog() == true;
    }
}
