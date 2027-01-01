using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Crow.Capture;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;
using PixelRect = Crow.Capture.PixelRect;

namespace Crow.Overlay;

/// <summary>Ce que propose un clic : la zone à tracer, une fenêtre, un élément d'une fenêtre ou une zone de taille fixe.</summary>
enum Aim { Zone, Window, Element, Fixed }

/// <summary>Sélecteur : le bureau figé, sur chaque écran, jusqu'au choix d'une zone.</summary>
sealed class Selector
{
    readonly Desk desk;
    readonly bool preset; // le pointeur y est choisi d'avance
    readonly SelectionCursor cursor;
    readonly List<SelectorWindow> windows;
    readonly TaskCompletionSource<(PixelRect? Zone, int Again, nuint Window)> done = new(TaskCreationOptions.RunContinuationsAsynchronously); // la suite attend que tout soit fermé
    readonly HashSet<(int X, int Y)> keyed = []; // positions données à la souris par le clavier, depuis son dernier vrai mouvement
    (PixelRect Place, (int X, int Y) At)? element; // le dernier trouvé, et pour quel point
    bool searching;

    internal Selector(Desk desk, CaptureRequest request)
    {
        (this.desk, Shape, ShowPointer, preset) = (desk, request.Shape, request.Pointer ?? App.Settings.ShowPointer, request.Pointer is not null);
        Aim = request.Kind == CaptureKind.Window ? Aim.Window : Shape is { Fixed: true } ? Aim.Fixed : Aim.Zone;
        Use = request.Use;
        Hint = request.Kind == CaptureKind.LastZone ? NoLastZone : "";
        cursor = new([.. desk.Screens], desk.Mouse, Under);
        windows = [.. desk.Screens.Select(s => new SelectorWindow(this, desk, s))];
        Follow();
    }

    public Aim Aim { get; private set; }
    public ZoneShape? Shape { get; private set; }
    public bool ShowPointer { get; private set; }
    /// <summary>Ce que devient l'image : une photo, une épingle, ou seulement une mesure.</summary>
    public CaptureUse Use { get; private set; }
    public bool Measuring => Use == CaptureUse.Measure;
    public bool Filming => Use == CaptureUse.Video;
    public string Hint { get; private set; }
    public SelectionCursor Cursor => cursor;
    internal IReadOnlyList<SelectorWindow> Windows => windows;
    /// <summary>Le sélecteur à l'écran.</summary>
    internal static Selector? Current { get; private set; }

    /// <summary>Zone demandée, sans rien montrer quand la demande suffit.</summary>
    /// <returns>Zone null : l'utilisateur renonce. Again : il veut rouvrir le sélecteur après ce nombre de secondes. Window : fenêtre à filmer seule, ou <see cref="Desk.Ask"/> ; sinon 0.</returns>
    public static async Task<(PixelRect? Zone, bool Pointer, int Again, CaptureUse Use, nuint Window)> Choose(Desk desk, CaptureRequest request)
    {
        PixelRect? direct = request.Kind switch { CaptureKind.Screen => desk.ScreenAt(desk.Mouse), CaptureKind.AllScreens => desk.Bounds, CaptureKind.LastZone => LastZone(desk), _ => null };
        if (direct is not null) return (direct, request.Pointer ?? App.Settings.ShowPointer, 0, request.Use, 0);
        var selector = Current = new Selector(desk, request);
        selector.Open();
        var (zone, again, window) = await selector.done.Task;
        Current = null;
        return (zone, selector.ShowPointer, again, selector.Use, window);
    }

    internal void Open()
    {
        foreach (var w in windows) w.Show();
        windows.Find(w => w.Screen.Contains(cursor.At.X, cursor.At.Y))!.Activate();
        Refresh();
    }

    static string NoLastZone => App.Settings.LastRegion is null ? Strings.NoLastRegion : Strings.LastRegionHidden;
    static PixelRect? LastZone(Desk desk) => App.Settings.LastRegion is { IsEmpty: false } zone && desk.Bounds.Intersect(zone) == zone && desk.Screens.Any(s => !s.Intersect(zone).IsEmpty) ? zone : null;
    public bool HasLast => LastZone(desk) is not null;

    PixelRect Under((int X, int Y) at)
    {
        if (Aim == Aim.Element) return element is { } e && e.At == at ? e.Place : desk.Under(at); // d'ici là, la fenêtre est proposée
        if (Aim != Aim.Fixed || Shape is not { } s) return desk.Under(at);
        var b = desk.ScreenAt(at);
        return new PixelRect(Math.Clamp(at.X - s.Width / 2, b.X, Math.Max(b.X, b.Right - s.Width)), Math.Clamp(at.Y - s.Height / 2, b.Y, Math.Max(b.Y, b.Bottom - s.Height)), s.Width, s.Height).Intersect(b);
    }

    void Follow()
    {
        (cursor.WindowsOnly, cursor.Ratio) = (Aim != Aim.Zone, Aim == Aim.Zone && Shape is { } s ? (double)s.Width / s.Height : null);
        LookForElement();
    }

    /// <summary>Cherche l'élément sous le point visé, une recherche à la fois.</summary>
    async void LookForElement()
    {
        if (Aim != Aim.Element || searching || desk.ElementAt is not { } find) return;
        searching = true;
        while (Aim == Aim.Element && element?.At != cursor.At)
        {
            var at = cursor.At;
            element = (await find(at) ?? desk.Under(at), at);
            Refresh();
        }
        searching = false;
    }
    internal void Refresh() { foreach (var w in windows) w.Refresh(); }

    internal void Press((int X, int Y) at) { cursor.Press(at); Refresh(); }
    internal void MoveTo((int X, int Y) at)
    {
        if (keyed.Contains(at)) return; // écho en retard d'un déplacement au clavier
        keyed.Clear();
        cursor.To(at);
        LookForElement();
        Refresh();
    }
    internal void Release((int X, int Y) at, bool adjust) { if (cursor.Release(at, adjust || Measuring)) FinishSelection(); else Refresh(); }

    /// <returns>Vrai si la touche a servi.</returns>
    internal bool Press(Key key, int step)
    {
        var from = cursor.At;
        switch (key)
        {
            case Key.Escape: Close(null); return true;
            case Key.Enter: if (cursor.Confirm()) FinishSelection(); else Refresh(); return true;
            case Key.E or Key.T or Key.D or Key.Z or Key.F or Key.I when cursor.Dragging: return true;
            case Key.F when Filming && desk.Asks: Close(desk.ScreenAt(cursor.At), window: Desk.Ask); return true;
            case Key.E: Finish(desk.ScreenAt(cursor.At)); return true;
            case Key.T: Finish(desk.Bounds); return true;
            case Key.D: if (LastZone(desk) is { } zone) Finish(zone); else { Hint = NoLastZone; Refresh(); } return true;
            case Key.Z or Key.F or Key.I:
                Aim = key switch { Key.F => Aim.Window, Key.I => Aim.Element, _ => Aim.Zone };
                Hint = key == Key.F && desk.Windows.Count == 0 ? Strings.WindowsUnknown : key == Key.I && desk.ElementAt is null ? Strings.DeskNoElement : "";
                if (Shape is { Fixed: true }) Shape = null;
                Follow();
                Refresh();
                return true;
            case Key.V when App.IsFilming: return true;
            case Key.G or Key.A or Key.V or Key.R or Key.X: (Use, Hint) = ((key switch { Key.G => CaptureUse.Measure, Key.A => CaptureUse.Pin, Key.R => CaptureUse.Scroll, Key.X => CaptureUse.Text, _ => CaptureUse.Video }) is var use && use != Use ? use : CaptureUse.Photo, ""); Refresh(); return true;
            case Key.S when Filming: App.Update(App.Settings with { RecordSound = !App.Settings.RecordSound }); Refresh(); return true;
            case Key.C when Filming: App.Update(App.Settings with { RecordMicrophone = !App.Settings.RecordMicrophone }); Refresh(); return true;
            case Key.W when Filming: App.Update(App.Settings with { ShowWebcam = !App.Settings.ShowWebcam }); LookForWebcam(); return true;
            case Key.L or Key.K when Filming && Portal.Needed: Hint = Strings.DeskNoMarks; Refresh(); return true;
            case Key.L when Filming: App.Update(App.Settings with { ShowClicks = !App.Settings.ShowClicks }); Refresh(); return true;
            case Key.K when Filming: App.Update(App.Settings with { ShowKeys = !App.Settings.ShowKeys }); Refresh(); return true;
            case Key.P when Filming && App.Settings.ShowClicks && !Portal.Needed: Hint = Strings.PointerWithClicks; Refresh(); return true; // le pointeur va avec ses clics
            case Key.P:
                ShowPointer = !ShowPointer;
                if (!preset) App.Update(App.Settings with { ShowPointer = ShowPointer });
                Hint = ShowPointer && desk.Pointer is null ? Strings.PointerNone : "";
                Refresh();
                return true;
            case Key.M: App.Update(App.Settings with { ShowMagnifier = !App.Settings.ShowMagnifier }); Refresh(); return true;
            case Key.Left: cursor.Move(-step, 0); break;
            case Key.Right: cursor.Move(step, 0); break;
            case Key.Up: cursor.Move(0, -step); break;
            case Key.Down: cursor.Move(0, step); break;
            case Key.Tab: cursor.SwapCorners(); break;
            default: return false;
        }
        if (desk.MoveMouse is { } move) { keyed.UnionWith([from, cursor.At]); move(cursor.At.X, cursor.At.Y); } // la souris peut reprendre de là
        Refresh();
        return true;
    }

    internal void Constrain(ZoneShape? shape)
    {
        if (cursor.Dragging) return;
        (Shape, Aim, Hint) = (shape, shape is { Fixed: true } ? Aim.Fixed : Aim.Zone, "");
        Follow();
        Refresh();
    }

    async void LookForWebcam()
    {
        Hint = "";
        Refresh();
        if (!App.Settings.ShowWebcam || (await Webcam.All()).Count > 0 || done.Task.IsCompleted || !Filming || !App.Settings.ShowWebcam) return; // fermé entre-temps, ou l'utilisateur a changé d'avis
        Hint = Strings.WebcamNone;
        Refresh();
    }

    void FinishSelection()
    {
        var zone = cursor.Selection;
        if (!Measuring && zone != App.Settings.LastRegion) App.Update(App.Settings with { LastRegion = zone });
        Close(Measuring ? null : zone, window: Filming && Aim != Aim.Element && cursor.Picked is { } at ? desk.HandleAt(at) : 0);
    }
    void Finish(PixelRect zone) => Close(Measuring ? null : zone);

    internal void Close(PixelRect? zone, int again = 0, nuint window = 0)
    {
        if (!done.TrySetResult((zone, again, window))) return;
        foreach (var w in windows) w.Close();
    }
}

/// <summary>Sélecteur sur un écran.</summary>
sealed class SelectorWindow : Window
{
    readonly Selector selector;
    readonly Desk desk;
    readonly Surface surface;
    readonly Border bar;
    readonly TextBlock hint = new() { HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(12, 4, 12, 6) };
    readonly ToggleButton zone, window, element, film, pin, scroll, text, measure, pointer, sound, microphone, webcam, clicks, keys;
    readonly StackPanel options;
    readonly Button shape, last;
    bool overBar;

    public SelectorWindow(Selector selector, Desk desk, PixelRect screen)
    {
        (this.selector, this.desk, Screen) = (selector, desk, screen);
        (Title, WindowDecorations, Topmost, ShowInTaskbar, WindowStartupLocation) = (Strings.SelectorTitle, WindowDecorations.None, true, false, WindowStartupLocation.Manual); // sans CanResize = false : GNOME refuserait le plein écran
        RequestedThemeVariant = ThemeVariant.Dark; // la barre du sélecteur est toujours sombre
        Position = Corner(screen);
        Cursor = new(StandardCursorType.Cross);
        surface = new(selector, desk, screen);

        ToggleButton Choice(string icon, string name, Key key, string? tip) { var b = Ui.Toggle(icon, name, () => { selector.Press(key, 0); Focus(); }, key.ToString(), tip); b.Focusable = false; return b; }
        Button Act(string icon, string name, Key key, string tip) { var b = Ui.Flat(icon, name, () => selector.Press(key, 0), key.ToString(), tip); b.Focusable = false; return b; }
        zone = Choice("M2 5V2H5M11 2H14V5M14 11V14H11M5 14H2V11", Strings.SelectorZone, Key.Z, Strings.SelectorZoneTip);
        window = Choice("M1.5 3H14.5V13H1.5ZM1.5 6H14.5", Strings.SelectorWindow, Key.F, Strings.SelectorWindowTip);
        element = Choice("M1.5 2.5H14.5V13.5H1.5ZM4 8.5H9V11H4ZM4 5.5H12", Strings.SelectorElement, Key.I, Strings.SelectorElementTip);
        film = Choice("M1.5 4H10.5V12H1.5ZM10.5 7L14.5 4.5V11.5L10.5 9", Strings.ModeVideo, Key.V, Strings.ModeVideoTip);
        film.Classes.Add("film"); // rouge : réservé à la vidéo
        pin = Choice("M5.5 2H10.5M6.5 2V7L4 9.5H12L9.5 7V2M8 9.5V14.5", Strings.ModePin, Key.A, Strings.ModePinTip);
        scroll = Choice("M2.5 1.5H13.5V9M2.5 1.5V9M5 4.5H11M5 7H9M8 9.5V15M5.5 12.5L8 15L10.5 12.5", Strings.ModeScroll, Key.R, Strings.ModeScrollTip);
        text = Choice("M2 5V2H5M11 2H14V5M14 11V14H11M5 14H2V11M5 5.5H11M8 5.5V11.5", Strings.ModeText, Key.X, Strings.ModeTextTip);
        measure = Choice("M1 5.5H15V11.5H1ZM4 5.5V8.5M7 5.5V7.5M10 5.5V8.5M13 5.5V7.5", Strings.ModeMeasure, Key.G, Strings.ModeMeasureTip);
        pointer = Choice("M4 1.5V12.5L7 9.8L9 14.2L10.9 13.4L9 9.1H13Z", Strings.Pointer, Key.P, Strings.PointerTip);
        sound = Choice(Ui.SoundIcon, Strings.Sound, Key.S, Strings.SoundTip);
        microphone = Choice(Ui.MicrophoneIcon, Strings.Microphone, Key.C, Strings.MicrophoneTip);
        webcam = Choice(Ui.WebcamIcon, Strings.Webcam, Key.W, Strings.WebcamTip);
        clicks = Choice(Ui.ClicksIcon, Strings.Clicks, Key.L, Portal.Needed ? Strings.DeskNoMarks : Strings.ClicksTip);
        keys = Choice(Ui.KeysIcon, Strings.Keys, Key.K, Portal.Needed ? Strings.DeskNoMarks : Strings.KeysTip);
        (clicks.IsEnabled, keys.IsEnabled) = (!Portal.Needed, !Portal.Needed);
        options = Ui.Row(0, sound, microphone, webcam, clicks, keys);
        options.HorizontalAlignment = HorizontalAlignment.Center;
        last = Act("M3 8a5 5 0 1 0 1.5-3.6M3 2.5V5.2H5.8M8 5.2V8L10 9.5", Strings.ModeLast, Key.D, Strings.SelectorLastTip);
        shape = Ui.Flat("M4 1V12H15M1 4H12V15", Strings.Shape, () => { }, hint: Strings.ShapeTip);
        shape.Focusable = false;
        shape.Flyout = Menu(ZoneShape.Choices.Prepend(null).Select(s => (s?.Display() ?? Strings.ShapeFree, (Action)(() => selector.Constrain(s)))));
        var delay = Ui.Flat("M8 2.5a6 6 0 1 0 0 12a6 6 0 1 0 0-12M8 5.5V8.5L10 10M6.5 1H9.5", Strings.Delay, () => { }, hint: Strings.SelectorDelayTip);
        delay.Focusable = false;
        delay.Flyout = Menu(Countdown.Choices.Where(s => s > 0).Select(s => (string.Format(Strings.DelaySeconds, s), (Action)(() => selector.Close(null, s)))));
        var close = Ui.Flat("M4 4 L12 12 M12 4 L4 12", Strings.SettingsClose, () => selector.Close(null), Strings.KeyEscape);
        close.Focusable = false;
        static Border Line() => new Border { Width = 1, Margin = new(6, 4), Opacity = 0.3 }.Tinted(Border.BackgroundProperty, Ui.Text);
        var buttons = Ui.Row(0, zone, window, element, shape, Act("M1.5 3H14.5V11.5H1.5ZM5.5 14H10.5M8 11.5V14", Strings.ModeScreen, Key.E, Strings.SelectorScreenTip), Act("M1 4H8.5V10H1ZM8.5 6H15V12H8.5ZM3 12.5H6", Strings.ModeAll, Key.T, Strings.SelectorAllTip), last, Line(), film, pin, scroll, text, measure, delay, pointer, Line(), close);
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Assertive);
        bar = new Border { Margin = new(16, 24, 16, 0), Padding = new(6), CornerRadius = new(8), BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Cursor = new(StandardCursorType.Arrow), BorderBrush = Mark.Edge.Screen(), Child = new StackPanel { Children = { buttons, options, hint } } }.Tinted(Border.BackgroundProperty, Ui.Background);
        bar.PointerPressed += (_, e) => e.Handled = true; // entre deux boutons, un clic ne commence pas une zone
        bar.PointerEntered += (_, _) => { overBar = true; Refresh(); }; // la loupe et les lignes gêneraient le choix d'un bouton
        bar.PointerExited += (_, _) => { overBar = false; Refresh(); };
        Content = new Panel { Children = { surface, bar } };
        Opened += (_, _) => Cover();
        ScalingChanged += (_, _) => Cover();
        PositionChanged += (_, e) => // un bureau en mosaïque (Sway) choisit l'écran lui-même : montrer celui où l'on est
        {
            if (WindowState != WindowState.FullScreen || e.Point == Corner(Screen) || desk.Screens.FirstOrDefault(s => Corner(s) == e.Point) is not { IsEmpty: false } real) return;
            surface.Screen = Screen = real;
            Refresh();
        };

        static MenuFlyout Menu(IEnumerable<(string Text, Action Act)> choices)
        {
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (var (text, act) in choices) { var item = new MenuItem { Header = text }; item.Click += (_, _) => act(); menu.Items.Add(item); }
            return menu;
        }
    }

    public PixelRect Screen { get; private set; }
    /// <summary>Pixels de l'image par unité de cette fenêtre.</summary>
    double Scale => RenderScaling * desk.Scale;
    Avalonia.PixelPoint Corner(PixelRect screen) => new((int)Math.Round(screen.X / desk.Scale), (int)Math.Round(screen.Y / desk.Scale));

    /// <summary>L'écran entier, barres du bureau comprises.</summary>
    void Cover()
    {
        Position = Corner(Screen);
        (Width, Height) = (Screen.Width / Scale, Screen.Height / Scale);
        WindowState = WindowState.FullScreen;
        Refresh();
    }

    public void Refresh()
    {
        var cursor = selector.Cursor;
        bool here = Screen.Contains(cursor.At.X, cursor.At.Y);
        bar.IsVisible = here && !cursor.Drawing;
        (hint.Text, hint.IsVisible) = (selector.Hint, selector.Hint != "");
        (element.IsChecked, scroll.IsChecked, text.IsChecked) = (selector.Aim == Aim.Element, selector.Use == CaptureUse.Scroll, selector.Use == CaptureUse.Text);
        (zone.IsChecked, window.IsChecked, pin.IsChecked, measure.IsChecked, pointer.IsChecked, last.IsEnabled) = (selector.Aim == Aim.Zone, selector.Aim == Aim.Window, selector.Use == CaptureUse.Pin, selector.Measuring, selector.ShowPointer || selector.Filming && App.Settings.ShowClicks && !Portal.Needed, selector.HasLast);
        (film.IsChecked, film.IsEnabled, options.IsVisible) = (selector.Filming, !App.IsFilming, selector.Filming);
        (sound.IsChecked, microphone.IsChecked, webcam.IsChecked, clicks.IsChecked, keys.IsChecked) = (App.Settings.RecordSound, App.Settings.RecordMicrophone, App.Settings.ShowWebcam, App.Settings.ShowClicks && !Portal.Needed, App.Settings.ShowKeys && !Portal.Needed);
        Ui.Describe(shape, selector.Shape is { } s ? $"{Strings.Shape} : {s.Display()}" : Strings.Shape, null, Strings.ShapeTip);
        surface.Aiming = here && !(overBar && bar.IsVisible);
        surface.InvalidateVisual();
    }

    // La souris reste à la fenêtre où le bouton a été pressé, même sur un autre écran.
    (int, int) Pixel(PointerEventArgs e) => e.GetPosition(this) is var p ? (Screen.X + (int)Math.Floor(p.X * Scale + 1e-6), Screen.Y + (int)Math.Floor(p.Y * Scale + 1e-6)) : default;
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); selector.MoveTo(Pixel(e)); }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        selector.Press(Pixel(e));
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Right) selector.Close(null); // au relâchement : l'application du dessous ouvrirait son menu
        else if (e.InitialPressMouseButton == MouseButton.Left && selector.Cursor.Dragging) selector.Release(Pixel(e), adjust: e.KeyModifiers.HasFlag(KeyModifiers.Alt));
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = selector.Press(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1);
        base.OnKeyDown(e);
    }
    protected override void OnClosing(WindowClosingEventArgs e) { base.OnClosing(e); selector.Close(null); } // fermée par le bureau : tout le sélecteur

    /// <summary>Image figée, voile, cadre, lignes de repère, loupe et taille, en pixels de l'écran.</summary>
    sealed class Surface : Control
    {
        static readonly IBrush Veil = new ImmutableSolidColorBrush(Color.FromUInt32(0x8C15181E)), Grid = new ImmutableSolidColorBrush(Color.FromUInt32(0x2E15181E)), Axis = new ImmutableSolidColorBrush(Color.FromUInt32(0x66FFB000));
        static readonly IBrush Ink = Mark.Ink.Screen(), Plume = Mark.Plume.Screen(), Amber = Mark.Amber.Screen(), Edge = Mark.Edge.Screen();
        readonly Selector selector;
        readonly Desk desk;
        Bitmap image;
        readonly Bitmap? pointer;
        public bool Aiming;
        PixelRect screen;
        public PixelRect Screen { set => (screen, image) = (value, Ui.Bitmap(desk.Crop(value))); }

        public Surface(Selector selector, Desk desk, PixelRect screen)
        {
            (this.selector, this.desk, this.screen, image) = (selector, desk, screen, Ui.Bitmap(desk.Crop(screen)));
            if (desk.Pointer is { } p) pointer = Ui.Bitmap(p.Image);
            RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None); // aucun lissage : pixels exacts à 150 %
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);
        }

        Rect Local(PixelRect r) => new(r.X - screen.X, r.Y - screen.Y, r.Width, r.Height);

        public override void Render(DrawingContext dc)
        {
            double scale = (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * desk.Scale, t = Math.Max(1, Math.Round(scale));
            using var pixels = dc.PushTransform(Matrix.CreateScale(1 / scale, 1 / scale)); // ensuite, une unité vaut un pixel de l'écran
            var cursor = selector.Cursor;
            var (at, chosen) = (cursor.At, cursor.Selection);
            var all = new Rect(0, 0, screen.Width, screen.Height);
            var part = chosen.Intersect(screen);
            Desktop();
            dc.DrawRectangle(Veil, null, all);
            if (!part.IsEmpty)
            {
                using (dc.PushClip(Local(part))) Desktop();
                foreach (var (brush, r) in Mark.Frame(new(chosen.X - screen.X, chosen.Y - screen.Y, chosen.Width, chosen.Height), 1 / t)) Line(dc, brush, new(r.X, r.Y, r.Width, r.Height));
                if (cursor.Drawing && !cursor.Dragging) // le coin que déplacent les flèches
                {
                    var z = Local(chosen);
                    var center = new Point(at.X > chosen.X ? z.Right + 5 * t : z.X - 5 * t, at.Y > chosen.Y ? z.Bottom + 5 * t : z.Y - 5 * t);
                    dc.DrawEllipse(Ink, null, center, 6.5 * t, 6.5 * t);
                    dc.DrawEllipse(Amber, null, center, 5.5 * t, 5.5 * t);
                }
            }
            var here = new Point(at.X - screen.X, at.Y - screen.Y);
            if (Aiming && !cursor.Drawing && !cursor.WindowsOnly) Guides(dc, here, t);
            if (!part.IsEmpty && screen.Contains(at.X, at.Y)) Size(dc, Local(part), chosen, scale, t);
            if (Aiming && App.Settings.ShowMagnifier) Magnifier(dc, at, here, scale, t);

            void Desktop()
            {
                dc.DrawImage(image, all, all);
                if (selector.ShowPointer && pointer is not null && desk.Pointer is var (place, _)) dc.DrawImage(pointer, new(0, 0, place.Width, place.Height), Local(place));
            }
        }

        static void Line(DrawingContext dc, System.Windows.Media.Brush brush, Rect r)
        {
            if (brush != Mark.Plume) { dc.DrawRectangle(brush == Mark.Ink ? Ink : Amber, null, r); return; }
            bool flat = r.Width > r.Height; // tirets blancs sur l'encre, qui reste continue
            double thick = flat ? r.Height : r.Width, half = thick / 2;
            dc.DrawLine(new Pen(Plume, thick, new DashStyle([4, 4], 0), PenLineCap.Flat), new(flat ? r.X : r.X + half, flat ? r.Y + half : r.Y), new(flat ? r.Right : r.X + half, flat ? r.Y + half : r.Bottom));
        }

        void Guides(DrawingContext dc, Point at, double t)
        {
            double gap = 16 * t, reach = Math.Max(screen.Width, screen.Height), core = t < 2 ? 1 : 3, from = (1 - core) / 2;
            foreach (double start in new[] { -reach, gap })
                foreach (var (brush, side) in new[] { (Ink, 1.0), (Amber, 0.0) })
                {
                    dc.DrawRectangle(brush, null, new(at.X + start, at.Y + from - side, reach - gap, core + 2 * side));
                    dc.DrawRectangle(brush, null, new(at.X + from - side, at.Y + start, core + 2 * side, reach - gap));
                }
        }

        static FormattedText Text(string text, double size) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, Plume);

        /// <summary>Au-dessus de la zone ; sinon en dessous ; sinon, plein écran, dans son coin.</summary>
        void Size(DrawingContext dc, Rect zone, PixelRect chosen, double scale, double t)
        {
            var text = Text(string.Format(selector.Measuring ? Strings.SelectorMeasure : Strings.SelectorSize, chosen.Width, chosen.Height, Math.Round(Math.Sqrt(Math.Pow(chosen.Width, 2) + Math.Pow(chosen.Height, 2)))), 13 * scale);
            double width = text.Width + 16 * t, height = text.Height + 6 * t, gap = 8 * t, y = zone.Y - gap - height;
            if (y < 0) y = zone.Bottom + gap;
            if (y + height > screen.Height) y = zone.Y + gap;
            var box = new Rect(Math.Clamp(zone.X, 0, Math.Max(0, screen.Width - width)), y, width, height);
            dc.DrawRectangle(Ink, new Pen(Edge, t), box, 4 * t, 4 * t);
            dc.DrawText(text, new(box.X + 8 * t, box.Y + 3 * t));
        }

        void Magnifier(DrawingContext dc, (int X, int Y) at, Point here, double scale, double t)
        {
            const int Side = 21;
            double zoom = Math.Round(8 * scale), side = Side * zoom, gap = 24 * scale, middle = Side / 2 * zoom;
            var text = Text(string.Format(Strings.SelectorPosition, at.X, at.Y), 13 * scale);
            double height = side + text.Height + 9 * t;
            double x = here.X + gap + side <= screen.Width ? here.X + gap : here.X - gap - side, y = here.Y + gap + height <= screen.Height ? here.Y + gap : here.Y - gap - height;
            dc.DrawRectangle(Ink, new Pen(Edge, t), new(x - t / 2, y - t / 2, side + t, height + t));
            // Seulement ce qui est à l'écran : au bord, le reste garde l'encre.
            var seen = new Rect(here.X - Side / 2, here.Y - Side / 2, Side, Side).Intersect(new(0, 0, screen.Width, screen.Height));
            dc.DrawImage(image, seen, new(x + (seen.X - here.X + Side / 2) * zoom, y + (seen.Y - here.Y + Side / 2) * zoom, seen.Width * zoom, seen.Height * zoom));
            for (int i = 1; i < Side; i++)
            {
                dc.DrawRectangle(Grid, null, new(x + i * zoom, y, t, side));
                dc.DrawRectangle(Grid, null, new(x, y + i * zoom, side, t));
            }
            foreach (double start in new[] { 0, middle + zoom })
            {
                dc.DrawRectangle(Axis, null, new(x + start, y + middle, middle, zoom));
                dc.DrawRectangle(Axis, null, new(x + middle, y + start, zoom, middle));
            }
            foreach (var (brush, o) in new[] { (Ink, 1.5 * t), (Amber, 0.5 * t) }) dc.DrawRectangle(null, new Pen(brush, t), new Rect(x + middle, y + middle, zoom, zoom).Inflate(o));
            dc.DrawText(text, new(x + (side - text.Width) / 2, y + side + 4 * t));
        }
    }
}

/// <summary>Compte à rebours, en haut de l'écran. Il ne prend jamais le clavier : un menu ouvert pendant l'attente le reste.</summary>
sealed class Countdown : Window
{
    /// <summary>Secondes proposées ; 0 : pas d'attente.</summary>
    public static readonly int[] Choices = [0, 3, 5, 10];
    readonly TaskCompletionSource<bool> done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    Countdown(int seconds)
    {
        (Title, Width, Height, WindowDecorations, ShowActivated, ShowInTaskbar, Topmost, CanResize, Cursor) = (Strings.CountdownTitle, 240, 110, WindowDecorations.None, false, false, true, false, new(StandardCursorType.Hand));
        var number = new TextBlock { Text = seconds.ToString(), FontSize = 40, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetLiveSetting(number, AutomationLiveSetting.Polite);
        Content = new Border { BorderThickness = new(1), Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { number, new TextBlock { Text = Strings.CountdownCancel, HorizontalAlignment = HorizontalAlignment.Center } } } }.Tinted(Border.BorderBrushProperty, Ui.Text);
        PointerReleased += (_, _) => Close();
        Closed += (_, _) => { timer.Stop(); done.TrySetResult(false); };
        timer.Tick += (_, _) => { if (--seconds > 0) number.Text = seconds.ToString(); else { done.TrySetResult(true); Close(); } };
        if (Screens.Primary is { } screen) // avant de paraître : ensuite, c'est le bureau qui la place
            Position = new(screen.Bounds.X + (int)(screen.Bounds.Width - Width * screen.Scaling) / 2, screen.Bounds.Y + (int)(48 * screen.Scaling));
    }
    readonly Avalonia.Threading.DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    static Countdown? current;
    /// <summary>Renonce au compte à rebours en cours.</summary>
    public static void Cancel() => current?.Close();

    /// <returns>Faux si l'utilisateur renonce.</returns>
    public static Task<bool> Run(int seconds)
    {
        var window = current = new Countdown(seconds);
        window.Closed += (_, _) => current = null;
        window.Show();
        window.timer.Start();
        return window.done.Task;
    }
}
