namespace Crow.Record;

/// <summary>Découpe en cours : repère de lecture, sélection, passages retirés, annulation. Se manie comme du texte.</summary>
public sealed class VideoSession(int frames)
{
    readonly Stack<VideoCut> undo = [], redo = [];
    VideoCut? grabbed;
    int? anchor;

    public int Frames { get; } = frames;
    public VideoCut Cut { get; private set; } = new(frames);

    /// <summary>Entre deux images : de 0 à <see cref="Frames"/> inclus.</summary>
    public int Position { get; private set; }

    public FrameRange? Selection { get; private set; }

    /// <param name="extend">Sélectionner depuis la place d'avant.</param>
    public void MoveTo(int frame, bool extend = false)
    {
        frame = Math.Clamp(frame, 0, Frames);
        if (extend)
        {
            int from = anchor ??= Position;
            Selection = from == frame ? null : new(Math.Min(from, frame), Math.Max(from, frame));
        }
        else (anchor, Selection) = (null, null);
        Position = frame;
    }

    /// <summary>La lecture avance ; la sélection reste.</summary>
    public void Follow(int frame) => (Position, anchor) = (Math.Clamp(frame, 0, Frames), null);

    public bool CanRemove => Selection is { } s && Cut.Remove(s).KeptFrames < Cut.KeptFrames;

    public void Remove()
    {
        if (!CanRemove || Selection is not { } s) return;
        Do(Cut.Remove(s));
        MoveTo(s.From);
    }

    /// <summary>Ce qui peut revenir : la partie retirée de la sélection ou, sans sélection, le passage sous le repère.</summary>
    public FrameRange? Restorable => Selection is { } s
        ? Cut.Removed.Any(r => r.From < s.To && r.To > s.From) ? s : null
        : Cut.Removed.FirstOrDefault(r => r.Contains(Math.Min(Position, Frames - 1))) is { Count: > 0 } under ? under : null;

    public void Restore() { if (Restorable is { } r) Do(Cut.Restore(r)); }

    /// <summary>Début ou fin saisi à la souris : tout le geste s'annule d'un coup.</summary>
    public void Grab() { grabbed = Cut; MoveTo(Position); }

    public void Trim(bool start, int frame)
    {
        Cut = start ? Cut.MoveStart(frame) : Cut.MoveEnd(frame);
        Position = start ? Cut.Span.From : Cut.Span.To;
    }

    public void Drop()
    {
        if (grabbed is not { } before) return;
        grabbed = null;
        var now = Cut;
        Cut = before;
        Do(now);
    }

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    void Do(VideoCut cut)
    {
        if (cut.Kept.SequenceEqual(Cut.Kept)) return;
        undo.Push(Cut);
        redo.Clear();
        Cut = cut;
    }

    void Step(Stack<VideoCut> from, Stack<VideoCut> to)
    {
        if (from.Count == 0) return;
        to.Push(Cut);
        Cut = from.Pop();
        (anchor, Selection) = (null, null);
    }
}
