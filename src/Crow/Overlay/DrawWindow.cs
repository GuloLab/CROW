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
sealed partial class DrawWindow : Window
{
    static readonly Brush Catcher = Mark.Solid(Color.FromArgb(1, 0, 0, 0)); // invisible, mais reçoit la souris : Windows la laisse traverser ce qui est tout à fait transparent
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
