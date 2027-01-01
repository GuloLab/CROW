using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Library;
using Crow.Resources;
using Crow.Shell;
#if WINDOWS
using Button = System.Windows.Controls.Button;
#else
using Button = Avalonia.Controls.Button;
#endif

namespace Crow.Write;

/// <summary>Ce que l'éditeur décide sans toucher à un bouton : le même code sert à la fenêtre de Windows et à celle d'Avalonia (src/Crow.Desktop).</summary>
sealed partial class EditorWindow
{
    internal const double HandleReach = 8; // rayon de prise d'une poignée, à l'écran
    static readonly double[] Thicknesses = [2, 4, 6, 8, 12, 16, 24]; // paires : un bord posé sur un pixel entier reste net
    static readonly double[] Strengths = [4, 8, 12, 16, 24, 32, 48];
    static readonly double[] TextSizes = [12, 16, 20, 24, 32, 40, 48, 64, 96, 128];
    static readonly double[] Darkness = [30, 45, 60, 75, 90], Zooms = [1.5, 2, 3, 4, 6], Borders = [0, 1, 2, 4, 8, 16, 32], Scales = [25, 50, 75, 100, 150, 200];
    static readonly (string Name, Color Color)[] Choices = // une rangée vive, une rangée claire
    [
        (Strings.ColorInk, Color.FromRgb(0x15, 0x18, 0x1E)), (Strings.ColorGray, Color.FromRgb(0x80, 0x88, 0x94)), (Strings.ColorRed, Color.FromRgb(0xE5, 0x39, 0x35)), (Strings.ColorOrange, Color.FromRgb(0xF2, 0x71, 0x1C)),
        (Strings.ColorAmber, Color.FromRgb(0xFF, 0xB0, 0x00)), (Strings.ColorGreen, Color.FromRgb(0x2E, 0x9E, 0x44)), (Strings.ColorBlue, Color.FromRgb(0x1E, 0x73, 0xE8)), (Strings.ColorPurple, Color.FromRgb(0x8E, 0x44, 0xC9)),
        (Strings.ColorWhite, Colors.White), (Strings.ColorLightGray, Color.FromRgb(0xC9, 0xCE, 0xD6)), (Strings.ColorLightRed, Color.FromRgb(0xF7, 0xB4, 0xB4)), (Strings.ColorLightOrange, Color.FromRgb(0xFF, 0xD3, 0xA6)),
        (Strings.ColorLightAmber, Color.FromRgb(0xFF, 0xE9, 0xA8)), (Strings.ColorLightGreen, Color.FromRgb(0xB5, 0xE3, 0xC1)), (Strings.ColorLightBlue, Color.FromRgb(0xB7, 0xD4, 0xFB)), (Strings.ColorLightPurple, Color.FromRgb(0xDC, 0xC3, 0xF3)),
    ];
    static readonly int[] BorderChoices = [0, 1, 8, 4, 2, 6]; // couleurs du cadre de l'image, dans Choices
    static readonly string[] ToolNames = [Strings.ToolSelect, Strings.ToolArrow, Strings.ToolLine, Strings.ToolRectangle, Strings.ToolEllipse, Strings.ToolText, Strings.ToolStep, Strings.ToolPen, Strings.ToolHighlighter, Strings.ToolRedact, Strings.ToolEffect, Strings.ToolCrop,
        Strings.ToolDoubleArrow, Strings.ToolRoundedRectangle, Strings.ToolTriangle, Strings.ToolDiamond, Strings.ToolHexagon, Strings.ToolStar, Strings.ToolBubble, Strings.ToolOvalBubble, Strings.ToolEraser, Strings.ToolFill, Strings.ToolPiece, Strings.ToolStamp, Strings.ToolLens, Strings.ToolStrip]; // ordre de Tool
    static readonly string[] StampNames = [Strings.StampCheck, Strings.StampCross, Strings.StampWarning, Strings.StampQuestion, Strings.StampInfo, Strings.StampStar, Strings.StampHeart, Strings.StampBolt]; // ordre de StampKind

    BitmapSource source;
    EditorSession session;
    AutoSave autoSave;
    CrowDocument? reported; // document dont parle le message en bas
    CrowDocument? indexed; // tant que ses masques ne changent pas, l'index peut garder son texte ; null : il l'a oublié
    string? wanted; // dernière capture demandée dans l'historique

    public string ProjectPath { get; private set; }
    /// <summary>Sa capture vient d'être supprimée : plus rien à sauvegarder.</summary>
    public bool IsGone { get; private set; }
    /// <summary>Dernière fois qu'elle a pris le clavier : la capture suivante s'ouvre dans la plus récente.</summary>
    public DateTime Used { get; private set; }

    [MemberNotNull(nameof(source), nameof(session), nameof(autoSave), nameof(ProjectPath))]
    void Begin(Project project, string path, Tool tool)
    {
        (source, ProjectPath, IsGone, indexed) = (project.Image, path, false, project.Document);
        static Style Usable(Style s) => s with { Thickness = Math.Clamp(s.Thickness, 1, 100) };
        session = new(project.Document, Usable(App.Settings.Style), App.Settings.TextLook with { Size = Math.Clamp(App.Settings.TextLook.Size, 8, 1000) }, Usable(App.Settings.Highlighter), App.Settings.Mask, App.Settings.EffectLook with { Strength = Math.Clamp(App.Settings.EffectLook.Strength, 2, 200) }, App.Settings.Bubble, App.Settings.Fill) { Tool = tool, Cut = Piece };
        session.SetStamp(App.Settings.Stamp);
        autoSave = new(path, project, () => session.Latest, ok => { if (!ok) Say(session.Document, Strings.AutoSaveFailed); });
        Captures.Current = path;
    }

    /// <summary>Montre une autre capture dans cette fenêtre. Sans effet si l'utilisateur a changé d'avis pendant la lecture.</summary>
    public void Replace(Project project, string path) { if (wanted == path) _ = TryReplace(project, path); }

    /// <summary>Réglages offerts pour l'annotation choisie, sinon pour l'outil.</summary>
    readonly record struct Offered(Tool Kind, bool Bubble, bool Text, bool Effect, bool Crop, bool Stamp, bool Lens, bool Spot, bool Line, bool Fill, bool Colors)
    {
        public bool Thickness => Line || Kind == Tool.Highlighter;
        public bool Dash => Line && !Lens;
        public bool Shadow => Line || Text || Stamp || Kind == Tool.Step;
        public bool Opacity => Line || Text || Stamp || Kind is Tool.Step or Tool.Fill; // un masque est toujours opaque, un surligneur toujours transparent
        public string Header => Text ? Strings.ToolText : Effect ? Strings.EditorEffect : Crop ? Strings.GroupCrop : Stamp ? Strings.ToolStamp : Lens ? Strings.ToolLens : Strings.GroupStyle;
        public string ColorName => Kind == Tool.Text ? Strings.ToolText : Fill && !Bubble ? Strings.EditorOutline : Strings.EditorColor; // celle d'une bulle est aussi celle de son texte
    }

    Offered Offers()
    {
        var kind = session.Selected is { } selected ? KindOf(selected) : session.Tool;
        bool bubble = kind is Tool.Bubble or Tool.OvalBubble, text = bubble || kind == Tool.Text, effect = kind == Tool.Effect, crop = kind == Tool.Crop, bare = session.Selected is Pointer or Picture || kind is Tool.Piece or Tool.Strip, stamp = kind == Tool.Stamp, lens = kind == Tool.Lens, spot = effect && session.EffectLook.Kind == EffectKind.Spotlight;
        bool line = !(bare || text || stamp || kind is Tool.Step or Tool.Highlighter or Tool.Redact or Tool.Effect or Tool.Crop or Tool.Eraser or Tool.Fill), fill = text || (line && kind is not (Tool.Lens or Tool.Arrow or Tool.DoubleArrow or Tool.Line or Tool.Pen));
        return new(kind, bubble, text, effect, crop, stamp, lens, spot, line, fill, !(effect || crop || bare || kind == Tool.Eraser));
    }

    /// <summary>Dessine le document et ce qui est choisi, dont elle rend les cadres.</summary>
    List<Rect> ShowImage()
    {
        var chosen = session.Selection;
        List<Rect> boxes = [.. chosen.Select(a => DocumentRenderer.Outline(a).Bounds).Where(b => !b.IsEmpty)];
        Canvas.Show(session.Shown, source, session.Handles, session.Frame, session.Typing is null && session.Frame is null ? session.Selected : null, chosen.Count > 1 ? boxes : [.. session.Linked.Select(a => DocumentRenderer.Outline(a).Bounds)], session.Marquee, session.Guides);
        return boxes;
    }

    /// <summary>Un masque posé, déplacé ou retiré, un nouveau cadre : ce que l'index sait du texte ne vaut plus, sans attendre l'enregistrement ni la fermeture.</summary>
    void FollowMasks()
    {
        if (indexed is not { } old || session.Document is var now && now == old) return;
        if (now.Crop != old.Crop || now.Source != old.Source || !now.Items.Where(Hides).SequenceEqual(old.Items.Where(Hides))) ForgetText();
    }

    void ForgetText()
    {
        indexed = null;
        App.Index.Forget(ProjectPath);
        App.ReadCaptures(); // efface aussi le cache du disque
    }

    /// <summary>Annotation qui cache l'image sous elle.</summary>
    static bool Hides(Annotation a) => a is Crow.Write.Effect { Kind: not EffectKind.Spotlight } or Patch or Redaction or Picture;

    /// <summary>Purger supprimerait quelque chose.</summary>
    bool CanPurge => session.Document.Crop != session.Document.Whole || session.Document.Source.Cuts is not null || session.Document.Items.Exists(a => a is Redaction);

    Color? Chosen => Filling ? session.Style.Fill : session.Style.Color;
    static double PercentOf(Color c) => Math.Round(c.A / 2.55);

    /// <summary>L'image suit la jauge : le geste entier fera une seule étape d'annulation.</summary>
    void Fade(double percent)
    {
        var (alpha, filling) = ((byte)Math.Round(percent * 2.55), Filling);
        session.SetStyle(s => filling ? s with { Fill = s.Fill is { } f ? Color.FromArgb(alpha, f.R, f.G, f.B) : null } : s with { Color = Color.FromArgb(alpha, s.Color.R, s.Color.G, s.Color.B) }, live: true);
        Refresh();
    }

    void KeepOpacity()
    {
        if (session.Typing is null) session.Commit(); // sans terminer la saisie d'un texte
        Remember();
        Refresh();
    }

    void SetLook(TextLook look)
    {
        session.SetLook(look);
        if (App.Settings.TextLook != session.Look) App.Update(App.Settings with { TextLook = session.Look });
        Refresh();
    }

    void SetEffect(EffectKind kind, double? strength)
    {
        bool other = (kind == EffectKind.Spotlight) != (session.EffectLook.Kind == EffectKind.Spotlight); // l'un en pour cent, l'autre en pixels
        session.SetEffect(new(kind, other ? kind == EffectKind.Spotlight ? 60 : 12 : strength ?? session.EffectLook.Strength));
        if (App.Settings.EffectLook != session.EffectLook) App.Update(App.Settings with { EffectLook = session.EffectLook });
        Refresh();
    }

    void SetStamp(StampKind kind)
    {
        session.SetStamp(kind);
        App.Update(App.Settings with { Stamp = session.StampKind });
        Refresh();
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

    bool picking; // le prochain clic prend une couleur ; l'outil et l'annotation choisis ne changent pas

    void Pick(Point at)
    {
        if (DocumentRenderer.ColorAt(session.Document, source, at) is not { } color) return; // à côté de l'image
        SetPicking(false);
        Paint(color);
        Say(session.Document, string.Format(Strings.PickDone, ColorCode.Of(color)));
        FocusWork();
    }

    void TurnImage(bool flip) { session.TurnImage(flip); Refresh(); if (!flip) Canvas.Fit(); }

    /// <summary>Pixels pour un objet : sans les annotations, mais avec les masques. Le morceau ne doit pas livrer ce qu'ils cachent.</summary>
    byte[] Piece(PixelRect r) => ImageExporter.Png(DocumentRenderer.Flatten(session.Document with { Crop = r, Items = session.Document.Items.FindAll(Hides) }, source));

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

    BitmapSource Flat() { session.Commit(); return DocumentRenderer.Final(session.Document, source); }

    /// <summary>Fond tout ce qui est visible dans une image neuve : un texte sous un masque, un flou ou une annotation hors du cadre ne laissent rien non plus.</summary>
    void Purge()
    {
        session.Commit();
        var image = DocumentRenderer.Flatten(session.Document, source);
        var purged = CrowDocument.Of(image, session.Document.Captured) with { Finish = session.Document.Finish, Tags = session.Document.Tags, Guide = session.Document.Guide };
        if (!autoSave.Replace(purged, image)) { Say(session.Document, Strings.PurgeFailed); return; }
        source = image;
        session.Restart(purged);
        Canvas.Fit();
        Say(purged, Strings.PurgeDone);
        ForgetText();
        FocusWork();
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
        Refresh();
        ForgetText();
        FocusWork();
    }

    static readonly string[] SensitiveNames = [Strings.SensitiveEmail, Strings.SensitivePhone, Strings.SensitiveCard, Strings.SensitiveIban, Strings.SensitiveSocial, Strings.SensitiveAddress, Strings.SensitiveSecret]; // ordre de SensitiveKind

    /// <summary>Cherche les données sensibles de l'image et les cache ; à l'utilisateur de retirer un masque de trop (WRT-24).</summary>
    async void Suggest(Button button)
    {
        session.Commit();
        var (asked, document) = (session, session.Document);
        var seen = DocumentRenderer.Flatten(document with { Crop = document.Whole }, source); // le hors-cadre aussi ; ce qui est déjà masqué n'est plus lu
        Say(document, Strings.SuggestReading);
        button.IsEnabled = false;
        List<List<TextWord>>? lines = null;
        try { lines = await ScreenText.Lines(seen); }
        catch (Exception x) { Log.Error("Données sensibles", x); }
        button.IsEnabled = true;
        if (asked != session || IsGone) return; // une autre capture est ouverte depuis
        if (lines is null) { Say(session.Document, ScreenText.Missing); return; }
        if (session.Latest.Source != document.Source) { Suggest(button); return; } // tournée, rognée ou reprise depuis : les masques tomberaient à côté
        var found = SensitiveText.Find(lines);
        session.Mask(found.Select(f => f.Place));
        Say(session.Document, found.Count == 0 ? Strings.SuggestNone : string.Format(Strings.SuggestDone, string.Join(", ", found.GroupBy(f => f.Kind).OrderBy(g => g.Key).Select(g => $"{SensitiveNames[(int)g.Key]} ({g.Count()})"))));
        Refresh();
        FocusWork();
    }

    internal CrowDocument Document => session.Latest;

    /// <summary>Change ce qui accompagne l'image : étiquettes, place dans un guide.</summary>
    internal void Note(Func<CrowDocument, CrowDocument> change) { session.Note(change); Refresh(); autoSave.Changed(); }

    /// <summary>Enregistre tout de suite. Faux si le fichier n'est pas à jour : ses derniers masques y manquent peut-être.</summary>
    public bool Rescue() => autoSave.SaveNow();

    void Write(CrowDocument document, BitmapSource image, string path)
    {
        int quality = App.Settings.JpegQuality;
        _ = Save();

        async Task Save()
        {
            try
            {
                await Task.Run(() => ImageExporter.Write(path, ImageExporter.For(path, image, quality)));
                Say(document, string.Format(Strings.EditorSaved, Path.GetFileName(path)));
            }
            catch (InvalidDataException e) { Log.Error("Enregistrement de l'image", e); Say(document, Strings.EditorSaveTooBig); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Enregistrement de l'image", e); Say(document, Strings.EditorSaveFailed); }
        }
    }

    /// <summary>Annonce l'annotation choisie au clavier, et l'amène à l'écran si le zoom la laisse dehors.</summary>
    void Reveal()
    {
        if (session.Selection is { Count: > 1 } several) Say(session.Document, string.Format(Strings.SelectionCount, several.Count));
        if (session.Selected is not { } item) return;
        Say(session.Document, string.Format(Strings.EditorSelected, NameOf(item), session.Document.Items.IndexOf(item) + 1, session.Document.Items.Count));
        var bounds = DocumentRenderer.Outline(item).Bounds;
        var at = Canvas.FromImage(bounds.TopLeft + (bounds.BottomRight - bounds.TopLeft) / 2);
        if (!new Rect(0, 0, Middle.X * 2, Middle.Y * 2).Contains(at)) Canvas.Pan(Middle - at);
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

    /// <summary>Annotation dite en quelques mots.</summary>
    string NameOf(Annotation a) => a switch
    {
        TextNote t when t.Text.Trim() is { Length: > 0 } text => text.ReplaceLineEndings(" ") is var one && one.Length > 40 ? one[..40] + "…" : one,
        Step s => $"{Strings.ToolStep} {session.Document.NumberOf(s)}",
        Crow.Write.Effect e => e.Kind switch { EffectKind.Blur => Strings.EffectBlur, EffectKind.Pixelate => Strings.EffectPixelate, _ => Strings.EffectSpotlight },
        Stamp s => StampNames[(int)s.Kind],
        Pointer => Strings.Pointer,
        Picture => Strings.Picture,
        _ => ToolNames[(int)KindOf(a)].Split(',')[0], // sans la mise en garde
    };

    void Finish(Func<Finish, Finish> change) { session.SetFinish(change(session.Document.Finish ?? Crow.Write.Finish.None)); Refresh(); }

    /// <summary>Faux si ce n'est pas une largeur, ou si c'est déjà la sienne.</summary>
    bool SetWidth(string text)
    {
        if (!int.TryParse(text, out int width) || width <= 0 || width == DocumentRenderer.SizeOf(session.Document).Width) return false;
        Finish(f => f with { Scale = Usable((double)width / (session.Document.Crop.Width + 2 * f.Margin)) });
        return true;
    }

    /// <summary>Échelle que la mémoire supporte.</summary>
    double Usable(double scale)
    {
        double pixels = (double)session.Document.Crop.Width * session.Document.Crop.Height;
        return Math.Clamp(scale, Crow.Write.Finish.MinScale, Math.Min(Crow.Write.Finish.MaxScale, Math.Max(1, Math.Sqrt(CrowFile.MaxPixels / 2 / pixels))));
    }

    static void KeepTheme()
    {
        int n = 1;
        while (App.Settings.Themes.Exists(t => t.Name == string.Format(Strings.ThemeMine, n))) n++;
        var (s, bubble) = (App.Settings.Style, App.Settings.Bubble);
        App.Update(App.Settings with { Themes = [.. App.Settings.Themes, new(string.Format(Strings.ThemeMine, n), DocumentRenderer.Opaque(s.Color), DocumentRenderer.Opaque(s.Fill ?? bubble.Fill ?? Colors.White), DocumentRenderer.Opaque(bubble.Color), DocumentRenderer.Opaque(App.Settings.Highlighter.Color), s.Thickness, s.Shadow, App.Settings.TextLook.Font)] });
    }

    void ApplyTheme(StyleTheme theme)
    {
        session.Apply(theme);
        var s = App.Settings;
        App.Update(s with { TextLook = s.TextLook with { Font = theme.Font }, Style = theme.OnShapes(s.Style), Bubble = theme.OnBubbles(s.Bubble), Highlighter = s.Highlighter with { Color = theme.Accent } }); // aussi pour les prochaines captures
        Say(session.Document, string.Format(Strings.ThemeDone, theme.Name));
    }
}
