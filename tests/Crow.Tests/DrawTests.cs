using Xunit;
using System.Windows;
using System.Windows.Media;
using Crow.Overlay;
using Crow.Write;

namespace Crow.Tests;

public sealed class DrawTests
{
    static EditorSession Blank(Tool tool) => new(new(new("", 800, 600), new(0, 0, 800, 600), []), new(Colors.Red, 6)) { Tool = tool };

    static void Drag(EditorSession s, Point from, Point to) { s.Press(from, 10); s.MoveTo(to, false); s.Release(); s.Cancel(); }

    /// <summary>Dans l'éditeur, le deuxième geste déplacerait la forme : à l'écran, on dessine toujours.</summary>
    [Fact]
    public void A_gesture_on_a_drawing_draws_again()
    {
        var s = Blank(Tool.Rectangle);
        Drag(s, new(100, 100), new(300, 200));
        var first = s.Document.Items[0];
        Drag(s, new(300, 200), new(500, 400));
        Assert.Equal(2, s.Document.Items.Count);
        Assert.Equal(first, s.Document.Items[0]);
    }

    [Fact]
    public void Every_tool_of_the_bar_has_its_key_and_draws()
    {
        Assert.Equal(DrawWindow.Tools.Length, DrawWindow.Tools.DistinctBy(t => t.Key).Count());
        foreach (var t in DrawWindow.Tools.Where(t => t.Tool != Tool.Eraser))
        {
            var s = Blank(t.Tool);
            Drag(s, new(100, 100), new(300, 200));
            Assert.Single(s.Document.Items);
        }
    }
}
