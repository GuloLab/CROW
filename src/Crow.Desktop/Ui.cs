using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Crow.Resources;
using Path = Avalonia.Controls.Shapes.Path;
using Image = System.Windows.Media.Imaging.BitmapSource;
using Tint = System.Windows.Media.Color;

namespace Crow.Shell;

/// <summary>Boutons, couleurs de la charte et conversions entre Avalonia et les types du cœur.</summary>
static class Ui
{
    public static readonly bool Mac = OperatingSystem.IsMacOS();
    /// <summary>Ctrl, ou Commande sur un Mac.</summary>
    public static readonly KeyModifiers Command = Mac ? KeyModifiers.Meta : KeyModifiers.Control;
    public static string Keys(string text) => Mac ? text.Replace("Ctrl+", "⌘").Replace("Ctrl", "⌘") : text;

    public static System.Windows.Point Core(this Point p) => new(p.X, p.Y);
    public static Color Screen(this Tint c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    /// <summary>Un pinceau uni du code commun.</summary>
    public static IBrush Screen(this System.Windows.Media.Brush brush) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(((System.Windows.Media.SolidColorBrush)brush).Color.Screen());
    public static IBrush Brush(Tint c) => new SolidColorBrush(c.Screen());

    public static unsafe Bitmap Bitmap(Image image)
    {
        var from = image.Format.BitsPerPixel == 32 ? image : new System.Windows.Media.Imaging.FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        var alpha = from.Format == System.Windows.Media.PixelFormats.Bgra32 ? AlphaFormat.Unpremul : from.Format == System.Windows.Media.PixelFormats.Pbgra32 ? AlphaFormat.Premul : AlphaFormat.Opaque;
        fixed (byte* at = from.Data) return new(PixelFormat.Bgra8888, alpha, (nint)at, new(from.PixelWidth, from.PixelHeight), new(96, 96), from.PixelWidth * 4);
    }

    /// <summary>Tracé de 16 sur 16, de la couleur du bouton qui le porte.</summary>
    public static Path Icon(string data, double thickness = 1.5, bool filled = false)
    {
        var icon = new Path { Width = 16, Height = 16, Data = Geometry.Parse(data), StrokeThickness = thickness, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        var ink = icon.GetObservable(TextElement.ForegroundProperty);
        icon.Bind(Shape.StrokeProperty, ink);
        if (filled) icon.Bind(Shape.FillProperty, ink);
        return icon;
    }

    public static void Describe(Control control, string name, string? keys = null, string? hint = null)
    {
        AutomationProperties.SetName(control, name);
        ToolTip.SetTip(control, Keys((keys is null ? name : $"{name} ({keys})") + (hint is null ? "" : "\n" + hint)));
        ToolTip.SetShowOnDisabled(control, true);
    }

    public static Button Flat(string icon, string name, Action click, string? keys = null, string? hint = null)
    {
        var button = new Button { Content = Icon(icon), Classes = { "flat" } };
        Describe(button, name, keys, hint);
        button.Click += (_, _) => click();
        return button;
    }

    public static ToggleButton Toggle(string icon, string name, Action click, string? keys = null, string? hint = null, double thickness = 1.5, bool filled = false)
    {
        var button = new ToggleButton { Content = Icon(icon, thickness, filled), Classes = { "tool" } };
        Describe(button, name, keys, hint);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Bouton avec une icône et un mot.</summary>
    public static Button Labeled(string icon, string text, Action click, string? keys = null)
    {
        var button = new Button { Content = Row(8, Icon(icon), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }) };
        AutomationProperties.SetName(button, text);
        if (keys is not null) ToolTip.SetTip(button, Keys(keys));
        button.Click += (_, _) => click();
        return button;
    }

    public static StackPanel Row(double spacing, params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        row.Children.AddRange(children);
        return row;
    }

    /// <summary>Suit la couleur du thème.</summary>
    public static T Tinted<T>(this T control, AvaloniaProperty property, string key) where T : Control { control[!property] = new DynamicResourceExtension(key); return control; }

    /// <summary>Question à laquelle on répond par oui ou par non ; sans question, un simple message. Fermer la fenêtre vaut non.</summary>
    public static async Task<bool> Ask(Window owner, string title, string text, bool question = true)
    {
        var dialog = new Window { Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var buttons = Row(8);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        void Add(string name, bool answer, bool safe)
        {
            var button = new Button { Content = name, MinWidth = 100, IsDefault = safe, IsCancel = safe, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => dialog.Close(answer);
            buttons.Children.Add(button);
            if (safe) dialog.Opened += (_, _) => button.Focus();
        }
        if (question) Add(Strings.Yes, true, false);
        Add(question ? Strings.No : Strings.Ok, false, true);
        dialog.Content = new StackPanel { Margin = new(20), Spacing = 18, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, buttons } };
        return await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>La fenêtre suit la souris qui tire cette partie. Au premier mouvement seulement : après un clic bref, le bureau croirait le bouton encore enfoncé et garderait la souris.</summary>
    public static void Movable(Window window, Control part)
    {
        PointerPressedEventArgs? pressed = null;
        part.PointerPressed += (_, e) => pressed = !e.Handled && e.GetCurrentPoint(part).Properties.IsLeftButtonPressed ? e : null;
        part.PointerReleased += (_, _) => pressed = null;
        part.PointerMoved += (_, e) =>
        {
            if (pressed is not { } from || Point.Distance(from.GetPosition(part), e.GetPosition(part)) < 3) return;
            pressed = null;
            window.BeginMoveDrag(from);
        };
    }

    public const string SoundIcon = "M1.5 6H4L7.5 3V13L4 10H1.5ZM10 6a3 3 0 0 1 0 4M12 4a5.7 5.7 0 0 1 0 8", MicrophoneIcon = "M8 1.5a2 2 0 0 0-2 2V7.5a2 2 0 0 0 4 0V3.5a2 2 0 0 0-2-2M3.5 7.5a4.5 4.5 0 0 0 9 0M8 12V14.5M5.5 14.5H10.5",
        WebcamIcon = "M8 1.5a5 5 0 1 0 0 10a5 5 0 1 0 0-10M8 4.7a1.8 1.8 0 1 0 0 3.6a1.8 1.8 0 1 0 0-3.6M5.5 11L4 14.5H12L10.5 11", ClicksIcon = "M6.5 6.5V14.5L8.7 12.6L10.2 15L11.6 14.3L10.3 12H13ZM6.5 1V3.5M1 6.5H3.5M2.6 2.6L4.4 4.4M10.4 2.6L8.6 4.4",
        KeysIcon = "M1.5 3.5H14.5V12.5H1.5ZM4 6.5H4.5M7 6.5H7.5M10 6.5H10.5M12 6.5H12.5M5 9.8H11", PointerIcon = "M4 1.5V12.5L7 9.8L9 14.2L10.9 13.4L9 9.1H13Z";

    public static WindowIcon Logo() => new(AssetLoader.Open(new("avares://Crow.Desktop/crow.png")));
    /// <summary>Le corbeau et une pastille : rouge pendant une vidéo, ambre en pause.</summary>
    public static WindowIcon Logo(IBrush dot)
    {
        using var crow = new Bitmap(AssetLoader.Open(new("avares://Crow.Desktop/crow.png")));
        var image = new RenderTargetBitmap(new(64, 64));
        using (var dc = image.CreateDrawingContext()) { dc.DrawImage(crow, new(0, 0, 64, 64)); dc.DrawEllipse(dot, new Pen(Brushes.White, 4), new(46, 46), 15, 15); }
        return new(image);
    }

    /// <summary>Remplace les pixels d'une image de la même taille.</summary>
    public static unsafe void Put(WriteableBitmap image, ReadOnlySpan<byte> pixels)
    {
        using var at = image.Lock();
        for (int y = 0; y < at.Size.Height; y++) pixels.Slice(y * at.Size.Width * 4, at.Size.Width * 4).CopyTo(new Span<byte>((void*)(at.Address + y * at.RowBytes), at.Size.Width * 4));
    }

    public const string Background = "CrowBackground", Surface = "CrowSurface", Text = "CrowText", Accent = "CrowAccent", OnAccent = "CrowOnAccent", Marked = "CrowMark";

    /// <summary>Couleurs de la charte, claires ou sombres selon le système.</summary>
    public static void Dress(Application app)
    {
        Color ink = Color.FromRgb(0x15, 0x18, 0x1E), plume = Color.FromRgb(0xF6, 0xF7, 0xF9), amber = Color.FromRgb(0xFF, 0xB0, 0x00);
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = Colors(plume, Avalonia.Media.Colors.White, ink, amber, ink, Color.FromRgb(0xC7, 0x6B, 0x00)); // l'ambre ne se voit pas sur du blanc
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = Colors(ink, Color.FromRgb(0x23, 0x27, 0x2F), plume, amber, ink, amber);
        app.Styles.Add(new FluentTheme
        {
            DensityStyle = DensityStyle.Compact,
            Palettes = { [ThemeVariant.Light] = new ColorPaletteResources { Accent = amber, RegionColor = plume }, [ThemeVariant.Dark] = new ColorPaletteResources { Accent = amber, RegionColor = ink } },
        });

        static ResourceDictionary Colors(Color background, Color surface, Color text, Color accent, Color onAccent, Color mark)
        {
            var all = Own(background, surface, text, accent, onAccent, mark);
            // Le thème écrirait en blanc sur l'ambre, illisible.
            foreach (string state in (string[])["", "PointerOver", "Pressed"]) all["AccentButtonForeground" + state] = all["ToggleButtonForegroundChecked" + state] = all["CheckBoxCheckGlyphForegroundChecked" + state] = all[OnAccent];
            return all;
        }
        static ResourceDictionary Own(Color background, Color surface, Color text, Color accent, Color onAccent, Color mark) => new()
        {
            [Background] = new SolidColorBrush(background), [Surface] = new SolidColorBrush(surface), [Text] = new SolidColorBrush(text),
            [Accent] = new SolidColorBrush(accent), [OnAccent] = new SolidColorBrush(onAccent), [Marked] = new SolidColorBrush(mark),
        };

        DynamicResourceExtension text = new(Text), accent = new(Accent), onAccent = new(OnAccent);
        static Selector Part<T>(Selector of) where T : Control => of.Template().OfType<T>();
        void Style(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object? Value)[] setters)
        {
            var style = new Style(selector);
            foreach (var (property, value) in setters) style.Setters.Add(new Setter(property, value));
            app.Styles.Add(style);
        }

        Style(x => x.OfType<Window>(), (TemplatedControl.BackgroundProperty, new DynamicResourceExtension(Background)), (Window.IconProperty, Logo()));
        Style(x => x.OfType<Button>().Class("flat"), (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.PaddingProperty, new Thickness(8)), (TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        Style(x => x.OfType<ToggleButton>().Class("tool"), (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.PaddingProperty, new Thickness(7)), (Layoutable.MarginProperty, new Thickness(1)), (TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        foreach (var of in new Func<Selector?, Selector>[] { x => x.OfType<Button>().Class("flat"), x => x.OfType<ToggleButton>().Class("tool") })
        {
            Style(x => of(x).Class(":disabled"), (Visual.OpacityProperty, 0.35));
            Style(x => Part<ContentPresenter>(of(x).Class(":disabled")), (ContentPresenter.BackgroundProperty, Brushes.Transparent), (ContentPresenter.ForegroundProperty, text));
        }
        foreach (string state in (string[])[":checked", ":checked:pointerover", ":checked:pressed"])
            Style(x => Part<ContentPresenter>(state.Split(':', StringSplitOptions.RemoveEmptyEntries).Aggregate(x.OfType<ToggleButton>().Class("tool"), (s, c) => s.Class(":" + c))), (ContentPresenter.BackgroundProperty, accent), (ContentPresenter.ForegroundProperty, onAccent));
        var red = Brush(System.Windows.Media.Color.FromRgb(0xD3, 0x2F, 0x33)); // celui de l'enregistrement, réservé à la vidéo
        foreach (string state in (string[])[":checked", ":checked:pointerover", ":checked:pressed"])
            Style(x => Part<ContentPresenter>(state.Split(':', StringSplitOptions.RemoveEmptyEntries).Aggregate(x.OfType<ToggleButton>().Class("film"), (s, c) => s.Class(":" + c))), (ContentPresenter.BackgroundProperty, red), (ContentPresenter.ForegroundProperty, Brushes.White));
        Style(x => x.OfType<Button>().Class("film"), (TemplatedControl.BackgroundProperty, red), (TemplatedControl.ForegroundProperty, Brushes.White));
        foreach (string state in (string[])[":pointerover", ":pressed"])
            Style(x => Part<ContentPresenter>(x.OfType<Button>().Class("film").Class(state)), (ContentPresenter.BackgroundProperty, red), (ContentPresenter.ForegroundProperty, Brushes.White));
        Style(x => x.OfType<TextBlock>().Class("small"), (TextBlock.FontSizeProperty, 12d));
    }
}
