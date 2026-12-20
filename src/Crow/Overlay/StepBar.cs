using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Barre d'un guide en cours : nombre d'étapes, retirer la dernière, terminer. Absente des images ; ses clics ne sont pas des étapes.</summary>
sealed class StepBar : Window
{
    readonly TextBlock count = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 20, TextAlignment = TextAlignment.Center };
    readonly Border undo;

    public StepBar(Action undo, Action done)
    {
        (Width, Height, WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (300, 56, WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        Title = Strings.GuideBar;
        Background = Brushes.Transparent;
        Foreground = Mark.Plume;
        var dot = new Ellipse { Width = 12, Height = 12, Fill = Mark.Red, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0), ToolTip = RecordingBar.Tip(Strings.GuideBarHint) };
        this.undo = RecordingBar.Button(new Path { Data = Geometry.Parse("M4.5 1L1 4.5L4.5 8M1 4.5H8A3.2 3.2 0 0 1 8 11H5"), Stroke = Mark.Plume, StrokeThickness = 1.8, Width = 12, Height = 12 }, Mark.Hover, new(14, 0, 0, 0), undo);
        RecordingBar.Label(this.undo, Strings.GuideUndo);
        var end = RecordingBar.Button(new Path { Data = Geometry.Parse("M1.5 6.5L4.8 10L10.5 2.5"), Stroke = Mark.Ink, StrokeThickness = 2, Width = 12, Height = 12 }, Mark.Amber, new(6, 0, 0, 0), done);
        RecordingBar.Label(end, Strings.GuideDone);
        Content = new Border
        {
            Background = Mark.Ink, BorderBrush = Mark.Edge, BorderThickness = new(1), CornerRadius = new(8), Padding = new(14, 6, 6, 6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, count, this.undo, end } },
        };
        MouseLeftButtonDown += (_, _) => DragMove();
        SourceInitialized += (_, _) => Shell.Foreground.Float(this, Displays.UnderPointer());
        Count = 0;
    }

    public int Count { set { count.Text = value.ToString(); (undo.Opacity, undo.IsHitTestVisible) = (value > 0 ? 1 : 0.35, value > 0); } }

    /// <summary>Faux si Windows refuse de l'exclure des images : elle serait sur chaque étape.</summary>
    public bool Open()
    {
        if (!PInvoke.SetWindowDisplayAffinity((HWND)new WindowInteropHelper(this).EnsureHandle(), WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) { Log.Info("Barre du guide refusée : elle serait dans les images"); return false; }
        Show();
        return true;
    }
}
