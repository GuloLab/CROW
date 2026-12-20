using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Resources;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Sélecteur sur un écran : son image figée, un voile sombre, la zone choisie en clair.</summary>
sealed unsafe class SelectionWindow : Window
{
    static readonly Cursor Cross = new(Application.GetResourceStream(new("/Crow;component/Resources/selector.cur", UriKind.Relative)).Stream, scaleWithDpi: true);
    readonly SelectionSession session;
    readonly HWND handle;
    readonly RectangleGeometry hole = new(Rect.Empty);
    readonly Image image = new() { Stretch = Stretch.Fill }, veiled = new() { Stretch = Stretch.Fill }, pointer = new() { Stretch = Stretch.Fill, IsHitTestVisible = false }; // l'image claire ne se voit que dans la zone
    readonly SelectionFrame frame = new() { Visibility = Visibility.Collapsed };
    readonly Guide across = new(vertical: false), down = new(vertical: true);
    readonly TextBlock size = new() { Foreground = Mark.Plume, FontSize = 13, FontWeight = FontWeights.SemiBold };
    readonly Border sizeBox;
    readonly Magnifier magnifier = new();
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
        Cursor = Cross;
        sizeBox = new() { Child = size, Background = Mark.Ink, BorderBrush = Mark.Edge, BorderThickness = new(1), CornerRadius = new(4), Padding = new(8, 2, 8, 3), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        foreach (var i in new[] { veiled, image, pointer })
        {
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.NearestNeighbor); // aucun lissage : pixels exacts à 150 %
            RenderOptions.SetEdgeMode(i, EdgeMode.Aliased);
        }
        image.Clip = hole;
        Content = new Canvas { Children = { veiled, image, pointer, across, down, frame, sizeBox, toolbar, magnifier }, ClipToBounds = true };
        handle = (HWND)new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(handle)!.CompositionTarget.RenderMode = RenderMode.SoftwareOnly; // aussi quand un éditeur est ouvert : une fenêtre cachée garderait ses tampons graphiques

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

    /// <param name="mouse">Pointeur de la souris au moment du gel, montré s'il sera dans l'image.</param>
    public void Open(FrozenScreen screen, (PixelRect Place, BitmapSource Image)? mouse)
    {
        display = screen.Display;
        var b = display.Bounds;
        (veiled.Source, image.Source) = (screen.Veiled, screen.Image);
        (veiled.Width, veiled.Height) = (image.Width, image.Height) = (b.Width / display.Scale, b.Height / display.Scale);
        if (mouse is var (place, look))
        {
            (pointer.Source, pointer.Width, pointer.Height) = (look, place.Width / display.Scale, place.Height / display.Scale);
            Canvas.SetLeft(pointer, (place.X - b.X) / display.Scale);
            Canvas.SetTop(pointer, (place.Y - b.Y) / display.Scale);
        }
        // Deux fois : changer d'écran peut changer l'échelle, et WPF redimensionne alors la fenêtre.
        for (int i = 0; i < 2; i++) PInvoke.SetWindowPos(handle, AboveAll, b.X, b.Y, b.Width, b.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        Show();
    }

    /// <summary>Cachée, et vidée : sans cela, l'application garde environ 140 Mo de plus au repos (P-02).</summary>
    public void Clear()
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        Hide();
        veiled.Source = image.Source = pointer.Source = null;
        hole.Rect = Rect.Empty;
        foreach (var mark in new UIElement[] { frame, across, down, sizeBox, magnifier, toolbar }) mark.Visibility = Visibility.Collapsed; // rien de l'ancienne zone à l'ouverture suivante
        if (display is { Bounds: var b }) PInvoke.SetWindowPos(handle, AboveAll, b.X, b.Y, 1, 1, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    /// <param name="adjusting">Le coin au point visé attend les flèches : il est marqué.</param>
    /// <param name="hint">Message de la barre, souvent vide ; null pour la cacher, une fois le tracé commencé.</param>
    public void ShowSelection(FrozenDesktop desktop, (int X, int Y) at, PixelRect selection, bool adjusting, string? hint, bool hasLast, bool windowsOnly)
    {
        if (display is null) return;
        var (b, s) = (display.Bounds, display.Scale);
        bool here = b.Contains(at.X, at.Y);
        pointer.Visibility = session.ShowPointer ? Visibility.Visible : Visibility.Collapsed;
        bool aiming = here && !toolbar.IsMouseOver; // la loupe et les lignes gêneraient le choix d'un bouton
        if (aiming && App.Settings.ShowMagnifier) magnifier.Show(desktop, display, at); else magnifier.Visibility = Visibility.Collapsed;
        if (here && hint is not null)
        {
            toolbar.Show(hint, hasLast, b.Width / s);
        }
        else toolbar.Visibility = Visibility.Collapsed;
        if (aiming && hint is not null && !windowsOnly)
        {
            var (point, reach) = (new Point((at.X - b.X) / s, (at.Y - b.Y) / s), Math.Max(b.Width, b.Height) / s);
            across.Show(point, reach, s);
            down.Show(point, reach, s);
        }
        else across.Visibility = down.Visibility = Visibility.Collapsed;

        // Cadre en entier autour de la zone : c'est sur l'écran qui l'affiche que ses côtés se voient.
        Rect Local(PixelRect r) => r.IsEmpty ? Rect.Empty : new((r.X - b.X) / s, (r.Y - b.Y) / s, r.Width / s, r.Height / s);
        var part = selection.Intersect(b);
        hole.Rect = Local(part);
        frame.Show(part.IsEmpty ? Rect.Empty : Local(selection), 1 / s, adjusting ? (at.X > selection.X, at.Y > selection.Y) : null);
        sizeBox.Visibility = here && !part.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (sizeBox.Visibility != Visibility.Visible) return;
        size.Text = string.Format(session.Use == CaptureUse.Measure ? Strings.SelectorMeasure : Strings.SelectorSize, selection.Width, selection.Height, Math.Round(Math.Sqrt(Math.Pow(selection.Width, 2) + Math.Pow(selection.Height, 2))));
        sizeBox.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var place = PlaceSize(Local(part), sizeBox.DesiredSize, new(b.Width / s, b.Height / s));
        Canvas.SetLeft(sizeBox, place.X);
        Canvas.SetTop(sizeBox, place.Y);
    }

    /// <summary>Au-dessus de la zone ; sinon en dessous ; sinon, plein écran, dans son coin.</summary>
    internal static Point PlaceSize(Rect zone, Size box, Size screen)
    {
        const double Gap = 8;
        double y = zone.Y - Gap - box.Height;
        if (y < 0) y = zone.Bottom + Gap;
        if (y + box.Height > screen.Height) y = zone.Y + Gap;
        return new(Math.Clamp(zone.X, 0, Math.Max(0, screen.Width - box.Width)), y);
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
