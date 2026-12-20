using System.Collections.Immutable;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Dessin en direct sur un écran (OVL-03). Les gestes et le rendu sont ceux de l'éditeur ; rien n'est enregistré. Les traits restent dans les captures et les vidéos de l'écran, pas la barre.</summary>
sealed class DrawWindow : Window
{
    /// <summary>Mêmes touches et mêmes icônes que dans l'éditeur.</summary>
    internal static readonly (Tool Tool, Key Key, string Name, string Icon)[] Tools =
    [
        (Tool.Pen, Key.D, Strings.ToolPen, "M1.5 12 C3 4 6 2.5 7 5 S4 12.5 7 12.5 S10 6 12 6.5 S12 11 14.5 10"),
        (Tool.Highlighter, Key.H, Strings.ToolHighlighter, "M5 8.5 L11 2 L14 5 L7.5 11 Z M5 8.5 L3.5 11.5 L4.5 12.5 L7.5 11 M1.5 15 H14.5"),
        (Tool.Arrow, Key.F, Strings.ToolArrow, "M2 14 L14 2 M7 2 L14 2 L14 9"),
        (Tool.Line, Key.L, Strings.ToolLine, "M2 14 L14 2"),
        (Tool.Rectangle, Key.R, Strings.ToolRectangle, "M1.5 3.5 H14.5 V12.5 H1.5 Z"),
        (Tool.Ellipse, Key.E, Strings.ToolEllipse, "M1 8 A7 5 0 1 0 15 8 A7 5 0 1 0 1 8 Z"),
        (Tool.Step, Key.N, Strings.ToolStep, "M1 8 A7 7 0 1 0 15 8 A7 7 0 1 0 1 8 Z M6.3 6 L8.5 4.5 V11.5"),
        (Tool.Eraser, Key.G, Strings.ToolEraser, "M6 13.5 L2 9.5 L9.5 2 L14 6.5 L7 13.5 Z M5.2 6.3 L9.8 10.8 M6 13.5 H14"),
    ];
    const double Reach = 10; // rayon de la gomme
    static readonly Brush Catcher = Mark.Solid(Color.FromArgb(1, 0, 0, 0)); // invisible, mais reçoit la souris : Windows la laisse traverser ce qui est tout à fait transparent
    // Reprises au dessin suivant, jusqu'à la fermeture de CROW.
    static Tool lastTool = Tool.Pen;
    static Write.Style lastPen = new(Color.FromRgb(0xE5, 0x39, 0x35), 6), lastMarker = new(Color.FromRgb(0xFF, 0xB0, 0x00), 28);

    readonly EditorSession session;
    readonly Board board = new();
    readonly DrawBar bar;
    readonly HWND handle;
    ImmutableList<Annotation> settled = []; // déjà tracées sur la couche du dessous

    /// <summary>Dessins à l'écran et leur place, lus à chaque image par le fil de la vidéo.</summary>
    internal static ImmutableArray<(nint Handle, PixelRect Place)> Shown { get; private set; } = [];

    public static IEnumerable<DrawWindow> All => Application.Current.Windows.OfType<DrawWindow>();

    public Display Display { get; }

    public DrawWindow(Display on)
    {
        Display = on;
        var b = on.Bounds;
        int width = (int)Math.Ceiling(b.Width / on.Scale), height = (int)Math.Ceiling(b.Height / on.Scale);
        session = new(new(new("", width, height), new(0, 0, width, height), []), lastPen, marker: lastMarker) { Tool = lastTool };
        (WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        (Title, Background, Content) = (Strings.DrawName, Catcher, board);
        handle = (HWND)new WindowInteropHelper(this).EnsureHandle();
        var source = HwndSource.FromHwnd(handle)!;
        source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        source.AddHook((nint _, int msg, nint _, nint _, ref bool _) => { if (msg == PInvoke.WM_DISPLAYCHANGE) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!Displays.IsCurrent(Display)) Close(); }); return 0; });
        Show();
        Place();
        Shown = Shown.Add(((nint)handle, b));
        bar = new DrawBar(this, on);
        ShowTool();
    }

    /// <summary>Les traits restent, la souris et le clavier vont aux applications du dessous.</summary>
    public bool Through { get; private set; }

    public bool IsBlank => session.Document.Items.IsEmpty;
    public bool CanUndo => session.CanUndo;
    public Tool Tool => session.Tool;
    public Write.Style Pen => session.Style;

    /// <param name="yield">Rendre aussi le clavier. Non si une autre fenêtre de CROW va le prendre.</param>
    public void LetThrough(bool yield = true)
    {
        if (Through) return;
        if (IsMouseCaptured) ReleaseMouseCapture();
        (Through, Background) = (true, Brushes.Transparent);
        Shell.Foreground.Pass(this, true);
        if (yield) Shell.Foreground.Yield(this);
        bar.Refresh();
    }

    public void Resume()
    {
        (Through, Background) = (false, Catcher);
        Shell.Foreground.Pass(this, false);
        Shell.Foreground.Take(this);
        RaiseVideoBar();
        bar.Refresh();
    }

    /// <summary>Pause et arrêt restent sous la souris : activer cette fenêtre la fait passer devant.</summary>
    static void RaiseVideoBar()
    {
        foreach (var b in Application.Current.Windows.OfType<RecordingBar>())
            PInvoke.SetWindowPos((HWND)new WindowInteropHelper(b).Handle, (HWND)(-1), 0, 0, 0, 0, SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); Dispatcher.BeginInvoke(RaiseVideoBar); }

    public void Use(Tool tool) { session.Tool = lastTool = tool; if (Through) Resume(); ShowTool(); }

    public void Paint(Color? color = null, double? thickness = null)
    {
        session.SetStyle(session.Style with { Color = color ?? session.Style.Color, Thickness = thickness ?? session.Style.Thickness });
        if (Tool == Tool.Highlighter) lastMarker = session.Style; else lastPen = session.Style;
        if (Through) Resume();
        bar.Refresh();
    }

    public void Undo() { session.Undo(); Refresh(); }

    public void Clear()
    {
        session.SelectAll();
        session.Delete();
        session.Tool = lastTool;
        Refresh();
    }

    void ShowTool() { Cursor = Tool is Tool.Pen or Tool.Highlighter ? Cursors.Pen : Cursors.Cross; bar.Refresh(); }

    void Place()
    {
        var b = Display.Bounds;
        // Deux fois : changer d'écran peut changer l'échelle, et WPF redimensionne alors la fenêtre.
        for (int i = 0; i < 2; i++) PInvoke.SetWindowPos(handle, default, b.X, b.Y, b.Width, b.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
    }

    /// <summary>Le trait en cours a sa couche : les autres ne sont pas redessinés à chaque mouvement.</summary>
    void Refresh()
    {
        var all = session.Document.Items;
        bool adding = IsMouseCaptured && Tool != Tool.Eraser && all.Count == settled.Count + 1;
        if (!adding && all != settled) { board.Draw(0, session.Document, all); settled = all; }
        board.Draw(1, session.Document, adding ? [all[^1]] : []);
        bar.Refresh();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Through || !CaptureMouse()) return;
        session.Press(e.GetPosition(board), Reach);
        Refresh();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        session.MoveTo(e.GetPosition(board), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), EditorCanvas.Passed(board, e));
        Refresh();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        session.Release();
        session.Cancel(); // rien ne reste choisi : le geste suivant dessine, même sur un trait
        Refresh();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var tool = Tools.FirstOrDefault(t => t.Key == e.Key);
        Action? act = (Keyboard.Modifiers, e.Key) switch
        {
            (_, Key.Escape) => () => { foreach (var w in All.ToList()) w.Close(); },
            (ModifierKeys.None, Key.Delete) => Clear,
            (ModifierKeys.None, Key.Space) => () => LetThrough(),
            (ModifierKeys.Control, Key.Z) => Undo,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => () => { session.Redo(); Refresh(); },
            (ModifierKeys.None, _) when tool.Name is not null => () => Use(tool.Tool),
            _ => null,
        };
        act?.Invoke();
        e.Handled = act is not null;
    }

    protected override void OnDpiChanged(DpiScale old, DpiScale now) { base.OnDpiChanged(old, now); Dispatcher.BeginInvoke(Place); }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { base.OnClosing(e); Shell.Foreground.Yield(this); }

    protected override void OnClosed(EventArgs e) { Shown = Shown.RemoveAll(s => s.Handle == (nint)handle); base.OnClosed(e); }

    /// <summary>Deux couches : les traits finis, et celui en cours.</summary>
    sealed class Board : FrameworkElement
    {
        readonly DrawingVisual[] layers = [new(), new()];

        public Board() { foreach (var v in layers) AddVisualChild(v); }

        protected override int VisualChildrenCount => layers.Length;
        protected override Visual GetVisualChild(int index) => layers[index];

        public void Draw(int layer, CrowDocument document, IEnumerable<Annotation> items)
        {
            using var dc = layers[layer].RenderOpen();
            foreach (var item in items) DocumentRenderer.Draw(dc, document, item);
        }
    }
}
