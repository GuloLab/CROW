using System.Windows;

namespace Crow.Write;

public enum Tool { Select, Arrow, Line, Rectangle, Ellipse }

/// <summary>Gestes de l'éditeur, en pixels de l'image. Un geste, de l'appui au relâchement, n'est qu'une étape d'annulation.</summary>
public sealed class EditorSession(CrowDocument start, Style style)
{
    readonly History history = new(start);
    CrowDocument? draft; // geste en cours
    Guid? selected;
    Annotation? held; // annotation saisie, dans son état du début du geste
    int handle; // -1 : l'annotation entière
    bool pressed, creating;
    Point from;
    double tolerance;

    public Tool Tool { get; set; }
    /// <summary>Style de la prochaine annotation ; aussi celui de l'annotation choisie.</summary>
    public Style Style { get; private set; } = style;
    public CrowDocument Document => draft ?? history.Current;
    public Annotation? Selected => Document.Items.Find(a => a.Id == selected);
    public bool CanUndo => history.CanUndo || draft is not null;
    public bool CanRedo => history.CanRedo;

    /// <param name="tolerance">Rayon d'une poignée, en pixels de l'image.</param>
    public void Press(Point at, double tolerance)
    {
        if (pressed) return;
        Commit();
        (from, this.tolerance, pressed, creating) = (at, tolerance, true, false);
        handle = HandleAt(at, tolerance);
        if (handle >= 0 || Selected?.Touches(at, tolerance) == true) { held = Selected; return; } // quel que soit l'outil : on ajuste souvent ce qu'on vient de poser
        if (Tool == Tool.Select) { Select(Document.Hit(at, tolerance)); held = Selected; return; }
        var p = Rounded(at);
        held = Tool switch
        {
            Tool.Arrow => new Arrow(p, p) { Style = Style },
            Tool.Line => new Shape(ShapeKind.Line, p, p) { Style = Style },
            Tool.Rectangle => new Shape(ShapeKind.Rectangle, p, p) { Style = Style },
            _ => new Shape(ShapeKind.Ellipse, p, p) { Style = Style },
        };
        (creating, handle) = (true, held.Handles().Count - 1);
    }

    /// <param name="constrain">Touche Maj.</param>
    public void MoveTo(Point at, bool constrain)
    {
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
        if (creating && draft is null) Select(Document.Hit(from, tolerance)); // simple clic avec un outil de forme : choisir
        Commit();
    }

    /// <summary>Échap : abandonne le geste, sinon la sélection.</summary>
    public void Cancel()
    {
        if (pressed) (pressed, draft) = (false, null);
        else { Commit(); selected = null; }
    }

    /// <summary>Déplacement au clavier. Une touche maintenue reste un seul geste, jusqu'à <see cref="Commit"/>.</summary>
    public void Nudge(Vector by)
    {
        if (!pressed && Selected is { } item) draft = With(item.Move(by));
    }

    /// <summary>Fin d'un geste au clavier.</summary>
    public void Commit()
    {
        if (pressed || draft is null) return;
        history.Add(draft);
        draft = null;
    }

    public void SetStyle(Style style)
    {
        if (pressed) return;
        Commit();
        Style = style;
        if (Selected is { } item && item.Style != style) history.Add(With(item with { Style = style }));
    }

    public void Delete()
    {
        if (pressed || Selected is not { } item) return;
        Commit();
        history.Add(Document with { Items = Document.Items.RemoveAll(a => a.Id == item.Id) });
    }

    public void Duplicate()
    {
        if (pressed || Selected is not { } item) return;
        Commit();
        var copy = item.Move(new(16, 16)) with { Id = Guid.NewGuid() };
        history.Add(Document with { Items = Document.Items.Add(copy) });
        selected = copy.Id;
    }

    public void Undo() { if (pressed) return; Commit(); history.Undo(); TakeStyle(); }
    public void Redo() { if (pressed) return; Commit(); history.Redo(); TakeStyle(); }

    /// <summary>Poignée sous ce point, ou -1.</summary>
    public int HandleAt(Point at, double tolerance)
    {
        if (Selected is not { } item) return -1;
        var near = item.Handles().Index().Where(h => (h.Item - at).Length <= tolerance).OrderBy(h => (h.Item - at).Length).ToList();
        // À égalité, la dernière : une forme toute petite se redimensionne alors du côté où elle a été tracée.
        return near.Count == 0 ? -1 : near.Last(h => (h.Item - at).Length == (near[0].Item - at).Length).Index;
    }

    void Select(Annotation? item) { selected = item?.Id; TakeStyle(); }
    void TakeStyle() { if (Selected is { } item) Style = item.Style; }
    CrowDocument With(Annotation item) => Document with { Items = Document.Items.SetItem(Document.Items.FindIndex(a => a.Id == item.Id), item) };
    static Point Rounded(Point p) => new(Math.Round(p.X), Math.Round(p.Y)); // bords nets
}
