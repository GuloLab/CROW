using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Crow.Resources;
using Crow.Shell;
using Grid = Avalonia.Controls.Grid;
using Mixed = System.Windows.Media.Colors;
using Tint = System.Windows.Media.Color;

namespace Crow.Write;

/// <summary>Barres et panneaux de l'éditeur : leur mise en place, et leur état après chaque geste.</summary>
sealed partial class EditorWindow
{
    readonly Button pictureButton = Plain("M10 3 H1.5 V13 H14.5 V7.5 M1.5 11 L5.5 7 L11 13 M13 1 V6 M10.5 3.5 H15.5"), turnButton = Plain("M13.5 8 A5.5 5.5 0 1 1 11.5 3.8 M12 1 V4.2 H8.8"), flipButton = Plain("M8 1.5 V14.5 M6 4 V12 H1 Z M10 4 V12 H15 Z"),
        renewButton = Plain("M1.5 5 H4.5 L6 3 H10 L11.5 5 H14.5 V13.5 H1.5 Z M5.4 9.6 A2.7 2.7 0 1 0 6.2 7.2 M5.9 5.9 V7.6 H7.6"), suggestButton = Plain("M8 1.5 L13.5 3.5 V8 C13.5 11 11 13.5 8 14.5 C5 13.5 2.5 11 2.5 8 V3.5 Z M5 6.5 H11 M5 9.5 H9"),
        pasteButton = Plain("M5 3 H3 V14.5 H13 V3 H11 M5.5 1.5 H10.5 V4.5 H5.5 Z M5.5 8 H10.5 M5.5 11 H10.5"), finishButton = Plain("M1.5 1.5 H14.5 V14.5 H1.5 Z M4.5 4.5 H11.5 V11.5 H4.5 Z"),
        frontButton = Plain("M8 14 V5.5 M4.5 9 L8 5.5 L11.5 9 M2.5 2 H13.5"), backButton = Plain("M8 2 V10.5 M4.5 7 L8 10.5 L11.5 7 M2.5 14 H13.5"), alignButton = Plain("M2 1.5 V14.5 M5 3.5 H14 V6.5 H5 Z M5 9.5 H10.5 V12.5 H5 Z"),
        groupButton = Plain("M4 1.5 H1.5 V4 M12 1.5 H14.5 V4 M14.5 12 V14.5 H12 M4 14.5 H1.5 V12 M4.5 4.5 H9 V9 H4.5 Z M7 9 V11.5 H11.5 V7 H9"), connectButton = Plain("M1.5 1.5 H7 V6 H1.5 Z M9 10 H14.5 V14.5 H9 Z M4 6 V12 H7.5 M6 10 L8 12 L6 14"),
        duplicateButton = Plain("M2 2 H10 V10 H2 Z M6 10 V14 H14 V6 H10"), deleteButton = Plain("M2 4 H14 M6 4 V2 H10 V4 M3.5 4 L4.5 14.5 H11.5 L12.5 4 M6.5 7 V12 M9.5 7 V12"),
        themeButton = Plain("M8 1.5 A6.5 6.5 0 1 0 8 14.5 C9.6 14.5 9.6 13 9 12.2 C8.2 11 9 9.8 10.4 9.8 H12.4 A2.1 2.1 0 0 0 14.5 7.7 A6.5 6.2 0 0 0 8 1.5 Z M4.6 8 V8.1 M6.2 4.9 V5 M9.8 4.6 V4.7"),
        undoButton = Plain("M5 2 L2 5 L5 8 M2 5 H10 A4 4 0 0 1 10 13 H6"), redoButton = Plain("M11 2 L14 5 L11 8 M14 5 H6 A4 4 0 0 0 6 13 H10"), saveButton = Plain("M2 2 H11 L14 5 V14 H2 Z M5 2 V6 H10 V2 M5 14 V9.5 H11 V14"),
        zoomInButton = Plain("M2 7 A5 5 0 1 0 12 7 A5 5 0 1 0 2 7 Z M10.6 10.6 L14.5 14.5 M4.5 7 H9.5 M7 4.5 V9.5"), zoomOutButton = Plain("M2 7 A5 5 0 1 0 12 7 A5 5 0 1 0 2 7 Z M10.6 10.6 L14.5 14.5 M4.5 7 H9.5"),
        actualButton = new() { MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center }, purgeButton = new() { Content = Strings.Purge },
        cropApplyButton = new() { Content = Strings.CropApply, VerticalAlignment = VerticalAlignment.Center }, cropResetButton = new() { Content = Strings.CropReset, VerticalAlignment = VerticalAlignment.Center };
    readonly ToggleButton pickButton = Switch("M8 5 L11 8 M9.5 6.5 L3.5 12.5 L2 14 M7 4 L12 9 M9.5 4.5 L11.8 2.2 A1.6 1.6 0 0 1 13.9 4.4 L11.6 6.6"), layersButton = Switch("M8 1.5 L14.5 5 L8 8.5 L1.5 5 Z M1.5 8 L8 11.5 L14.5 8 M1.5 11 L8 14.5 L14.5 11"),
        shadowButton = Switch("M1.5 1.5 H11 V11 H1.5 Z M13 5 V13 H5 M14.5 6.5 V14.5 H6.5"), boldButton = Switch("M4 2 H8.5 A2.9 2.9 0 0 1 8.5 7.8 H4 Z M4 7.8 H9.3 A3.1 3.1 0 0 1 9.3 14 H4 Z", 2.4), italicButton = Switch("M6.5 2 H12 M4 14 H9.5 M9.3 2 L6.7 14"),
        leftButton = Switch("M2 3 H14 M2 8 H9 M2 13 H12"), centerButton = Switch("M2 3 H14 M4.5 8 H11.5 M3 13 H13"), rightButton = Switch("M2 3 H14 M7 8 H14 M4 13 H14");
    readonly ComboBox thicknessBox = List(88, "{0} px"), dashBox = new() { Width = 150 }, fontBox = new() { Width = 150 }, textSizeBox = List(88, "{0} px"), effectBox = new() { Width = 150 }, strengthBox = List(88, "{0} px"), stampBox = new() { Width = 180 }, lensBox = List(88, "× {0}"), scaleBox = List(92, "{0} %"), borderBox = List(92, "{0} px");
    readonly Slider opacityBar = new() { Minimum = 5, Maximum = 100, SmallChange = 5, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true }, zoomSlider = new() { Width = 120, SmallChange = 0.25, LargeChange = 1, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock opacityText = new() { Classes = { "small" } }, pointerText = new(), selectionText = new(), sizeText = new(), heightText = new() { MinWidth = 76, VerticalAlignment = VerticalAlignment.Center }, message = Note(""), effectNote = Note(Strings.EffectNote),
        colorName = new() { Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Center }, noLayer = new() { Text = Strings.LayersEmpty, TextWrapping = TextWrapping.Wrap };
    readonly TextBox widthBox = new() { Width = 98, MaxLength = 5 }, freeCode = new() { Width = 110, MaxLength = 9 };
    readonly CheckBox frameShadowBox = new() { Content = Strings.FinishShadow };
    readonly Border colorLook = Patch32(), fillLook = Patch32(), freePreview = Patch32();
    readonly UniformGrid swatches = new() { Columns = 9, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel borderColors = Ui.Row(0), themePanel = new() { MinWidth = 230 };
    readonly ListBox layers = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent };
    readonly List<Button> edges = [];
    ToggleButton colorTarget = null!, fillTarget = null!, freeSwatch = null!, noneSwatch = null!;
    StackPanel lookPanel = null!, opacityPanel = null!, colorsPanel = null!, pointerPanel = null!, selectionPanel = null!;
    Control historyPanel = null!, layersPanel = null!;
    Button historyButton = null!;
    Flyout alignMenu = null!, finishMenu = null!, themeMenu = null!, freeMenu = null!;
    bool filling; // les couleurs changent le fond, et non le contour
    bool Filling => filling;

    static Button Plain(string icon) => new() { Classes = { "flat" }, Content = Ui.Icon(icon) };
    static ToggleButton Switch(string icon, double thickness = 1.5) => new() { Classes = { "tool" }, Content = Ui.Icon(icon, thickness) };
    static TextBlock Note(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(16, 0, 0, 0) };
    static Border Patch32() => new Border { Width = 32, Height = 32, CornerRadius = new(3), BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Center }.Tinted(Border.BorderBrushProperty, Ui.Text);
    static ComboBox List(double width, string format) => new() { MinWidth = width, Tag = format, ItemTemplate = Format(format) };
    static IDataTemplate Format(string format) => new FuncDataTemplate<double>((value, _) => new TextBlock { Text = string.Format(format, value) });
    static UniformGrid Cells(int columns, params Control[] children) { var grid = new UniformGrid { Columns = columns, VerticalAlignment = VerticalAlignment.Top }; grid.Children.AddRange(children); return grid; }

    static readonly IBrush Nothing = new DrawingBrush(new DrawingGroup
    {
        ClipGeometry = Geometry.Parse("M0 0 H20 V20 H0 Z"),
        Children =
        {
            new GeometryDrawing { Brush = Brushes.White, Geometry = Geometry.Parse("M0 0 H20 V20 H0 Z") },
            new GeometryDrawing { Geometry = Geometry.Parse("M0 20 L20 0"), Pen = new Pen(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)), 2.5) },
        },
    });

    static LinearGradientBrush Hues()
    {
        Color[] all = [Color.FromRgb(255, 0, 0), Color.FromRgb(255, 255, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 255, 255), Color.FromRgb(0, 0, 255), Color.FromRgb(255, 0, 255), Color.FromRgb(255, 0, 0)];
        var brush = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(1, 0, RelativeUnit.Relative) };
        foreach (var (i, c) in all.Index()) brush.GradientStops.Add(new(c, i / 6.0));
        return brush;
    }

    /// <summary>Pastille ronde, cerclée quand elle est choisie.</summary>
    static ToggleButton Swatch(string name, IBrush color, Action click)
    {
        var swatch = new ToggleButton
        {
            Width = 26, Height = 26, Background = color,
            Template = new FuncControlTemplate<ToggleButton>((button, _) =>
            {
                var ring = new Ellipse { StrokeThickness = 2, IsVisible = button.IsChecked == true }.Tinted(Avalonia.Controls.Shapes.Shape.StrokeProperty, Ui.Text);
                button.IsCheckedChanged += (_, _) => ring.IsVisible = button.IsChecked == true;
                return new Panel { Background = Brushes.Transparent, Children = { ring, new Ellipse { StrokeThickness = 1, Margin = new(4), [!Avalonia.Controls.Shapes.Shape.FillProperty] = button[!BackgroundProperty] }.Tinted(Avalonia.Controls.Shapes.Shape.StrokeProperty, Ui.Text) } };
            }),
        };
        Ui.Describe(swatch, name);
        swatch.Click += (_, _) => click();
        return swatch;
    }

    static Flyout Menu(Button button, Control content) { var menu = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = content }; button.Flyout = menu; return menu; }

    Control StylePanel()
    {
        lookPanel = Ui.Row(0, boldButton, italicButton, leftButton, centerButton, rightButton);
        foreach (var b in lookPanel.Children.OfType<ToggleButton>()) (b.Padding, b.Margin) = (new(4, 7), new(0));
        opacityText.Margin = new(2, 0, 0, -8);
        opacityBar.Margin = new(0, -6);
        opacityPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { opacityText, opacityBar } };
        var settings = Ui.Row(4, thicknessBox, dashBox, fontBox, textSizeBox, effectBox, strengthBox, stampBox, lensBox, cropApplyButton);
        foreach (var box in settings.Children) box.VerticalAlignment = VerticalAlignment.Center;
        shadowButton.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(lookPanel, Dock.Right);
        DockPanel.SetDock(cropResetButton, Dock.Left);
        var second = new DockPanel { Children = { lookPanel, cropResetButton, opacityPanel } };
        Grid.SetRow(second, 1);
        // Largeur fixe : aucun groupe ne bouge quand les réglages changent avec l'outil.
        return new Grid { Width = 280, Height = 72, RowDefinitions = new("*,*"), Children = { new Panel { Children = { settings, shadowButton } }, second } };
    }

    Control ColorsPanel()
    {
        ToggleButton Target(Border look, Control name, bool fill)
        {
            var button = new ToggleButton { Width = 58, Classes = { "target" }, Padding = new(2), Content = new StackPanel { Spacing = 3, Children = { look, name } } };
            button.Click += (_, _) => { filling = fill; Refresh(); if (!colorsGroup.IsOpen) FocusWork(); };
            return button;
        }
        colorTarget = Target(colorLook, colorName, false);
        fillTarget = Target(fillLook, new TextBlock { Text = Strings.EditorFill, Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Center }, true);
        AutomationProperties.SetName(fillTarget, Strings.EditorFill);
        foreach (var (name, color) in Choices)
        {
            var swatch = Swatch(name, Ui.Brush(color), () => Do(() => Paint(color)));
            swatch.Tag = color;
            swatches.Children.Add(swatch);
        }
        swatches.Children.Insert(8, freeSwatch = Swatch(Strings.ColorFree, Hues(), OpenFreeColor)); // au bout de la première rangée
        swatches.Children.Add(noneSwatch = Swatch(Strings.FillNone, Nothing, () => Do(() => Paint(null))));
        freeMenu = new() { Placement = PlacementMode.BottomEdgeAlignedRight, Content = FreeColor() };
        freeMenu.Closed += (_, _) => { Refresh(); if (!colorsGroup.IsOpen) FocusWork(); };
        colorsPanel = Ui.Row(6, colorTarget, fillTarget, swatches);
        return Ui.Row(6, colorsPanel, themeButton);
    }

    void OpenFreeColor()
    {
        freeCode.Text = Chosen is { } c ? ColorCode.Of(c) : "#";
        freeMenu.ShowAt(freeSwatch);
        freeCode.Focus();
        freeCode.SelectAll();
    }

    Control FreeColor()
    {
        static Color Gray(byte alpha, byte level) => Color.FromArgb(alpha, level, level, level);
        var shade = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = { new(Gray(255, 255), 0), new(Gray(0, 255), 0.5), new(Gray(0, 0), 0.5), new(Gray(255, 0), 1) } };
        var spectrum = new Border { Width = 264, Height = 132, Background = Hues(), Cursor = new(StandardCursorType.Cross), Child = new Rectangle { Fill = shade } };
        AutomationProperties.SetName(spectrum, Strings.ColorSpectrum);
        bool sliding = false;
        void Take(PointerEventArgs e) { var at = e.GetPosition(spectrum); freeCode.Text = ColorCode.Of(ColorCode.At(at.X / spectrum.Width, at.Y / spectrum.Height)); }
        spectrum.PointerPressed += (_, e) => { sliding = true; Take(e); };
        spectrum.PointerMoved += (_, e) => { if (sliding) Take(e); };
        spectrum.PointerReleased += (_, _) => { if (!sliding) return; sliding = false; Paint(ColorCode.Parse(freeCode.Text!)); };
        freeCode.TextChanged += (_, _) =>
        {
            var color = ColorCode.Parse(freeCode.Text ?? "");
            freePreview.Background = color is { } c ? Ui.Brush(c) : null;
            if (freeMenu.IsOpen && color is not null && !sliding) Paint(color); // dans le nuancier, au relâchement : une seule étape d'annulation
        };
        freeCode.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Escape) { freeMenu.Hide(); e.Handled = true; } };
        Ui.Describe(freeCode, Strings.ColorCode);
        return new StackPanel { Spacing = 10, Children = { spectrum, Ui.Row(8, freePreview, freeCode) } };
    }

    /// <summary>Noms, infobulles et actions des boutons déclarés plus haut.</summary>
    void Prepare()
    {
        void On(Button button, string name, Action act, string? keys = null, string? hint = null) { Ui.Describe(button, name, keys, hint); button.Click += (_, _) => Do(act); }
        On(pictureButton, Strings.PictureAdd, PickPictures, hint: Strings.PictureAddHint);
        On(turnButton, Strings.ImageTurn, () => TurnImage(flip: false), "Ctrl+R");
        On(flipButton, Strings.ImageFlip, () => TurnImage(flip: true));
        On(pasteButton, Strings.PicturePaste, Paste, "Ctrl+V");
        On(suggestButton, Strings.Suggest, () => Suggest(suggestButton), hint: Strings.SuggestHint);
        Ui.Describe(renewButton, Strings.Renew, null, Strings.RenewHint);
        renewButton.Click += async (_, _) => { if (await Ui.Ask(this, Strings.Renew, Strings.RenewConfirm)) App.Renew(this); };
        renewButton.IsVisible = App.Freeze is not null;
        On(frontButton, Strings.ArrangeFront, () => session.Reorder(front: true), Strings.KeyPageUp, Strings.ArrangeStepHint);
        On(backButton, Strings.ArrangeBack, () => session.Reorder(front: false), Strings.KeyPageDown, Strings.ArrangeStepHint);
        On(groupButton, Strings.ArrangeGroup, () => session.ToggleGroup(), "Ctrl+G");
        On(connectButton, Strings.ArrangeConnect, () => session.Connect(), "Ctrl+L", Strings.ArrangeConnectHint);
        On(duplicateButton, Strings.EditorDuplicate, () => session.Duplicate(), "Ctrl+D");
        On(deleteButton, Strings.EditorDelete, () => session.Delete(), Strings.KeyDelete);
        On(undoButton, Strings.EditorUndo, () => session.Undo(), "Ctrl+Z");
        On(redoButton, Strings.EditorRedo, () => session.Redo(), "Ctrl+Y");
        On(saveButton, Strings.EditorSave, Save, "Ctrl+S");
        On(zoomInButton, Strings.ZoomIn, () => Zoom(Canvas.Zoom * 1.25), "Ctrl++");
        On(zoomOutButton, Strings.ZoomOut, () => Zoom(Canvas.Zoom / 1.25), "Ctrl+-");
        On(actualButton, Strings.EditorActualSize, () => Zoom(1));
        On(purgeButton, Strings.Purge, AskPurge, hint: Strings.PurgeHint);
        On(cropApplyButton, Strings.CropApply, ApplyCrop, Strings.KeyEnter);
        On(cropResetButton, Strings.CropReset, () => session.ResetFrame(), hint: Strings.CropResetHint);
        Ui.Describe(pickButton, Strings.ToolPick, "I", Strings.PickHint);
        pickButton.Click += (_, _) => { toolsGroup.IsOpen = false; SetPicking(pickButton.IsChecked == true); FocusWork(); };
        Ui.Describe(layersButton, Strings.Layers, null, Strings.LayersHint);
        layersButton.Click += (_, _) => Do(() => ShowLayers(layersButton.IsChecked == true));
        Ui.Describe(shadowButton, Strings.EditorShadow);
        shadowButton.Click += (_, _) => { bool on = shadowButton.IsChecked == true; Restyle(s => s with { Shadow = on }); Back(); };
        foreach (var (button, name, keys) in new[] { (boldButton, Strings.TextBold, "Ctrl+B"), (italicButton, Strings.TextItalic, "Ctrl+I") })
        {
            Ui.Describe(button, name, keys);
            button.Click += (_, _) => { ApplyLook(); Back(); };
        }
        foreach (var (button, name, align) in new[] { (leftButton, Strings.AlignLeft, TextAlign.Left), (centerButton, Strings.AlignCenter, TextAlign.Center), (rightButton, Strings.AlignRight, TextAlign.Right) })
        {
            Ui.Describe(button, name);
            button.Click += (_, _) => { SetLook(session.Look with { Align = align }); Back(); };
        }

        dashBox.ItemsSource = new[] { Strings.DashSolid, Strings.DashDashed, Strings.DashDotted }; // ordre de Dash
        dashBox.ItemTemplate = new FuncDataTemplate<string>((name, _) => name is null ? null : Ui.Row(8, DashLine(name), new TextBlock { Text = name }));
        effectBox.ItemsSource = new[] { Strings.EffectBlur, Strings.EffectPixelate, Strings.EffectSpotlight }; // ordre d'EffectKind
        stampBox.ItemsSource = StampNames;
        stampBox.ItemTemplate = new FuncDataTemplate<string>((name, _) => name is null ? null : Ui.Row(8, new Image { Source = StampLook(Array.IndexOf(StampNames, name)), Width = 18, Height = 18 }, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }));
        void Choose(ComboBox box, string name, Action act)
        {
            Ui.Describe(box, name);
            box.SelectionChanged += (_, _) => { if (!showing && box.SelectedIndex >= 0) act(); };
            box.DropDownClosed += (_, _) => Back();
        }
        Choose(thicknessBox, Strings.EditorThickness, () => { double thickness = (double)thicknessBox.SelectedItem!; if (thickness != session.Style.Thickness) Restyle(s => s with { Thickness = thickness }); });
        Choose(dashBox, Strings.EditorDash, () => { var dash = (Dash)dashBox.SelectedIndex; if (dash != session.Style.Dash) Restyle(s => s with { Dash = dash }); });
        Choose(fontBox, Strings.EditorFont, ApplyLook);
        Choose(textSizeBox, Strings.EditorTextSize, ApplyLook);
        Choose(effectBox, Strings.EditorEffect, () => SetEffect((EffectKind)effectBox.SelectedIndex, strengthBox.SelectedItem as double?));
        Choose(strengthBox, Strings.EditorEffectStrength, () => SetEffect((EffectKind)effectBox.SelectedIndex, strengthBox.SelectedItem as double?));
        Choose(stampBox, Strings.ToolStamp, () => SetStamp((StampKind)stampBox.SelectedIndex));
        Choose(lensBox, Strings.LensZoom, () => { session.SetZoom((double)lensBox.SelectedItem!); Refresh(); });

        Ui.Describe(opacityBar, Strings.EditorOpacity);
        opacityBar.ValueChanged += (_, e) => { if (!showing) Fade(e.NewValue); };
        opacityBar.AddHandler(PointerReleasedEvent, (_, _) => { KeepOpacity(); Back(); }, RoutingStrategies.Bubble, handledEventsToo: true);
        opacityBar.AddHandler(KeyUpEvent, (_, _) => KeepOpacity(), RoutingStrategies.Bubble, handledEventsToo: true);
        (zoomSlider.Minimum, zoomSlider.Maximum) = (Math.Log2(EditorCanvas.MinZoom), Math.Log2(EditorCanvas.MaxZoom)); // un même écart double toujours la taille
        Ui.Describe(zoomSlider, Strings.ZoomLevel);
        zoomSlider.ValueChanged += (_, e) => { if (!showing) Zoom(Math.Abs(e.NewValue) < 0.1 ? 1 : Math.Pow(2, e.NewValue)); }; // 100 % s'attrape facilement

        PrepareMenus();
        PrepareLayers();
        AutomationProperties.SetName(Canvas, Strings.EditorSurface);
        AutomationProperties.SetHelpText(Canvas, Strings.EditorKeys);
        AutomationProperties.SetName(TextEditor, Strings.ToolText);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        TextEditor.Template = new FuncControlTemplate<TextBox>((box, scope) => new Panel
        {
            Children =
            {
                new Border { BorderThickness = new(1), [!Border.BackgroundProperty] = box[!BackgroundProperty], [!MarginProperty] = box[!TagProperty] }.Tinted(Border.BorderBrushProperty, Ui.Accent),
                new TextPresenter
                {
                    Name = "PART_TextPresenter",
                    [!!TextPresenter.TextProperty] = box[!!TextBox.TextProperty], [!!TextPresenter.CaretIndexProperty] = box[!!TextBox.CaretIndexProperty],
                    [!TextPresenter.SelectionStartProperty] = box[!TextBox.SelectionStartProperty], [!TextPresenter.SelectionEndProperty] = box[!TextBox.SelectionEndProperty],
                    [!TextPresenter.LineHeightProperty] = box[!TextBox.LineHeightProperty], [!TextPresenter.TextAlignmentProperty] = box[!TextBox.TextAlignmentProperty], [!TextPresenter.CaretBrushProperty] = box[!TextBox.CaretBrushProperty], [!TextPresenter.SelectionBrushProperty] = box[!TextBox.SelectionBrushProperty],
                }.RegisterInNameScope(scope),
            },
        });

        static Control DashLine(string name)
        {
            var line = new Line { StartPoint = new(2, 2), EndPoint = new(30, 2), Width = 32, Height = 4, StrokeThickness = 3, VerticalAlignment = VerticalAlignment.Center };
            if (name != Strings.DashSolid) line.StrokeDashArray = new AvaloniaList<double>(name == Strings.DashDashed ? DocumentRenderer.Dashes : DocumentRenderer.Dots);
            if (name == Strings.DashDotted) line.StrokeLineCap = PenLineCap.Round;
            return line.Tinted(Avalonia.Controls.Shapes.Shape.StrokeProperty, Ui.Text);
        }
        static IImage StampLook(int kind)
        {
            var blank = System.Windows.Media.Imaging.BitmapSource.Create(36, 36, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[36 * 36 * 4], 36 * 4);
            return Ui.Bitmap(DocumentRenderer.Flatten(CrowDocument.Of(blank, default) with { Items = [new Stamp((StampKind)kind, new(0, 0), new(36, 36)) { Style = new(EditorSession.ColorOf((StampKind)kind), 0) }] }, blank));
        }
    }

    /// <summary>Après un réglage : d'autres suivent peut-être si leur menu est ouvert.</summary>
    void Back() { if (!styleGroup.IsOpen) FocusWork(); }

    void ApplyLook() => SetLook(session.Look with { Font = fontBox.SelectedItem as string ?? session.Look.Font, Size = textSizeBox.SelectedItem as double? ?? session.Look.Size, Bold = boldButton.IsChecked == true, Italic = italicButton.IsChecked == true });

    void PrepareMenus()
    {
        (string Name, string Icon, Action Act)[] ways =
        [
            (Strings.EdgeLeft, "M2 1.5 V14.5 M5 3.5 H14 V6.5 H5 Z M5 9.5 H10.5 V12.5 H5 Z", () => session.Align(Edge.Left)),
            (Strings.EdgeCenter, "M8 1.5 V3.5 M8 6.5 V9.5 M8 12.5 V14.5 M3.5 3.5 H12.5 V6.5 H3.5 Z M5.5 9.5 H10.5 V12.5 H5.5 Z", () => session.Align(Edge.Center)),
            (Strings.EdgeRight, "M14 1.5 V14.5 M2 3.5 H11 V6.5 H2 Z M5.5 9.5 H11 V12.5 H5.5 Z", () => session.Align(Edge.Right)),
            (Strings.SpreadAcross, "M1.5 2 V14 M14.5 2 V14 M6 4.5 H10 V11.5 H6 Z", () => session.Spread(across: true)),
            (Strings.EdgeTop, "M1.5 2 H14.5 M3.5 5 V14 H6.5 V5 Z M9.5 5 V10.5 H12.5 V5 Z", () => session.Align(Edge.Top)),
            (Strings.EdgeMiddle, "M1.5 8 H3.5 M6.5 8 H9.5 M12.5 8 H14.5 M3.5 3.5 V12.5 H6.5 V3.5 Z M9.5 5.5 V10.5 H12.5 V5.5 Z", () => session.Align(Edge.Middle)),
            (Strings.EdgeBottom, "M1.5 14 H14.5 M3.5 2 V11 H6.5 V2 Z M9.5 5.5 V11 H12.5 V5.5 Z", () => session.Align(Edge.Bottom)),
            (Strings.SpreadDown, "M2 1.5 H14 M2 14.5 H14 M4.5 6 V10 H11.5 V6 Z", () => session.Spread(across: false)),
        ];
        foreach (var (i, way) in ways.Index()) edges.Add(Ui.Flat(way.Icon, way.Name, () => Do(way.Act), hint: i % 4 == 3 ? Strings.SpreadHint : null));
        Ui.Describe(alignButton, Strings.ArrangeAlign, null, Strings.ArrangeAlignHint);
        alignMenu = Menu(alignButton, Cells(4, [.. edges]));
        alignMenu.Opened += (_, _) => { edges[3].IsEnabled = edges[7].IsEnabled = session.CanSpread; edges[0].Focus(); };

        Ui.Describe(themeButton, Strings.Themes, null, Strings.ThemesHint);
        themeMenu = Menu(themeButton, themePanel);
        themeMenu.Opening += (_, _) => FillThemes();

        Ui.Describe(finishButton, Strings.FinishName);
        Ui.Describe(widthBox, Strings.FinishWidth);
        Ui.Describe(scaleBox, Strings.FinishScale);
        Ui.Describe(borderBox, Strings.FinishBorder);
        void TakeWidth() { if (!SetWidth(widthBox.Text ?? "")) Refresh(); }
        widthBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TakeWidth(); e.Handled = true; } };
        widthBox.LostFocus += (_, _) => TakeWidth();
        scaleBox.SelectionChanged += (_, _) => { if (!showing && scaleBox.SelectedItem is double percent) Finish(f => f with { Scale = Usable(percent / 100) }); };
        borderBox.SelectionChanged += (_, _) => { if (!showing && borderBox.SelectedItem is double border) Finish(f => f with { Border = (int)border }); };
        frameShadowBox.Click += (_, _) => Finish(f => f with { Shadow = frameShadowBox.IsChecked == true });
        foreach (var (name, color) in BorderChoices.Select(i => Choices[i]))
        {
            var swatch = Swatch(name, Ui.Brush(color), () => Finish(f => f with { Color = color }));
            swatch.Tag = color;
            borderColors.Children.Add(swatch);
        }
        var table = new Grid { ColumnDefinitions = new("Auto,Auto"), RowDefinitions = new("Auto,Auto,Auto"), ColumnSpacing = 16, RowSpacing = 8 };
        void Line(int row, string text, Control control)
        {
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, row);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            table.Children.AddRange([label, control]);
        }
        Line(0, Strings.FinishSize, Ui.Row(8, widthBox, heightText, scaleBox));
        Line(1, Strings.FinishBorder, Ui.Row(10, borderBox, borderColors));
        Line(2, "", frameShadowBox);
        finishMenu = Menu(finishButton, table);
        finishMenu.Opened += (_, _) => { widthBox.Focus(); widthBox.SelectAll(); };
    }

    void CloseMenus()
    {
        foreach (var group in (ToolGroup[])[imageGroup, toolsGroup, shapesGroup, styleGroup, colorsGroup, arrangeGroup]) group.IsOpen = false;
        foreach (var menu in (Flyout[])[alignMenu, finishMenu, themeMenu]) menu.Hide();
    }

    void FillThemes()
    {
        themePanel.Children.Clear();
        foreach (var theme in StyleTheme.BuiltIn.Concat(App.Settings.Themes))
        {
            var letter = new TextBlock { Text = theme.Name[..1], FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Ui.Brush(theme.Ink), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var look = new Border { Width = 32, Height = 22, CornerRadius = new(3), BorderThickness = new(3), BorderBrush = Ui.Brush(theme.Line), Background = Ui.Brush(theme.Fill), Child = letter };
            var mark = new Ellipse { Width = 14, Height = 14, Fill = Ui.Brush(theme.Accent), VerticalAlignment = VerticalAlignment.Center };
            var apply = new Button { Classes = { "flat" }, Content = Ui.Row(8, look, mark, new TextBlock { Text = theme.Name, VerticalAlignment = VerticalAlignment.Center }), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(apply, theme.Name);
            apply.Click += (_, _) => Do(() => ApplyTheme(theme));
            var row = new DockPanel();
            if (!StyleTheme.BuiltIn.Contains(theme))
            {
                var remove = Ui.Flat("M4 4 L12 12 M12 4 L4 12", string.Format(Strings.ThemeRemove, theme.Name), () => { App.Update(App.Settings with { Themes = [.. App.Settings.Themes.Where(t => t != theme)] }); FillThemes(); });
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
            }
            row.Children.Add(apply);
            themePanel.Children.Add(row);
        }
        if (App.Settings.Themes.Count >= StyleTheme.Max) return;
        var keep = new Button { Content = Strings.ThemeKeep, Margin = new(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        Ui.Describe(keep, Strings.ThemeKeep, null, Strings.ThemeKeepHint);
        keep.Click += (_, _) => { KeepTheme(); FillThemes(); };
        themePanel.Children.Add(keep);
    }

    /// <summary>Ligne de la liste des calques.</summary>
    sealed record LayerRow(Guid Id, string Name, bool Hidden, bool Locked);

    void PrepareLayers()
    {
        const string eye = "M1 8 C3.5 4 5.8 3.2 8 3.2 C10.2 3.2 12.5 4 15 8 C12.5 12 10.2 12.8 8 12.8 C5.8 12.8 3.5 12 1 8 Z ", shackle = "M3 7 H13 V14 H3 Z M5 7 V4.8 A3 3 0 0 1 ";
        AutomationProperties.SetName(layers, Strings.Layers);
        layers.SelectionChanged += (_, _) => { if (showing) return; session.Choose(layers.SelectedItems!.Cast<LayerRow>().Select(r => r.Id)); Refresh(); };
        static ToggleButton Small(string icon, string name, bool on, Action click)
        {
            var button = Ui.Toggle(icon, name, click);
            (button.Padding, button.IsChecked) = (new(4), on);
            DockPanel.SetDock(button, Dock.Right);
            return button;
        }
        layers.ItemTemplate = new FuncDataTemplate<LayerRow>((row, _) => row is null ? null : new DockPanel
        {
            Children =
            {
                Small(shackle + (row.Locked ? "11 4.8 V7" : "10.6 3.6"), Strings.LayerLock, row.Locked, () => { session.SetLayer(row.Id, row.Hidden, !row.Locked); Refresh(); }),
                Small(eye + (row.Hidden ? "M2.5 14 L13.5 2" : "M5.8 8 A2.2 2.2 0 1 0 10.2 8 A2.2 2.2 0 1 0 5.8 8 Z"), Strings.LayerHide, row.Hidden, () => { session.SetLayer(row.Id, !row.Hidden, row.Locked); Refresh(); }),
                new TextBlock { Text = row.Name, Opacity = row.Hidden ? 0.6 : 1, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        });
    }

    void ShowLayers(bool shown)
    {
        if (App.Settings.ShowLayers != shown) App.Update(App.Settings with { ShowLayers = shown });
        layersButton.IsChecked = layersPanel.IsVisible = shown;
    }

    /// <summary>La plus haute en premier, comme sur l'image.</summary>
    void ShowLayerList()
    {
        if (!layersPanel.IsVisible) return;
        List<LayerRow> rows = [.. session.Document.Stacked().Reverse().Select(a => new LayerRow(a.Id, NameOf(a), a.Hidden, a.Locked))];
        if (layers.ItemsSource is not List<LayerRow> old || !old.SequenceEqual(rows)) layers.ItemsSource = rows;
        noLayer.IsVisible = rows.Count == 0;
        HashSet<Guid> chosen = [.. session.Selection.Select(a => a.Id)];
        foreach (var row in rows)
            if (chosen.Contains(row.Id) == layers.SelectedItems!.Contains(row)) continue;
            else if (chosen.Contains(row.Id)) layers.SelectedItems.Add(row);
            else layers.SelectedItems.Remove(row);
    }

    Control Arranged()
    {
        var copy = Ui.Labeled("M2 2 H10 V10 H2 Z M6 10 V14 H14 V6 H10", Strings.EditorCopy, () => Do(Copy), "Ctrl+C");
        copy.Classes.Add("accent");
        // Poignée de glissement : sur l'image, glisser dessine.
        var handle = new Border { Padding = new(8), Background = Brushes.Transparent, Cursor = new(StandardCursorType.Hand), Child = Ui.Icon("M9 2 H2 V14 H14 V9 M7 9 L14 2 M10 2 H14 V6") };
        Ui.Describe(handle, Strings.EditorDrag);
        handle.PointerPressed += (_, e) => { if (e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) Give(e); };
        var right = Ui.Row(4, saveButton, handle, copy);
        if (App.Freeze is not null) right.Children.Insert(1, Ui.Flat("M5.5 2H10.5M6.5 2V7L4 9.5H12L9.5 7V2M8 9.5V14.5", Strings.EditorPin, Pin, "Ctrl+E"));
        right.Children.Insert(0, Ui.Flat("M2 4 H8 M11 4 H14 M9.5 2.5 V5.5 M2 8 H4 M7 8 H14 M5.5 6.5 V9.5 M2 12 H9 M12 12 H14 M10.5 10.5 V13.5", Strings.SettingsName, App.ShowSettings));
        DockPanel.SetDock(right, Dock.Right);
        var top = new DockPanel { Margin = new(12, 8), Children = { right, Ui.Row(4, undoButton, redoButton) } };
        if (App.Freeze is not null)
        {
            var capture = Ui.Labeled("M1.5 4.5 H4.5 L6 2.5 H10 L11.5 4.5 H14.5 V13 H1.5 Z M5.4 8.6 A2.6 2.6 0 1 0 10.6 8.6 A2.6 2.6 0 1 0 5.4 8.6 Z", Strings.ActionCapture, () => App.Capture(this, new(Overlay.CaptureKind.Zone)));
            ToolTip.SetTip(capture, Strings.EditorCapture);
            capture.Margin = new(0, 0, 6, 0);
            top.Children.Insert(1, capture);
            filmButton.Click += (_, _) => { if (App.IsFilming) App.Record(); else App.Capture(this, new(Overlay.CaptureKind.Zone, Overlay.CaptureUse.Video)); };
            filmButton.Margin = new(0, 0, 12, 0);
            FollowFilm();
            top.Children.Insert(2, filmButton);
        }

        var groups = new ToolGroups(imageGroup, toolsGroup, shapesGroup, styleGroup, colorsGroup, arrangeGroup).Tinted(Border.BackgroundProperty, Ui.Surface);
        var line = new Border { Height = 1, Opacity = 0.2 }.Tinted(Border.BackgroundProperty, Ui.Text);

        static StackPanel Fact(string icon, TextBlock text, double width = double.NaN)
        {
            var row = Ui.Row(6, Ui.Icon(icon, 1.2), text);
            (row.Width, row.VerticalAlignment, text.VerticalAlignment) = (width, VerticalAlignment.Center, VerticalAlignment.Center);
            return row;
        }
        pointerPanel = Fact("M4 1.5V12.5L7 9.8L9 14.2L10.9 13.4L9 9.1H13Z", pointerText, 112);
        pointerPanel.Opacity = 0;
        selectionPanel = Fact("M2 5V2H5M11 2H14V5M14 11V14H11M5 14H2V11", selectionText, 132);
        var fit = new Button { Content = Strings.EditorFit };
        ToolTip.SetTip(fit, "Ctrl+0");
        fit.Click += (_, _) => Do(Canvas.Fit);
        historyButton = Ui.Labeled("M4 10 L8 6 L12 10", Strings.History, () => Do(ToggleHistory), "Ctrl+H");
        AutomationProperties.SetName(historyButton, Strings.HistoryShow);
        var tools = Ui.Row(4, historyButton, purgeButton, fit, actualButton, zoomOutButton, zoomSlider, zoomInButton);
        DockPanel.SetDock(tools, Dock.Right);
        var bottom = new DockPanel { Margin = new(12, 4), Children = { tools, pointerPanel, selectionPanel, Fact("M1.5 3.5 H14.5 V12.5 H1.5 Z", sizeText), effectNote, message } };

        var hide = Ui.Labeled("M4 6 L8 10 L12 6", Strings.Hide, () => Do(ToggleHistory), "Ctrl+H");
        AutomationProperties.SetName(hide, Strings.HistoryHide);
        var all = new Button { Content = Strings.HistoryAll };
        Ui.Describe(all, Strings.HistoryAll, null, Strings.HistoryAllHint);
        all.Click += (_, _) => App.ShowMain();
        var bar = Ui.Row(8, all, hide);
        DockPanel.SetDock(bar, Dock.Right);
        var head = new DockPanel { Margin = new(0, 0, 0, 4), Children = { bar, new TextBlock { Text = Strings.History, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } };
        DockPanel.SetDock(head, Dock.Top);
        historyPanel = new Border { Padding = new(12, 6, 12, 4), Child = new DockPanel { Children = { head, Captures } } }.Tinted(Border.BackgroundProperty, Ui.Surface);

        var title = new TextBlock { Text = Strings.Layers, FontWeight = FontWeight.SemiBold, Margin = new(0, 0, 0, 6) };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(noLayer, Dock.Top);
        layersPanel = new Border { Width = 264, Padding = new(12, 8, 4, 8), Child = new DockPanel { Children = { title, noLayer, layers } } }.Tinted(Border.BackgroundProperty, Ui.Surface);

        // Saisie posée sur l'image, à l'endroit et à la taille du texte final.
        var surface = new Panel { ClipToBounds = true, Children = { Canvas, new Canvas { Children = { TextEditor } } } };
        foreach (var (control, dock) in new (Control, Dock)[] { (top, Dock.Top), (groups, Dock.Top), (line, Dock.Top), (bottom, Dock.Bottom), (historyPanel, Dock.Bottom), (layersPanel, Dock.Right) }) DockPanel.SetDock(control, dock);
        return new DockPanel { Children = { top, groups, line, bottom, historyPanel, layersPanel, surface } };
    }

    void ShowZoom()
    {
        bool before = showing;
        showing = true;
        zoomSlider.Value = Math.Log2(Canvas.Zoom);
        showing = before;
    }

    void Refresh()
    {
        var boxes = ShowImage();
        var size = session.Frame is { } f ? (f.Width, f.Height) : DocumentRenderer.SizeOf(session.Document);
        sizeText.Text = string.Format(Strings.SelectorSize, size.Width, size.Height);
        var box = boxes.Aggregate(System.Windows.Rect.Empty, System.Windows.Rect.Union);
        selectionText.Text = box.IsEmpty ? "" : string.Format(Strings.SelectorSize, Math.Round(box.Width), Math.Round(box.Height));
        selectionPanel.Opacity = box.IsEmpty ? 0 : 1; // garde sa place
        ShowTextEditor();
        if (session.Document != reported || (session.Frame is { } pending && pending != session.Document.Crop)) message.Text = "";
        autoSave.Changed();
        FollowMasks();
        purgeButton.IsEnabled = CanPurge;

        showing = true;
        foreach (var (tool, button) in tools) button.IsChecked = tool == session.Tool;
        var offers = Offers();
        styleGroup.Header = offers.Header;
        cropApplyButton.IsVisible = cropResetButton.IsVisible = offers.Crop;
        cropResetButton.IsEnabled = session.Frame != session.Document.Whole;
        fontBox.IsVisible = textSizeBox.IsVisible = lookPanel.IsVisible = offers.Text;
        effectBox.IsVisible = strengthBox.IsVisible = effectNote.IsVisible = offers.Effect;
        thicknessBox.IsVisible = offers.Thickness;
        dashBox.IsVisible = offers.Dash;
        stampBox.IsVisible = offers.Stamp;
        lensBox.IsVisible = offers.Lens;
        shadowButton.IsVisible = offers.Shadow;
        opacityPanel.IsVisible = offers.Opacity;
        Offer(thicknessBox, Thicknesses, session.Style.Thickness);
        dashBox.SelectedIndex = (int)session.Style.Dash;
        shadowButton.IsChecked = session.Style.Shadow;
        ShowColors(offers.Colors, offers.Fill, offers.ColorName);
        if (offers.Text)
        {
            // Longue à établir : seulement si elle sert. Une police absente de ce système y garde son nom.
            if (fontBox.ItemsSource is not List<string> fonts || !fonts.Contains(session.Look.Font)) fontBox.ItemsSource = DocumentRenderer.InstalledFonts.Keys.Append(session.Look.Font).Distinct().Order().ToList();
            fontBox.SelectedItem = session.Look.Font;
            Offer(textSizeBox, TextSizes, session.Look.Size);
            (boldButton.IsChecked, italicButton.IsChecked) = (session.Look.Bold, session.Look.Italic);
            (leftButton.IsChecked, centerButton.IsChecked, rightButton.IsChecked) = (session.Look.Align == TextAlign.Left, session.Look.Align == TextAlign.Center, session.Look.Align == TextAlign.Right);
        }
        effectBox.SelectedIndex = (int)session.EffectLook.Kind;
        string unit = offers.Spot ? "{0} %" : "{0} px";
        if ((string)strengthBox.Tag! != unit) (strengthBox.Tag, strengthBox.ItemTemplate) = (unit, Format(unit));
        Offer(strengthBox, offers.Spot ? Darkness : Strengths, session.EffectLook.Strength);
        stampBox.SelectedIndex = (int)session.StampKind;
        Offer(lensBox, Zooms, session.LensZoom);
        ShowFinish();
        ShowLayerList();
        showing = false;

        (undoButton.IsEnabled, redoButton.IsEnabled) = (session.CanUndo, session.CanRedo);
        duplicateButton.IsEnabled = deleteButton.IsEnabled = frontButton.IsEnabled = backButton.IsEnabled = alignButton.IsEnabled = session.Selection.Count > 0;
        groupButton.IsEnabled = session.CanGroup;
        connectButton.IsEnabled = session.CanConnect;
        Ui.Describe(groupButton, session.IsGroup ? Strings.ArrangeUngroup : Strings.ArrangeGroup, "Ctrl+G", session.CanGroup ? null : Strings.ArrangeGroupHint);
    }

    /// <param name="fill">L'outil ou l'annotation a un fond.</param>
    void ShowColors(bool enabled, bool fill, string name)
    {
        if (!fill) filling = false;
        (colorsPanel.IsEnabled, pickButton.IsEnabled, fillTarget.IsEnabled, noneSwatch.IsEnabled) = (enabled, enabled, fill, filling);
        (colorTarget.IsChecked, fillTarget.IsChecked) = (!filling, filling);
        colorName.Text = name;
        AutomationProperties.SetName(colorTarget, name);
        colorLook.Background = Ui.Brush(session.Style.Color);
        fillLook.Background = session.Style.Fill is { } back ? Ui.Brush(back) : Nothing;
        Tint? shown = enabled && Chosen is { } c ? DocumentRenderer.Opaque(c) : null;
        var all = swatches.Children.Cast<ToggleButton>().ToList();
        foreach (var swatch in all) swatch.IsChecked = swatch.Tag is Tint color && color == shown;
        freeSwatch.IsChecked = shown is not null && !all.Exists(s => s.IsChecked == true);
        noneSwatch.IsChecked = enabled && shown is null;
        opacityPanel.IsEnabled = Chosen is not null;
        opacityBar.Value = PercentOf(Chosen ?? Mixed.White);
        opacityText.Text = string.Format(Strings.OpacityValue, PercentOf(Chosen ?? Mixed.White));
    }

    void ShowFinish()
    {
        var finish = session.Document.Finish ?? Crow.Write.Finish.None;
        var (width, height) = DocumentRenderer.SizeOf(session.Document);
        widthBox.Text = width.ToString();
        heightText.Text = string.Format(Strings.FinishHeight, height);
        Offer(scaleBox, Scales, Math.Round(finish.Scale * 100));
        Offer(borderBox, Borders, finish.Border);
        borderColors.IsEnabled = finish.Border > 0;
        foreach (ToggleButton swatch in borderColors.Children) swatch.IsChecked = finish.Border > 0 && (Tint)swatch.Tag! == finish.Color;
        frameShadowBox.IsChecked = finish.Shadow;
    }

    /// <summary>Une valeur obtenue par une poignée s'ajoute à la liste, sinon rien n'y serait choisi.</summary>
    static void Offer(ComboBox box, double[] usual, double value)
    {
        if (box.SelectedItem is double now && now == value) return;
        box.ItemsSource = usual.Contains(value) ? usual : usual.Append(value).Order().ToArray();
        box.SelectedItem = value;
    }

    readonly Button filmButton = new();
    /// <summary>Filmer, ou arrêter la vidéo en cours.</summary>
    internal void FollowFilm()
    {
        string name = App.IsFilming ? Strings.ModeFilmStop : Strings.ModeFilm;
        filmButton.Content = Ui.Row(8, new Panel { Children = { Ui.Icon("M1.5 8 A6.5 6.5 0 1 0 14.5 8 A6.5 6.5 0 1 0 1.5 8 Z"), Ui.Icon(App.IsFilming ? "M5 5 H11 V11 H5 Z" : "M4.5 8 A3.5 3.5 0 1 0 11.5 8 A3.5 3.5 0 1 0 4.5 8 Z", 0, filled: true) } }, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(filmButton, name);
        ToolTip.SetTip(filmButton, App.IsFilming ? null : Strings.ModeFilmTip);
    }
}
