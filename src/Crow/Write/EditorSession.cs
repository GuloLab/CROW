using System.Windows;
using Crow.Capture;

namespace Crow.Write;

public enum Tool { Select, Arrow, Line, Rectangle, Ellipse, Text, Step, Pen, Highlighter, Redact, Effect, Crop, DoubleArrow, RoundedRectangle, Triangle, Diamond, Hexagon, Star, Bubble, OvalBubble, Eraser, Fill }

/// <summary>Outils au style distinct : un surligneur est large et clair, un masque est sombre, une bulle a un fond.</summary>
public enum StyleUse { Common, Highlighter, Mask, Bubble, Fill }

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
    CrowDocument? draft; // geste en cours
    Guid? selected;
    Annotation? held; // annotation saisie, dans son état du début du geste
    int handle; // -1 : l'annotation entière
    bool pressed, creating, erasing;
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
            if (value != Tool.Select) selected = null; // la barre montre alors les réglages du nouvel outil
        }
    }

    readonly Style[] styles = [style, marker ?? style, mask ?? style, bubble ?? style, fill ?? style]; // ordre de StyleUse
    public StyleUse Use => Selected switch
    {
        null => Tool switch { Tool.Highlighter => StyleUse.Highlighter, Tool.Redact => StyleUse.Mask, Tool.Bubble or Tool.OvalBubble => StyleUse.Bubble, Tool.Fill => StyleUse.Fill, _ => StyleUse.Common },
        Stroke { Highlighter: true } => StyleUse.Highlighter,
        Redaction => StyleUse.Mask,
        TextNote { Balloon: not null } => StyleUse.Bubble,
        Patch => StyleUse.Fill,
        _ => StyleUse.Common,
    };
    /// <summary>Style de la prochaine annotation ; aussi celui de l'annotation choisie.</summary>
    public Style Style { get => styles[(int)Use]; private set => styles[(int)Use] = value; }
    public TextLook Look { get; private set; } = look ?? new(DocumentRenderer.DefaultFont, 24);
    public EffectLook EffectLook { get; private set; } = effect ?? new(EffectKind.Blur, 12);
    double stepSize = 36;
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
        Commit();
        selected = null;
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
            if (Frame is not null) return Document with { Crop = Document.Whole };
            if (Typing is not { } note) return Document;
            int i = Document.Items.FindIndex(a => a.Id == note.Id);
            return Document with { Items = note.Balloon is null ? i < 0 ? Document.Items : Document.Items.RemoveAt(i) : i < 0 ? Document.Items.Add(note) : Document.Items.SetItem(i, note) };
        }
    }
    public Annotation? Selected => Typing ?? Document.Items.Find(a => a.Id == selected);
    public bool CanUndo => history.CanUndo || draft is not null || Typing is not null || (frame is { } f && f != Document.Crop);
    public bool CanRedo => history.CanRedo;

    /// <param name="tolerance">Rayon d'une poignée, en pixels de l'image.</param>
    public void Press(Point at, double tolerance)
    {
        if (pressed || Tool == Tool.Fill) return;
        if (Tool == Tool.Crop) { PressFrame(at, tolerance); return; }
        Commit();
        (from, this.tolerance, pressed, creating) = (at, tolerance, true, false);
        if (Tool == Tool.Eraser)
        {
            (selected, held) = (null, null);
            var top = Document.Hit(at, tolerance);
            erasing = top is null or Stroke; // un objet s'efface d'un clic, seul : glisser n'emporte que des dessins
            if (erasing) Erase([at]);
            else draft = Document with { Items = Document.Items.Remove(top!) };
            return;
        }
        if (Tool is Tool.Pen or Tool.Highlighter) // dessine toujours, même sur une annotation : en écrivant, les traits se croisent
        {
            selected = null;
            held = new Stroke(Tool == Tool.Highlighter, [at]) { Style = Style };
            creating = true;
            draft = Document with { Items = Document.Items.Add(held) };
            return;
        }
        handle = HandleAt(at, tolerance);
        // Quel que soit l'outil : on ajuste souvent ce qu'on vient de poser. Mais un texte ou une étape se pose aussi sur une forme choisie.
        if (handle >= 0 || (Selected?.Touches(at, tolerance) == true && Tool switch { Tool.Text or Tool.Bubble or Tool.OvalBubble => Selected is TextNote, Tool.Step => Selected is Step, _ => true })) { held = Selected; return; }
        if (Tool is Tool.Text or Tool.Step or Tool.Bubble or Tool.OvalBubble)
        {
            var same = Document.Items.FindLast(a => (Tool == Tool.Step ? a is Step : a is TextNote) && a.Touches(at, tolerance));
            Select(same);
            held = same;
            if (Tool == Tool.Text || same is not null) return;
            if (Tool != Tool.Step) { held = NewBubble(Rounded(at), new(Look.Size, -3 * Look.Size)); creating = true; return; }
            held = new Step(Rounded(at), stepSize) { Style = Style };
            creating = true;
            draft = Document with { Items = Document.Items.Add(held) }; // posée dès l'appui, ajustable jusqu'au relâchement
            selected = held.Id;
            return;
        }
        if (Tool == Tool.Select) { Select(Document.Hit(at, tolerance)); held = Selected; return; }
        var p = Rounded(at);
        selected = null; // le style est celui de l'outil
        held = Drawn(p, p);
        (creating, handle) = (true, held.Handles().Count - 1);
    }

    Annotation Drawn(Point p, Point to) => Tool switch
    {
        Tool.Arrow => new Arrow(p, to) { Style = Style },
        Tool.DoubleArrow => new Arrow(p, to, Both: true) { Style = Style },
        Tool.Redact => new Redaction(p, to) { Style = Style },
        Tool.Effect => new Effect(EffectLook.Kind, p, to, EffectLook.Strength) { Style = Style },
        _ => new Shape(ShapeOf(Tool) ?? throw new NotSupportedException(), p, to) { Style = Style },
    };

    public static ShapeKind? ShapeOf(Tool tool) => tool switch
    {
        Tool.Line => ShapeKind.Line, Tool.Rectangle => ShapeKind.Rectangle, Tool.RoundedRectangle => ShapeKind.RoundedRectangle, Tool.Ellipse => ShapeKind.Ellipse,
        Tool.Triangle => ShapeKind.Triangle, Tool.Diamond => ShapeKind.Diamond, Tool.Hexagon => ShapeKind.Hexagon, Tool.Star => ShapeKind.Star, _ => null,
    };

    TextNote NewText(Point at) => Look.On(new(at, "", Look.Font, Look.Size) { Style = Style });
    /// <param name="by">De ce que désigne la bulle à son texte.</param>
    TextNote NewBubble(Point tail, Vector by) => NewText(Rounded(tail + by)) with { Balloon = new(tail, Tool == Tool.OvalBubble) };

    /// <param name="constrain">Touche Maj.</param>
    /// <param name="passed">Points parcourus depuis le dernier appel, <paramref name="at"/> compris : un geste rapide reste rond.</param>
    public void MoveTo(Point at, bool constrain, IEnumerable<Point>? passed = null)
    {
        if (Tool == Tool.Crop) { MoveFrame(at, constrain); return; }
        if (pressed && erasing) { Erase(passed ?? [at]); return; }
        if (pressed && creating && held is Stroke s)
        {
            held = s with { Points = constrain ? [s.Points[0], AnnotationEditing.Snap(s.Points[0], at)] : s.Points.AddRange(passed ?? [at]) };
            draft = history.Current with { Items = history.Current.Items.Add(held) };
            return;
        }
        if (!pressed || held is null || (draft is null && (at - from).Length < tolerance / 2)) return; // une main tremble en cliquant
        var now = creating && held is TextNote { Balloon: not null } bubble ? bubble with { At = Rounded(at - new Vector(0, Look.Size * 0.66)) } // la pointe reste sur ce qu'elle désigne
            : handle >= 0 ? held.Resize(handle, Rounded(at), constrain) : held.Move((Vector)Rounded((Point)(at - from)));
        var current = history.Current;
        draft = current with { Items = creating ? current.Items.Add(now) : current.Items.SetItem(current.Items.FindIndex(a => a.Id == now.Id), now) };
        selected = now.Id;
    }

    public void Release()
    {
        if (!pressed) return;
        (pressed, erasing) = (false, false);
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
        else if (Tool is Tool.Text or Tool.Bubble or Tool.OvalBubble && draft is null && handle < 0)
            Type(held as TextNote ?? NewText(Rounded(from - new Vector(0, Look.Size * 0.66)))); // première ligne à hauteur du clic
        else if (creating && draft is null) Select(Document.Hit(from, tolerance)); // simple clic avec un outil de forme : choisir
        else { Commit(); TakeStyle(); }
    }

    /// <summary>Échap : abandonne le geste, sinon la sélection.</summary>
    public void Cancel()
    {
        if (pressed) (pressed, erasing, draft, frame) = (false, false, null, frameBefore);
        else if (Tool == Tool.Crop) { frame = null; Tool = Tool.Select; }
        else { Commit(); selected = null; }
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
                foreach (var s in Document.Items.OfType<Stroke>().ToList())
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
        selected = null;
        var item = Document.Stacked().LastOrDefault(a => a.Touches(at, tolerance) || (a is Shape or TextNote && DocumentRenderer.Outline(a).FillContains(at)));
        var color = Style.Color;
        switch (item)
        {
            case Effect or Pointer: return;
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
    public void Type(TextNote note) { if (pressed) return; Commit(); Typing = note; selected = note.Id; TakeStyle(); }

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

    /// <summary>Pose une annotation sans souris, au centre de ce qui est visible et prête à être déplacée.</summary>
    /// <param name="length">Sa longueur, en pixels de l'image.</param>
    public void Place(Point center, double length)
    {
        if (pressed || Tool is Tool.Select or Tool.Crop or Tool.Eraser or Tool.Fill) return;
        Commit();
        selected = null; // le style est celui de l'outil
        var crop = Document.Crop;
        var at = Rounded(new(Math.Clamp(center.X, crop.X, crop.Right), Math.Clamp(center.Y, crop.Y, crop.Bottom)));
        Vector half = new(Math.Ceiling(Math.Min(length, crop.Width / 2.0) / 2), Math.Ceiling(Math.Min(length * 0.6, crop.Height / 2.0) / 2)), across = new(half.X, 0);
        if (Tool == Tool.Text) { Type(NewText(at)); return; }
        if (Tool is Tool.Bubble or Tool.OvalBubble) { Type(NewBubble(at, new(Look.Size, -3 * Look.Size))); return; }
        Annotation item = Tool switch
        {
            Tool.Step => new Step(at, stepSize) { Style = Style },
            Tool.Pen or Tool.Highlighter => new Stroke(Tool == Tool.Highlighter, [at - across, at + across]) { Style = Style },
            _ => Drawn(at - half, at + half),
        };
        history.Add(Document with { Items = Document.Items.Add(item) });
        selected = item.Id;
    }

    /// <summary>Choisit l'annotation suivante, ou la précédente, dans l'ordre où elles ont été posées.</summary>
    public void SelectNext(int by)
    {
        if (pressed || Tool == Tool.Crop) return;
        Tool = Tool.Select;
        Commit();
        int count = Document.Items.Count, i = Document.Items.FindIndex(a => a.Id == selected);
        if (count > 0) Select(Document.Items[i < 0 ? (by > 0 ? 0 : count - 1) : (i + by + count) % count]);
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
        else if (!pressed && Typing is null && Selected is { } item) draft = With(item.Move(by));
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
        history.Add(draft);
        draft = null;
    }

    public void SetStyle(Style style)
    {
        if (pressed) return;
        Style = style;
        if (Typing is not null) { Typing = Typing with { Style = style }; return; }
        Commit();
        if (Selected is { } item && item.Style != style) history.Add(With(item with { Style = style }));
    }

    public void Delete()
    {
        Commit();
        if (pressed || Selected is not { } item) return;
        history.Add(Document with { Items = Document.Items.RemoveAll(a => a.Id == item.Id) });
    }

    public void Duplicate()
    {
        Commit();
        if (pressed || Selected is not { } item) return;
        var copy = item.Move(new(16, 16)) with { Id = Guid.NewGuid() };
        history.Add(Document with { Items = Document.Items.Add(copy) });
        selected = copy.Id;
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

    void Select(Annotation? item) { selected = item?.Id; TakeStyle(); }
    void TakeStyle()
    {
        if (Selected is not { } item) return;
        if (item is Pointer) return; // il n'a pas de style
        if (item is Effect e) { EffectLook = new(e.Kind, e.Strength); return; } // sa couleur ne sert à rien
        Style = item.Style;
        if (item is TextNote t) Look = TextLook.Of(t);
        if (item is Step s) stepSize = s.Size;
    }
    CrowDocument With(Annotation item) => Document with { Items = Document.Items.SetItem(Document.Items.FindIndex(a => a.Id == item.Id), item) };
    static Point Rounded(Point p) => new(Math.Round(p.X), Math.Round(p.Y)); // bords nets
}
