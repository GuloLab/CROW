using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace Crow.Shell;

public enum AppTheme { Auto, Plume, Ink, Amber, MonoInk, MonoWhite }

/// <summary>Couleurs de la charte (branding/charte.html) posées sur les styles Windows 11 de WPF, dont les autres teintes sont translucides.</summary>
public sealed record Palette(bool Dark, Color Background, Color Surface, Color Text, Color Accent, Color OnAccent)
{
    static readonly Color Ink = Color.FromRgb(0x15, 0x18, 0x1E), Amber = Color.FromRgb(0xFF, 0xB0, 0x00), DeepAmber = Color.FromRgb(0xC7, 0x6B, 0x00), Plume = Color.FromRgb(0xF6, 0xF7, 0xF9);

    /// <summary>null : suivre Windows, en Plume ou en Encre selon son mode clair ou sombre.</summary>
    public static Palette? Of(AppTheme theme) => theme switch
    {
        AppTheme.Plume => new(false, Plume, Colors.White, Ink, Amber, Ink),
        AppTheme.Ink => new(true, Ink, Color.FromRgb(0x23, 0x27, 0x2F), Plume, Amber, Ink),
        AppTheme.Amber => new(false, Amber, Color.FromRgb(0xFF, 0xC2, 0x3D), Ink, Ink, Plume),
        AppTheme.MonoInk => new(false, Colors.White, Colors.White, Ink, Ink, Colors.White),
        AppTheme.MonoWhite => new(true, Ink, Color.FromRgb(0x23, 0x27, 0x2F), Colors.White, Colors.White, Ink),
        _ => null,
    };

    public const string BackgroundKey = "CrowBackground", MarkKey = "CrowMark";
    static ResourceDictionary? current;
    static Palette? shown;

    public static void Apply(AppTheme theme)
    {
        var app = Application.Current;
        if (current is not null) app.Resources.MergedDictionaries.Remove(current);
        current = null;
        // Le contraste élevé choisi dans Windows passe avant la charte.
        if (SystemParameters.HighContrast)
        {
            shown = null;
            app.ThemeMode = ThemeMode.System;
            app.Resources[BackgroundKey] = SystemColors.WindowBrush;
            app.Resources.MergedDictionaries.Add(current = HighContrast());
            foreach (Window w in app.Windows) PaintTitleBar(w);
            return;
        }
        var p = Of(theme) ?? Of(WindowsIsDark() ? AppTheme.Ink : AppTheme.Plume)!;
        app.ThemeMode = p.Dark ? ThemeMode.Dark : ThemeMode.Light;
        app.Resources[BackgroundKey] = Brush(p.Background);
        current = p.Overrides();
        app.Resources.MergedDictionaries.Add(current); // après les styles de ThemeMode : la dernière définition gagne
        shown = p;
        foreach (Window w in app.Windows) PaintTitleBar(w);
    }

    /// <summary>À appeler aussi à la création de chaque fenêtre.</summary>
    public static unsafe void PaintTitleBar(Window window)
    {
        var handle = (HWND)new WindowInteropHelper(window).Handle;
        if (handle.IsNull) return;
        static uint Dwm(Color? c) => c is { } x ? (uint)(x.R | x.G << 8 | x.B << 16) : 0xFFFFFFFF; // sinon couleur par défaut de Windows
        bool high = SystemParameters.HighContrast; // la barre de la fenêtre principale porte des onglets : même fond que le reste
        uint caption = Dwm(shown?.Background ?? (high ? SystemColors.WindowColor : null)), text = Dwm(shown?.Text ?? (high ? SystemColors.WindowTextColor : null));
        PInvoke.DwmSetWindowAttribute(handle, DWMWINDOWATTRIBUTE.DWMWA_CAPTION_COLOR, &caption, sizeof(uint));
        PInvoke.DwmSetWindowAttribute(handle, DWMWINDOWATTRIBUTE.DWMWA_TEXT_COLOR, &text, sizeof(uint));
    }

    public static bool WindowsIsDark() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    internal ResourceDictionary Overrides()
    {
        var d = new ResourceDictionary();
        void Set(Color color, params string[] keys) { foreach (string key in keys) d[key] = Brush(color); }
        static Color Fade(Color c, double opacity) => Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B);

        Set(Background, "ApplicationBackgroundBrush", "WindowBackground", "SolidBackgroundFillColorBaseBrush");
        Set(Surface, "ContextMenuBackground", "SolidBackgroundFillColorQuarternaryBrush", "ComboBoxDropDownBackground", "TabViewItemHeaderBackgroundSelected");
        Set(Accent == Amber && !Dark ? DeepAmber : Accent, MarkKey, "SliderThumbBackground", "SliderThumbBackgroundPointerOver"); // l'ambre ne se voit pas sur du blanc
        Set(Text, "TextFillColorPrimaryBrush", "WindowForeground", "ContextMenuForeground", "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed",
            "LabelForeground", "ComboBoxForeground", "ComboBoxForegroundFocused", "ComboBoxForegroundPointerOver", "ComboBoxForegroundPressed", "ComboBoxForegroundFocusedPressed", "ComboBoxItemForegroundSelected", "TabViewForeground", "TabViewItemForegroundSelected");
        Set(Accent, "AccentFillColorDefaultBrush", "AccentButtonBackground", "AccentFillColorSelectedTextBackgroundBrush", "ComboBoxItemPillFillBrush",
            "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked");
        Set(Fade(Accent, 0.9), "AccentFillColorSecondaryBrush", "AccentButtonBackgroundPointerOver", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver");
        Set(Fade(Accent, 0.8), "AccentFillColorTertiaryBrush", "AccentButtonBackgroundPressed", "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed");
        Set(OnAccent, "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed", "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush",
            "CheckBoxCheckGlyphForeground", "CheckBoxCheckGlyphForegroundPressed");
        return d;
    }

    /// <summary>Couleurs que les styles de WPF laissent à celle d'accentuation, ou au gris, malgré le contraste élevé.</summary>
    internal static ResourceDictionary HighContrast() => new()
    {
        ["AccentFillColorDefaultBrush"] = SystemColors.HighlightBrush,
        [MarkKey] = SystemColors.HighlightBrush,
        ["TextOnAccentFillColorPrimaryBrush"] = SystemColors.HighlightTextBrush,
        ["TextFillColorPrimaryBrush"] = SystemColors.WindowTextBrush,
        ["LabelForeground"] = SystemColors.WindowTextBrush,
        ["TabViewItemForegroundSelected"] = SystemColors.WindowTextBrush,
    };

    static SolidColorBrush Brush(Color color) { var b = new SolidColorBrush(color); b.Freeze(); return b; }
}
