using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Crow.Library;
using Crow.Resources;
using Crow.Shell;
using Spot = System.Windows.Point;
using Shift = System.Windows.Vector;
using Tint = System.Windows.Media.Color;

namespace Crow.Write;

/// <summary>Éditeur d'une capture, en Avalonia. Les gestes sont dans <see cref="EditorSession"/>, les décisions dans EditorWindow.Logic.cs ; ici, la souris, le clavier et les boutons.</summary>
sealed partial class EditorWindow : Window
{
    /// <summary>Outils dans l'ordre de leur groupe, avec leur touche.</summary>
    static readonly (Tool Tool, string Icon, Key? Key, string? Hint)[] Tools =
    [
        (Tool.Crop, "M4 1 V12 H15 M1 4 H12 V15", Key.C, null),
        (Tool.Piece, "M2 5 V2 H5 M7 2 H9 M11 2 H14 V5 M14 7 V9 M14 11 V14 H11 M9 14 H7 M5 14 H2 V11 M2 9 V7", Key.O, Strings.PieceHint),
        (Tool.Strip, "M2 2 H14 V5 L11.5 6.5 L9 5 L6.5 6.5 L4 5 L2 6 Z M2 14 V10 L4 9 L6.5 10.5 L9 9 L11.5 10.5 L14 9 V14 Z", Key.X, Strings.StripHint),
        (Tool.Select, "M3 1 L3 13 L6.2 10 L8.5 15 L10.5 14 L8.3 9.3 L12.5 9 Z", Key.S, Strings.EditorKeys),
        (Tool.Pen, "M1.5 12 C3 4 6 2.5 7 5 S4 12.5 7 12.5 S10 6 12 6.5 S12 11 14.5 10", Key.D, null),
        (Tool.Highlighter, "M5 8.5 L11 2 L14 5 L7.5 11 Z M5 8.5 L3.5 11.5 L4.5 12.5 L7.5 11 M1.5 15 H14.5", Key.H, null),
        (Tool.Eraser, "M6 13.5 L2 9.5 L9.5 2 L14 6.5 L7 13.5 Z M5.2 6.3 L9.8 10.8 M6 13.5 H14", Key.G, Strings.EraserHint),
        (Tool.Fill, "M7 2 L13 8 L7.5 13.5 L1.5 7.5 Z M7 2 L4.8 -0.2 M1.8 7.8 H12.7 M14.2 10.5 C13.2 12 13 12.6 13 13.3 A1.2 1.2 0 0 0 15.4 13.3 C15.4 12.6 15.2 12 14.2 10.5 Z", Key.V, Strings.FillHint),
        (Tool.Text, "M2.5 4.5 V2.5 H13.5 V4.5 M8 2.5 V13.5 M5.5 13.5 H10.5", Key.T, null),
        (Tool.Step, "M1 8 A7 7 0 1 0 15 8 A7 7 0 1 0 1 8 Z M6.3 6 L8.5 4.5 V11.5", Key.N, null),
        (Tool.Redact, "M1.5 4.5 H14.5 V11.5 H1.5 Z", Key.M, null),
        (Tool.Effect, "M2 2 H14 V14 H2 Z M6 2 V14 M10 2 V14 M2 6 H14 M2 10 H14", Key.P, null),
        (Tool.Stamp, "M6 8 C6 6.5 5 5.8 5 4 A3 3 0 0 1 11 4 C11 5.8 10 6.5 10 8 H13.5 V11.5 H2.5 V8 Z M2.5 14.5 H13.5", Key.K, null),
        (Tool.Lens, "M1.5 6.5 A5 5 0 1 0 11.5 6.5 A5 5 0 1 0 1.5 6.5 Z M10.2 10.2 L14.5 14.5 M4 6.5 H9 M6.5 4 V9", Key.Z, Strings.LensHint),
        (Tool.Line, "M2 14 L14 2", Key.L, null),
        (Tool.Arrow, "M2 14 L14 2 M7 2 L14 2 L14 9", Key.F, null),
        (Tool.DoubleArrow, "M2.5 13.5 L13.5 2.5 M8 2.5 H13.5 V8 M2.5 8 V13.5 H8", null, null),
        (Tool.Rectangle, "M1.5 3.5 H14.5 V12.5 H1.5 Z", Key.R, null),
        (Tool.RoundedRectangle, "M5 3.5 H11 A3.5 3.5 0 0 1 14.5 7 V9 A3.5 3.5 0 0 1 11 12.5 H5 A3.5 3.5 0 0 1 1.5 9 V7 A3.5 3.5 0 0 1 5 3.5 Z", null, null),
        (Tool.Ellipse, "M1 8 A7 5 0 1 0 15 8 A7 5 0 1 0 1 8 Z", Key.E, null),
        (Tool.Triangle, "M8 2 L14.5 13.5 H1.5 Z", null, null),
        (Tool.Diamond, "M8 1 L15 8 L8 15 L1 8 Z", null, null),
        (Tool.Hexagon, "M4.5 2 H11.5 L15 8 L11.5 14 H4.5 L1 8 Z", null, null),
        (Tool.Star, "M8 1 L10 6 L15.3 6.3 L11.2 9.6 L12.6 14.8 L8 11.9 L3.4 14.8 L4.8 9.6 L0.7 6.3 L6 6 Z", null, null),
        (Tool.Bubble, "M1.5 2 H14.5 V11 H8 L4 14.5 V11 H1.5 Z", Key.B, Strings.BubbleHint),
        (Tool.OvalBubble, "M5.2 11.1 A7 4.8 0 1 1 8.6 11.6 L4 14.8 Z", null, Strings.BubbleHint),
    ];

    internal readonly EditorCanvas Canvas = new();
    internal readonly HistoryView Captures = new(days: false) { Height = 138 };
    internal readonly TextBox TextEditor = new() { IsVisible = false, AcceptsReturn = true, Padding = new(0), MinWidth = 0, MinHeight = 0 };
    readonly Dictionary<Tool, ToggleButton> tools = [];
    readonly ToolGroup imageGroup, toolsGroup, shapesGroup, styleGroup, colorsGroup, arrangeGroup;
    bool showing; // l'interface suit le document : ses propres changements ne sont pas des choix de l'utilisateur
    bool pressing; // un geste est en cours sur l'image
    bool entered; // Entrée est tenue : Avalonia ne dit pas qu'une touche se répète
    bool leaving; // la capture est enregistrée, ou l'utilisateur accepte de la perdre

    public EditorWindow(Project project, string path)
    {
        (Title, MinWidth, MinHeight, WindowStartupLocation) = (Strings.EditorTitle, 640, 480, WindowStartupLocation.CenterScreen);
        Begin(project, path, Tool.Arrow);

        foreach (var (tool, icon, key, hint) in Tools) tools[tool] = Ui.Toggle(icon, ToolNames[(int)tool], () => Do(() => session.Tool = tool), key?.ToString(), hint, filled: tool == Tool.Redact);
        imageGroup = new(Strings.GroupImage, "M4 1 V12 H15 M1 4 H12 V15", 1, Cells(5, [.. Tools[..3].Select(t => tools[t.Tool]), pictureButton, renewButton, turnButton, flipButton, pasteButton, suggestButton, finishButton]));
        toolsGroup = new(Strings.GroupTools, Tools[3].Icon, 6, Cells(6, [.. Tools[3..14].Select(t => tools[t.Tool]), pickButton]));
        shapesGroup = new(Strings.GroupShapes, "M1.5 3.5 H14.5 V12.5 H1.5 Z", 3, Cells(6, [.. Tools[14..].Select(t => tools[t.Tool])]));
        styleGroup = new(Strings.GroupStyle, "M2 3H14M2 7.5H14M2 8.5H14M2 12.5H14M2 13.5H14M2 14.5H14", 5, StylePanel());
        colorsGroup = new(Strings.GroupColors, "M8 2 A6 6 0 1 0 8 14 A6 6 0 1 0 8 2 Z M8 2 V14 M2 8 H14", 4, ColorsPanel());
        arrangeGroup = new(Strings.GroupArrange, "M2 2 H10 V10 H2 Z M6 10 V14 H14 V6 H10", 2, Cells(4, [frontButton, backButton, alignButton, groupButton, connectButton, duplicateButton, deleteButton, layersButton]));
        Prepare();
        Content = Arranged();

        Canvas.PointerPressed += OnPress;
        Canvas.PointerMoved += OnMove;
        Canvas.PointerExited += (_, _) => { pointerPanel.Opacity = 0; if (picking) Refresh(); }; // la couleur montrée n'est pas encore prise
        Canvas.PointerReleased += (_, _) => EndPress();
        Canvas.PointerCaptureLost += (_, _) => EndPress(); // aussi quand une autre fenêtre prend la souris
        Canvas.ViewChanged += () => { actualButton.Content = Canvas.Zoom.ToString("P0"); ShowZoom(); ShowTextEditor(); };
        Canvas.KeyDown += OnCanvasKey;
        Canvas.KeyUp += (_, e) => { if (Direction(e.Key) != default && session.Tool != Tool.Crop) { session.Commit(); Refresh(); } };
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Enter) entered = false; }, RoutingStrategies.Tunnel); // où que soit passé le clavier
        Deactivated += (_, _) => entered = false;
        TextEditor.TextChanged += (_, _) => OnTyped();
        Captures.Opened += Open;
        Captures.Reported += text => Say(session.Document, text);
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) => e.DragEffects = Given(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, (_, e) => AddPictures(Given(e)));
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Bubble);
        SizeChanged += (_, _) => pointerPanel.IsVisible = selectionPanel.IsVisible = zoomSlider.IsVisible = Bounds.Width >= 1000; // la place va aux messages
        Opened += (_, _) => { SizeToImage(); Canvas.Focus(); };
        Activated += (_, _) => Used = DateTime.Now;
        ShowHistory(App.Settings.ShowHistory);
        ShowLayers(App.Settings.ShowLayers);
        Refresh();
    }

    /// <summary>Image à 100 % si l'écran le permet.</summary>
    void SizeToImage()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        double scale = screen.Scaling, width = screen.WorkingArea.Width / scale * 0.9, height = screen.WorkingArea.Height / scale * 0.9;
        Width = Math.Min(Math.Max(session.Document.Source.Width / scale + 48, 1600), width);
        Height = Math.Min(Math.Max(session.Document.Source.Height / scale + (App.Settings.ShowHistory ? 460 : 280), 560), height);
        if (Screens.ScreenFromWindow(this) is { } on) Position = new(on.WorkingArea.X + (int)(on.WorkingArea.Width - Width * scale) / 2, on.WorkingArea.Y + (int)(on.WorkingArea.Height - Height * scale) / 2);
    }

    double Reach => Canvas.ImageLength(HandleReach);
    Spot Middle => new(Canvas.Bounds.Width / 2, Canvas.Bounds.Height / 2);
    Spot At(PointerEventArgs e) => Canvas.ToImage(e.GetPosition(Canvas).Core());
    static bool Has(KeyModifiers keys, KeyModifiers one) => (keys & one) != 0;

    void OnPress(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Canvas).Properties.IsLeftButtonPressed) return;
        var at = At(e);
        e.Handled = true;
        if (picking) { Pick(at); return; }
        if (session.Typing is not null) session.Commit(); // cliquer ailleurs termine la saisie, rien de plus
        else if (e.ClickCount == 2 && session.Tool != Tool.Crop && session.Document.Hit(at, Reach) is TextNote note) session.Type(note);
        else if (session.Tool == Tool.Fill) session.FillAt(at, Reach, style => PatchMask.Around(DocumentRenderer.Oriented(source, session.Document.Source), at, style));
        else { pressing = true; session.Magnetic = !Has(e.KeyModifiers, KeyModifiers.Control); session.Press(at, Reach, add: Has(e.KeyModifiers, KeyModifiers.Shift | KeyModifiers.Control)); }
        Refresh();
        if (session.Typing is null) Canvas.Focus();
    }

    void OnMove(object? sender, PointerEventArgs e)
    {
        var at = At(e);
        if (pressing)
        {
            session.Magnetic = !Has(e.KeyModifiers, KeyModifiers.Control);
            session.MoveTo(at, Has(e.KeyModifiers, KeyModifiers.Shift), e.GetIntermediatePoints(Canvas).Select(p => Canvas.ToImage(p.Position.Core())));
            Refresh();
        }
        else ShowCursor(at);
        pointerPanel.Opacity = 1;
        pointerText.Text = string.Format(Strings.PointerAt, Math.Floor(at.X - session.Shown.Crop.X), Math.Floor(at.Y - session.Shown.Crop.Y));
        if (!picking || DocumentRenderer.ColorAt(session.Document, source, at) is not { } color) return;
        message.Text = string.Format(Strings.PickDone, ColorCode.Of(color));
        (Filling ? fillLook : colorLook).Background = Ui.Brush(color);
    }

    void EndPress()
    {
        if (!pressing) return;
        pressing = false;
        session.Release();
        Refresh();
    }

    static readonly Dictionary<StandardCursorType, Cursor> cursors = [];
    void ShowCursor(Spot at)
    {
        var type = picking || session.Tool is Tool.Eraser or Tool.Fill ? StandardCursorType.Cross : session.OnKnob(at, Reach) || session.HandleAt(at, Reach) >= 0 ? StandardCursorType.Hand : session.FrameMoves(at) || session.Selection.Any(a => a.Touches(at, Reach)) ? StandardCursorType.SizeAll : session.Tool == Tool.Text ? StandardCursorType.Ibeam : session.Tool != Tool.Select ? StandardCursorType.Cross : session.Document.Hit(at, Reach) is not null ? StandardCursorType.SizeAll : StandardCursorType.Arrow;
        if (!cursors.TryGetValue(type, out var cursor)) cursors[type] = cursor = new(type);
        Canvas.Cursor = cursor;
    }

    void Open(string path)
    {
        wanted = path;
        if (path == ProjectPath && !IsGone) FocusWork();
        else App.OpenProject(path, this);
    }

    /// <summary>Faux si l'utilisateur préfère garder la capture ouverte, qui n'a pas pu être enregistrée.</summary>
    internal async Task<bool> TryReplace(Project project, string path)
    {
        if (!await Leave()) return false;
        wanted = path; // une lecture en cours ne la remplacera pas
        autoSave.Release();
        Begin(project, path, session.Tool is Tool.Crop ? Tool.Arrow : session.Tool);
        Canvas.Fit();
        Refresh();
        Canvas.Focus();
        App.ReadCaptures();
        return true;
    }

    /// <summary>La capture n'existe plus : passe à sa voisine de l'historique, ou se ferme.</summary>
    public void Vanish()
    {
        IsGone = true;
        autoSave.Release();
        if (Captures.Neighbour(ProjectPath) is { } next) Open(next); else Close();
    }

    /// <summary>Enregistre avant de quitter la capture. Faux si l'utilisateur préfère rester.</summary>
    async Task<bool> Leave()
    {
        if (IsGone) return true;
        session.Commit();
        return autoSave.SaveNow() || await Ui.Ask(this, Title!, Strings.CloseUnsaved);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (leaving || IsGone) return;
        session.Commit();
        if (autoSave.SaveNow()) return;
        e.Cancel = true; // la question ne peut pas attendre ici sa réponse
        _ = TryClose();
    }

    /// <summary>Faux si l'utilisateur préfère garder cette capture, qui n'a pas pu être enregistrée.</summary>
    internal async Task<bool> TryClose()
    {
        if (!await Leave()) return false;
        leaving = true;
        Close();
        return true;
    }

    protected override void OnClosed(EventArgs e)
    {
        wanted = null;
        autoSave.Release();
        base.OnClosed(e);
        App.ReadCaptures(); // ce qui vient d'être masqué sort de l'index
    }

    void ToggleHistory()
    {
        App.Update(App.Settings with { ShowHistory = !App.Settings.ShowHistory });
        ShowHistory(App.Settings.ShowHistory);
    }
    void ShowHistory(bool shown) => (historyPanel.IsVisible, Captures.IsVisible, historyButton.IsVisible) = (shown, shown, !shown);

    void Do(Action action)
    {
        CloseMenus();
        if (picking) SetPicking(false);
        action();
        Refresh();
        FocusWork();
    }
    void FocusWork() { if (session.Typing is null) Canvas.Focus(); else TextEditor.Focus(); }

    void SetPicking(bool on)
    {
        pickButton.IsChecked = picking = on;
        Say(session.Document, on ? Strings.PickNow : "");
    }

    void Say(CrowDocument about, string text)
    {
        reported = about;
        message.Text = text;
        ToolTip.SetTip(message, text == "" ? null : text); // coupé dans une fenêtre étroite
        Refresh(); // l'efface si le document a changé entre-temps
    }

    async void Copy()
    {
        var image = Flat();
        var document = session.Document;
        Say(document, await App.Copy(this, image) ? Strings.EditorCopied : Strings.ClipboardBusyText);
    }

    void Pin() => App.Pin(Flat(), ProjectPath);

    async void Paste()
    {
        try
        {
            if (await Clipboard!.TryGetFilesAsync() is { } files && files.Select(f => f.TryGetLocalPath()).OfType<string>().Where(PictureImport.IsPicture).ToList() is { Count: > 0 } paths) { AddPictures(paths); return; }
            var bitmap = await Clipboard!.TryGetBitmapAsync();
            if (bitmap is null) { Say(session.Document, Strings.PictureNone); return; }
            var png = new MemoryStream();
            bitmap.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            png.Position = 0;
            AddPicture(() => ImageExporter.Png(PictureImport.Read(png)));
        }
        catch (Exception e) { Log.Error("Image collée", e); Say(session.Document, Strings.ClipboardBusyText); }
    }

    async void PickPictures()
    {
        var found = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [new(Strings.PictureFilter) { Patterns = [.. PictureImport.Extensions.Select(x => "*" + x)] }] });
        AddPictures(found.Select(f => f.TryGetLocalPath()).OfType<string>());
        FocusWork();
    }

    string[] Given(DragEventArgs e) => giving ? [] : [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(PictureImport.IsPicture)];
    bool giving; // l'image de cette fenêtre, glissée vers une autre application, ne s'ajoute pas à elle-même

    async void Give(PointerPressedEventArgs e)
    {
        giving = true;
        try { await App.Drag(e, this, Flat(), session.Document.Captured); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Error("Glisser-déposer", x); Say(session.Document, Strings.EditorSaveFailed); }
        finally { giving = false; }
        Refresh();
    }

    static string lastFormat = ImageExporter.Formats[0]; // comme la dernière fois
    async void Save()
    {
        var image = Flat();
        var document = session.Document;
        string[] parts = Strings.EditorSaveFilter.Split('|'); // nom, motifs, nom, motifs… dans l'ordre de Formats
        var types = parts.Chunk(2).Select(p => new FilePickerFileType(p[0]) { Patterns = p[1].Split(';') }).ToList();
        var file = await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = ImageExporter.FileName(document.Captured) + lastFormat, DefaultExtension = lastFormat[1..], FileTypeChoices = types, SuggestedFileType = types[Math.Max(0, Array.IndexOf(ImageExporter.Formats, lastFormat))] });
        if (file?.TryGetLocalPath() is not { } path) return;
        if (!ImageExporter.IsSupported(path)) { await Ui.Ask(this, Strings.EditorSave, Strings.EditorSaveFormat, question: false); return; }
        lastFormat = ImageExporter.IsJpeg(path) ? ".jpg" : System.IO.Path.GetExtension(path).ToLowerInvariant();
        Write(document, image, path);
    }

    async void AskPurge() { if (await Ui.Ask(this, Strings.Purge, Strings.PurgeConfirm)) Purge(); }

    /// <summary>Place la zone de saisie exactement là où le texte sera dessiné.</summary>
    void ShowTextEditor()
    {
        if (session.Typing is not { } note) { TextEditor.IsVisible = false; return; }
        double scale = 1 / Canvas.ImageLength(1);
        var at = Canvas.FromImage(note.At);
        Avalonia.Controls.Canvas.SetLeft(TextEditor, at.X);
        Avalonia.Controls.Canvas.SetTop(TextEditor, at.Y);
        TextEditor.Tag = new Thickness(-DocumentRenderer.PaddingOf(note) * scale);
        bool own = note.Font == DocumentRenderer.DefaultFont && !DocumentRenderer.InstalledFonts.ContainsKey(note.Font); // remplacée, comme sur l'image
        TextEditor.FontFamily = new(own ? "avares://Crow.Desktop/Fonts#Selawik" : note.Font);
        TextEditor.FontSize = note.Size * scale;
        TextEditor.LineHeight = own ? note.Size * scale * 1.3301 : double.NaN;
        (TextEditor.FontWeight, TextEditor.FontStyle) = (note.Bold ? FontWeight.Bold : FontWeight.Normal, note.Italic ? FontStyle.Italic : FontStyle.Normal);
        TextEditor.TextAlignment = note.Align switch { TextAlign.Center => TextAlignment.Center, TextAlign.Right => TextAlignment.Right, _ => TextAlignment.Left };
        bool drawn = note.Balloon is not null; // la surface montre déjà la bulle et son texte : ici, seulement le curseur
        TextEditor.Background = !drawn && note.Style.Fill is { } fill ? Ui.Brush(fill) : Brushes.Transparent;
        TextEditor.CaretBrush = Ui.Brush(DocumentRenderer.InkOf(note.Style));
        TextEditor.Foreground = drawn ? Brushes.Transparent : TextEditor.CaretBrush;
        if (TextEditor.IsVisible) return;
        TextEditor.Text = note.Text;
        TextEditor.IsVisible = true;
        TextEditor.CaretIndex = note.Text.Length;
        TextEditor.Focus();
        Dispatcher.UIThread.Post(() => { if (session.Typing is not null) TextEditor.Focus(); }); // après le clic qui l'a ouverte
    }

    void OnTyped()
    {
        if (!TextEditor.IsVisible) return;
        session.SetText(TextEditor.Text ?? "");
        if (session.Typing?.Balloon is not null) Canvas.Show(session.Shown, source);
        autoSave.Changed();
    }

    static Shift Direction(Key key) => key switch { Key.Left => new(-1, 0), Key.Right => new(1, 0), Key.Up => new(0, -1), Key.Down => new(0, 1), _ => default };

    // Sur l'image seulement : ailleurs, les flèches passent d'un bouton à l'autre.
    void OnCanvasKey(object? sender, KeyEventArgs e)
    {
        bool shift = e.KeyModifiers == KeyModifiers.Shift || e.KeyModifiers == (KeyModifiers.Shift | KeyModifiers.Control), grow = Has(e.KeyModifiers, KeyModifiers.Control);
        e.Handled = true;
        bool again = e.Key == Key.Enter && entered;
        entered |= e.Key == Key.Enter;
        if (e.Key == Key.Enter && session.Tool == Tool.Crop) ApplyCrop();
        else if (e.Key is Key.Enter or Key.F2 && session.Selected is TextNote note) session.Type(note);
        else if (e.Key == Key.Enter) { if (!again) session.Place(Canvas.ToImage(Middle), Canvas.ImageLength(160)); }
        else if (e.Key is Key.PageDown or Key.PageUp && e.KeyModifiers == KeyModifiers.Control) session.Reorder(front: e.Key == Key.PageUp);
        else if (e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.Alt) session.Turn(e.Key == Key.Left ? -15 : 15);
        else if (e.Key is Key.PageDown or Key.PageUp) { session.SelectNext(e.Key == Key.PageDown ? 1 : -1); Reveal(); }
        else if (Direction(e.Key) is { Length: > 0 } step && (e.KeyModifiers & ~(KeyModifiers.Shift | KeyModifiers.Control)) == 0)
        {
            if (session.Selection.Count == 0 && session.Frame is null) { if (!grow) Canvas.Pan(step * -48); } // rien à déplacer : l'image elle-même
            else if (grow) session.Grow(step * (shift ? 10 : 1));
            else session.Nudge(step * (shift ? 10 : 1));
        }
        else { e.Handled = false; return; }
        Refresh();
    }
    void ApplyCrop() => session.Tool = Tool.Select; // quitter l'outil valide le cadre
    void Zoom(double zoom) => Canvas.SetZoom(zoom, Middle);

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Source is ComboBox or ComboBoxItem || (e.Source is TextBox box && box != TextEditor)) return;
        if (picking && e.Key == Key.Escape) { SetPicking(false); e.Handled = true; return; } // avant la saisie d'un texte, qu'Échap terminerait
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.B or Key.I && lookPanel.IsVisible)
        {
            var button = e.Key == Key.B ? boldButton : italicButton;
            button.IsChecked = button.IsChecked != true;
            ApplyLook();
            e.Handled = true;
            return;
        }
        if (TextEditor.IsFocused) // les lettres et les raccourcis vont au texte
        {
            if (e.Key != Key.Escape && (e.Key, e.KeyModifiers) != (Key.Enter, KeyModifiers.Control)) return;
            Do(session.Commit);
            e.Handled = true;
            return;
        }
        bool command = e.KeyModifiers == KeyModifiers.Control, none = e.KeyModifiers == KeyModifiers.None;
        Action? action = e.Key switch
        {
            Key.I when none && pickButton.IsEnabled => () => SetPicking(!picking),
            Key.Z when command => session.Undo,
            Key.Y when command => session.Redo,
            Key.Z when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) => session.Redo,
            Key.D when command => session.Duplicate,
            Key.A when command => session.SelectAll,
            Key.G when command => session.ToggleGroup,
            Key.L when command => session.Connect,
            Key.R when command => () => TurnImage(flip: false),
            Key.V when command => Paste,
            Key.C when command => Copy,
            Key.E when command && App.Freeze is not null => Pin,
            Key.S when command => Save,
            Key.H when command => ToggleHistory,
            Key.D0 or Key.NumPad0 when command => Canvas.Fit,
            Key.D1 or Key.NumPad1 when command => () => Zoom(1),
            Key.OemPlus or Key.Add when command => () => Zoom(Canvas.Zoom * 1.25),
            Key.OemMinus or Key.D6 or Key.Subtract when command => () => Zoom(Canvas.Zoom / 1.25), // D6 : « - » d'un clavier français
            Key.Delete when none => session.Delete,
            Key.Escape when none => session.Cancel,
            _ when none && Tools.FirstOrDefault(t => t.Key == e.Key) is { Key: not null } found => () => { if (picking) SetPicking(false); session.Tool = found.Tool; },
            _ => null,
        };
        if (action is null) return;
        action();
        Refresh();
        e.Handled = true;
    }
}
