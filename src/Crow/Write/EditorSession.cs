using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;
using Crow.Capture;

namespace Crow.Write;

public enum Tool { Select, Arrow, Line, Rectangle, Ellipse, Text, Step, Pen, Highlighter, Redact, Effect, Crop, DoubleArrow, RoundedRectangle, Triangle, Diamond, Hexagon, Star, Bubble, OvalBubble, Eraser, Fill, Piece, Stamp, Lens, Strip }

public enum Edge { Left, Center, Right, Top, Middle, Bottom }

/// <summary>Outils au style distinct : un surligneur est large et clair, un masque est sombre, une bulle a un fond.</summary>
public enum StyleUse { Common, Highlighter, Mask, Bubble, Fill, Stamp }

public sealed record TextLook(string Font, double Size, bool Bold = false, bool Italic = false, TextAlign Align = TextAlign.Left)
{
    public static TextLook Of(TextNote t) => new(t.Font, t.Size, t.Bold, t.Italic, t.Align);
    public TextNote On(TextNote t) => t with { Font = Font, Size = Size, Bold = Bold, Italic = Italic, Align = Align };
}
public sealed record EffectLook(EffectKind Kind, double Strength);

/// <summary>Gestes de l'éditeur, en pixels de l'image. Un geste, de l'appui au relâchement, n'est qu'une étape d'annulation.</summary>
public sealed class EditorSession(CrowDocument start, Style style, TextLook? look = null, Style? marker = null, Style? mask = null, EffectLook? effect = null, Style? bubble = null, Style? fill = null)
{
    readonly History history = new(start);
    CrowDocument? draft { get; set => field = value?.Relinked(); } // geste en cours
    Guid[] selected = [], selectedBefore = []; // en tête, l'annotation désignée ; les autres sont de son groupe ou ajoutées
    Annotation? held; // annotation saisie, dans son état du début du geste
    int handle; // -1 : l'annotation entière
    bool pressed, creating, erasing, boxing, turning;
    double turnedBy; // de la direction de la souris à l'angle de l'annotation
    Point from;
    double tolerance;
    PixelRect? frame, frameBefore; // cadre en cours de réglage, et au début du geste

    public Tool Tool
    {
        get;
        set
        {
            if (pressed || value == field) return;
            Commit();
            field = value;
            if (value != Tool.Select) selected = []; // la barre montre alors les réglages du nouvel outil
        }
    }

    readonly Style[] styles = [style, marker ?? style, mask ?? style, bubble ?? style, fill ?? style, new(ColorOf(StampKind.Check), 0)]; // ordre de StyleUse
    public StyleUse Use => Selected switch
    {
        null => Tool switch { Tool.Highlighter => StyleUse.Highlighter, Tool.Redact => StyleUse.Mask, Tool.Bubble or Tool.OvalBubble => StyleUse.Bubble, Tool.Fill => StyleUse.Fill, Tool.Stamp => StyleUse.Stamp, _ => StyleUse.Common },
        Stroke { Highlighter: true } => StyleUse.Highlighter,
        Redaction => StyleUse.Mask,
        TextNote { Balloon: not null } => StyleUse.Bubble,
        Patch => StyleUse.Fill,
        Stamp => StyleUse.Stamp,
        _ => StyleUse.Common,
    };
    /// <summary>Style de la prochaine annotation ; aussi celui de l'annotation choisie.</summary>
    public Style Style { get => styles[(int)Use]; private set => styles[(int)Use] = value; }
    public TextLook Look { get; private set; } = look ?? new(DocumentRenderer.DefaultFont, 24);
    public EffectLook EffectLook { get; private set; } = effect ?? new(EffectKind.Blur, 12);
    double stepSize = 36, stampSize = 48;
    public StampKind StampKind { get; private set; }
    /// <summary>Grossissement de la prochaine loupe ; aussi celui de la loupe choisie.</summary>
    public double LensZoom { get; private set; } = 2;

    /// <summary>Couleur attendue pour ce signe.</summary>
    internal static Color ColorOf(StampKind kind) => kind switch
    {
        StampKind.Check => Color.FromRgb(0x2E, 0x9E, 0x44), StampKind.Question => Color.FromRgb(0x8E, 0x44, 0xC9), StampKind.Info => Color.FromRgb(0x1E, 0x73, 0xE8),
        StampKind.Warning or StampKind.Star => Color.FromRgb(0xFF, 0xB0, 0x00), StampKind.Bolt => Color.FromRgb(0xF2, 0x71, 0x1C), _ => Color.FromRgb(0xE5, 0x39, 0x35),
    };
    /// <summary>Texte en cours de saisie. Il n'entre dans le document qu'à <see cref="Commit"/> : la saisie entière est une seule étape.</summary>
    public TextNote? Typing { get; private set; }
    public CrowDocument Document => draft ?? history.Current;
    /// <summary>Document à sauvegarder : comme si la saisie d'un texte s'arrêtait maintenant.</summary>
    public CrowDocument Latest
    {
        get
        {
            if (Typing is not { } note) return Document;
            var d = Document;
            int i = d.Items.FindIndex(a => a.Id == note.Id);
            if (string.IsNullOrWhiteSpace(note.Text)) return i < 0 ? d : d with { Items = d.Items.RemoveAt(i) };
            return i < 0 ? d with { Items = d.Items.Add(note) } : d.Items[i] == note ? d : With(note);
        }
    }

    /// <summary>Repart de ce document, sans retour possible.</summary>
    public void Restart(CrowDocument document)
    {
        if (pressed) Cancel(); // le geste portait sur l'ancien
        Commit();
        selected = [];
        history.Add(document);
        history.Clear();
    }

    /// <summary>Cadre à régler, avec l'outil de recadrage. Il n'entre dans le document qu'à <see cref="Commit"/>.</summary>
    public PixelRect? Frame => Tool == Tool.Crop ? frame ?? Document.Crop : null;
    /// <summary>Document à l'écran : l'image entière pendant le recadrage ; le texte en cours de saisie est montré par la zone de saisie, sauf dans une bulle, qui suit la frappe.</summary>
    public CrowDocument Shown
    {
        get
        {
            if (Frame is not null) return Document with { Crop = Document.Whole, Finish = null };
            if (Typing is not { } note) return Document;
            int i = Document.Items.FindIndex(a => a.Id == note.Id);
            return Document with { Items = note.Balloon is null ? i < 0 ? Document.Items : Document.Items.RemoveAt(i) : i < 0 ? Document.Items.Add(note) : Document.Items.SetItem(i, note) };
        }
    }
    /// <summary>Ce qui bouge s'aligne sur ses voisins, et un bout de flèche se relie à la forme qu'il touche.</summary>
    public bool Magnetic { get; set; }
    /// <summary>Alignements trouvés pendant le geste, à montrer.</summary>
    public IReadOnlyList<(Point From, Point To)> Guides { get; private set; } = [];
    /// <summary>Formes auxquelles la flèche choisie est reliée.</summary>
    public IReadOnlyList<Annotation> Linked => Selected is Span { } line && (line.Start ?? line.End) is not null ? [.. Document.Items.Where(a => a.Id == line.Start || a.Id == line.End)] : [];
    /// <summary>Annotations choisies, de la plus basse à la plus haute.</summary>
    public IReadOnlyList<Annotation> Selection => Typing is { } note ? [note] : selected.Length == 0 ? [] : [.. Document.Items.Where(a => a.IsFree && selected.Contains(a.Id))];
    /// <summary>L'annotation choisie, si elle est seule.</summary>
    public Annotation? Selected => Selection is [var only] ? only : null;
    /// <summary>Cadre tracé à la souris pour choisir, ou pour prendre un morceau d'image.</summary>
    public Rect? Marquee { get; private set; }
    /// <summary>Pixels de l'image dans ce cadre, pour l'outil Morceau.</summary>
    public Func<PixelRect, byte[]>? Cut { get; set; }
    public bool CanUndo => history.CanUndo || draft is not null || Typing is not null || (frame is { } f && f != Document.Crop);
    public bool CanRedo => history.CanRedo;

    /// <param name="tolerance">Rayon d'une poignée, en pixels de l'image.</param>
    /// <param name="add">Avec la sélection : ajoute à ce qui est déjà choisi, ou en retire.</param>
    public void Press(Point at, double tolerance, bool add = false)
    {
        if (pressed || Tool == Tool.Fill) return;
        if (Tool == Tool.Crop) { PressFrame(at, tolerance); return; }
        Commit();
        (from, this.tolerance, pressed, creating, frameBefore) = (at, tolerance, true, false, null);
        if (Tool == Tool.Eraser)
        {
            selected = [];
            held = null;
            var top = Document.Hit(at, tolerance);
            erasing = top is null or Stroke; // un objet s'efface d'un clic, seul : glisser n'emporte que des dessins
            if (erasing) Erase([at]);
            else draft = Document with { Items = Document.Items.Remove(top!) };
            return;
        }
        if (Tool is Tool.Pen or Tool.Highlighter) // dessine toujours, même sur une annotation : en écrivant, les traits se croisent
        {
            selected = [];
            held = new Stroke(Tool == Tool.Highlighter, [at]) { Style = Style };
            creating = true;
            draft = Document with { Items = Document.Items.Add(held) };
            return;
        }
        (handle, held) = (-1, null);
        if (Tool is Tool.Piece or Tool.Strip) { Box(); return; }
        if (OnKnob(at, tolerance))
        {
            (turning, held) = (true, Selected!);
            turnedBy = held.Angle - Bearing(held.Center(), at);
            return;
        }
        handle = HandleAt(at, tolerance);
        if (handle < 0 && add && Tool == Tool.Select)
        {
            if (Document.Hit(at, tolerance) is not { } other) { Box(); return; }
            var unit = Unit(other);
            selected = selected.Contains(other.Id) ? [.. selected.Except(unit)] : [.. selected, .. unit];
            pressed = false;
            TakeStyle();
            return;
        }
        // Quel que soit l'outil : on ajuste souvent ce qu'on vient de poser. Mais un texte ou une étape se pose aussi sur une forme choisie.
        var grip = handle >= 0 ? Selected : Selection.LastOrDefault(a => a.Touches(at, tolerance));
        if (handle >= 0 || (grip is not null && Tool switch { Tool.Text or Tool.Bubble or Tool.OvalBubble => grip is TextNote, Tool.Step => grip is Step, Tool.Stamp => grip is Stamp, _ => true })) { held = grip; return; }
        if (Tool is Tool.Text or Tool.Step or Tool.Stamp or Tool.Bubble or Tool.OvalBubble)
        {
            var same = Document.Items.FindLast(a => (Tool == Tool.Step ? a is Step : Tool == Tool.Stamp ? a is Stamp : a is TextNote) && a.IsFree && a.Touches(at, tolerance));
            Select(same);
            held = same;
            if (Tool == Tool.Text || same is not null) return;
            if (Tool is not (Tool.Step or Tool.Stamp)) { held = NewBubble(Rounded(at), new(Look.Size, -3 * Look.Size)); creating = true; return; }
            held = NewMark(Rounded(at));
            creating = true;
            draft = Document with { Items = Document.Items.Add(held) }; // posée dès l'appui, ajustable jusqu'au relâchement
            selected = [held.Id];
            return;
        }
        if (Tool == Tool.Select)
        {
            held = Document.Hit(at, tolerance);
            Select(held);
            if (held is null) Box();
            return;
        }
        var p = Rounded(at);
        selected = []; // le style est celui de l'outil
        held = Drawn(p, p);
        if (held is Span line && line.IsLine()) held = line with { Start = LinkAt(at) };
        (creating, handle) = (true, held.Handles().Count - 1);
    }

    /// <summary>Bande d'un bord à l'autre de l'image visible, en travers du geste.</summary>
    Rect Band(Point at)
    {
        var c = Document.Crop;
        Point a = Rounded(from), b = Rounded(at);
        return Math.Abs(b.Y - a.Y) >= Math.Abs(b.X - a.X) ? Rect.Intersect(new(new Point(c.X, a.Y), new Point(c.Right, b.Y)), new(c.X, c.Y, c.Width, c.Height)) : Rect.Intersect(new(new Point(a.X, c.Y), new Point(b.X, c.Bottom)), new(c.X, c.Y, c.Width, c.Height));
    }

    /// <summary>Retire cette bande de l'image.</summary>
    void TakeStrip(Rect band)
    {
        if (band.IsEmpty) return;
        bool rows = band.Width == Document.Crop.Width;
        history.Add(rows ? Document.Without(true, (int)band.Y, (int)band.Height) : Document.Without(false, (int)band.X, (int)band.Width));
    }

    void Box() => (boxing, selectedBefore) = (true, selected);

    /// <summary>Direction de la souris vue du centre, en degrés ; 0 vers le haut.</summary>
    static double Bearing(Point center, Point at) => Math.Atan2(at.X - center.X, center.Y - at.Y) * 180 / Math.PI;

    public bool OnKnob(Point at, double tolerance) => Typing is null && Frame is null && Selected?.Knob(KnobReach * tolerance, Document.Crop) is { } knob && (at - knob).Length <= tolerance;
    /// <summary>Distance de la poignée de rotation, en rayons de poignée.</summary>
    public const double KnobReach = 3;

    Annotation Drawn(Point p, Point to) => Tool switch
    {
        Tool.Arrow => new Arrow(p, to) { Style = Style },
        Tool.DoubleArrow => new Arrow(p, to, Both: true) { Style = Style },
        Tool.Lens => Lens.Over(p, to, LensZoom, Style with { Fill = null }),
        Tool.Redact => new Redaction(p, to) { Style = Style },
        Tool.Effect => new Effect(EffectLook.Kind, p, to, EffectLook.Strength) { Style = Style },
        _ => new Shape(ShapeOf(Tool) ?? throw new NotSupportedException(), p, to) { Style = Style },
    };

    public static ShapeKind? ShapeOf(Tool tool) => tool switch
    {
        Tool.Line => ShapeKind.Line, Tool.Rectangle => ShapeKind.Rectangle, Tool.RoundedRectangle => ShapeKind.RoundedRectangle, Tool.Ellipse => ShapeKind.Ellipse,
        Tool.Triangle => ShapeKind.Triangle, Tool.Diamond => ShapeKind.Diamond, Tool.Hexagon => ShapeKind.Hexagon, Tool.Star => ShapeKind.Star, _ => null,
    };

    Annotation NewMark(Point at) => Tool == Tool.Step ? new Step(at, stepSize) { Style = Style } : new Stamp(StampKind, at - new Vector(stampSize, stampSize) / 2, at + new Vector(stampSize, stampSize) / 2) { Style = Style };
    TextNote NewText(Point at) => Look.On(new(at, "", Look.Font, Look.Size) { Style = Style });
    /// <param name="by">De ce que désigne la bulle à son texte.</param>
    TextNote NewBubble(Point tail, Vector by) => NewText(Rounded(tail + by)) with { Balloon = new(tail, Tool == Tool.OvalBubble) };

    /// <param name="constrain">Touche Maj.</param>
    /// <param name="passed">Points parcourus depuis le dernier appel, <paramref name="at"/> compris : un geste rapide reste rond.</param>
    public void MoveTo(Point at, bool constrain, IEnumerable<Point>? passed = null)
    {
        if (Tool == Tool.Crop) { MoveFrame(at, constrain); return; }
        if (pressed && erasing) { Erase(passed ?? [at]); return; }
        if (pressed && boxing)
        {
            if (Marquee is null && (at - from).Length < tolerance / 2) return;
            var box = Tool == Tool.Strip ? Band(at) : new Rect(from, at);
            Marquee = box;
            if (Tool == Tool.Select) selected = [.. selectedBefore.Concat(Document.Items.Where(a => a.IsFree && box.Contains(DocumentRenderer.Outline(a).Bounds)).SelectMany(Unit)).Distinct()];
            return;
        }
        if (pressed && creating && held is Stroke s)
        {
            held = s with { Points = constrain ? [s.Points[0], AnnotationEditing.Snap(s.Points[0], at)] : s.Points.AddRange(passed ?? [at]) };
            draft = history.Current with { Items = history.Current.Items.Add(held) };
            return;
        }
        if (!pressed || held is null || (draft is null && (at - from).Length < tolerance / 2)) return; // une main tremble en cliquant
        var current = history.Current;
        var by = (Vector)Rounded((Point)(at - from));
        Guides = [];
        bool moving = !creating && !turning && handle < 0;
        if (moving)
        {
            var box = Selection.Where(IsBox).Aggregate(Rect.Empty, (r, a) => Rect.Union(r, DocumentRenderer.Outline(current.Items.Find(i => i.Id == a.Id) ?? a).Bounds));
            if (!box.IsEmpty) by += Pull(Rect.Offset(box, by));
            draft = Each(current, a => Moved(a, by)); // avec tout ce qui est choisi
            return;
        }
        if (handle >= 0 && !constrain && held is Span { Angle: 0 } and not (Pointer or Picture) && !held.IsLine()) at += Pull(new(Rounded(at), Rounded(at)), AnnotationEditing.Sides(handle));
        var now = creating && held is TextNote { Balloon: not null } bubble ? bubble with { At = Rounded(at - new Vector(0, Look.Size * 0.66)) } // la pointe reste sur ce qu'elle désigne
            : creating && Tool == Tool.Lens ? Lens.Over(Rounded(from), Rounded(at), LensZoom, held.Style) with { Id = held.Id }
            : turning ? held.TurnTo(Steady(turnedBy + Bearing(held.Center(), at), constrain))
            : handle >= 0 ? held.Resize(handle, Rounded(at), constrain) : held.Move(by);
        if (handle >= 0 && now is Span end && end.IsLine()) now = handle == 0 ? end with { Start = LinkAt(at, end.End) } : end with { End = LinkAt(at, end.Start) };
        draft = current with { Items = creating ? current.Items.Add(now) : current.Items.SetItem(current.Items.FindIndex(a => a.Id == now.Id), now) };
        selected = [now.Id];
    }

    /// <param name="other">Forme de l'autre bout : un trait ne relie pas une forme à elle-même.</param>
    Guid? LinkAt(Point at, Guid? other = null) => Magnetic && history.Current.LinkAt(at, tolerance) is { } item && item.Id != other ? item.Id : null;

    /// <summary>Ce qui a des bords à aligner ; un dessin ou une zone remplie n'en a pas de voulus.</summary>
    static bool IsBox(Annotation a) => !a.IsLine() && a is not (Stroke or Patch or Pointer);

    Vector Pull(Rect box, (bool Across, bool Down)? sides = null)
    {
        if (!Magnetic) return default;
        var crop = Document.Crop;
        Rect[] others = [.. history.Current.Items.Where(a => IsBox(a) && !a.Hidden && !selected.Contains(a.Id) && a.Id != held?.Id).Select(a => DocumentRenderer.Outline(a).Bounds), new(crop.X, crop.Y, crop.Width, crop.Height)];
        (var by, Guides) = Magnet.Pull(box, others, tolerance * 0.75, sides?.Across ?? true, sides?.Down ?? true);
        return by;
    }

    /// <summary>Une flèche déplacée sans aucune de ses formes s'en détache : elle y reviendrait aussitôt.</summary>
    Annotation Moved(Annotation a, Vector by) => a.Move(by) is Span s && (s.Start ?? s.End) is not null && !selected.Contains(s.Start ?? default) && !selected.Contains(s.End ?? default) ? s with { Start = null, End = null } : a.Move(by);

    /// <summary>Au degré près ; tous les 15° avec Maj, et bien droite si elle l'est presque.</summary>
    static double Steady(double angle, bool constrain)
    {
        double right = Math.Round(angle / 90) * 90;
        return constrain ? Math.Round(angle / 15) * 15 : Math.Abs(angle - right) < 3 ? right : Math.Round(angle);
    }

    public void Release()
    {
        if (!pressed) return;
        bool turned = turning;
        (pressed, erasing, turning, Guides) = (false, false, false, []);
        if (boxing)
        {
            var box = Marquee;
            (boxing, Marquee) = (false, null);
            if (Tool == Tool.Select) TakeStyle();
            else if (box is { } b) { if (Tool == Tool.Strip) TakeStrip(b); else TakePiece(b); }
            return;
        }
        if (Tool == Tool.Crop) return; // le cadre reste à valider
        if (creating && held is Stroke s) // pas choisi : le trait suivant ne doit pas le déplacer
        {
            draft = history.Current with { Items = history.Current.Items.Add(s with { Points = AnnotationEditing.Simplify(s.Points, 0.5) }) };
            Commit();
        }
        else if (creating && held is TextNote bubble) // posée : au texte, qui fera avec elle une seule étape d'annulation
        {
            var placed = draft?.Items[^1] as TextNote ?? bubble;
            draft = null;
            Type(placed);
        }
        else if (Tool is Tool.Text or Tool.Bubble or Tool.OvalBubble && draft is null && handle < 0 && !turned)
            Type(held as TextNote ?? NewText(Rounded(from - new Vector(0, Look.Size * 0.66)))); // première ligne à hauteur du clic
        else if (draft is null && (creating || (handle < 0 && !turned && Tool == Tool.Select))) Select(Document.Hit(from, tolerance)); // simple clic avec un outil de forme, ou dans une sélection : choisir
        else { Commit(); TakeStyle(); }
    }

    /// <summary>Échap : abandonne le geste, sinon la sélection.</summary>
    public void Cancel()
    {
        if (pressed)
        {
            if (boxing) selected = selectedBefore;
            (pressed, erasing, turning, boxing, Marquee, Guides, draft, frame) = (false, false, false, false, null, [], null, frameBefore);
        }
        else if (Tool == Tool.Crop) { frame = null; Tool = Tool.Select; }
        else { Commit(); selected = []; }
    }

    /// <param name="path">Positions de la gomme depuis la dernière fois.</param>
    void Erase(IEnumerable<Point> path)
    {
        foreach (var at in path)
        {
            // Assez serré pour qu'un geste rapide ne saute rien.
            int steps = Math.Max(1, (int)Math.Ceiling((at - from).Length / (tolerance / 2)));
            var start = from;
            for (int i = 1; i <= steps; i++)
                foreach (var s in Document.Items.OfType<Stroke>().Where(s => s.IsFree).ToList())
                    if (s.Erase(start + (at - start) * ((double)i / steps), tolerance) is { } rest)
                    {
                        int index = Document.Items.IndexOf(s);
                        draft = Document with { Items = Document.Items.RemoveAt(index).InsertRange(index, rest) };
                    }
            from = at;
        }
    }

    /// <summary>Verse la couleur : sur l'annotation à cet endroit, même sans fond, sinon sur l'image.</summary>
    /// <param name="zone">Zone de l'image à recouvrir.</param>
    public void FillAt(Point at, double tolerance, Func<Style, Patch?> zone)
    {
        if (pressed || Tool != Tool.Fill) return;
        Commit();
        selected = [];
        var item = Document.Stacked().LastOrDefault(a => a.IsFree && (a.Touches(at, tolerance) || (a is Shape or TextNote && DocumentRenderer.Outline(a).FillContains(at))));
        var color = Style.Color;
        switch (item)
        {
            case Effect or Pointer or Picture: return;
            case null:
                if (zone(Style) is { } patch) history.Add(Document with { Items = Document.Items.Add(patch) });
                return;
            case TextNote or Shape { Kind: not ShapeKind.Line }: item = item with { Style = item.Style with { Fill = color } }; break;
            default: item = item with { Style = item.Style with { Color = color } }; break;
        }
        if (With(item) is var done && !done.Items.SequenceEqual(Document.Items)) history.Add(done);
    }

    static Shape Outline(PixelRect r) => new(ShapeKind.Rectangle, new(r.X, r.Y), new(r.Right, r.Bottom)) { Style = new(default, 0) };

    void PressFrame(Point at, double tolerance)
    {
        (from, this.tolerance, pressed, creating, frameBefore) = (at, tolerance, true, false, frame);
        handle = HandleAt(at, tolerance);
        held = Outline(Frame!.Value);
        if (handle >= 0 || FrameMoves(at)) return;
        var p = Within(at);
        held = new Shape(ShapeKind.Rectangle, p, p) { Style = Style };
        (creating, handle) = (true, held.Handles().Count - 1);
    }

    /// <summary>Ce point saisit le cadre entier. Un cadre qui prend toute l'image n'a nulle part où aller : on en trace un autre.</summary>
    public bool FrameMoves(Point at) => Frame is { } f && f != Document.Whole && f.Contains((int)Math.Floor(at.X), (int)Math.Floor(at.Y));

    void MoveFrame(Point at, bool constrain)
    {
        if (!pressed || held is not Shape s || (frame == frameBefore && (at - from).Length < tolerance / 2)) return;
        if (handle < 0) { ShiftFrame(new((int)s.From.X, (int)s.From.Y, (int)(s.To.X - s.From.X), (int)(s.To.Y - s.From.Y)), at - from); return; }
        var r = DocumentRenderer.PixelBox((Shape)s.Resize(handle, Within(at), constrain));
        var now = new PixelRect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height).Intersect(Document.Whole);
        if (!now.IsEmpty) frame = now; // jamais moins d'un pixel
    }

    void ShiftFrame(PixelRect r, Vector by) => frame = r with
    {
        X = (int)Math.Clamp(Math.Round(r.X + by.X), 0, Document.Source.Width - r.Width),
        Y = (int)Math.Clamp(Math.Round(r.Y + by.Y), 0, Document.Source.Height - r.Height),
    };

    Point Within(Point p) => new(Math.Clamp(Math.Round(p.X), 0, Document.Source.Width), Math.Clamp(Math.Round(p.Y), 0, Document.Source.Height));

    /// <summary>Reprend l'image entière.</summary>
    public void ResetFrame()
    {
        if (pressed || Tool != Tool.Crop) return;
        frame = Document.Whole;
        Commit();
    }

    /// <summary>Ouvre la saisie d'un texte, nouveau ou déjà posé.</summary>
    public void Type(TextNote note) { if (pressed) return; Commit(); Typing = note; selected = [note.Id]; TakeStyle(); }

    /// <summary>Texte tapé jusqu'ici.</summary>
    public void SetText(string text) { if (Typing is not null) Typing = Typing with { Text = text.ReplaceLineEndings("\n") }; }

    public void SetLook(TextLook look)
    {
        if (pressed) return;
        Look = look;
        if (Typing is not null) { Typing = look.On(Typing); return; }
        Commit();
        if (Selected is TextNote t && TextLook.Of(t) != look) history.Add(With(look.On(t)));
    }

    public void SetEffect(EffectLook look)
    {
        if (pressed) return;
        EffectLook = look;
        Commit();
        if (Selected is Effect e && (e.Kind, e.Strength) != (look.Kind, look.Strength)) history.Add(With(e with { Kind = look.Kind, Strength = look.Strength }));
    }

    /// <summary>Signe du tampon choisi, ou du prochain ; il prend sa couleur habituelle.</summary>
    public void SetStamp(StampKind kind)
    {
        if (pressed) return;
        Commit();
        StampKind = kind;
        styles[(int)StyleUse.Stamp] = styles[(int)StyleUse.Stamp] with { Color = ColorOf(kind) };
        if (Selected is Stamp s && s.Kind != kind) history.Add(With(s with { Kind = kind, Style = s.Style with { Color = ColorOf(kind) } }));
    }

    /// <summary>Grossissement de la loupe choisie, ou de la prochaine.</summary>
    public void SetZoom(double zoom)
    {
        if (pressed) return;
        Commit();
        LensZoom = zoom;
        if (Selected is Lens l && l.Zoom != zoom) history.Add(With(l with { Zoom = zoom }));
    }

    /// <summary>Cadre, ombre et taille de l'image en sortie.</summary>
    public void SetFinish(Finish finish)
    {
        if (pressed) return;
        Commit();
        var now = finish with { Color = finish.Border == 0 ? Finish.None.Color : finish.Color };
        var kept = now == Finish.None ? null : now;
        if (kept != Document.Finish) history.Add(Document with { Finish = kept });
    }

    /// <summary>Étiquettes de la capture.</summary>
    public void Note(Func<CrowDocument, CrowDocument> change)
    {
        Commit();
        if (!pressed && change(Document) is var next && next != Document) history.Add(next);
    }

    /// <summary>Cache ces zones sous des masques, d'un seul geste à annuler, et les choisit.</summary>
    public void Mask(IEnumerable<Rect> zones)
    {
        Commit();
        if (pressed) return;
        List<Annotation> masks = [.. zones.Select(z => new Redaction(z.TopLeft, z.BottomRight) { Style = styles[(int)StyleUse.Mask] })];
        if (masks.Count == 0) return;
        history.Add(Document with { Items = Document.Items.AddRange(masks) });
        selected = [.. masks.Select(m => m.Id)];
        Tool = Tool.Select;
        selected = [.. masks.Select(m => m.Id)];
    }

    /// <summary>Applique un thème aux annotations choisies, ou à toutes, et aux prochaines.</summary>
    public void Apply(StyleTheme theme)
    {
        Commit();
        if (pressed) return;
        bool all = selected.Length == 0;
        styles[(int)StyleUse.Common] = theme.OnShapes(styles[(int)StyleUse.Common]);
        styles[(int)StyleUse.Bubble] = theme.OnBubbles(styles[(int)StyleUse.Bubble]);
        styles[(int)StyleUse.Highlighter] = styles[(int)StyleUse.Highlighter] with { Color = theme.Accent };
        Look = Look with { Font = theme.Font };
        var items = Document.Items.Select(a => !a.Locked && (all || selected.Contains(a.Id)) ? theme.On(a) : a).ToImmutableList();
        if (!items.SequenceEqual(Document.Items)) history.Add(Document with { Items = items });
    }

    /// <summary>Masque ou verrouille une annotation ; elle cesse alors d'être choisie.</summary>
    public void SetLayer(Guid id, bool hidden, bool locked)
    {
        Commit();
        if (pressed || Document.Items.Find(a => a.Id == id) is not { } item || (item.Hidden, item.Locked) == (hidden, locked)) return;
        history.Add(With(item with { Hidden = hidden, Locked = locked }));
    }

    /// <summary>Choisit ces annotations, depuis la liste des calques.</summary>
    public void Choose(IEnumerable<Guid> ids)
    {
        if (pressed) return;
        Tool = Tool.Select;
        Commit();
        selected = [.. ids.Select(id => Document.Items.Find(a => a.Id == id)).OfType<Annotation>().Where(a => a.IsFree).SelectMany(Unit).Distinct()];
        TakeStyle();
    }

    /// <summary>Pose une annotation sans souris, au centre de ce qui est visible et prête à être déplacée.</summary>
    /// <param name="length">Sa longueur, en pixels de l'image.</param>
    public void Place(Point center, double length)
    {
        if (pressed || Tool is Tool.Select or Tool.Crop or Tool.Eraser or Tool.Fill or Tool.Strip) return;
        Commit();
        selected = []; // le style est celui de l'outil
        var crop = Document.Crop;
        var at = Rounded(new(Math.Clamp(center.X, crop.X, crop.Right), Math.Clamp(center.Y, crop.Y, crop.Bottom)));
        Vector half = new(Math.Ceiling(Math.Min(length, crop.Width / 2.0) / 2), Math.Ceiling(Math.Min(length * 0.6, crop.Height / 2.0) / 2)), across = new(half.X, 0);
        if (Tool == Tool.Piece) { TakePiece(new(at - half, at + half)); return; }
        if (Tool == Tool.Text) { Type(NewText(at)); return; }
        if (Tool is Tool.Bubble or Tool.OvalBubble) { Type(NewBubble(at, new(Look.Size, -3 * Look.Size))); return; }
        Annotation item = Tool switch
        {
            Tool.Step or Tool.Stamp => NewMark(at),
            Tool.Pen or Tool.Highlighter => new Stroke(Tool == Tool.Highlighter, [at - across, at + across]) { Style = Style },
            _ => Drawn(at - half, at + half),
        };
        history.Add(Document with { Items = Document.Items.Add(item) });
        selected = [item.Id];
    }

    void TakePiece(Rect box)
    {
        box = Rect.Intersect(box, new(Document.Crop.X, Document.Crop.Y, Document.Crop.Width, Document.Crop.Height));
        if (box.IsEmpty || Cut is null) return;
        var r = PixelRect.FromEdges((int)Math.Floor(box.Left), (int)Math.Floor(box.Top), (int)Math.Ceiling(box.Right), (int)Math.Ceiling(box.Bottom));
        if (!r.IsEmpty) Add(Picture.Of(Cut(r), new(r.X, r.Y), new(r.Right, r.Bottom))); // sur place : il ne reste qu'à le déplacer
    }

    /// <summary>Ajoute une image au centre de ce qui est visible, réduite si elle dépasse du cadre. Faux si le projet en contient déjà trop.</summary>
    public bool Insert(byte[] png, Point center)
    {
        if (pressed) return false;
        Commit();
        var crop = Document.Crop;
        var picture = Picture.Of(png, default, default);
        var image = DocumentRenderer.ImageOf(picture);
        double scale = Math.Min(1, Math.Min((double)crop.Width / image.PixelWidth, (double)crop.Height / image.PixelHeight));
        var size = new Vector(Math.Max(1, Math.Round(image.PixelWidth * scale)), Math.Max(1, Math.Round(image.PixelHeight * scale)));
        var at = center - size / 2;
        at = new(Math.Clamp(Math.Round(at.X), crop.X, crop.Right - size.X), Math.Clamp(Math.Round(at.Y), crop.Y, crop.Bottom - size.Y));
        while (Document.Items.OfType<Picture>().Any(p => p.From == at)) at += new Vector(16, 16); // collée deux fois : les deux se voient
        return Add(picture with { From = at, To = at + size });
    }

    bool Add(Picture picture)
    {
        if (Document.Items.OfType<Picture>().Append(picture).DistinctBy(p => p.Sha256).Sum(Library.CrowFile.PixelsOf) > Library.CrowFile.MaxPixels) return false; // le projet ne se rouvrirait plus
        Tool = Tool.Select;
        history.Add(Document with { Items = Document.Items.Add(picture) });
        selected = [picture.Id];
        return true;
    }

    /// <summary>Tourne l'image entière vers la droite, ou échange sa gauche et sa droite.</summary>
    public void TurnImage(bool flip) { if (pressed) return; Commit(); history.Add(Document.Turned(flip)); }

    /// <summary>Tourne l'annotation choisie, au clavier.</summary>
    public void Turn(double by)
    {
        Commit();
        if (!pressed && Selected is { } item && item.CanTurn()) history.Add(With(item.TurnTo(item.Angle + by)));
    }

    public void SelectAll() { if (pressed) return; Tool = Tool.Select; Commit(); selected = [.. Document.Items.Where(a => a.IsFree).Select(a => a.Id)]; TakeStyle(); }

    /// <summary>Au-dessus ou au-dessous de tout le reste. Les masques restent devant, les effets et les zones remplies derrière (<see cref="DocumentRenderer.Stacked"/>).</summary>
    public void Reorder(bool front)
    {
        Commit();
        if (pressed || Selection is not { Count: > 0 } chosen) return;
        var rest = Document.Items.RemoveAll(a => a.IsFree && selected.Contains(a.Id)); // masquée ou verrouillée, elle garde sa place
        var items = front ? rest.AddRange(chosen) : rest.InsertRange(0, chosen);
        if (!items.SequenceEqual(Document.Items)) history.Add(Document with { Items = items });
    }

    /// <summary>Ce qui s'aligne d'un bloc : chaque groupe, et chaque annotation seule.</summary>
    List<(Guid Key, Rect Box)> Units() => [.. Selection.GroupBy(a => a.Group ?? a.Id).Select(g => (g.Key, g.Aggregate(Rect.Empty, (box, a) => Rect.Union(box, DocumentRenderer.Outline(a).Bounds)))).Where(u => !u.Item2.IsEmpty)];
    public bool CanSpread => Units().Count > 2;

    /// <summary>Aligne les annotations choisies entre elles ; une seule, sur l'image visible.</summary>
    public void Align(Edge edge)
    {
        if (pressed) return;
        Commit();
        var units = Units();
        if (units.Count == 0) return;
        var all = units.Count > 1 ? units.Aggregate(Rect.Empty, (box, u) => Rect.Union(box, u.Box)) : new(Document.Crop.X, Document.Crop.Y, Document.Crop.Width, Document.Crop.Height);
        Shift(units.ToDictionary(u => u.Key, u => edge switch
        {
            Edge.Left => new Vector(all.Left - u.Box.Left, 0),
            Edge.Center => new((all.Left + all.Right - u.Box.Left - u.Box.Right) / 2, 0),
            Edge.Right => new(all.Right - u.Box.Right, 0),
            Edge.Top => new(0, all.Top - u.Box.Top),
            Edge.Middle => new(0, (all.Top + all.Bottom - u.Box.Top - u.Box.Bottom) / 2),
            _ => new(0, all.Bottom - u.Box.Bottom),
        }));
    }

    /// <summary>Espaces égaux entre les annotations choisies ; les deux extrêmes ne bougent pas.</summary>
    /// <param name="across">De gauche à droite, sinon de haut en bas.</param>
    public void Spread(bool across)
    {
        if (pressed) return;
        Commit();
        var units = Units().Select(u => (u.Key, From: across ? u.Box.Left : u.Box.Top, Size: across ? u.Box.Width : u.Box.Height)).OrderBy(u => u.From + u.Size / 2).ToList();
        if (units.Count < 3) return;
        double at = units[0].From, gap = (units[^1].From + units[^1].Size - at - units.Sum(u => u.Size)) / (units.Count - 1); // négatif : elles se recouvrent également
        var by = new Dictionary<Guid, Vector>();
        foreach (var u in units)
        {
            by[u.Key] = across ? new(at - u.From, 0) : new(0, at - u.From);
            at += u.Size + gap;
        }
        Shift(by);
    }

    /// <summary>Par pixels entiers : un bord net le reste.</summary>
    void Shift(Dictionary<Guid, Vector> by)
    {
        by = by.ToDictionary(u => u.Key, u => (Vector)Rounded((Point)u.Value));
        if (by.Values.Any(v => v.Length > 0)) history.Add(Each(Document, a => by.TryGetValue(a.Group ?? a.Id, out var v) && v.Length > 0 ? Moved(a, v) : a)); // déjà à sa place, une flèche reste reliée
    }

    /// <summary>Un groupe est choisi, et lui seul.</summary>
    public bool IsGroup => Selection is [{ Group: { } g }, _, ..] all && all.All(a => a.Group == g);
    public bool CanGroup => Selection.Count > 1;

    /// <summary>Réunit les annotations choisies, ou sépare celles du groupe choisi. Pas de groupe dans un groupe.</summary>
    public void ToggleGroup()
    {
        Commit();
        if (pressed || !CanGroup) return;
        Guid? group = IsGroup ? null : Guid.NewGuid();
        history.Add(Each(Document, a => a with { Group = group }));
    }

    /// <summary>Formes à relier, dans l'ordre où elles ont été choisies : la plus grande de chaque groupe.</summary>
    List<Guid> Linkable => [.. selected.Select(id => Document.Items.Find(a => a.Id == id)).OfType<Annotation>().GroupBy(a => a.Group ?? a.Id)
        .Select(g => g.Where(a => a.CanLink()).MaxBy(a => DocumentRenderer.Outline(a).Bounds is { IsEmpty: false } b ? b.Width * b.Height : 0)).OfType<Annotation>().Select(a => a.Id)];
    public bool CanConnect => Typing is null && Linkable.Count > 1;

    /// <summary>Relie les formes choisies par des flèches, de l'une à la suivante.</summary>
    public void Connect()
    {
        Commit();
        if (pressed || !CanConnect) return;
        var forms = Linkable;
        var style = styles[(int)StyleUse.Common] with { Fill = null };
        List<Annotation> arrows = [.. forms.Zip(forms.Skip(1), (a, b) => new Arrow(default, default) { Start = a, End = b, Style = style })];
        history.Add(Document with { Items = Document.Items.AddRange(arrows) });
        selected = [.. arrows.Select(a => a.Id)];
        TakeStyle();
    }

    /// <summary>Choisit l'annotation suivante, ou la précédente, dans l'ordre où elles ont été posées.</summary>
    public void SelectNext(int by)
    {
        if (pressed || Tool == Tool.Crop) return;
        Tool = Tool.Select;
        Commit();
        var free = Document.Items.FindAll(a => a.IsFree);
        int count = free.Count, i = selected.Length == 0 ? -1 : free.FindIndex(a => a.Id == selected[0]);
        if (count > 0) Select(free[i < 0 ? (by > 0 ? 0 : count - 1) : (i + by + count) % count]);
    }

    /// <summary>Redimensionnement au clavier, comme <see cref="Nudge"/>.</summary>
    public void Grow(Vector by)
    {
        if (pressed) return;
        if (Frame is { } f)
        {
            var corner = Within(new Point(f.Right, f.Bottom) + by);
            frame = f with { Width = Math.Max(1, (int)corner.X - f.X), Height = Math.Max(1, (int)corner.Y - f.Y) };
        }
        else if (Typing is null && Selected is { } item) draft = With(item.Grow(by));
    }

    /// <summary>Déplacement au clavier. Une touche maintenue reste un seul geste, jusqu'à <see cref="Commit"/>.</summary>
    public void Nudge(Vector by)
    {
        if (!pressed && Frame is { } f) ShiftFrame(f, by);
        else if (!pressed && Typing is null && selected.Length > 0) draft = Each(Document, a => Moved(a, by));
    }

    /// <summary>Fin d'un geste au clavier, d'une saisie ou d'un recadrage. Un texte vide disparaît.</summary>
    public void Commit()
    {
        if (pressed) return;
        if (frame is { } f)
        {
            frame = null;
            if (f != history.Current.Crop) history.Add(history.Current with { Crop = f });
        }
        if (Typing is not null)
        {
            var done = Latest;
            Typing = null;
            history.Add(done);
        }
        if (draft is null) return;
        if (!draft.Items.SequenceEqual(history.Current.Items)) history.Add(draft); // revenu à son point de départ : pas d'étape
        draft = null;
    }

    public void SetStyle(Style style) => SetStyle(_ => style);

    /// <param name="change">Appliqué à chaque annotation choisie : changer une couleur garde les épaisseurs.</param>
    /// <param name="live">Réglage en cours, comme une jauge que l'on glisse : une seule étape d'annulation, à <see cref="Commit"/>.</param>
    public void SetStyle(Func<Style, Style> change, bool live = false)
    {
        if (pressed) return;
        Style = change(Style);
        if (Typing is not null) { Typing = Typing with { Style = Style }; return; }
        if (!live) Commit();
        var done = Each(Document, a => a is Pointer or Picture or Effect ? a : a with { Style = change(a.Style) });
        if (done.Items.SequenceEqual(Document.Items)) return;
        if (live) draft = done; else history.Add(done);
    }

    public void Delete()
    {
        Commit();
        if (pressed || Selection.Count == 0) return;
        history.Add(Document with { Items = Document.Items.RemoveAll(a => a.IsFree && selected.Contains(a.Id)) });
    }

    public void Duplicate()
    {
        Commit();
        if (pressed || Selection.Count == 0) return;
        var news = new Dictionary<Guid, Guid>(); // les copies d'un groupe forment le leur, et leurs flèches les relient entre elles
        Guid New(Guid id) => news.TryGetValue(id, out var copy) ? copy : news[id] = Guid.NewGuid();
        Guid? Link(Guid? id) => id is { } g && selected.Contains(g) ? New(g) : null;
        var copies = Selection.Select(a => a.Move(new(16, 16)) with { Id = New(a.Id), Group = a.Group is { } g ? New(g) : null }).Select(a => a is Span s ? s with { Start = Link(s.Start), End = Link(s.End) } : a).ToList();
        history.Add(Document with { Items = Document.Items.AddRange(copies) });
        selected = [.. copies.Select(a => a.Id)];
    }

    public void Undo() { if (pressed) return; Commit(); history.Undo(); TakeStyle(); }
    public void Redo() { if (pressed) return; Commit(); history.Redo(); TakeStyle(); }

    /// <summary>Poignées à l'écran : celles du cadre à régler, ou de l'annotation choisie.</summary>
    public IReadOnlyList<Point> Handles => Frame is { } f ? Outline(f).Handles() : Typing is null && Selected is { } item ? item.Handles() : [];

    /// <summary>Poignée sous ce point, ou -1.</summary>
    public int HandleAt(Point at, double tolerance)
    {
        var near = Handles.Index().Where(h => (h.Item - at).Length <= tolerance).OrderBy(h => (h.Item - at).Length).ToList();
        // À égalité, la dernière : une forme toute petite se redimensionne alors du côté où elle a été tracée.
        return near.Count == 0 ? -1 : near.Last(h => (h.Item - at).Length == (near[0].Item - at).Length).Index;
    }

    void Select(Annotation? item) { selected = item is null ? [] : Unit(item); TakeStyle(); }
    /// <summary>L'annotation, puis le reste de son groupe.</summary>
    Guid[] Unit(Annotation item) => item.Group is not { } g ? [item.Id] : [item.Id, .. Document.Items.Where(a => a.Group == g && a.Id != item.Id && a.IsFree).Select(a => a.Id)];
    void TakeStyle()
    {
        if (Selected is not { } item) return;
        if (item is Pointer or Picture) return; // sans style
        if (item is Effect e) { EffectLook = new(e.Kind, e.Strength); return; } // sa couleur ne sert à rien
        Style = item.Style;
        if (item is TextNote t) Look = TextLook.Of(t);
        if (item is Step s) stepSize = s.Size;
        if (item is Stamp m) (StampKind, stampSize) = (m.Kind, Math.Max(16, Math.Abs(m.To.X - m.From.X)));
        if (item is Lens l) LensZoom = l.Zoom;
    }
    /// <summary>Le document où chaque annotation choisie est changée.</summary>
    CrowDocument Each(CrowDocument document, Func<Annotation, Annotation> change)
    {
        var items = document.Items.ToBuilder();
        for (int i = 0; i < items.Count; i++)
            if (items[i].IsFree && selected.Contains(items[i].Id)) items[i] = change(items[i]);
        return document with { Items = items.ToImmutable() };
    }
    CrowDocument With(Annotation item) => Document with { Items = Document.Items.SetItem(Document.Items.FindIndex(a => a.Id == item.Id), item) };
    static Point Rounded(Point p) => new(Math.Round(p.X), Math.Round(p.Y)); // bords nets
}
