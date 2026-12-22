namespace Crow.Write;

/// <summary>États successifs du document. Une étape coûte quelques références, donc aucune limite (ARCH § 8.2).</summary>
public sealed class History(CrowDocument start)
{
    readonly List<CrowDocument> states = [start];
    int at;

    public CrowDocument Current => states[at];
    public bool CanUndo => at > 0;
    public bool CanRedo => at < states.Count - 1;

    /// <summary>Nouvel état ; ceux qui avaient été annulés sont perdus. Un geste de l'utilisateur n'en ajoute qu'un.</summary>
    public void Add(CrowDocument document)
    {
        document = document.Relinked().Bounded();
        if (ReferenceEquals(document, Current)) return;
        states.RemoveRange(at + 1, states.Count - at - 1);
        states.Add(document);
        at++;
    }

    public void Undo() { if (CanUndo) at--; }
    public void Redo() { if (CanRedo) at++; }

    /// <summary>Ne garde que l'état actuel.</summary>
    public void Clear()
    {
        var now = Current;
        states.Clear();
        states.Add(now);
        at = 0;
    }
}
