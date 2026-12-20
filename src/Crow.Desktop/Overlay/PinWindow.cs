using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using PixelRect = Crow.Capture.PixelRect;
using Picture = System.Windows.Media.Imaging.BitmapSource;

namespace Crow.Overlay;

/// <summary>Capture épinglée au premier plan (OVL-02). Molette : zoom ; Ctrl+molette : opacité ; double-clic : éditer ; clic du milieu : fermer.</summary>
sealed partial class PinWindow : Window
{
    static readonly List<PinWindow> all = [];
    readonly Picture image;
    readonly string path;
    readonly Face face;
    PixelRect shown; // image à l'écran, sans son bord

    public static IReadOnlyList<PinWindow> All => all;

    /// <param name="path">Projet à ouvrir pour l'éditer.</param>
    /// <param name="place">Où l'image a été prise ; null : au centre de l'écran du pointeur.</param>
    public PinWindow(Picture image, string path, PixelRect? place)
    {
        (this.image, this.path, face) = (image, path, new(Ui.Bitmap(image)));
        (Title, WindowDecorations, CanResize, ShowInTaskbar, ShowActivated, Topmost, WindowStartupLocation) = (Strings.PinName, WindowDecorations.None, false, false, false, true, WindowStartupLocation.Manual);
        (TransparencyLevelHint, Background, Cursor, Content) = ([WindowTransparencyLevel.Transparent], Brushes.Transparent, new(StandardCursorType.SizeAll), face);
        X11Properties.SetNetWmWindowType(this, X11NetWmWindowType.Utility); // un bureau en mosaïque la laisse flotter
        AutomationProperties.SetHelpText(this, Strings.PinHelp);
        ContextMenu = new();
        ContextMenu.Opening += (_, _) => FillMenu();
        Ui.Movable(this, this);
        FillMenu(); // vide, il ne s'ouvrirait pas
        var (screens, here, _) = App.Layout();
        var at = Start(image.PixelWidth, image.PixelHeight, place, here, screens);
        while (place is null && all.Any(p => (p.shown.X, p.shown.Y) == (at.X, at.Y))) at = at with { X = at.X + 24, Y = at.Y + 24 }; // pas exactement sur une autre
        all.Add(this);
        Closed += (_, _) => all.Remove(this);
        Place(at);
        Opened += (_, _) => Place(at); // le bureau a pu la placer lui-même
        ScalingChanged += (_, _) => Place(shown); // ce sont ses pixels qui ne doivent pas changer
        PositionChanged += (_, e) => shown = shown with { X = e.Point.X + Edge, Y = e.Point.Y + Edge };
        Screens.Changed += (_, _) => BringBack();
    }

    internal PixelRect Shown => shown;
    internal double Faded => face.Opacity;
    double Zoom => (double)shown.Width / image.PixelWidth;

    /// <summary>Les clics atteignent l'application du dessous. Seuls le raccourci et le menu de CROW y mettent fin.</summary>
    public bool Through
    {
        get;
        private set { field = value; App.Pass(this, value); face.Through = value; face.InvalidateVisual(); }
    }

    /// <summary>Toutes deviennent traversantes ; si l'une l'est déjà, toutes reprennent les clics.</summary>
    public static void ToggleThrough()
    {
        bool on = !all.Any(p => p.Through);
        foreach (var p in all) p.Through = on;
    }

    void Place(PixelRect r)
    {
        shown = r;
        (Width, Height) = ((r.Width + 2 * Edge + 0.01) / RenderScaling, (r.Height + 2 * Edge + 0.01) / RenderScaling); // un centième : la division suivante tronque
        Position = new(r.X - Edge, r.Y - Edge);
        RenderOptions.SetBitmapInterpolationMode(face, r.Width % image.PixelWidth == 0 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality); // pixels exacts à 100 %, 200 %…
        face.InvalidateVisual();
    }

    void ZoomTo(double zoom, (int X, int Y)? at = null) => Place(Zoomed(shown, at ?? (shown.X + shown.Width / 2, shown.Y + shown.Height / 2), zoom, image.PixelWidth, image.PixelHeight));
    void Move(int x, int y) => Place(shown with { X = shown.X + x, Y = shown.Y + y });

    bool CanFade => ActualTransparencyLevel != WindowTransparencyLevel.None;
    void Fade(double to) { if (CanFade) face.Opacity = Math.Clamp(Math.Round(to, 1), 0.2, 1); } // en dessous, elle ne se retrouverait plus

    /// <summary>Son écran a été débranché : elle revient sur un autre.</summary>
    void BringBack()
    {
        var (screens, here, _) = App.Layout();
        if (screens.Count > 0 && screens.All(s => s.Intersect(shown).IsEmpty)) Place(Start(shown.Width, shown.Height, null, here, []));
    }

    void Edit() => App.OpenProject(path, null);
    async void Copy() { if (!await App.Copy(this, image)) App.Tell(Strings.AppName, Strings.ClipboardBusyText); }
    void LetThrough() { Through = true; App.Tell(Strings.PinThroughTitle, App.PinsKeys is { } keys ? string.Format(Strings.PinThroughText, keys) : Strings.PinThroughMenu); }

    void FillMenu()
    {
        var items = ContextMenu!.Items;
        items.Clear();
        static MenuItem Add(ItemCollection to, string text, string? keys, Action act) { var i = new MenuItem { Header = keys is null ? text : $"{text} ({keys})" }; i.Click += (_, _) => act(); to.Add(i); return i; }
        Add(items, Strings.PinEdit, Strings.KeyEnter, Edit);
        Add(items, Strings.PinCopy, "Ctrl+C", Copy);
        items.Add(new Separator());
        Add(items, Strings.PinThrough, App.PinsKeys, LetThrough).IsEnabled = App.PinsKeys is not null || App.HasTray; // sinon, rien ne la reprendrait
        var opacity = new MenuItem { Header = Strings.PinOpacity, IsEnabled = CanFade };
        for (int o = 100; o >= 20; o -= 20)
        {
            double to = o / 100.0;
            var item = Add(opacity.Items, $"{o} %", null, () => Fade(to));
            (item.ToggleType, item.IsChecked) = (MenuItemToggleType.Radio, Math.Abs(face.Opacity - to) < 0.01);
        }
        items.Add(opacity);
        Add(items, Strings.PinActualSize, "Ctrl+1", () => ZoomTo(1));
        items.Add(new Separator());
        Add(items, Strings.PinClose, Strings.KeyEscape, Close);
        if (all.Count > 1) Add(items, Strings.PinCloseAll, null, CloseAll);
    }

    public static void CloseAll() { foreach (var p in all.ToList()) p.Close(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        int notches = Math.Sign(e.Delta.Y);
        if (e.KeyModifiers == KeyModifiers.Control) { Fade(face.Opacity + 0.1 * notches); return; }
        var at = this.PointToScreen(e.GetPosition(this));
        ZoomTo(Zoom * Math.Pow(1.1, notches) is var z && Math.Abs(z - 1) < 0.04 ? 1 : z, (at.X, at.Y)); // 100 % s'attrape facilement
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsMiddleButtonPressed) Close();
        else if (buttons.IsLeftButtonPressed && e.ClickCount == 2) Edit();
        else if (buttons.IsLeftButtonPressed) Activate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = e.KeyModifiers == KeyModifiers.Shift ? 10 : 1;
        Action? act = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.None, Key.Escape) => Close,
            (KeyModifiers.None, Key.Enter) => Edit,
            (KeyModifiers.Control, Key.C) => Copy,
            (KeyModifiers.Control, Key.D1 or Key.NumPad1) => () => ZoomTo(1),
            (_, Key.OemPlus or Key.Add) => () => ZoomTo(Zoom * 1.1),
            (_, Key.OemMinus or Key.D6 or Key.Subtract) => () => ZoomTo(Zoom / 1.1), // D6 : « - » d'un clavier français
            (KeyModifiers.Control, Key.Up) => () => Fade(face.Opacity + 0.1),
            (KeyModifiers.Control, Key.Down) => () => Fade(face.Opacity - 0.1),
            (KeyModifiers.None or KeyModifiers.Shift, Key.Left) => () => Move(-step, 0),
            (KeyModifiers.None or KeyModifiers.Shift, Key.Right) => () => Move(step, 0),
            (KeyModifiers.None or KeyModifiers.Shift, Key.Up) => () => Move(0, -step),
            (KeyModifiers.None or KeyModifiers.Shift, Key.Down) => () => Move(0, step),
            _ => null,
        };
        act?.Invoke();
        e.Handled = act is not null;
    }

    /// <summary>L'image et son bord, en pixels de l'écran.</summary>
    sealed class Face(Bitmap image) : Control
    {
        static readonly IBrush Amber = Mark.Amber.Screen(), Plume = Mark.Plume.Screen();
        public bool Through;

        public override void Render(DrawingContext dc)
        {
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, w = Math.Round(Bounds.Width * scale), h = Math.Round(Bounds.Height * scale);
            using var pixels = dc.PushTransform(Matrix.CreateScale(1 / scale, 1 / scale));
            dc.DrawRectangle(Brushes.Transparent, new Pen(Through ? Plume : Amber, Edge), new(Edge / 2.0, Edge / 2.0, w - Edge, h - Edge)); // transparent : reçoit la souris
            dc.DrawImage(image, new(0, 0, image.PixelSize.Width, image.PixelSize.Height), new(Edge, Edge, w - 2 * Edge, h - 2 * Edge));
        }
    }
}
