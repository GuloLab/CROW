using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Capture épinglée au premier plan (OVL-02). Molette : zoom ; Ctrl+molette : opacité ; double-clic : éditer ; clic du milieu : fermer.</summary>
sealed class PinWindow : Window
{
    const int Edge = 2; // pixels, autour de l'image : elle se confondrait sinon avec ce qu'elle montre
    const int Longest = 8192; // pixels : au-delà, Windows garderait plus de 100 Mo pour cette seule fenêtre
    readonly BitmapSource image;
    readonly string path;
    readonly HWND handle;
    readonly Image picture = new() { Stretch = Stretch.Fill };
    readonly Border frame;
    PixelRect placed;

    public static IEnumerable<PinWindow> All => Application.Current.Windows.OfType<PinWindow>();

    /// <param name="path">Projet à ouvrir pour l'éditer.</param>
    /// <param name="place">Où l'image a été prise ; null : au centre de l'écran du pointeur.</param>
    public PinWindow(BitmapSource image, string path, PixelRect? place)
    {
        (this.image, this.path) = (image, path);
        (WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost) = (WindowStyle.None, ResizeMode.NoResize, true, false, false, true);
        (Title, Background, Cursor, picture.Source) = (Strings.PinName, Brushes.Transparent, Cursors.SizeAll, image);
        Content = frame = new Border { Child = picture, BorderBrush = Mark.Amber };
        AutomationProperties.SetHelpText(this, Strings.PinHelp);
        ContextMenu = new ContextMenu();
        ContextMenuOpening += (_, _) => FillMenu();
        FillMenu(); // vide, il ne s'ouvrirait pas
        handle = (HWND)new WindowInteropHelper(this).EnsureHandle();
        var source = HwndSource.FromHwnd(handle)!;
        source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        source.AddHook((nint _, int msg, nint _, nint _, ref bool _) => { if (msg == PInvoke.WM_DISPLAYCHANGE) Dispatcher.BeginInvoke(DispatcherPriority.Background, BringBack); return 0; });
        Show();
        var screens = Displays.All().Select(d => d.Bounds).ToList();
        var at = Start(image.PixelWidth, image.PixelHeight, place, Displays.UnderPointer().Bounds, screens);
        while (place is null && All.Any(p => p != this && (p.Shown.X, p.Shown.Y) == (at.X, at.Y))) at = at with { X = at.X + 24, Y = at.Y + 24 }; // pas exactement sur une autre
        Place(at);
    }

    /// <summary>Image à l'écran, sans son bord, en pixels du bureau.</summary>
    PixelRect Shown { get { PInvoke.GetWindowRect(handle, out var r); return PixelRect.FromEdges(r.left + Edge, r.top + Edge, r.right - Edge, r.bottom - Edge); } }

    double Zoom => (double)Shown.Width / image.PixelWidth;

    /// <summary>Les clics atteignent l'application du dessous. Seuls le raccourci et le menu de CROW y mettent fin.</summary>
    public bool Through
    {
        get;
        set
        {
            field = value;
            var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(value ? style | WINDOW_EX_STYLE.WS_EX_TRANSPARENT : style & ~WINDOW_EX_STYLE.WS_EX_TRANSPARENT));
            frame.BorderBrush = value ? Mark.Plume : Mark.Amber;
            if (value && PInvoke.GetForegroundWindow() == handle && WindowSnapshot.Take() is [var next, ..]) PInvoke.SetForegroundWindow((HWND)next.Handle); // le clavier suit les clics
        }
    }

    /// <summary>Toutes deviennent traversantes ; si l'une l'est déjà, toutes reprennent les clics.</summary>
    public static void ToggleThrough()
    {
        bool on = !All.Any(p => p.Through);
        foreach (var p in All) p.Through = on;
    }

    /// <summary>Là où elle a été prise. Plus grande qu'un écran, elle est réduite : elle cacherait tout.</summary>
    internal static PixelRect Start(int width, int height, PixelRect? place, PixelRect screen, IReadOnlyList<PixelRect> screens)
    {
        if (place is { } p && !screens.Any(s => s.Intersect(p) == s)) return p;
        double zoom = Math.Min(1, Math.Min(screen.Width * 0.5 / width, screen.Height * 0.5 / height));
        int w = Math.Max(1, (int)Math.Round(width * zoom)), h = Math.Max(1, (int)Math.Round(height * zoom));
        return new(screen.X + (screen.Width - w) / 2, screen.Y + (screen.Height - h) / 2, w, h);
    }

    /// <summary>Le point <paramref name="at"/> de l'image ne bouge pas.</summary>
    internal static PixelRect Zoomed(PixelRect now, (int X, int Y) at, double zoom, int width, int height)
    {
        int longest = Math.Max(width, height);
        zoom = Math.Clamp(zoom, Math.Min(1, 48.0 / longest), Math.Clamp((double)Longest / longest, 1, 8));
        int w = Math.Max(1, (int)Math.Round(width * zoom)), h = Math.Max(1, (int)Math.Round(height * zoom));
        return new(at.X - (int)Math.Round((double)(at.X - now.X) / now.Width * w), at.Y - (int)Math.Round((double)(at.Y - now.Y) / now.Height * h), w, h);
    }

    void Place(PixelRect r)
    {
        placed = r;
        // Deux fois : changer d'écran peut changer l'échelle, et WPF redimensionne alors la fenêtre.
        for (int i = 0; i < 2; i++) PInvoke.SetWindowPos(handle, default, r.X - Edge, r.Y - Edge, r.Width + 2 * Edge, r.Height + 2 * Edge, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER);
        frame.BorderThickness = new(Edge / VisualTreeHelper.GetDpi(this).DpiScaleX);
        RenderOptions.SetBitmapScalingMode(picture, r.Width % image.PixelWidth == 0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality); // pixels exacts à 100 %, 200 %…
    }

    void ZoomTo(double zoom, (int X, int Y)? at = null)
    {
        var now = Shown;
        Place(Zoomed(now, at ?? (now.X + now.Width / 2, now.Y + now.Height / 2), zoom, image.PixelWidth, image.PixelHeight));
    }

    void Move(int x, int y) { var r = Shown; Place(r with { X = r.X + x, Y = r.Y + y }); }

    void Fade(double by) => Opacity = Math.Clamp(Math.Round(Opacity + by, 1), 0.2, 1); // en dessous, elle ne se retrouverait plus

    /// <summary>Son écran a été débranché : elle revient sur un autre.</summary>
    void BringBack()
    {
        var all = Displays.All();
        if (all.Count > 0 && !all.Any(d => !d.Bounds.Intersect(Shown).IsEmpty)) Place(Start(Shown.Width, Shown.Height, null, Displays.UnderPointer().Bounds, []));
    }

    void Edit() => ((App)Application.Current).OpenProject(path, null);

    async void Copy() { if (!await ClipboardWriter.Copy(image)) App.Tell(Strings.AppName, Strings.ClipboardBusyText); }

    void LetThrough() { Through = true; App.Tell(Strings.PinThroughTitle, App.PinsHotkey is { Length: > 0 } keys ? string.Format(Strings.PinThroughText, keys) : Strings.PinThroughMenu); }

    void FillMenu()
    {
        var items = ContextMenu!.Items;
        items.Clear();
        MenuItem Add(ItemCollection to, string text, string keys, Action act) { var i = new MenuItem { Header = text, InputGestureText = keys }; i.Click += (_, _) => act(); to.Add(i); return i; }
        Add(items, Strings.PinEdit, Strings.KeyEnter, Edit);
        Add(items, Strings.PinCopy, "Ctrl+C", Copy);
        items.Add(new Separator());
        Add(items, Strings.PinThrough, App.PinsHotkey, LetThrough);
        var opacity = new MenuItem { Header = Strings.PinOpacity };
        for (int o = 100; o >= 20; o -= 20) { double to = o / 100.0; Add(opacity.Items, $"{o} %", "", () => Opacity = to).IsChecked = Math.Abs(Opacity - to) < 0.01; }
        items.Add(opacity);
        Add(items, Strings.PinActualSize, "Ctrl+1", () => ZoomTo(1));
        items.Add(new Separator());
        Add(items, Strings.PinClose, Strings.KeyEscape, Close);
        if (All.Skip(1).Any()) Add(items, Strings.PinCloseAll, "", CloseAll);
    }

    public static void CloseAll() { foreach (var p in All.ToList()) p.Close(); }

    protected override void OnDpiChanged(DpiScale old, DpiScale now)
    {
        base.OnDpiChanged(old, now); // WPF garde sa taille en unités : ici, ce sont ses pixels qui ne doivent pas changer
        Dispatcher.BeginInvoke(() => Place(Shown with { Width = placed.Width, Height = placed.Height }));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        int notches = Math.Sign(e.Delta);
        if (Keyboard.Modifiers == ModifierKeys.Control) { Fade(0.1 * notches); return; }
        PInvoke.GetCursorPos(out var at);
        ZoomTo(Zoom * Math.Pow(1.1, notches) is var z && Math.Abs(z - 1) < 0.04 ? 1 : z, (at.X, at.Y)); // 100 % s'attrape facilement
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle) Close();
        else if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) Edit();
        else if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1;
        Action? act = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.None, Key.Escape) => Close,
            (ModifierKeys.None, Key.Enter) => Edit,
            (ModifierKeys.Control, Key.C) => Copy,
            (ModifierKeys.Control, Key.D1 or Key.NumPad1) => () => ZoomTo(1),
            (_, Key.OemPlus or Key.Add) => () => ZoomTo(Zoom * 1.1),
            (_, Key.OemMinus or Key.D6 or Key.Subtract) => () => ZoomTo(Zoom / 1.1), // D6 : « - » d'un clavier français
            (ModifierKeys.Control, Key.Up) => () => Fade(0.1),
            (ModifierKeys.Control, Key.Down) => () => Fade(-0.1),
            (ModifierKeys.None or ModifierKeys.Shift, Key.Left) => () => Move(-step, 0),
            (ModifierKeys.None or ModifierKeys.Shift, Key.Right) => () => Move(step, 0),
            (ModifierKeys.None or ModifierKeys.Shift, Key.Up) => () => Move(0, -step),
            (ModifierKeys.None or ModifierKeys.Shift, Key.Down) => () => Move(0, step),
            _ => null,
        };
        act?.Invoke();
        e.Handled = act is not null;
    }
}
