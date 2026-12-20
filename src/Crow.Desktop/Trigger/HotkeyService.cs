namespace Crow.Trigger;

/// <summary>Associe des raccourcis aux actions. Mêmes règles que sous Windows ; les touches, c'est le bureau qui les prête.</summary>
/// <param name="take">Prend une touche dans toutes les applications ; faux si elle est déjà prise.</param>
public sealed class HotkeyService(Action<HotkeyAction> run, Func<Hotkey, bool> take, Action<Hotkey> give)
{
    readonly Dictionary<HotkeyAction, Hotkey> active = [];

    /// <summary>Pendant la saisie d'un raccourci, ceux de CROW sont rendus ici au lieu d'agir. null pour revenir à la normale.</summary>
    public Action<Hotkey>? Recorder { get; set; }

    public Hotkey? this[HotkeyAction action] => active.TryGetValue(action, out var h) ? h : null;

    public HotkeyAction? Owner(Hotkey hotkey) => active.Where(a => a.Value == hotkey).Select(a => (HotkeyAction?)a.Key).FirstOrDefault();

    /// <summary>Le nouveau raccourci est pris avant de rendre l'ancien : en cas de refus, rien n'a changé.</summary>
    public HotkeyResult Set(HotkeyAction action, Hotkey? wanted)
    {
        if (wanted is { } hotkey)
        {
            if (!hotkey.IsUsable) return HotkeyResult.Unusable;
            if (Owner(hotkey) is { } owner) return owner == action ? HotkeyResult.Ok : HotkeyResult.UsedByCrow;
            if (!take(hotkey)) return HotkeyResult.UsedElsewhere;
        }
        if (active.Remove(action, out var old)) give(old);
        if (wanted is { } h) active[action] = h;
        return HotkeyResult.Ok;
    }

    public void Press(Hotkey hotkey)
    {
        if (Recorder is { } recorder) recorder(hotkey);
        else if (Owner(hotkey) is { } action) run(action);
    }
}
