using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Path = Avalonia.Controls.Shapes.Path;
using PixelRect = Crow.Capture.PixelRect;

namespace Crow.Overlay;

/// <summary>Petite barre devant tout le reste, pendant que CROW travaille. Que des icônes : les mots sont dans les infobulles. Elle ne prend jamais le clavier.</summary>
abstract class CaptureBar : Window
{
    const int High = 48, Gap = 12;
    protected const string Tick = "M1.5 6.5L4.8 10L10.5 2.5", Cross = "M2 2L10 10M10 2L2 10", Back = "M4.5 1L1 4.5L4.5 8M1 4.5H8A3.2 3.2 0 0 1 8 11H5";
    PlacementMode tips = PlacementMode.Bottom;

    protected CaptureBar(string title, int wide)
    {
        (Title, Width, Height, WindowDecorations, CanResize, ShowInTaskbar, ShowActivated, Topmost, WindowStartupLocation) = (title, wide, High, WindowDecorations.None, false, false, false, true, WindowStartupLocation.Manual);
        this.Tinted(ForegroundProperty, Ui.Text); // et le fond de toutes les fenêtres de CROW : clair ou sombre, comme elles
        X11Properties.SetNetWmWindowType(this, X11NetWmWindowType.Utility);
    }

    protected void Fill(Control[] state, Control[] buttons)
    {
        var right = Ui.Row(6, buttons);
        DockPanel.SetDock(right, Dock.Right);
        var back = new Border { BorderBrush = Mark.Edge.Screen(), BorderThickness = new(1), Padding = new(13, 5, 5, 5), Child = new DockPanel { Children = { right, Ui.Row(0, state) } } };
        Content = back;
        Ui.Movable(this, back);
    }

    protected void Label(Control on, string name) { if (Equals(ToolTip.GetTip(on), name)) return; ToolTip.SetTip(on, name); ToolTip.SetPlacement(on, tips); AutomationProperties.SetName(on, name); }
    protected static TextBlock Number() => new() { FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
    protected static Path Sign(string data, string ink = Ui.Text) => new Path { Data = Geometry.Parse(data), StrokeThickness = 2, Width = 12, Height = 12 }.Tinted(Shape.StrokeProperty, ink);
    /// <summary>Couleur du thème à cet instant.</summary>
    protected IBrush Color(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Mark.Amber.Screen();
    protected Border Button(Control symbol, IBrush back, Action click, string? name = null)
    {
        var b = new Border { Background = back, CornerRadius = new(5), Padding = new(14, 10), Cursor = new(StandardCursorType.Hand), Child = symbol };
        b.PointerPressed += (_, e) => e.Handled = true; // ne déplace pas la barre
        b.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) click(); };
        if (name is not null) Label(b, name);
        return b;
    }

    /// <summary>Son identifiant, pour la retirer d'une image.</summary>
    internal nuint Handle => TryGetPlatformHandle() is { } h ? (nuint)h.Handle : 0;

    /// <summary>La pose hors de cette zone, donnée à l'échelle où se placent les fenêtres ; faute de place, en haut de l'écran si <paramref name="over"/> le permet. Faux si elle n'a nulle part où aller.</summary>
    protected bool Place(PixelRect zone, bool over)
    {
        if (Spot(zone, over, Width) is not var (x, y)) return false;
        tips = y > zone.Y ? PlacementMode.Bottom : PlacementMode.Top;
        foreach (var c in Content is Border { Child: DockPanel { Children: [Panel right, Panel left] } } ? right.Children.Concat(left.Children) : []) ToolTip.SetPlacement(c, tips);
        Position = new(x, y);
        return true;
    }

    protected static (int X, int Y)? Spot(PixelRect zone, bool over, double wide)
    {
        var screens = App.Layout().Screens;
        var on = screens.OrderByDescending(s => s.Intersect(zone) is var part ? (long)part.Width * part.Height : 0).FirstOrDefault();
        double scale = screens.Count == 0 ? 1 : App.ScaleAt(on);
        var (width, height, gap) = ((int)(wide * scale), (int)(High * scale), (int)(Gap * scale));
        return PlaceFor(zone, screens, width, height, gap) ?? (over && !on.IsEmpty ? (on.X + (on.Width - width) / 2, on.Y + gap) : null);
    }

    /// <summary>Où la poser sans qu'elle soit dans l'image : au-dessus de la zone, en dessous, à côté, sinon sur un autre écran. null : nulle part.</summary>
    internal static (int X, int Y)? PlaceFor(PixelRect zone, IReadOnlyList<PixelRect> screens, int width, int height, int gap)
    {
        foreach (var s in screens.OrderByDescending(s => s.Intersect(zone) is var part ? (long)part.Width * part.Height : 0))
        {
            int x = Math.Clamp(zone.X + (zone.Width - width) / 2, s.X, Math.Max(s.X, s.Right - width)), y = Math.Clamp(zone.Y + (zone.Height - height) / 2, s.Y, Math.Max(s.Y, s.Bottom - height));
            foreach (var (left, top) in new[] { (x, zone.Y - gap - height), (x, zone.Bottom + gap), (zone.Right + gap, y), (zone.X - gap - width, y), (s.X + (s.Width - width) / 2, s.Y + gap) })
                if (new PixelRect(left, top, width, height) is var box && box.Intersect(s) == box && box.Intersect(zone).IsEmpty) return (left, top);
        }
        return null;
    }
}

/// <summary>Barre du défilement en cours : hauteur assemblée, terminer, abandonner.</summary>
sealed class ScrollBar : CaptureBar
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    const int Wide = 232;

    /// <param name="ended">Entrée ou Échap est enfoncée : le clavier reste à la page, les touches sont lues au vol.</param>
    public ScrollBar(ScrollCapture capture, Func<bool> ended, Action cancel) : base(Strings.ScrollTitle, Wide)
    {
        var arrow = new Path { Data = Geometry.Parse("M8 2V14M3.5 9.5L8 14L12.5 9.5"), StrokeThickness = 2, Width = 16, Height = 16 };
        var state = new Border { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Child = arrow };
        var height = Number();
        Fill([state, height], [Button(Sign(Tick, Ui.OnAccent), Mark.Amber.Screen(), capture.Stop, Strings.ScrollDone), Button(Sign(Cross), Mark.Hover.Screen(), cancel, Strings.ScrollCancel)]);
        timer.Tick += (_, _) => { Refresh(); if (ended()) capture.Stop(); };
        Closed += (_, _) => timer.Stop();
        Refresh();
        timer.Start();

        void Refresh()
        {
            height.Text = string.Format(Strings.ScrollHeight, capture.Height);
            arrow.Stroke = capture.Auto ? Color(Ui.Marked) : capture.Astray ? Mark.Red.Screen() : Color(Ui.Text);
            arrow.RenderTransform = capture.Astray && !capture.Auto ? new RotateTransform(180) : null; // il faut remonter
            Label(state, capture.Auto ? Strings.ScrollAuto : capture.Astray ? Strings.ScrollAstray : Strings.ScrollManual);
        }
    }

    /// <inheritdoc cref="CaptureBar.Place"/>
    public new bool Place(PixelRect zone, bool over) => base.Place(zone, over);

    /// <summary>Elle trouve une place hors de la zone : sous Wayland, elle ne peut pas être retirée de l'image.</summary>
    public static bool HasRoom(PixelRect zone) => Spot(zone, over: false, Wide) is not null;
}

/// <summary>Barre d'un guide en cours : nombre d'étapes, retirer la dernière, terminer. Ses clics ne sont pas des étapes.</summary>
sealed class StepBar : CaptureBar
{
    readonly TextBlock count = Number();
    readonly Border undo;

    public StepBar(Action undo, Action done) : base(Strings.GuideBar, 200)
    {
        var dot = new Ellipse { Width = 12, Height = 12, Fill = Mark.Red.Screen(), VerticalAlignment = VerticalAlignment.Center };
        Label(dot, Strings.GuideBarHint);
        Fill([dot, count], [this.undo = Button(Sign(Back), Mark.Hover.Screen(), undo, Strings.GuideUndo), Button(Sign(Tick, Ui.OnAccent), Mark.Amber.Screen(), done, Strings.GuideDone)]);
        Count = 0;
        var here = App.Layout().Here;
        Place(here, over: true);
    }

    public int Count { set { count.Text = value.ToString(); (undo.Opacity, undo.IsHitTestVisible) = (value > 0 ? 1 : 0.35, value > 0); } }
}
