using System.Windows.Input;
using System.Windows.Media;
using Crow.Resources;
using Crow.Write;

namespace Crow.Overlay;

/// <summary>Outils, couleurs et gestes du dessin en direct, communs à Windows et à Avalonia.</summary>
partial class DrawWindow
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
    internal static readonly (string Name, Color Color)[] Colours =
    [
        (Strings.ColorRed, Color.FromRgb(0xE5, 0x39, 0x35)), (Strings.ColorAmber, Color.FromRgb(0xFF, 0xB0, 0x00)), (Strings.ColorGreen, Color.FromRgb(0x2E, 0x9E, 0x44)),
        (Strings.ColorBlue, Color.FromRgb(0x1E, 0x73, 0xE8)), (Strings.ColorInk, Color.FromRgb(0x15, 0x18, 0x1E)), (Strings.ColorWhite, Colors.White),
    ];
    internal static readonly (string Name, double Pen, double Marker, double Shown)[] Widths = [(Strings.DrawThin, 3, 16, 1.5), (Strings.DrawMedium, 6, 28, 3.5), (Strings.DrawThick, 12, 44, 6.5)];

    // Reprises au dessin suivant, jusqu'à la fermeture de CROW.
    static Tool lastTool = Tool.Pen;
    static Write.Style lastPen = new(Color.FromRgb(0xE5, 0x39, 0x35), 6), lastMarker = new(Color.FromRgb(0xFF, 0xB0, 0x00), 28);

    public bool IsBlank => session.Document.Items.IsEmpty;
    public bool CanUndo => session.CanUndo;
    public Tool Tool => session.Tool;
    public Write.Style Pen => session.Style;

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
}
