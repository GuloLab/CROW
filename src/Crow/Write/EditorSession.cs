using System.Windows;

namespace Crow.Write;

public enum Tool { Select, Arrow, Line, Rectangle, Ellipse, Text, Step, Pen, Highlighter, Redact, Effect }

/// <summary>Outils au style distinct : un surligneur est large et clair, un masque est sombre.</summary>
public enum StyleUse { Common, Highlighter, Mask }

public sealed record TextLook(string Font, double Size);
public sealed record EffectLook(EffectKind Kind, double Strength);

/// <summary>Gestes de l'éditeur, en pixels de l'image. Un geste, de l'appui au relâchement, n'est qu'une étape d'annulation.</summary>
public sealed class EditorSession(CrowDocument start, Style style, TextLook? look = null, Style? marker = null, Style? mask = null, EffectLook? effect = null)
{
    readonly History history = new(start);
    CrowDocument? draft; // geste en cours
    Guid? selected;
    Annotation? held; // annotation saisie, dans son état du début du geste
    int handle; // -1 : l'annotation entière
    bool pressed, creating;
    Point from;
    double tolerance;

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

    readonly Style[] styles = [style, marker ?? style, mask ?? style]; // ordre de StyleUse
    public StyleUse Use => Selected switch
    {
        null => Tool switch { Tool.Highlighter => StyleUse.Highlighter, Tool.Redact => StyleUse.Mask, _ => StyleUse.Common },
        Stroke { Highlighter: true } => StyleUse.Highlighter,
        Redaction => StyleUse.Mask,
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
    /// <summary>Document à l'écran : le texte en cours de saisie est montré par la zone de saisie.</summary>
    public CrowDocument Shown => Typing is null ? Document : Document with { Items = Document.Items.RemoveAll(a => a.Id == Typing.Id) };
    public Annotation? Selected => Typing ?? Document.Items.Find(a => a.Id == selected);
    public bool CanUndo => history.CanUndo || draft is not null || Typing is not null;
    public bool CanRedo => history.CanRedo;

    /// <param name="tolerance">Rayon d'une poignée, en pixels de l'image.</param>
    public void Press(Point at, double tolerance)
    {
        if (pressed) return;
        Commit();
        (from, this.tolerance, pressed, creating) = (at, tolerance, true, false);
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
        if (handle >= 0 || (Selected?.Touches(at, tolerance) == true && Tool switch { Tool.Text => Selected is TextNote, Tool.Step => Selected is Step, _ => true })) { held = Selected; return; }
        if (Tool is Tool.Text or Tool.Step)
        {
            var same = Document.Items.FindLast(a => (Tool == Tool.Text ? a is TextNote : a is Step) && a.Touches(at, tolerance));
            Select(same);
            held = same;
            if (Tool == Tool.Text || same is not null) return;
            held = new Step(Rounded(at), stepSize) { Style = Style };
            creating = true;
            draft = Document with { Items = Document.Items.Add(held) }; // posée dès l'appui, ajustable jusqu'au relâchement
            selected = held.Id;
            return;
        }
        if (Tool == Tool.Select) { Select(Document.Hit(at, tolerance)); held = Selected; return; }
        var p = Rounded(at);
        selected = null; // le style est celui de l'outil
        held = Tool switch
        {
            Tool.Arrow => new Arrow(p, p) { Style = Style },
            Tool.Line => new Shape(ShapeKind.Line, p, p) { Style = Style },
            Tool.Rectangle => new Shape(ShapeKind.Rectangle, p, p) { Style = Style },
            Tool.Redact => new Redaction(p, p) { Style = Style },
            Tool.Effect => new Effect(EffectLook.Kind, p, p, EffectLook.Strength) { Style = Style },
            _ => new Shape(ShapeKind.Ellipse, p, p) { Style = Style },
        };
        (creating, handle) = (true, held.Handles().Count - 1);
    }

    /// <param name="constrain">Touche Maj.</param>
    /// <param name="passed">Points parcourus depuis le dernier appel, <paramref name="at"/> compris : un geste rapide reste rond.</param>
    public void MoveTo(Point at, bool constrain, IEnumerable<Point>? passed = null)
    {
        if (pressed && creating && held is Stroke s)
        {
            held = s with { Points = constrain ? [s.Points[0], AnnotationEditing.Snap(s.Points[0], at)] : s.Points.AddRange(passed ?? [at]) };
            draft = history.Current with { Items = history.Current.Items.Add(held) };
            return;
        }
        if (!pressed || held is null || (draft is null && (at - from).Length < tolerance / 2)) return; // une main tremble en cliquant
        var now = handle >= 0 ? held.Resize(handle, Rounded(at), constrain) : held.Move((Vector)Rounded((Point)(at - from)));
        var current = history.Current;
        draft = current with { Items = creating ? current.Items.Add(now) : current.Items.SetItem(current.Items.FindIndex(a => a.Id == now.Id), now) };
        selected = now.Id;
    }

    public void Release()
    {
        if (!pressed) return;
        pressed = false;
        if (creating && held is Stroke s) // pas choisi : le trait suivant ne doit pas le déplacer
        {
            draft = history.Current with { Items = history.Current.Items.Add(s with { Points = AnnotationEditing.Simplify(s.Points, 0.5) }) };
            Commit();
        }
        else if (Tool == Tool.Text && draft is null && handle < 0)
            Type(held as TextNote ?? new(Rounded(from - new Vector(0, Look.Size * 0.66)), "", Look.Font, Look.Size) { Style = Style }); // première ligne à hauteur du clic
        else if (creating && draft is null) Select(Document.Hit(from, tolerance)); // simple clic avec un outil de forme : choisir
        else { Commit(); TakeStyle(); }
    }

    /// <summary>Échap : abandonne le geste, sinon la sélection.</summary>
    public void Cancel()
    {
        if (pressed) (pressed, draft) = (false, null);
        else { Commit(); selected = null; }
    }

    /// <summary>Ouvre la saisie d'un texte, nouveau ou déjà posé.</summary>
    public void Type(TextNote note) { if (pressed) return; Commit(); Typing = note; selected = note.Id; TakeStyle(); }

    /// <summary>Texte tapé jusqu'ici.</summary>
    public void SetText(string text) { if (Typing is not null) Typing = Typing with { Text = text.ReplaceLineEndings("\n") }; }

    public void SetLook(TextLook look)
    {
        if (pressed) return;
        Look = look;
        if (Typing is not null) { Typing = Typing with { Font = look.Font, Size = look.Size }; return; }
        Commit();
        if (Selected is TextNote t && (t.Font, t.Size) != (look.Font, look.Size)) history.Add(With(t with { Font = look.Font, Size = look.Size }));
    }

    public void SetEffect(EffectLook look)
    {
        if (pressed) return;
        EffectLook = look;
        Commit();
        if (Selected is Effect e && (e.Kind, e.Strength) != (look.Kind, look.Strength)) history.Add(With(e with { Kind = look.Kind, Strength = look.Strength }));
    }

    /// <summary>Déplacement au clavier. Une touche maintenue reste un seul geste, jusqu'à <see cref="Commit"/>.</summary>
    public void Nudge(Vector by)
    {
        if (!pressed && Typing is null && Selected is { } item) draft = With(item.Move(by));
    }

    /// <summary>Fin d'un geste au clavier ou d'une saisie. Un texte vide disparaît.</summary>
    public void Commit()
    {
        if (pressed) return;
        if (Typing is { } note)
        {
            Typing = null;
            var d = history.Current;
            int i = d.Items.FindIndex(a => a.Id == note.Id);
            if (string.IsNullOrWhiteSpace(note.Text)) { if (i >= 0) history.Add(d with { Items = d.Items.RemoveAt(i) }); }
            else if (i < 0) history.Add(d with { Items = d.Items.Add(note) });
            else if (d.Items[i] != note) history.Add(With(note));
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

    /// <summary>Poignée sous ce point, ou -1.</summary>
    public int HandleAt(Point at, double tolerance)
    {
        if (Typing is not null || Selected is not { } item) return -1;
        var near = item.Handles().Index().Where(h => (h.Item - at).Length <= tolerance).OrderBy(h => (h.Item - at).Length).ToList();
        // À égalité, la dernière : une forme toute petite se redimensionne alors du côté où elle a été tracée.
        return near.Count == 0 ? -1 : near.Last(h => (h.Item - at).Length == (near[0].Item - at).Length).Index;
    }

    void Select(Annotation? item) { selected = item?.Id; TakeStyle(); }
    void TakeStyle()
    {
        if (Selected is not { } item) return;
        if (item is Effect e) { EffectLook = new(e.Kind, e.Strength); return; } // sa couleur ne sert à rien
        Style = item.Style;
        if (item is TextNote t) Look = new(t.Font, t.Size);
        if (item is Step s) stepSize = s.Size;
    }
    CrowDocument With(Annotation item) => Document with { Items = Document.Items.SetItem(Document.Items.FindIndex(a => a.Id == item.Id), item) };
    static Point Rounded(Point p) => new(Math.Round(p.X), Math.Round(p.Y)); // bords nets
}
