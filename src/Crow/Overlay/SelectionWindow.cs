using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Sélecteur sur un écran : son image figée, un voile sombre, la zone choisie en clair.</summary>
sealed unsafe class SelectionWindow : Window
{
    static readonly Brush Amber = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x00))); // charte : Ambre
    static readonly Brush Veil = Frozen(new SolidColorBrush(Color.FromArgb(0x80, 0x15, 0x18, 0x1E))); // charte : Encre, à moitié
    readonly SelectionSession session;
    readonly HWND handle;
    readonly Image image = new() { Stretch = Stretch.Fill };
    readonly RectangleGeometry hole = new();
    readonly Rectangle frame = new() { Stroke = Amber, StrokeThickness = 1, Visibility = Visibility.Collapsed };
    readonly Magnifier magnifier = new(Amber);
    readonly SelectionToolbar toolbar;
    static readonly HWND AboveAll = (HWND)(-1);
    Display? display;

    public SelectionWindow(SelectionSession session)
    {
        this.session = session;
        (WindowStyle, ResizeMode, ShowInTaskbar, ShowActivated) = (WindowStyle.None, ResizeMode.NoResize, false, false);
        base.Topmost = true;
        toolbar = new(session);
        Title = Strings.SelectorTitle; // lu par les lecteurs d'écran
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor); // aucun lissage : pixels exacts à 150 %
        var veil = new Path { Fill = Veil, Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { new RectangleGeometry(new(0, 0, 1e5, 1e5)), hole } } };
        RenderOptions.SetEdgeMode(veil, EdgeMode.Aliased);
        RenderOptions.SetEdgeMode(frame, EdgeMode.Aliased);
        Content = new Canvas { Children = { image, veil, frame, toolbar, magnifier }, ClipToBounds = true };
        handle = (HWND)new WindowInteropHelper(this).EnsureHandle();

        // Premier affichage, invisible : le suivant en est bien plus rapide (P-02).
        Cloak(true);
        Show();
        Hide();
        Cloak(false);
    }

    void Cloak(bool on)
    {
        BOOL value = on;
        PInvoke.DwmSetWindowAttribute(handle, DWMWINDOWATTRIBUTE.DWMWA_CLOAK, &value, (uint)sizeof(BOOL));
    }

    static Brush Frozen(Brush b) { b.Freeze(); return b; }

    public void Open(FrozenScreen screen)
    {
        display = screen.Display;
        var b = display.Bounds;
        var bitmap = new WriteableBitmap(b.Width, b.Height, 96, 96, PixelFormats.Bgr32, null);
        bitmap.WritePixels(new(0, 0, b.Width, b.Height), screen.Pixels, b.Width * b.Height * 4, b.Width * 4);
        image.Source = bitmap;
        (image.Width, image.Height) = (b.Width / display.Scale, b.Height / display.Scale);
        // Deux fois : changer d'écran peut changer l'échelle, et WPF redimensionne alors la fenêtre.
        for (int i = 0; i < 2; i++) PInvoke.SetWindowPos(handle, AboveAll, b.X, b.Y, b.Width, b.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        Show();
    }

    /// <summary>
    /// Windows ne laisse passer au premier plan que le programme qui a reçu la dernière saisie. Or la touche de capture est
    /// interceptée avant d'arriver à CROW : sans ce mouvement de souris nul, les touches iraient à l'application du dessous.
    /// </summary>
    public void TakeKeyboard()
    {
        Activate();
        if (PInvoke.GetForegroundWindow() == handle) return;
        PInvoke.mouse_event(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, 0, 0, 0, 0);
        Activate();
        if (PInvoke.GetForegroundWindow() != handle) Log.Info("Sélecteur : clavier refusé par Windows");
    }

    /// <summary>Cachée, et vidée : sans cela, l'application garde environ 140 Mo de plus au repos (P-02).</summary>
    public void Clear()
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        Hide();
        image.Source = null;
        (hole.Rect, frame.Visibility, magnifier.Visibility, toolbar.Visibility) = (Rect.Empty, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed); // rien de l'ancienne zone à l'ouverture suivante
        if (display is { Bounds: var b }) PInvoke.SetWindowPos(handle, AboveAll, b.X, b.Y, 1, 1, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    /// <param name="hint">Texte de la barre de modes ; null pour la cacher.</param>
    public void ShowSelection(FrozenDesktop desktop, (int X, int Y) at, PixelRect selection, string? hint, bool hasLast)
    {
        if (display is null) return;
        bool here = display.Bounds.Contains(at.X, at.Y);
        if (here) magnifier.Show(desktop, display, at, selection); else magnifier.Visibility = Visibility.Collapsed;
        if (here && hint is not null) toolbar.Show(hint, hasLast, display.Bounds.Width / display.Scale); else toolbar.Visibility = Visibility.Collapsed;
        var part = selection.Intersect(display.Bounds);
        double s = display.Scale;
        var r = new Rect((part.X - display.Bounds.X) / s, (part.Y - display.Bounds.Y) / s, part.Width / s, part.Height / s);
        hole.Rect = part.IsEmpty ? Rect.Empty : r;
        // Cadre tracé autour de la zone, pour ne masquer aucun de ses pixels ; en entier, c'est sur l'écran qui l'affiche.
        var all = new Rect((selection.X - display.Bounds.X) / s, (selection.Y - display.Bounds.Y) / s, selection.Width / s, selection.Height / s);
        frame.Visibility = part.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (part.IsEmpty) return;
        all.Inflate(1 / s, 1 / s);
        Canvas.SetLeft(frame, all.X);
        Canvas.SetTop(frame, all.Y);
        (frame.Width, frame.Height) = (all.Width, all.Height);
    }

    // Position portée par l'événement, en pixels physiques : la souris a souvent bougé depuis.
    // Avec la souris capturée, elle reste exacte hors de la fenêtre, même sur un écran d'une autre échelle.
    (int, int) Pointer(MouseEventArgs e)
    {
        var p = PointToScreen(e.GetPosition(this));
        return ((int)Math.Round(p.X), (int)Math.Round(p.Y)); // entiers au bruit de calcul près
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse(); // le glisser peut continuer sur un autre écran
        session.Press(Pointer(e));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        session.MoveTo(Pointer(e));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        session.Release(Pointer(e), adjust: Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
    }

    // Au relâchement : fermer dès l'appui laisserait la fin du clic à l'application du dessous, qui ouvrirait son menu.
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => session.Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key; // Alt est peut-être encore tenue
        // Alt+F4 détruirait cette fenêtre, réutilisée d'une capture à l'autre ; F10 et Alt ouvriraient un menu invisible qui prendrait le clavier.
        e.Handled = session.Press(e.Key == Key.System && key == Key.F4 ? Key.Escape : key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1) || e.Key == Key.System;
    }

    protected override void OnKeyUp(KeyEventArgs e) => e.Handled = e.Key == Key.System;
}
