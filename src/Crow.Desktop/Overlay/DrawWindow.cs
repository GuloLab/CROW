using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using SkiaSharp;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using PixelRect = Crow.Capture.PixelRect;
using Picture = System.Windows.Media.Imaging.BitmapSource;

namespace Crow.Overlay;

/// <summary>Dessin en direct sur un écran (OVL-03). Les gestes et le rendu sont ceux de l'éditeur ; rien n'est enregistré. Les traits restent dans les captures de l'écran, pas la barre.</summary>
sealed partial class DrawWindow : Window
{
    static readonly List<DrawWindow> all = [];
    readonly EditorSession session;
    readonly Board board = new();
    readonly DrawBar bar;
    readonly nuint before = App.Active(); // application qui avait le clavier
    ImmutableList<Annotation> settled = []; // déjà tracées sur la couche du dessous
    bool drawing;

    public static IReadOnlyList<DrawWindow> All => all;
    internal DrawBar Bar => bar;
    public PixelRect Screen { get; }

    /// <param name="behind">Image figée de l'écran, quand le bureau ne sait pas montrer une fenêtre transparente ; sinon null.</param>
    public DrawWindow(PixelRect screen, Picture? behind = null)
    {
        (Screen, Frozen) = (screen, behind is not null);
        session = new(new(new("", screen.Width, screen.Height), new(0, 0, screen.Width, screen.Height), []), lastPen, marker: lastMarker) { Tool = lastTool };
        (Title, WindowDecorations, ShowInTaskbar, Topmost, WindowStartupLocation) = (Strings.DrawName, WindowDecorations.None, false, true, WindowStartupLocation.Manual);
        (TransparencyLevelHint, Background, Cursor, Position) = ([WindowTransparencyLevel.Transparent], Brushes.Transparent, new(StandardCursorType.Cross), new(screen.X, screen.Y));
        Content = board;
        if (behind is not null)
        {
            var image = new Image { Source = Ui.Bitmap(behind), Stretch = Stretch.Fill };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            Content = new Panel { Children = { image, board } };
        }
        all.Add(this);
        bar = new DrawBar(this);
        Opened += (_, _) => { Cover(); bar.Show(this); Activate(); };
        ScalingChanged += (_, _) => Cover();
        Screens.Changed += (_, _) => { if (!App.Layout().Screens.Contains(Screen)) Close(); };
        Closed += (_, _) => { all.Remove(this); bar.Close(); };
    }

    void Cover()
    {
        Position = new(Screen.X, Screen.Y);
        (Width, Height) = (Screen.Width / RenderScaling, Screen.Height / RenderScaling);
        WindowState = WindowState.FullScreen;
    }

    /// <summary>Le dessin se fait sur une image : rien ne peut passer au travers.</summary>
    public bool Frozen { get; }

    /// <summary>Les traits restent, la souris et le clavier vont aux applications du dessous.</summary>
    public bool Through { get; private set; }

    public void LetThrough()
    {
        if (Through || Frozen) return;
        Through = true;
        End();
        App.Pass(this, true);
        App.Activate(before);
        bar.Refresh();
    }

    public void Resume()
    {
        Through = false;
        App.Pass(this, false);
        Activate();
        bar.Refresh();
    }

    void ShowTool() => bar.Refresh();

    /// <summary>Le trait en cours a sa couche : les autres ne sont pas redessinés à chaque mouvement.</summary>
    void Refresh()
    {
        var items = session.Document.Items;
        bool adding = drawing && Tool != Tool.Eraser && items.Count == settled.Count + 1;
        if (!adding && items != settled) { board.Draw(0, session.Document, items); settled = items; }
        board.Draw(1, session.Document, adding ? [items[^1]] : []);
        bar.Refresh();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Through || !e.GetCurrentPoint(board).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        drawing = true;
        session.Press(e.GetPosition(board).Core(), Reach);
        Refresh();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!drawing) return;
        session.MoveTo(e.GetPosition(board).Core(), e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.GetIntermediatePoints(board).Select(p => p.Position.Core()));
        Refresh();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); if (e.InitialPressMouseButton == MouseButton.Left) End(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(); }

    void End()
    {
        if (!drawing) return;
        drawing = false;
        session.Release();
        session.Cancel(); // rien ne reste choisi : le geste suivant dessine, même sur un trait
        Refresh();
    }

    protected override void OnKeyDown(KeyEventArgs e) => Press(e);

    /// <summary>Aussi celles que reçoit la barre, quand elle vient d'être cliquée.</summary>
    internal void Press(KeyEventArgs e)
    {
        var tool = Tools.FirstOrDefault(t => (int)t.Key == (int)e.Key);
        Action? act = (e.KeyModifiers, e.Key) switch
        {
            (_, Key.Escape) => CloseAll,
            (KeyModifiers.None, Key.Delete) => Clear,
            (KeyModifiers.None, Key.Space) => LetThrough,
            (KeyModifiers.Control, Key.Z) => Undo,
            (KeyModifiers.Control, Key.Y) or (KeyModifiers.Control | KeyModifiers.Shift, Key.Z) => () => { session.Redo(); Refresh(); },
            (KeyModifiers.None, _) when tool.Name is not null => () => Use(tool.Tool),
            _ => null,
        };
        act?.Invoke();
        e.Handled = act is not null;
    }

    static void CloseAll() { foreach (var w in all.ToList()) w.Close(); }

    /// <summary>Deux couches : les traits finis, et celui en cours.</summary>
    sealed class Board : Control
    {
        readonly SKPicture?[] layers = new SKPicture?[2];

        public void Draw(int layer, CrowDocument document, IEnumerable<Annotation> items)
        {
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen()) foreach (var item in items) DocumentRenderer.Draw(dc, document, item);
            layers[layer] = visual.Picture;
            InvalidateVisual();
        }

        public override void Render(DrawingContext dc) { foreach (var picture in layers) dc.Custom(new EditorCanvas.Scene(new(Bounds.Size), picture)); }
    }
}

/// <summary>Barre du dessin en direct : que des icônes, comme le sélecteur. Elle se déplace à la souris.</summary>
sealed class DrawBar : Window
{
    readonly DrawWindow of;
    readonly List<(ToggleButton Button, Func<bool> On)> states = [];
    readonly Button undo, clear;

    public DrawBar(DrawWindow of)
    {
        (Title, WindowDecorations, CanResize, ShowInTaskbar, ShowActivated, Topmost, SizeToContent, WindowStartupLocation) = (Strings.DrawName, WindowDecorations.None, false, false, false, true, SizeToContent.WidthAndHeight, WindowStartupLocation.Manual);
        (RequestedThemeVariant, TransparencyLevelHint, Background) = (ThemeVariant.Dark, [WindowTransparencyLevel.Transparent], Brushes.Transparent);
        X11Properties.SetNetWmWindowType(this, X11NetWmWindowType.Utility);
        this.of = of;
        var row = Ui.Row(0);
        void Choice(string name, string? keys, Control content, Action click, Func<bool> on)
        {
            var button = new ToggleButton { Content = content, Classes = { "tool" }, Focusable = false };
            Ui.Describe(button, name, keys);
            button.Click += (_, _) => { click(); Refresh(); };
            states.Add((button, on));
            row.Children.Add(button);
        }
        Button Act(string name, string keys, string icon, Action click) { var button = Ui.Flat(icon, name, click, keys); button.Focusable = false; row.Children.Add(button); return button; }
        void Line() => row.Children.Add(new Border { Width = 1, Margin = new(6, 4), Opacity = 0.3 }.Tinted(Border.BackgroundProperty, Ui.Text));

        foreach (var t in DrawWindow.Tools) Choice(t.Name, t.Key.ToString(), Ui.Icon(t.Icon), () => of.Use(t.Tool), () => !of.Through && of.Tool == t.Tool);
        Line();
        foreach (var (name, color) in DrawWindow.Colours) Choice(name, null, new Ellipse { Width = 16, Height = 16, Fill = Ui.Brush(color), Stroke = Mark.Plume.Screen(), StrokeThickness = 1 }, () => of.Paint(color: color), () => of.Pen.Color == color);
        Line();
        foreach (var w in DrawWindow.Widths)
        {
            double Thickness() => of.Tool == Tool.Highlighter ? w.Marker : w.Pen;
            Choice(w.Name, null, Ui.Icon("M3 8 H13", w.Shown), () => of.Paint(thickness: Thickness()), () => of.Pen.Thickness == Thickness());
        }
        Line();
        undo = Act(Strings.EditorUndo, "Ctrl+Z", "M6 2.5L2.5 6L6 9.5M2.5 6H10a3.5 3.5 0 0 1 0 7H6.5", of.Undo);
        clear = Act(Strings.DrawClear, Strings.KeyDelete, "M2.5 4H13.5M6 4V2H10V4M4 4L4.7 14H11.3L12 4M6.7 6.5V11.5M9.3 6.5V11.5", of.Clear);
        Line();
        if (!of.Frozen) Choice(Strings.DrawThrough, Strings.KeySpace, Ui.Icon("M4 1.5V12.5L7 9.8L9 14.2L10.9 13.4L9 9.1H13Z"), () => { if (of.Through) of.Resume(); else of.LetThrough(); }, () => of.Through);
        Act(Strings.DrawClose, Strings.KeyEscape, "M3.5 3.5L12.5 12.5M12.5 3.5L3.5 12.5", of.Close);

        var back = new Border { BorderBrush = Mark.Edge.Screen(), BorderThickness = new(1), CornerRadius = new(8), Padding = new(6), Child = row }.Tinted(Border.BackgroundProperty, Ui.Background);
        Ui.Movable(this, back);
        Content = back;
        KeyDown += (_, e) => of.Press(e);
        SizeChanged += (_, e) => Position = new(of.Screen.X + (int)(of.Screen.Width - e.NewSize.Width * RenderScaling) / 2, of.Screen.Y + (int)(24 * RenderScaling)); // une seule fois : sa taille ne change plus
        Refresh();
    }

    /// <summary>Montre l'outil, la couleur et l'épaisseur en cours.</summary>
    public void Refresh()
    {
        foreach (var (button, on) in states) button.IsChecked = on();
        (undo.IsEnabled, clear.IsEnabled) = (of.CanUndo, !of.IsBlank);
    }
}
