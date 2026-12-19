using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Resources;

namespace Crow.Shell;

/// <summary>Compte à rebours, en haut de l'écran du pointeur. Il ne prend jamais le clavier : un menu ouvert pendant l'attente le reste.</summary>
sealed class Countdown : Window
{
    /// <summary>Secondes proposées ; 0 : pas d'attente.</summary>
    public static readonly int[] Choices = [0, 3, 5, 10];
    readonly TextBlock number = new() { FontSize = 40, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly TaskCompletionSource<bool> done = new();
    int left;

    Countdown(int seconds)
    {
        (Width, Height, WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (220, 108, WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Title = Strings.CountdownTitle;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        left = seconds;
        number.Text = left.ToString();
        AutomationProperties.SetLiveSetting(number, AutomationLiveSetting.Polite);
        var box = new Border { CornerRadius = new(8), BorderThickness = new(1), Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { number, new TextBlock { Text = Strings.CountdownCancel, HorizontalAlignment = HorizontalAlignment.Center } } } };
        box.SetResourceReference(Border.BackgroundProperty, Palette.BackgroundKey);
        box.SetResourceReference(Border.BorderBrushProperty, "TextFillColorPrimaryBrush");
        box.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        Content = box;
        MouseLeftButtonUp += (_, _) => End(false);
        timer.Tick += (_, _) => { if (--left == 0) End(true); else number.Text = left.ToString(); };
        SourceInitialized += (_, _) => Shell.Foreground.Float(this, Displays.UnderPointer());
    }

    public static Countdown Start(int seconds)
    {
        var c = new Countdown(seconds);
        c.Show();
        c.timer.Start();
        return c;
    }

    /// <summary>Vrai s'il faut capturer, faux si l'utilisateur a renoncé. La fenêtre a alors déjà quitté l'écran.</summary>
    public Task<bool> Done => done.Task;

    public void End(bool capture)
    {
        timer.Stop();
        Shell.Foreground.Hide([this]);
        Close();
        done.TrySetResult(capture);
    }
}
