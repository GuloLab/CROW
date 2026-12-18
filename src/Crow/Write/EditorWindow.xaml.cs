using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;

namespace Crow.Write;

/// <summary>Éditeur d'une capture. Les gestes sont dans <see cref="EditorSession"/> ; ici, la souris, le clavier et les boutons.</summary>
sealed partial class EditorWindow : Window
{
    const double HandleReach = 8; // rayon de prise d'une poignée, à l'écran
    const byte LightFill = 0x40;
    static readonly double[] Thicknesses = [2, 4, 6, 8, 12, 16, 24]; // paires : un bord posé sur un pixel entier reste net
    static readonly (string Name, Color Color)[] Choices =
    [
        (Strings.ColorRed, Color.FromRgb(0xE5, 0x39, 0x35)), (Strings.ColorAmber, Color.FromRgb(0xFF, 0xB0, 0x00)), (Strings.ColorGreen, Color.FromRgb(0x2E, 0x9E, 0x44)), (Strings.ColorBlue, Color.FromRgb(0x1E, 0x73, 0xE8)),
        (Strings.ColorPurple, Color.FromRgb(0x8E, 0x44, 0xC9)), (Strings.ColorInk, Color.FromRgb(0x15, 0x18, 0x1E)), (Strings.ColorGray, Color.FromRgb(0x80, 0x88, 0x94)), (Strings.ColorWhite, Colors.White),
    ];
    readonly BitmapSource source;
    readonly EditorSession session;
    CrowDocument? copied;
    bool showing; // l'interface suit le document : ses propres changements ne sont pas des choix de l'utilisateur

    public EditorWindow(BitmapSource image)
    {
        source = image;
        var style = App.Settings.Style;
        // Empreinte de l'image calculée à l'enregistrement du projet (T-117).
        session = new(new(new("", image.PixelWidth, image.PixelHeight), new(0, 0, image.PixelWidth, image.PixelHeight), []), style with { Thickness = Math.Clamp(style.Thickness, 1, 100) }) { Tool = Tool.Arrow };
        InitializeComponent();
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        SizeToImage();

        string[] tools = [Strings.ToolSelect, Strings.ToolArrow, Strings.ToolLine, Strings.ToolRectangle, Strings.ToolEllipse]; // ordre de Tool
        foreach (var (i, button) in Tools.Children.Cast<RadioButton>().Index())
        {
            Describe(button, tools[i], (string)button.Tag);
            button.Click += (_, _) => Do(() => session.Tool = (Tool)i);
        }
        foreach (var (name, color) in Choices)
        {
            var swatch = new RadioButton { Style = (System.Windows.Style)Resources["Swatch"], Background = new SolidColorBrush(color), Tag = color, ToolTip = name };
            AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => Do(ApplyStyle);
            Swatches.Children.Add(swatch);
        }
        ThicknessBox.ItemsSource = Thicknesses;
        FillBox.ItemsSource = new[] { Strings.FillNone, Strings.FillLight, Strings.FillSolid };
        Describe(UndoButton, Strings.EditorUndo, "Ctrl+Z");
        Describe(RedoButton, Strings.EditorRedo, "Ctrl+Y");
        Describe(DuplicateButton, Strings.EditorDuplicate, "Ctrl+D");
        Describe(DeleteButton, Strings.EditorDelete, Strings.KeyDelete);
        SizeText.Text = string.Format(Strings.SelectorSize, image.PixelWidth, image.PixelHeight);

        Canvas.MouseLeftButtonDown += (_, e) => { Canvas.Focus(); if (Canvas.CaptureMouse()) session.Press(At(e), Reach); Refresh(); };
        Canvas.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) { session.MoveTo(At(e), Shift); Refresh(); } else ShowCursor(At(e)); };
        Canvas.MouseLeftButtonUp += (_, _) => Canvas.ReleaseMouseCapture();
        Canvas.LostMouseCapture += (_, _) => { session.Release(); Refresh(); }; // aussi quand une autre fenêtre prend la souris
        Canvas.ViewChanged += () => ActualButton.Content = Canvas.Zoom.ToString("P0");
        Canvas.KeyDown += OnCanvasKey;
        Canvas.KeyUp += (_, e) => { if (Step(e.Key) != default) { session.Commit(); Refresh(); } };
        Loaded += (_, _) => Canvas.Focus();
        Refresh();
    }

    static bool Shift => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
    double Reach => Canvas.ImageLength(HandleReach);
    Point At(MouseEventArgs e) => Canvas.ToImage(e.GetPosition(Canvas));

    static void Describe(FrameworkElement element, string name, string keys)
    {
        AutomationProperties.SetName(element, name);
        element.ToolTip = $"{name} ({keys})";
    }

    /// <summary>Image à 100 % si l'écran de la souris le permet.</summary>
    void SizeToImage()
    {
        PInvoke.GetCursorPos(out var mouse);
        var displays = Displays.All();
        var display = displays.FirstOrDefault(d => d.Bounds.Contains(mouse.X, mouse.Y)) ?? displays[0];
        double width = display.Bounds.Width / display.Scale * 0.9, height = display.Bounds.Height / display.Scale * 0.85;
        Width = Math.Min(Math.Max(source.PixelWidth / display.Scale + 48, 980), width);
        Height = Math.Min(Math.Max(source.PixelHeight / display.Scale + 180, 480), height);
    }

    void Refresh()
    {
        Canvas.Show(session.Document, source, session.Selected?.Handles());
        if (session.Document != copied) Message.Text = "";
        showing = true;
        ((RadioButton)Tools.Children[(int)session.Tool]).IsChecked = true;
        foreach (RadioButton swatch in Swatches.Children) swatch.IsChecked = (Color)swatch.Tag == session.Style.Color;
        ThicknessBox.SelectedItem = session.Style.Thickness;
        FillBox.SelectedIndex = session.Style.Fill switch { null => 0, { A: LightFill } => 1, _ => 2 };
        showing = false;
        (UndoButton.IsEnabled, RedoButton.IsEnabled) = (session.CanUndo, session.CanRedo);
        DuplicateButton.IsEnabled = DeleteButton.IsEnabled = session.Selected is not null;
    }

    void ShowCursor(Point at) =>
        Canvas.Cursor = session.HandleAt(at, Reach) >= 0 ? Cursors.Hand : session.Selected?.Touches(at, Reach) == true ? Cursors.SizeAll : session.Tool != Tool.Select ? Cursors.Cross : session.Document.Hit(at, Reach) is not null ? Cursors.SizeAll : Cursors.Arrow;

    void OnStyle(object sender, SelectionChangedEventArgs e) { if (!showing) ApplyStyle(); }
    void OnDropDownClosed(object? sender, EventArgs e) => Canvas.Focus();

    void ApplyStyle()
    {
        var color = Swatches.Children.Cast<RadioButton>().FirstOrDefault(s => s.IsChecked == true)?.Tag as Color? ?? session.Style.Color;
        Color? fill = FillBox.SelectedIndex switch { 1 => Color.FromArgb(LightFill, color.R, color.G, color.B), 2 => color, _ => null };
        session.SetStyle(new(color, ThicknessBox.SelectedItem as double? ?? session.Style.Thickness, fill));
        if (App.Settings.Style != session.Style) App.Update(App.Settings with { Style = session.Style });
        Refresh();
    }

    void Do(Action action) { action(); Refresh(); Canvas.Focus(); }
    void OnUndo(object sender, RoutedEventArgs e) => Do(session.Undo);
    void OnRedo(object sender, RoutedEventArgs e) => Do(session.Redo);
    void OnDuplicate(object sender, RoutedEventArgs e) => Do(session.Duplicate);
    void OnDelete(object sender, RoutedEventArgs e) => Do(session.Delete);
    void OnFit(object sender, RoutedEventArgs e) => Do(Canvas.Fit);
    void OnActualSize(object sender, RoutedEventArgs e) => Do(() => Zoom(1));
    void OnCopy(object sender, RoutedEventArgs e) => Copy();

    void Zoom(double zoom) => Canvas.SetZoom(zoom, new(Canvas.ActualWidth / 2, Canvas.ActualHeight / 2));

    void Copy()
    {
        try { Clipboard.SetImage(DocumentRenderer.Flatten(session.Document, source)); copied = session.Document; Message.Text = Strings.EditorCopied; }
        catch (COMException e) { Log.Error("Presse-papiers", e); Message.Text = Strings.ClipboardBusyText; }
    }

    static Vector Step(Key key) => key switch { Key.Left => new(-1, 0), Key.Right => new(1, 0), Key.Up => new(0, -1), Key.Down => new(0, 1), _ => default };

    // Sur l'image seulement : ailleurs, les flèches passent d'un bouton à l'autre.
    void OnCanvasKey(object sender, KeyEventArgs e)
    {
        if (Step(e.Key) is not { Length: > 0 } step || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        session.Nudge(step * (Shift ? 10 : 1));
        Refresh();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Keyboard.FocusedElement is ComboBox or ComboBoxItem) return;
        Action? action = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.Control, Key.Z) => session.Undo,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => session.Redo,
            (ModifierKeys.Control, Key.D) => session.Duplicate,
            (ModifierKeys.Control, Key.C) => Copy,
            (ModifierKeys.Control, Key.D0 or Key.NumPad0) => Canvas.Fit,
            (ModifierKeys.Control, Key.D1 or Key.NumPad1) => () => Zoom(1),
            (ModifierKeys.Control, Key.OemPlus or Key.Add) => () => Zoom(Canvas.Zoom * 1.25),
            (ModifierKeys.Control, Key.OemMinus or Key.D6 or Key.Subtract) => () => Zoom(Canvas.Zoom / 1.25), // D6 : « - » d'un clavier français
            (ModifierKeys.None, Key.Delete) => session.Delete,
            (ModifierKeys.None, Key.Escape) => session.Cancel,
            (ModifierKeys.None, _) => ToolFor(e.Key),
            _ => null,
        };
        if (action is null) return;
        action();
        Refresh();
        e.Handled = true;
    }

    Action? ToolFor(Key key)
    {
        int i = Tools.Children.Cast<RadioButton>().ToList().FindIndex(t => (string)t.Tag == key.ToString());
        return i < 0 ? null : () => session.Tool = (Tool)i;
    }
}
