using System.Windows.Media;
using Crow.Write;
using Xunit;

namespace Crow.Tests;

public class HistoryTests
{
    static readonly CrowDocument Empty = new(new("", 100, 100), new(0, 0, 100, 100), []);
    static CrowDocument With(CrowDocument d, int x) => d with { Items = d.Items.Add(new Arrow(new(x, 0), new(0, x)) { Style = new(Colors.Red, 4) }) };

    [Fact]
    public void Two_hundred_steps_back_and_forth()
    {
        var history = new History(Empty);
        List<byte[]> states = [DocumentJson.Write(Empty)]; // copies indépendantes, prises à chaque étape
        for (int i = 1; i <= 200; i++)
        {
            // Ajouts, remplacements et suppressions mêlés.
            var d = history.Current;
            history.Add(i % 7 == 0 ? d with { Items = d.Items.RemoveAt(0) } : i % 3 == 0 ? d with { Items = d.Items.SetItem(0, d.Items[0] with { Style = new(Colors.Blue, i) }) } : With(d, i));
            states.Add(DocumentJson.Write(history.Current));
        }
        for (int i = 199; i >= 0; i--) { history.Undo(); Assert.Equal(states[i], DocumentJson.Write(history.Current)); }
        Assert.False(history.CanUndo);
        history.Undo(); // sans effet
        for (int i = 1; i <= 200; i++) { history.Redo(); Assert.Equal(states[i], DocumentJson.Write(history.Current)); }
        Assert.False(history.CanRedo);
        history.Redo();
        Assert.Equal(states[200], DocumentJson.Write(history.Current));
    }

    [Fact]
    public void New_change_drops_what_was_undone()
    {
        var history = new History(Empty);
        history.Add(With(Empty, 1));
        history.Undo();
        history.Add(Empty); // rien n'a changé
        Assert.True(history.CanRedo);
        var other = With(Empty, 2);
        history.Add(other);
        Assert.False(history.CanRedo);
        Assert.Same(other, history.Current);
        history.Undo();
        Assert.Same(Empty, history.Current);
    }

    [Fact]
    public void Clear_keeps_the_current_state()
    {
        var history = new History(Empty);
        var kept = With(Empty, 1);
        history.Add(kept);
        history.Add(With(kept, 2));
        history.Undo();
        history.Clear();
        Assert.Same(kept, history.Current);
        Assert.False(history.CanUndo || history.CanRedo);
    }
}
