using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Crow.Capture;
using Crow.Resources;
using Crow.Write;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Barre du dessin en direct : que des icônes, comme le sélecteur. Absente des captures et des vidéos, elle se déplace à la souris et ne prend jamais le clavier.</summary>
sealed class DrawBar : Window
{
    static readonly (string Name, Color Color)[] Colours =
    [
        (Strings.ColorRed, Color.FromRgb(0xE5, 0x39, 0x35)), (Strings.ColorAmber, Color.FromRgb(0xFF, 0xB0, 0x00)), (Strings.ColorGreen, Color.FromRgb(0x2E, 0x9E, 0x44)),
        (Strings.ColorBlue, Color.FromRgb(0x1E, 0x73, 0xE8)), (Strings.ColorInk, Color.FromRgb(0x15, 0x18, 0x1E)), (Strings.ColorWhite, Colors.White),
    ];
    static readonly (string Name, double Pen, double Marker, double Shown)[] Widths = [(Strings.DrawThin, 3, 16, 1.5), (Strings.DrawMedium, 6, 28, 3.5), (Strings.DrawThick, 12, 44, 6.5)];

    readonly StackPanel row = new() { Orientation = Orientation.Horizontal };
    readonly List<(ToggleButton Button, Func<bool> On)> states = [];
    readonly Button undo, clear;

    public DrawBar(DrawWindow of, Display on)
    {
        (WindowStyle, ResizeMode, AllowsTransparency, ShowInTaskbar, ShowActivated, Topmost, UseLayoutRounding) = (WindowStyle.None, ResizeMode.NoResize, true, false, false, true, true);
        (Title, Background, Owner) = (Strings.DrawName, Brushes.Transparent, of);
        foreach (var t in DrawWindow.Tools) Choice("tool", t.Name, t.Key.ToString(), Glyph(t.Icon), () => of.Use(t.Tool), () => !of.Through && of.Tool == t.Tool);
        Line();
        foreach (var (name, color) in Colours) Choice("color", name, null, new Ellipse { Width = 16, Height = 16, Fill = Mark.Solid(color), Stroke = Mark.Plume }, () => of.Paint(color: color), () => of.Pen.Color == color);
        Line();
        foreach (var w in Widths)
        {
            var sample = Glyph("M3 8 H13");
            sample.StrokeThickness = w.Shown;
            double Thickness() => of.Tool == Tool.Highlighter ? w.Marker : w.Pen;
            Choice("width", w.Name, null, sample, () => of.Paint(thickness: Thickness()), () => of.Pen.Thickness == Thickness());
        }
        Line();
        undo = Act(Strings.EditorUndo, "Ctrl+Z", "M6 2.5L2.5 6L6 9.5M2.5 6H10a3.5 3.5 0 0 1 0 7H6.5", of.Undo);
        clear = Act(Strings.DrawClear, Strings.KeyDelete, "M2.5 4H13.5M6 4V2H10V4M4 4L4.7 14H11.3L12 4M6.7 6.5V11.5M9.3 6.5V11.5", of.Clear);
        Line();
        Choice(null, Strings.DrawThrough, Strings.KeySpace, Glyph("M4 1.5V12.5L7 9.8L9 14.2L10.9 13.4L9 9.1H13Z"), () => { if (of.Through) of.Resume(); else of.LetThrough(); }, () => of.Through);
        Act(Strings.DrawClose, Strings.KeyEscape, "M3.5 3.5L12.5 12.5M12.5 3.5L3.5 12.5", of.Close);
        Refresh();

        var back = new Border { Background = Mark.Ink, BorderBrush = Mark.Edge, BorderThickness = new(1), CornerRadius = new(8), Padding = new(6), Child = row };
        Content = back;
        back.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        (Width, Height) = (Math.Ceiling(back.DesiredSize.Width), Math.Ceiling(back.DesiredSize.Height));
        MouseLeftButtonDown += (_, _) => DragMove();
        var handle = (HWND)new WindowInteropHelper(this).EnsureHandle();
        PInvoke.SetWindowDisplayAffinity(handle, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE); // refusé, elle serait dans les images : gênant, pas plus
        Shell.Foreground.Float(this, on, App.IsFilming ? 92 : 24); // sous la barre de la vidéo
        Show();
    }

    static Path Glyph(string data)
    {
        var icon = new Path { Data = Geometry.Parse(data) };
        icon.SetResourceReference(StyleProperty, "Icon");
        return icon;
    }

    T Add<T>(T button, string name, string? keys, UIElement content, Action click) where T : ButtonBase
    {
        button.SetResourceReference(StyleProperty, "BarItem");
        (button.Content, button.ToolTip) = (content, RecordingBar.Tip(keys is null ? name : $"{name} ({keys})"));
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        row.Children.Add(button);
        return button;
    }

    Button Act(string name, string keys, string icon, Action click) => Add(new Button(), name, keys, Glyph(icon), click);

    /// <param name="group">Un seul choix à la fois ; null pour un interrupteur.</param>
    void Choice(string? group, string name, string? keys, UIElement content, Action click, Func<bool> on) =>
        states.Add((Add(group is null ? new ToggleButton() : new RadioButton { GroupName = group }, name, keys, content, click), on));

    void Line()
    {
        var line = new Rectangle();
        line.SetResourceReference(StyleProperty, "BarLine");
        row.Children.Add(line);
    }

    /// <summary>Montre l'outil, la couleur et l'épaisseur en cours.</summary>
    public void Refresh()
    {
        var of = (DrawWindow)Owner;
        foreach (var (button, on) in states) button.IsChecked = on();
        (undo.IsEnabled, clear.IsEnabled) = (of.CanUndo, !of.IsBlank);
    }
}
