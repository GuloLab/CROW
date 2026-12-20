using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Library;
using Crow.Resources;
using Crow.Shell;
using Microsoft.Win32;

namespace Crow.Write;

/// <summary>Éditeur d'une capture. Les gestes sont dans <see cref="EditorSession"/> ; ici, la souris, le clavier et les boutons.</summary>
sealed partial class EditorWindow : Window
{
    internal const double HandleReach = 8; // rayon de prise d'une poignée, à l'écran
    static readonly double[] Thicknesses = [2, 4, 6, 8, 12, 16, 24]; // paires : un bord posé sur un pixel entier reste net
    static readonly double[] Strengths = [4, 8, 12, 16, 24, 32, 48];
    static readonly double[] TextSizes = [12, 16, 20, 24, 32, 40, 48, 64, 96, 128];
    sealed record DashChoice(string Name, DoubleCollection? Lengths, PenLineCap Cap) { public override string ToString() => Name; } // lu par les lecteurs d'écran
    static readonly DashChoice[] Dashes = [new(Strings.DashSolid, null, PenLineCap.Flat), new(Strings.DashDashed, DocumentRenderer.Dashes, PenLineCap.Flat), new(Strings.DashDotted, DocumentRenderer.Dots, PenLineCap.Round)]; // ordre de Dash
    static readonly (string Name, Color Color)[] Choices = // une rangée vive, une rangée claire
    [
        (Strings.ColorInk, Color.FromRgb(0x15, 0x18, 0x1E)), (Strings.ColorGray, Color.FromRgb(0x80, 0x88, 0x94)), (Strings.ColorRed, Color.FromRgb(0xE5, 0x39, 0x35)), (Strings.ColorOrange, Color.FromRgb(0xF2, 0x71, 0x1C)),
        (Strings.ColorAmber, Color.FromRgb(0xFF, 0xB0, 0x00)), (Strings.ColorGreen, Color.FromRgb(0x2E, 0x9E, 0x44)), (Strings.ColorBlue, Color.FromRgb(0x1E, 0x73, 0xE8)), (Strings.ColorPurple, Color.FromRgb(0x8E, 0x44, 0xC9)),
        (Strings.ColorWhite, Colors.White), (Strings.ColorLightGray, Color.FromRgb(0xC9, 0xCE, 0xD6)), (Strings.ColorLightRed, Color.FromRgb(0xF7, 0xB4, 0xB4)), (Strings.ColorLightOrange, Color.FromRgb(0xFF, 0xD3, 0xA6)),
        (Strings.ColorLightAmber, Color.FromRgb(0xFF, 0xE9, 0xA8)), (Strings.ColorLightGreen, Color.FromRgb(0xB5, 0xE3, 0xC1)), (Strings.ColorLightBlue, Color.FromRgb(0xB7, 0xD4, 0xFB)), (Strings.ColorLightPurple, Color.FromRgb(0xDC, 0xC3, 0xF3)),
    ];
    BitmapSource source;
    EditorSession session;
    AutoSave autoSave;
    readonly string[] toolNames;
    readonly RadioButton[] tools; // ordre de Tool
    readonly ToolGroup[] groups;
    readonly RadioButton freeSwatch, noneSwatch;
    static int lastFilter = 1; // PNG ou JPG, comme la dernière fois
    CrowDocument? reported; // document dont parle le message en bas
    Point? dragFrom;
    bool sliding; // le curseur de zoom suit l'image
    bool showing; // l'interface suit le document : ses propres changements ne sont pas des choix de l'utilisateur

    string? wanted; // dernière capture demandée dans l'historique

    public string ProjectPath { get; private set; }
    /// <summary>Sa capture vient d'être supprimée : plus rien à sauvegarder.</summary>
    public bool IsGone { get; private set; }

    public EditorWindow(Project project, string path)
    {
        InitializeComponent();
        FollowFilm();
        Begin(project, path, Tool.Arrow);
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        SizeToImage();

        toolNames = [Strings.ToolSelect, Strings.ToolArrow, Strings.ToolLine, Strings.ToolRectangle, Strings.ToolEllipse, Strings.ToolText, Strings.ToolStep, Strings.ToolPen, Strings.ToolHighlighter, Strings.ToolRedact, Strings.ToolEffect, Strings.ToolCrop,
            Strings.ToolDoubleArrow, Strings.ToolRoundedRectangle, Strings.ToolTriangle, Strings.ToolDiamond, Strings.ToolHexagon, Strings.ToolStar, Strings.ToolBubble, Strings.ToolOvalBubble, Strings.ToolEraser, Strings.ToolFill, Strings.ToolPiece, Strings.ToolStamp, Strings.ToolLens, Strings.ToolStrip]; // ordre de Tool
        tools = [SelectTool, ArrowTool, LineTool, RectangleTool, EllipseTool, TextTool, StepTool, PenTool, HighlighterTool, RedactTool, EffectTool, CropTool, DoubleArrowTool, RoundedRectangleTool, TriangleTool, DiamondTool, HexagonTool, StarTool, BubbleTool, OvalBubbleTool, EraserTool, FillTool, PieceTool, StampTool, LensTool, StripTool];
        groups = [ImageGroup, ToolsGroup, ShapesGroup, StyleGroup, ColorsGroup, ArrangeGroup];
        foreach (var (i, button) in tools.Index())
        {
            Describe(button, toolNames[i], (string?)button.Tag);
            button.Click += (_, _) => Do(() => session.Tool = (Tool)i);
        }
        SelectTool.ToolTip += "\n" + Strings.EditorKeys;
        Describe(PickButton, Strings.ToolPick, "I");
        PickButton.ToolTip += "\n" + Strings.PickHint;
        EraserTool.ToolTip += "\n" + Strings.EraserHint;
        FillTool.ToolTip += "\n" + Strings.FillHint;
        PieceTool.ToolTip += "\n" + Strings.PieceHint;
        LensTool.ToolTip += "\n" + Strings.LensHint;
        StripTool.ToolTip += "\n" + Strings.StripHint;
        PreparePanels();
        Describe(PictureButton, Strings.PictureAdd);
        PictureButton.ToolTip += "\n" + Strings.PictureAddHint;
        Describe(PasteButton, Strings.PicturePaste, "Ctrl+V");
        Describe(RenewButton, Strings.Renew);
        RenewButton.ToolTip += "\n" + Strings.RenewHint;
        Describe(SuggestButton, Strings.Suggest);
        SuggestButton.ToolTip += "\n" + Strings.SuggestHint;
        Describe(TurnButton, Strings.ImageTurn, "Ctrl+R");
        Describe(FlipButton, Strings.ImageFlip);
        Describe(FrontButton, Strings.ArrangeFront, Strings.KeyPageUp);
        Describe(BackButton, Strings.ArrangeBack, Strings.KeyPageDown);
        FrontButton.ToolTip += "\n" + Strings.ArrangeStepHint;
        BackButton.ToolTip += "\n" + Strings.ArrangeStepHint;
        Describe(AlignButton, Strings.ArrangeAlign);
        AlignButton.ToolTip += "\n" + Strings.ArrangeAlignHint;
        Describe(ConnectButton, Strings.ArrangeConnect, "Ctrl+L");
        ConnectButton.ToolTip += "\n" + Strings.ArrangeConnectHint;
        (string Name, Action Act)[] edges = // ordre des boutons du menu
        [
            (Strings.EdgeLeft, () => session.Align(Edge.Left)), (Strings.EdgeCenter, () => session.Align(Edge.Center)), (Strings.EdgeRight, () => session.Align(Edge.Right)), (Strings.SpreadAcross, () => session.Spread(across: true)),
            (Strings.EdgeTop, () => session.Align(Edge.Top)), (Strings.EdgeMiddle, () => session.Align(Edge.Middle)), (Strings.EdgeBottom, () => session.Align(Edge.Bottom)), (Strings.SpreadDown, () => session.Spread(across: false)),
        ];
        foreach (var (i, edge) in edges.Index())
        {
            var button = (Button)AlignPanel.Children[i];
            Describe(button, edge.Name);
            if (i % 4 == 3) button.ToolTip += "\n" + Strings.SpreadHint;
            button.Click += (_, _) => Do(edge.Act);
        }
        BubbleTool.ToolTip += "\n" + Strings.BubbleHint;
        OvalBubbleTool.ToolTip += "\n" + Strings.BubbleHint;
        AutomationProperties.SetHelpText(Canvas, Strings.EditorKeys);
        foreach (var (name, color) in Choices) Swatch(name, new SolidColorBrush(color), () => Do(() => Paint(color))).Tag = color;
        freeSwatch = Swatch(Strings.ColorFree, (Brush)Resources["Hues"], OpenFreeColor, 8); // au bout de la première rangée
        noneSwatch = Swatch(Strings.FillNone, (Brush)Resources["NoColor"], () => Do(() => Paint(null)));
        ThicknessBox.ItemsSource = Thicknesses;
        DashBox.ItemsSource = Dashes;
        EffectBox.ItemsSource = new[] { Strings.EffectBlur, Strings.EffectPixelate, Strings.EffectSpotlight }; // ordre d'EffectKind
        Describe(BoldButton, Strings.TextBold, "Ctrl+B");
        Describe(ItalicButton, Strings.TextItalic, "Ctrl+I");
        Describe(LeftButton, Strings.AlignLeft);
        Describe(CenterButton, Strings.AlignCenter);
        Describe(RightButton, Strings.AlignRight);
        Describe(UndoButton, Strings.EditorUndo, "Ctrl+Z");
        Describe(RedoButton, Strings.EditorRedo, "Ctrl+Y");
        Describe(DuplicateButton, Strings.EditorDuplicate, "Ctrl+D");
        Describe(SaveButton, Strings.EditorSave, "Ctrl+S");
        Describe(PinButton, Strings.EditorPin, "Ctrl+E");
        Describe(DeleteButton, Strings.EditorDelete, Strings.KeyDelete);
        Describe(ZoomInButton, Strings.ZoomIn, "Ctrl++");
        Describe(ZoomOutButton, Strings.ZoomOut, "Ctrl+-");
        (ZoomSlider.Minimum, ZoomSlider.Maximum) = (Math.Log2(EditorCanvas.MinZoom), Math.Log2(EditorCanvas.MaxZoom)); // un même écart double toujours la taille

        Canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (picking) { Pick(At(e)); e.Handled = true; return; }
            if (session.Typing is not null) session.Commit(); // cliquer ailleurs termine la saisie, rien de plus
            else if (e.ClickCount == 2 && session.Tool != Tool.Crop && session.Document.Hit(At(e), Reach) is TextNote note) session.Type(note);
            else if (session.Tool == Tool.Fill) session.FillAt(At(e), Reach, style => PatchMask.Around(DocumentRenderer.Oriented(source, session.Document.Source), At(e), style));
            else if (Canvas.CaptureMouse()) { session.Magnetic = !Control; session.Press(At(e), Reach, add: (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0); }
            Refresh();
            if (session.Typing is null) Canvas.Focus();
            e.Handled = true; // sans quoi la fenêtre reprendrait le clavier à la zone de saisie
        };
        Canvas.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) { session.Magnetic = !Control; session.MoveTo(At(e), Shift, Passed(e)); Refresh(); } else ShowCursor(At(e)); ShowPointer(At(e)); if (picking) Preview(At(e)); };
        Canvas.MouseLeave += (_, _) => { PointerPanel.Opacity = 0; if (picking) Refresh(); }; // la couleur montrée n'est pas encore prise
        Canvas.MouseLeftButtonUp += (_, _) => Canvas.ReleaseMouseCapture();
        Canvas.LostMouseCapture += (_, _) => { session.Release(); Refresh(); }; // aussi quand une autre fenêtre prend la souris
        Canvas.ViewChanged += () => { ActualButton.Content = Canvas.Zoom.ToString("P0"); sliding = true; ZoomSlider.Value = Math.Log2(Canvas.Zoom); sliding = false; ShowTextEditor(); };
        SizeChanged += (_, _) => PointerPanel.Visibility = SelectionPanel.Visibility = ZoomSlider.Visibility = ActualWidth < 1000 ? Visibility.Collapsed : Visibility.Visible; // la place va aux messages
        Captures.Opened += Open;
        Captures.Reported += text => Say(session.Document, text);
        ShowHistory(App.Settings.ShowHistory);
        Canvas.KeyDown += OnCanvasKey;
        Canvas.KeyUp += (_, e) => { if (Direction(e.Key) != default && session.Tool != Tool.Crop) { session.Commit(); Refresh(); } };
        Loaded += (_, _) => Canvas.Focus();
        Refresh();
    }

    RadioButton Swatch(string name, Brush color, Action click, int? at = null)
    {
        var swatch = new RadioButton { Style = (System.Windows.Style)Resources["Swatch"], Background = color, ToolTip = name };
        AutomationProperties.SetName(swatch, name);
        swatch.Click += (_, _) => click();
        Swatches.Children.Insert(at ?? Swatches.Children.Count, swatch);
        return swatch;
    }

    [MemberNotNull(nameof(source), nameof(session), nameof(autoSave), nameof(ProjectPath))]
    void Begin(Project project, string path, Tool tool)
    {
        (source, ProjectPath, IsGone) = (project.Image, path, false);
        static Style Usable(Style s) => s with { Thickness = Math.Clamp(s.Thickness, 1, 100) };
        session = new(project.Document, Usable(App.Settings.Style), App.Settings.TextLook with { Size = Math.Clamp(App.Settings.TextLook.Size, 8, 1000) }, Usable(App.Settings.Highlighter), App.Settings.Mask, App.Settings.EffectLook with { Strength = Math.Clamp(App.Settings.EffectLook.Strength, 2, 200) }, App.Settings.Bubble, App.Settings.Fill) { Tool = tool, Cut = Piece };
        session.SetStamp(App.Settings.Stamp);
        autoSave = new(path, project, () => session.Latest, ok => { if (!ok) Say(session.Document, Strings.AutoSaveFailed); });
        Captures.Current = path;
    }

    void Open(string path)
    {
        wanted = path;
        if (path == ProjectPath && !IsGone) FocusWork();
        else ((App)Application.Current).OpenProject(path, this);
    }

    /// <summary>Montre une autre capture dans cette fenêtre. Sans effet si l'utilisateur a changé d'avis pendant la lecture.</summary>
    public void Replace(Project project, string path) { if (wanted == path) TryReplace(project, path); }

    /// <summary>Faux si l'utilisateur préfère garder la capture ouverte, qui n'a pas pu être enregistrée.</summary>
    public bool TryReplace(Project project, string path)
    {
        if (!Leave()) return false;
        wanted = path; // une lecture en cours ne la remplacera pas
        autoSave.Release();
        Begin(project, path, session.Tool is Tool.Crop ? Tool.Arrow : session.Tool);
        Canvas.Fit();
        Refresh();
        Canvas.Focus();
        App.ReadCaptures();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, App.FreeImages); // l'image précédente peut peser 50 Mo
        return true;
    }

    void OnCapture(object sender, RoutedEventArgs e) => ((App)Application.Current).Capture(this, Overlay.CaptureKind.Zone);
    void OnFilm(object sender, RoutedEventArgs e) { if (App.IsFilming) ((App)Application.Current).Record(); else ((App)Application.Current).Capture(this, Overlay.CaptureKind.Zone, use: Overlay.CaptureUse.Video); }

    /// <summary>Le même bouton arrête la vidéo en cours.</summary>
    internal void FollowFilm()
    {
        FilmText.Text = App.IsFilming ? Strings.ModeFilmStop : Strings.ModeFilm;
        FilmDot.Data = System.Windows.Media.Geometry.Parse(App.IsFilming ? "M5 5 H11 V11 H5 Z" : "M4.5 8 A3.5 3.5 0 1 0 11.5 8 A3.5 3.5 0 1 0 4.5 8 Z");
        FilmButton.ToolTip = App.IsFilming ? null : Strings.ModeFilmTip;
        System.Windows.Automation.AutomationProperties.SetName(FilmButton, FilmText.Text);
    }
    void OnAllHistory(object sender, RoutedEventArgs e) => ((App)Application.Current).ShowMain(history: true);

    /// <summary>La capture n'existe plus : passe à sa voisine de l'historique, ou se ferme.</summary>
    public void Vanish()
    {
        IsGone = true;
        autoSave.Release();
        if (Captures.Neighbour(ProjectPath) is { } next) Open(next); else Close();
    }

    void OnHistory(object sender, RoutedEventArgs e) => Do(ToggleHistory);
    void ToggleHistory()
    {
        App.Update(App.Settings with { ShowHistory = !App.Settings.ShowHistory });
        ShowHistory(App.Settings.ShowHistory);
    }

    void ShowHistory(bool shown)
    {
        HistoryPanel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        HistoryButton.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
    }

    static bool Shift => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
    static bool Control => Keyboard.Modifiers.HasFlag(ModifierKeys.Control); // suspend l'aimantation et les liens
    double Reach => Canvas.ImageLength(HandleReach);
    Point At(MouseEventArgs e) => Canvas.ToImage(e.GetPosition(Canvas));

    IEnumerable<Point> Passed(MouseEventArgs e) => EditorCanvas.Passed(Canvas, e).Select(Canvas.ToImage);

    static void Describe(FrameworkElement element, string name, string? keys = null)
    {
        AutomationProperties.SetName(element, name);
        element.ToolTip = keys is null ? name : $"{name} ({keys})";
    }

    /// <summary>Image à 100 % si l'écran de la souris le permet.</summary>
    void SizeToImage()
    {
        var display = Displays.UnderPointer();
        double width = display.Bounds.Width / display.Scale * 0.9, height = display.Bounds.Height / display.Scale * 0.85;
        Width = Math.Min(Math.Max(session.Document.Source.Width / display.Scale + 48, 1600), width);
        Height = Math.Min(Math.Max(session.Document.Source.Height / display.Scale + (App.Settings.ShowHistory ? 460 : 280), 560), height);
    }

    void Refresh()
    {
        var chosen = session.Selection;
        List<Rect> boxes = [.. chosen.Select(a => DocumentRenderer.Outline(a).Bounds).Where(b => !b.IsEmpty)];
        Canvas.Show(session.Shown, source, session.Handles, session.Frame, session.Typing is null && session.Frame is null ? session.Selected : null, chosen.Count > 1 ? boxes : [.. session.Linked.Select(a => DocumentRenderer.Outline(a).Bounds)], session.Marquee, session.Guides);
        var size = session.Frame is { } f ? (f.Width, f.Height) : DocumentRenderer.SizeOf(session.Document);
        SizeText.Text = string.Format(Strings.SelectorSize, size.Width, size.Height);
        var box = boxes.Aggregate(Rect.Empty, Rect.Union);
        SelectionText.Text = box.IsEmpty ? "" : string.Format(Strings.SelectorSize, Math.Round(box.Width), Math.Round(box.Height));
        SelectionPanel.Opacity = box.IsEmpty ? 0 : 1; // garde sa place
        ShowTextEditor();
        if (session.Document != reported || (session.Frame is { } pending && pending != session.Document.Crop)) Message.Text = "";
        autoSave.Changed();
        PurgeButton.IsEnabled = session.Document.Crop != session.Document.Whole || session.Document.Source.Cuts is not null || session.Document.Items.Exists(a => a is Redaction);
        showing = true;
        foreach (var (i, tool) in tools.Index()) tool.IsChecked = i == (int)session.Tool;
        // Réglages de l'annotation choisie, sinon de l'outil.
        var kind = session.Selected is { } selected ? KindOf(selected) : session.Tool;
        bool bubble = kind is Tool.Bubble or Tool.OvalBubble, text = bubble || kind == Tool.Text, effect = kind == Tool.Effect, crop = kind == Tool.Crop, bare = session.Selected is Pointer or Picture || kind is Tool.Piece or Tool.Strip, stamp = kind == Tool.Stamp, lens = kind == Tool.Lens, spot = effect && session.EffectLook.Kind == EffectKind.Spotlight;
        bool line = !(bare || text || stamp || kind is Tool.Step or Tool.Highlighter or Tool.Redact or Tool.Effect or Tool.Crop or Tool.Eraser or Tool.Fill), fill = text || (line && kind is not (Tool.Lens or Tool.Arrow or Tool.DoubleArrow or Tool.Line or Tool.Pen));
        StyleGroup.Header = text ? Strings.ToolText : effect ? Strings.EditorEffect : crop ? Strings.GroupCrop : stamp ? Strings.ToolStamp : lens ? Strings.ToolLens : Strings.GroupStyle;
        CropApplyButton.Visibility = CropResetButton.Visibility = Shown(crop);
        CropResetButton.IsEnabled = session.Frame != session.Document.Whole;
        FontBox.Visibility = TextSizeBox.Visibility = LookPanel.Visibility = Shown(text);
        EffectBox.Visibility = StrengthBox.Visibility = EffectNote.Visibility = Shown(effect);
        ThicknessBox.Visibility = Shown(line || kind == Tool.Highlighter);
        DashBox.Visibility = Shown(line && !lens);
        StampBox.Visibility = Shown(stamp);
        LensBox.Visibility = Shown(lens);
        ShadowButton.Visibility = Shown(line || text || stamp || kind == Tool.Step);
        OpacityPanel.Visibility = Shown(line || text || stamp || kind is Tool.Step or Tool.Fill); // un masque est toujours opaque, un surligneur toujours transparent
        Offer(ThicknessBox, Thicknesses, session.Style.Thickness);
        DashBox.SelectedIndex = (int)session.Style.Dash;
        ShadowButton.IsChecked = session.Style.Shadow;
        ShowColors(enabled: !(effect || crop || bare || kind == Tool.Eraser), fill, kind == Tool.Text ? Strings.ToolText : fill && !bubble ? Strings.EditorOutline : Strings.EditorColor); // celle d'une bulle est aussi celle de son texte
        if (text)
        {
            FontBox.ItemsSource ??= DocumentRenderer.InstalledFonts.Keys; // liste longue à établir : seulement si elle sert
            FontBox.SelectedItem = session.Look.Font;
            Offer(TextSizeBox, TextSizes, session.Look.Size);
            (BoldButton.IsChecked, ItalicButton.IsChecked) = (session.Look.Bold, session.Look.Italic);
            (LeftButton.IsChecked, CenterButton.IsChecked, RightButton.IsChecked) = (session.Look.Align == TextAlign.Left, session.Look.Align == TextAlign.Center, session.Look.Align == TextAlign.Right);
        }
        EffectBox.SelectedIndex = (int)session.EffectLook.Kind;
        StrengthBox.ItemStringFormat = spot ? "{0} %" : "{0} px";
        Offer(StrengthBox, spot ? Darkness : Strengths, session.EffectLook.Strength);
        StampBox.SelectedIndex = (int)session.StampKind;
        Offer(LensBox, Zooms, session.LensZoom);
        ShowFinish();
        ShowLayerList();
        showing = false;
        (UndoButton.IsEnabled, RedoButton.IsEnabled) = (session.CanUndo, session.CanRedo);
        DuplicateButton.IsEnabled = DeleteButton.IsEnabled = FrontButton.IsEnabled = BackButton.IsEnabled = AlignButton.IsEnabled = chosen.Count > 0;
        GroupButton.IsEnabled = session.CanGroup;
        ConnectButton.IsEnabled = session.CanConnect;
        Describe(GroupButton, session.IsGroup ? Strings.ArrangeUngroup : Strings.ArrangeGroup, "Ctrl+G");
        if (!session.CanGroup) GroupButton.ToolTip += "\n" + Strings.ArrangeGroupHint;

        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    }

    bool Filling => FillTarget.IsChecked == true;
    Color? Chosen => Filling ? session.Style.Fill : session.Style.Color;

    /// <param name="fill">L'outil ou l'annotation a un fond.</param>
    void ShowColors(bool enabled, bool fill, string name)
    {
        if (!fill) ColorTarget.IsChecked = true;
        (ColorsPanel.IsEnabled, PickButton.IsEnabled, FillTarget.IsEnabled, noneSwatch.IsEnabled) = (enabled, enabled, fill, Filling);
        ColorTarget.Content = name;
        ColorTarget.Background = new SolidColorBrush(session.Style.Color);
        FillTarget.Background = session.Style.Fill is { } back ? new SolidColorBrush(back) : (Brush)Resources["NoColor"];
        Color? shown = enabled && Chosen is { } c ? DocumentRenderer.Opaque(c) : null;
        foreach (RadioButton swatch in Swatches.Children) swatch.IsChecked = swatch.Tag is Color color && color == shown;
        noneSwatch.IsChecked = enabled && shown is null;
        freeSwatch.IsChecked = shown is not null && !Swatches.Children.Cast<RadioButton>().Any(s => s.IsChecked == true);
        OpacityPanel.IsEnabled = Chosen is not null;
        OpacityBar.Value = PercentOf(Chosen ?? Colors.White);
        OpacityText.Text = string.Format(Strings.OpacityValue, PercentOf(Chosen ?? Colors.White));
    }

    static double PercentOf(Color c) => Math.Round(c.A / 2.55);

    /// <summary>Une valeur obtenue par une poignée s'ajoute à la liste, sinon rien n'y serait choisi.</summary>
    static void Offer(ComboBox box, double[] usual, double value)
    {
        if (box.SelectedItem is double now && now == value) return;
        box.ItemsSource = usual.Contains(value) ? usual : usual.Append(value).Order().ToArray();
        box.SelectedItem = value;
    }

    /// <summary>Place la zone de saisie exactement là où le texte sera dessiné.</summary>
    void ShowTextEditor()
    {
        if (session.Typing is not { } note) { TextEditor.Visibility = Visibility.Collapsed; return; }
        double scale = 1 / Canvas.ImageLength(1), padding = DocumentRenderer.PaddingOf(note) * scale;
        var at = Canvas.FromImage(note.At);
        TextEditor.Margin = new(at.X, at.Y, -1e5, -1e5); // peut dépasser de la surface sans être comprimée
        TextEditor.Tag = new Thickness(-padding);
        TextEditor.FontFamily = DocumentRenderer.InstalledFonts.GetValueOrDefault(note.Font) ?? new(DocumentRenderer.DefaultFont);
        TextEditor.FontSize = note.Size * scale;
        (TextEditor.FontWeight, TextEditor.FontStyle, TextEditor.TextAlignment) = (note.Bold ? FontWeights.Bold : FontWeights.Normal, note.Italic ? FontStyles.Italic : FontStyles.Normal, DocumentRenderer.Alignment(note.Align));
        bool drawn = note.Balloon is not null; // la surface montre déjà la bulle et son texte : ici, seulement le curseur
        TextEditor.Background = !drawn && note.Style.Fill is { } fill ? new SolidColorBrush(fill) : Brushes.Transparent;
        TextEditor.CaretBrush = new SolidColorBrush(DocumentRenderer.InkOf(note.Style));
        TextEditor.Foreground = drawn ? Brushes.Transparent : TextEditor.CaretBrush;
        if (TextEditor.Visibility == Visibility.Visible) return;
        TextEditor.Text = note.Text;
        TextEditor.Visibility = Visibility.Visible;
        TextEditor.Focus();
        TextEditor.CaretIndex = note.Text.Length;
    }

    void OnTyped(object sender, TextChangedEventArgs e) 
    {
        if (!TextEditor.IsVisible) return;
        session.SetText(TextEditor.Text);
        if (session.Typing?.Balloon is not null) Canvas.Show(session.Shown, source);
        autoSave.Changed();
    }

    void ShowPointer(Point at)
    {
        PointerPanel.Opacity = 1;
        PointerText.Text = string.Format(Strings.PointerAt, Math.Floor(at.X - session.Shown.Crop.X), Math.Floor(at.Y - session.Shown.Crop.Y));
    }

    void ShowCursor(Point at) =>
        Canvas.Cursor = picking || session.Tool is Tool.Eraser or Tool.Fill ? Cursors.Cross : session.OnKnob(at, Reach) || session.HandleAt(at, Reach) >= 0 ? Cursors.Hand : session.FrameMoves(at) ? Cursors.SizeAll : session.Selection.Any(a => a.Touches(at, Reach)) ? Cursors.SizeAll : session.Tool == Tool.Text ? Cursors.IBeam : session.Tool != Tool.Select ? Cursors.Cross : session.Document.Hit(at, Reach) is not null ? Cursors.SizeAll : Cursors.Arrow;

    void OnStyle(object sender, SelectionChangedEventArgs e) { if (!showing) ApplyStyle(); }
    void OnDropDownClosed(object? sender, EventArgs e) { if (!StyleGroup.IsOpen) FocusWork(); } // d'autres réglages suivent peut-être
    void FocusWork() { if (session.Typing is null) Canvas.Focus(); else TextEditor.Focus(); }

    void OnShadow(object sender, RoutedEventArgs e) => DoHere(() => { bool on = ShadowButton.IsChecked == true; Restyle(s => s with { Shadow = on }); });
    void OnLookClick(object sender, RoutedEventArgs e) => DoHere(ApplyLook);
    /// <summary>Sans refermer le menu : d'autres réglages suivent peut-être.</summary>
    void DoHere(Action action) { action(); if (!StyleGroup.IsOpen) FocusWork(); }

    void OnLook(object sender, SelectionChangedEventArgs e) { if (!showing) ApplyLook(); }
    void ApplyLook()
    {
        session.SetLook(new(FontBox.SelectedItem as string ?? session.Look.Font, TextSizeBox.SelectedItem as double? ?? session.Look.Size, BoldButton.IsChecked == true, ItalicButton.IsChecked == true,
            CenterButton.IsChecked == true ? TextAlign.Center : RightButton.IsChecked == true ? TextAlign.Right : TextAlign.Left));
        if (App.Settings.TextLook != session.Look) App.Update(App.Settings with { TextLook = session.Look });
        Refresh();
    }

    void OnEffect(object sender, SelectionChangedEventArgs e)
    {
        if (showing) return;
        var kind = (EffectKind)EffectBox.SelectedIndex;
        bool other = (kind == EffectKind.Spotlight) != (session.EffectLook.Kind == EffectKind.Spotlight); // l'un en pour cent, l'autre en pixels
        session.SetEffect(new(kind, other ? kind == EffectKind.Spotlight ? 60 : 12 : StrengthBox.SelectedItem as double? ?? session.EffectLook.Strength));
        if (App.Settings.EffectLook != session.EffectLook) App.Update(App.Settings with { EffectLook = session.EffectLook });
        Refresh();
    }

    void ApplyStyle()
    {
        // Seul le réglage changé s'applique : plusieurs annotations choisies gardent chacune le reste.
        var now = session.Style;
        if (ThicknessBox.SelectedItem is double thickness && thickness != now.Thickness) Restyle(s => s with { Thickness = thickness });
        else if (DashBox.SelectedIndex >= 0 && DashBox.SelectedIndex != (int)now.Dash) { var dash = (Dash)DashBox.SelectedIndex; Restyle(s => s with { Dash = dash }); }
    }

    /// <summary>L'image suit la jauge ; relâcher la souris ou la touche en fait une seule étape d'annulation.</summary>
    void OnOpacity(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (showing || !IsLoaded) return;
        var (alpha, filling) = ((byte)Math.Round(e.NewValue * 2.55), Filling);
        session.SetStyle(s => filling ? s with { Fill = s.Fill is { } f ? Color.FromArgb(alpha, f.R, f.G, f.B) : null } : s with { Color = Color.FromArgb(alpha, s.Color.R, s.Color.G, s.Color.B) }, live: true);
        Refresh();
    }

    void OnOpacityUp(object sender, MouseButtonEventArgs e) { KeepOpacity(); Dispatcher.BeginInvoke(() => { if (!StyleGroup.IsOpen) FocusWork(); }); } // une fois la jauge relâchée
    void OnOpacityKeyUp(object sender, KeyEventArgs e) => KeepOpacity();
    void KeepOpacity()
    {
        if (session.Typing is null) session.Commit(); // sans terminer la saisie d'un texte
        Remember();
        Refresh();
    }

    /// <summary>Cliquer sur la jauge y amène le curseur ; continuer à glisser le déplace, sans avoir à le reprendre.</summary>
    void OnOpacityMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && (OpacityBar.Template.FindName("PART_Track", OpacityBar) as Track)?.Thumb is { IsDragging: false, IsMouseOver: true } thumb)
            thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left) { RoutedEvent = MouseLeftButtonDownEvent });
    }

    /// <summary>Change la couleur du contour ou du fond, sans toucher à son opacité.</summary>
    /// <param name="color">null : sans fond.</param>
    void Paint(Color? color)
    {
        bool filling = Filling;
        Restyle(s => filling ? s with { Fill = Tinted(s.Fill) } : s with { Color = Tinted(s.Color) ?? s.Color });

        Color? Tinted(Color? old) => color is { } c ? Color.FromArgb(old?.A ?? 255, c.R, c.G, c.B) : null;
    }

    void Restyle(Func<Style, Style> change)
    {
        session.SetStyle(change);
        Remember();
        Refresh();
    }

    /// <summary>Le style servira aussi aux prochaines captures.</summary>
    void Remember()
    {
        var settings = session.Use switch
        {
            StyleUse.Highlighter => App.Settings with { Highlighter = session.Style },
            StyleUse.Mask => App.Settings with { Mask = session.Style },
            StyleUse.Bubble => App.Settings with { Bubble = session.Style },
            StyleUse.Fill => App.Settings with { Fill = session.Style },
            StyleUse.Stamp => App.Settings, // sa couleur vient de son signe
            _ => App.Settings with { Style = session.Style },
        };
        if (App.Settings != settings) App.Update(settings);
    }

    void OnTarget(object sender, RoutedEventArgs e) { Refresh(); if (!ColorsGroup.IsOpen) FocusWork(); }

    bool picking; // le prochain clic prend une couleur ; l'outil et l'annotation choisis ne changent pas

    void OnPick(object sender, RoutedEventArgs e)
    {
        SetPicking(PickButton.IsChecked == true);
        ToolsGroup.IsOpen = false;
        FocusWork();
    }

    void SetPicking(bool on)
    {
        PickButton.IsChecked = picking = on;
        Say(session.Document, on ? Strings.PickNow : "");
    }

    void Preview(Point at)
    {
        if (DocumentRenderer.ColorAt(session.Document, source, at) is not { } color) return;
        Message.Text = string.Format(Strings.PickDone, ColorCode.Of(color));
        (Filling ? FillTarget : ColorTarget).Background = new SolidColorBrush(color);
    }

    void Pick(Point at)
    {
        if (DocumentRenderer.ColorAt(session.Document, source, at) is not { } color) return; // à côté de l'image
        SetPicking(false);
        Paint(color);
        Say(session.Document, string.Format(Strings.PickDone, ColorCode.Of(color)));
        FocusWork();
    }

    void OpenFreeColor()
    {
        FreeCode.Text = Chosen is { } c ? ColorCode.Of(c) : "#";
        FreeColor.IsOpen = true;
        FreeCode.Focus();
        FreeCode.SelectAll();
    }

    void OnFreeColorClosed(object? sender, EventArgs e) { Refresh(); if (!ColorsGroup.IsOpen) FocusWork(); }

    void OnFreeCode(object sender, TextChangedEventArgs e)
    {
        var color = ColorCode.Parse(FreeCode.Text);
        FreePreview.Background = color is { } c ? new SolidColorBrush(c) : null;
        if (FreeColor.IsOpen && color is not null && !Spectrum.IsMouseCaptured) Paint(color); // dans le nuancier, au relâchement : une seule étape d'annulation
    }

    void OnFreeKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        FreeColor.IsOpen = false;
        e.Handled = true;
    }

    void OnSpectrumDown(object sender, MouseButtonEventArgs e) { if (Spectrum.CaptureMouse()) PickColor(e); }
    void OnSpectrumMove(object sender, MouseEventArgs e) { if (Spectrum.IsMouseCaptured) PickColor(e); }
    void OnSpectrumUp(object sender, MouseButtonEventArgs e)
    {
        if (!Spectrum.IsMouseCaptured) return;
        Spectrum.ReleaseMouseCapture();
        Paint(ColorCode.Parse(FreeCode.Text));
    }
    void PickColor(MouseEventArgs e) { var at = e.GetPosition(Spectrum); FreeCode.Text = ColorCode.Of(ColorCode.At(at.X / Spectrum.ActualWidth, at.Y / Spectrum.ActualHeight)); }

    void Do(Action action)
    {
        foreach (var group in groups) group.IsOpen = false;
        AlignMenu.IsOpen = FinishMenu.IsOpen = ThemeMenu.IsOpen = false;
        if (picking) SetPicking(false);
        action();
        Refresh();
        FocusWork();
    }
    void OnUndo(object sender, RoutedEventArgs e) => Do(session.Undo);
    void OnRedo(object sender, RoutedEventArgs e) => Do(session.Redo);
    void OnDuplicate(object sender, RoutedEventArgs e) => Do(session.Duplicate);
    void OnDelete(object sender, RoutedEventArgs e) => Do(session.Delete);
    void OnFront(object sender, RoutedEventArgs e) => Do(() => session.Reorder(front: true));
    void OnBack(object sender, RoutedEventArgs e) => Do(() => session.Reorder(front: false));
    void OnGroup(object sender, RoutedEventArgs e) => Do(session.ToggleGroup);
    void OnConnect(object sender, RoutedEventArgs e) => Do(session.Connect);
    void OnTurnImage(object sender, RoutedEventArgs e) => Do(() => TurnImage(flip: false));
    void OnFlipImage(object sender, RoutedEventArgs e) => Do(() => TurnImage(flip: true));
    void TurnImage(bool flip) { session.TurnImage(flip); Refresh(); if (!flip) Canvas.Fit(); }

    void OnAlign(object sender, RoutedEventArgs e)
    {
        AlignPanel.Children[3].IsEnabled = AlignPanel.Children[7].IsEnabled = session.CanSpread;
        Open(AlignMenu);
        AlignPanel.Children[0].Focus();
    }

    /// <summary>Pixels pour un objet : sans les annotations, mais avec les masques. Le morceau ne doit pas livrer ce qu'ils cachent.</summary>
    byte[] Piece(PixelRect r) => ImageExporter.Png(DocumentRenderer.Flatten(session.Document with { Crop = r, Items = session.Document.Items.FindAll(a => a is Crow.Write.Effect { Kind: not EffectKind.Spotlight } or Patch or Redaction or Picture) }, source));

    void OnAddPicture(object sender, RoutedEventArgs e) => Do(() =>
    {
        var dialog = new OpenFileDialog { Filter = $"{Strings.PictureFilter}|{string.Join(";", PictureImport.Extensions.Select(x => "*" + x))}", Multiselect = true };
        if (dialog.ShowDialog(this) == true) AddPictures(dialog.FileNames);
    });

    void OnPaste(object sender, RoutedEventArgs e) => Do(Paste);
    void Paste()
    {
        try
        {
            if (PictureImport.FromClipboard() is { } image) AddPicture(() => ImageExporter.Png(image));
            else Say(session.Document, Strings.PictureNone);
        }
        catch (System.Runtime.InteropServices.COMException e) { Log.Error("Presse-papiers", e); Say(session.Document, Strings.ClipboardBusyText); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Error("Image collée", e); Say(session.Document, Strings.PictureFailed); }
    }

    void AddPictures(IEnumerable<string> paths) { foreach (string path in paths) AddPicture(() => PictureImport.FromFile(path)); }

    async void AddPicture(Func<byte[]> read)
    {
        var asked = session;
        try
        {
            var png = await Task.Run(read);
            if (asked != session || IsGone) return; // une autre capture est ouverte depuis
            if (!session.Insert(png, Canvas.ToImage(Middle))) Say(session.Document, Strings.PictureTooMany);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Error("Image ajoutée", e); if (asked == session) Say(session.Document, Strings.PictureFailed); }
        Refresh();
    }

    bool giving; // l'image de cette fenêtre, glissée vers une autre application, ne s'ajoute pas à elle-même
    void OnDragOver(object sender, DragEventArgs e) { e.Effects = Given(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    void OnDrop(object sender, DragEventArgs e) { AddPictures(Given(e)); e.Handled = true; }
    string[] Given(DragEventArgs e) => !giving && e.Data.GetData(DataFormats.FileDrop) is string[] files ? [.. files.Where(PictureImport.IsPicture)] : [];

    void OnCropApply(object sender, RoutedEventArgs e) => Do(ApplyCrop);
    void OnCropReset(object sender, RoutedEventArgs e) => Do(session.ResetFrame);
    void ApplyCrop() => session.Tool = Tool.Select; // quitter l'outil valide le cadre
    void OnFit(object sender, RoutedEventArgs e) => Do(Canvas.Fit);
    void OnActualSize(object sender, RoutedEventArgs e) => Do(() => Zoom(1));
    void OnZoomIn(object sender, RoutedEventArgs e) => Do(() => Zoom(Canvas.Zoom * 1.25));
    void OnZoomOut(object sender, RoutedEventArgs e) => Do(() => Zoom(Canvas.Zoom / 1.25));
    void OnZoomSlider(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!sliding && IsLoaded) Zoom(Math.Abs(e.NewValue) < 0.1 ? 1 : Math.Pow(2, e.NewValue)); } // 100 % s'attrape facilement
    void OnZoomDone(object sender, DragCompletedEventArgs e) => FocusWork();
    void OnCopy(object sender, RoutedEventArgs e) => Do(Copy);
    void OnPin(object sender, RoutedEventArgs e) => Do(Pin);

    void Zoom(double zoom) => Canvas.SetZoom(zoom, new(Canvas.ActualWidth / 2, Canvas.ActualHeight / 2));

    void Say(CrowDocument about, string text)
    {
        reported = about;
        Message.Text = text;
        Message.ToolTip = text; // coupé dans une fenêtre étroite
        Refresh(); // l'efface si le document a changé entre-temps
        UIElementAutomationPeer.CreatePeerForElement(Message).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // lecteur d'écran
    }

    BitmapSource Flat() { session.Commit(); return DocumentRenderer.Final(session.Document, source); }

    void Pin() => App.Pin(Flat(), ProjectPath);

    async void Copy()
    {
        var image = Flat();
        var document = session.Document;
        Say(document, await ClipboardWriter.Copy(image) ? Strings.EditorCopied : Strings.ClipboardBusyText);
    }

    /// <summary>Fond tout ce qui est visible dans une image neuve : un texte sous un masque, un flou ou une annotation hors du cadre ne laissent rien non plus.</summary>
    void OnPurge(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Strings.PurgeConfirm, Strings.Purge, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        session.Commit();
        var image = DocumentRenderer.Flatten(session.Document, source);
        var purged = CrowDocument.Of(image, session.Document.Captured) with { Finish = session.Document.Finish, Tags = session.Document.Tags, Guide = session.Document.Guide };
        if (!autoSave.Replace(purged, image)) { Say(session.Document, Strings.PurgeFailed); return; }
        source = image;
        session.Restart(purged);
        Canvas.Fit();
        Say(purged, Strings.PurgeDone);
        App.ReadCaptures(); // l'index aussi oublie l'ancien texte
        FocusWork();
    }

    void OnRenew(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Strings.RenewConfirm, Strings.Renew, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes) ((App)Application.Current).Renew(this);
    }

    /// <summary>Met cette image à la place de l'ancienne, sous les mêmes annotations (CAP-21).</summary>
    internal void Renew(BitmapSource image, Pointer? pointer)
    {
        session.Commit();
        bool same = (image.PixelWidth, image.PixelHeight) == session.Document.Source.Uncut || (image.PixelWidth, image.PixelHeight) == (session.Document.Source.Width, session.Document.Source.Height);
        var renewed = session.Document.On(image.PixelWidth, image.PixelHeight, pointer);
        if (!autoSave.Replace(renewed, image)) { Say(session.Document, Strings.PurgeFailed); return; }
        source = image;
        session.Restart(renewed);
        Canvas.Fit();
        Say(session.Document, same ? Strings.RenewDone : Strings.RenewMoved);
        App.ReadCaptures();
        FocusWork();
    }

    /// <summary>Cherche les données sensibles de l'image et les cache ; à l'utilisateur de retirer un masque de trop (WRT-24).</summary>
    async void OnSuggest(object sender, RoutedEventArgs e)
    {
        session.Commit();
        var (asked, document) = (session, session.Document);
        var seen = DocumentRenderer.Flatten(document with { Crop = document.Whole }, source); // le hors-cadre aussi ; ce qui est déjà masqué n'est plus lu
        Say(document, Strings.SuggestReading);
        SuggestButton.IsEnabled = false;
        List<List<Capture.TextWord>>? lines = null;
        try { lines = await Capture.ScreenText.Lines(seen); }
        catch (Exception x) { Log.Error("Données sensibles", x); }
        SuggestButton.IsEnabled = true;
        if (asked != session || IsGone) return; // une autre capture est ouverte depuis
        if (lines is null) { Say(session.Document, Strings.TextFailedText); return; }
        var found = SensitiveText.Find(lines);
        session.Mask(found.Select(f => f.Place));
        string[] names = [Strings.SensitiveEmail, Strings.SensitivePhone, Strings.SensitiveCard, Strings.SensitiveIban, Strings.SensitiveSocial, Strings.SensitiveAddress, Strings.SensitiveSecret]; // ordre de SensitiveKind
        Say(session.Document, found.Count == 0 ? Strings.SuggestNone : string.Format(Strings.SuggestDone, string.Join(", ", found.GroupBy(f => f.Kind).OrderBy(g => g.Key).Select(g => $"{names[(int)g.Key]} ({g.Count()})"))));
        FocusWork();
    }

    internal CrowDocument Document => session.Latest;

    /// <summary>Change ce qui accompagne l'image : étiquettes, place dans un guide.</summary>
    internal void Note(Func<CrowDocument, CrowDocument> change) { session.Note(change); Refresh(); autoSave.Changed(); }

    /// <summary>Enregistre tout de suite. Faux si le fichier n'est pas à jour : ses derniers masques y manquent peut-être.</summary>
    public bool Rescue() => autoSave.SaveNow();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!Leave()) e.Cancel = true;
    }

    /// <summary>Enregistre avant de quitter la capture. Faux si l'utilisateur préfère rester.</summary>
    bool Leave()
    {
        if (IsGone) return true;
        session.Commit();
        return autoSave.SaveNow() || MessageBox.Show(this, Strings.CloseUnsaved, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    protected override void OnClosed(EventArgs e)
    {
        wanted = null;
        autoSave.Release();
        base.OnClosed(e);
        App.ReadCaptures(); // ce qui vient d'être masqué sort de l'index
    }

    void OnSave(object sender, RoutedEventArgs e) => Do(Save);
    async void Save()
    {
        var image = Flat();
        var document = session.Document;
        var dialog = new SaveFileDialog { FileName = ImageExporter.FileName(session.Document.Captured), Filter = Strings.EditorSaveFilter, FilterIndex = lastFilter, DefaultExt = ".png" };
        dialog.FileOk += (_, e) =>
        {
            if (ImageExporter.IsSupported(dialog.FileName)) return;
            e.Cancel = true;
            MessageBox.Show(this, Strings.EditorSaveFormat, Strings.EditorSave, MessageBoxButton.OK, MessageBoxImage.Information);
        };
        if (dialog.ShowDialog(this) != true) return;
        lastFilter = dialog.FilterIndex;
        string path = dialog.FileName;
        int quality = App.Settings.JpegQuality;
        try
        {
            await Task.Run(() => ImageExporter.Write(path, ImageExporter.For(path, image, quality)));
            Say(document, string.Format(Strings.EditorSaved, Path.GetFileName(path)));
        }
        catch (InvalidDataException e) { Log.Error("Enregistrement de l'image", e); Say(document, Strings.EditorSaveTooBig); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Enregistrement de l'image", e); Say(document, Strings.EditorSaveFailed); }
    }

    void OnDragDown(object sender, MouseButtonEventArgs e) { if (DragHandle.CaptureMouse()) dragFrom = e.GetPosition(this); } // un geste rapide quitte le bouton dès le premier mouvement
    void OnDragUp(object sender, MouseButtonEventArgs e) => DragHandle.ReleaseMouseCapture();
    void OnDragLost(object sender, MouseEventArgs e) => dragFrom = null;

    void OnDragMove(object sender, MouseEventArgs e)
    {
        if (dragFrom is not { } from || (Math.Abs(e.GetPosition(this).X - from.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(e.GetPosition(this).Y - from.Y) < SystemParameters.MinimumVerticalDragDistance)) return;
        DragHandle.ReleaseMouseCapture();
        giving = true;
        try { ImageExporter.Drag(DragHandle, Flat(), session.Document.Captured); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Error("Glisser-déposer", x); Say(session.Document, Strings.EditorSaveFailed); }
        finally { giving = false; }
        Refresh();
    }

    static Vector Direction(Key key) => key switch { Key.Left => new(-1, 0), Key.Right => new(1, 0), Key.Up => new(0, -1), Key.Down => new(0, 1), _ => default };

    // Sur l'image seulement : ailleurs, les flèches passent d'un bouton à l'autre.
    void OnCanvasKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && session.Tool == Tool.Crop) { ApplyCrop(); Refresh(); e.Handled = true; return; }
        if (e.Key is Key.Enter or Key.F2 && session.Selected is TextNote note) { session.Type(note); Refresh(); e.Handled = true; return; }
        if (e.Key == Key.Enter && !e.IsRepeat) session.Place(Canvas.ToImage(Middle), Canvas.ImageLength(160));
        else if (e.Key is Key.PageDown or Key.PageUp && Keyboard.Modifiers == ModifierKeys.Control) session.Reorder(front: e.Key == Key.PageUp);
        else if (e is { Key: Key.System, SystemKey: Key.Left or Key.Right } && Keyboard.Modifiers == ModifierKeys.Alt) session.Turn(e.SystemKey == Key.Left ? -15 : 15);
        else if (e.Key is Key.PageDown or Key.PageUp) { session.SelectNext(e.Key == Key.PageDown ? 1 : -1); Reveal(); }
        else if (Direction(e.Key) is { Length: > 0 } step && (Keyboard.Modifiers & ~(ModifierKeys.Shift | ModifierKeys.Control)) == 0)
        {
            bool grow = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (session.Selection.Count == 0 && session.Frame is null) { if (!grow) Canvas.Pan(step * -48); } // rien à déplacer : l'image elle-même
            else if (grow) session.Grow(step * (Shift ? 10 : 1));
            else session.Nudge(step * (Shift ? 10 : 1));
        }
        else return;
        Refresh();
        e.Handled = true;
    }

    Point Middle => new(Canvas.ActualWidth / 2, Canvas.ActualHeight / 2);

    /// <summary>Annonce l'annotation choisie au clavier, et l'amène à l'écran si le zoom la laisse dehors.</summary>
    void Reveal()
    {
        if (session.Selection is { Count: > 1 } several) Say(session.Document, string.Format(Strings.SelectionCount, several.Count));
        if (session.Selected is not { } item) return;
        Say(session.Document, string.Format(Strings.EditorSelected, NameOf(item), session.Document.Items.IndexOf(item) + 1, session.Document.Items.Count));
        var bounds = DocumentRenderer.Outline(item).Bounds;
        var at = Canvas.FromImage(bounds.TopLeft + (bounds.BottomRight - bounds.TopLeft) / 2);
        if (!new Rect(Canvas.RenderSize).Contains(at)) Canvas.Pan(Middle - at);
    }

    /// <summary>Outil qui pose cette annotation.</summary>
    static Tool KindOf(Annotation item) => item switch
    {
        Arrow a => a.Both ? Tool.DoubleArrow : Tool.Arrow,
        TextNote { Balloon: { } b } => b.Oval ? Tool.OvalBubble : Tool.Bubble,
        Shape s => Enum.GetValues<Tool>().First(t => EditorSession.ShapeOf(t) == s.Kind),
        Stamp => Tool.Stamp, Lens => Tool.Lens,
        Patch => Tool.Fill, TextNote => Tool.Text, Step => Tool.Step, Redaction => Tool.Redact, Crow.Write.Effect => Tool.Effect,
        Stroke s => s.Highlighter ? Tool.Highlighter : Tool.Pen,
        _ => Tool.Select,
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Keyboard.FocusedElement is ComboBox or ComboBoxItem || FreeCode.IsKeyboardFocused) return;
        if (picking && e.Key == Key.Escape) { SetPicking(false); e.Handled = true; return; } // avant la saisie d'un texte, qu'Échap terminerait
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.B or Key.I && LookPanel.Visibility == Visibility.Visible)
        {
            var button = e.Key == Key.B ? BoldButton : ItalicButton;
            button.IsChecked = button.IsChecked != true;
            ApplyLook();
            e.Handled = true;
            return;
        }
        if (TextEditor.IsKeyboardFocused) // les lettres et les raccourcis vont au texte
        {
            if (e.Key != Key.Escape && (e.Key, Keyboard.Modifiers) != (Key.Enter, ModifierKeys.Control)) return;
            Do(session.Commit);
            e.Handled = true;
            return;
        }
        Action? action = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.None, Key.I) when PickButton.IsEnabled => () => SetPicking(!picking),
            (ModifierKeys.Control, Key.Z) => session.Undo,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => session.Redo,
            (ModifierKeys.Control, Key.D) => session.Duplicate,
            (ModifierKeys.Control, Key.A) => session.SelectAll,
            (ModifierKeys.Control, Key.G) => session.ToggleGroup,
            (ModifierKeys.Control, Key.L) => session.Connect,
            (ModifierKeys.Control, Key.R) => () => TurnImage(flip: false),
            (ModifierKeys.Control, Key.V) => Paste,
            (ModifierKeys.Control, Key.C) => Copy,
            (ModifierKeys.Control, Key.S) => Save,
            (ModifierKeys.Control, Key.E) => Pin,
            (ModifierKeys.Control, Key.H) => ToggleHistory,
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
        int i = Array.FindIndex(tools, t => (string)t.Tag == key.ToString());
        return i < 0 ? null : () => { if (picking) SetPicking(false); session.Tool = (Tool)i; };
    }
}
