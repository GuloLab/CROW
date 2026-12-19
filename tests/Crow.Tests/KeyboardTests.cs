using System.Windows;
using System.Windows.Media;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

/// <summary>NFR-05 : l'éditeur entier sans souris.</summary>
public class KeyboardTests
{
    static EditorSession Session(Tool tool) => new(new(new("", 400, 300), new(0, 0, 400, 300), []), new(Colors.Red, 4)) { Tool = tool };

    [Theory]
    [InlineData(Tool.Arrow)] [InlineData(Tool.Line)] [InlineData(Tool.Rectangle)] [InlineData(Tool.Ellipse)] [InlineData(Tool.Step)]
    [InlineData(Tool.Pen)] [InlineData(Tool.Highlighter)] [InlineData(Tool.Redact)] [InlineData(Tool.Effect)]
    public void Place_move_and_grow(Tool tool)
    {
        var s = Session(tool);
        s.Place(new(200, 150), 100);
        Rect Box() => DocumentRenderer.Outline(s.Document.Items.Single()).Bounds;
        var placed = Box();
        Assert.NotNull(s.Selected);
        Assert.True(new Rect(0, 0, 400, 300).Contains(placed) && placed.Contains(new Point(200, 150)));
        s.Nudge(new(10, 0)); s.Nudge(new(10, 0)); s.Commit();
        Assert.Equal(placed.X + 20, Box().X, 6);
        double before = Box().Width;
        s.Grow(new(10, 0)); s.Commit();
        Assert.True(Box().Width > before);
        s.Undo(); s.Undo();
        Assert.Equal(placed, Box());
        s.Undo();
        Assert.Empty(s.Document.Items);
    }

    [Fact]
    public void Place_a_text_then_make_it_bigger()
    {
        var s = Session(Tool.Text);
        s.Place(new(900, 150), 100); // hors de l'image : ramené au bord
        s.SetText("ici");
        s.Commit();
        var note = (TextNote)s.Document.Items.Single();
        Assert.Equal(new(400, 150), note.At);
        s.Grow(new(1, 0)); s.Commit();
        Assert.Equal(note.Size + 1, ((TextNote)s.Document.Items.Single()).Size);
    }

    [Fact]
    public void Walk_through_annotations()
    {
        var s = Session(Tool.Select);
        s.SelectNext(1); // document vide
        Assert.Null(s.Selected);
        s.Tool = Tool.Arrow; s.Place(new(50, 50), 40);
        s.Tool = Tool.Step; s.Place(new(200, 50), 40);
        s.Cancel();
        s.SelectNext(1); Assert.IsType<Arrow>(s.Selected);
        Assert.Equal(Tool.Select, s.Tool);
        s.SelectNext(1); Assert.IsType<Step>(s.Selected);
        s.SelectNext(1); Assert.IsType<Arrow>(s.Selected);
        s.SelectNext(-1); Assert.IsType<Step>(s.Selected);
    }

    [Fact]
    public void Frame_by_keyboard()
    {
        var s = Session(Tool.Crop);
        s.Grow(new(-100, 0)); s.Grow(new(0, -50)); s.Nudge(new(10, 10));
        Assert.Equal(new(10, 10, 300, 250), s.Frame);
        s.Grow(new(-1000, 1000));
        Assert.Equal(new(10, 10, 1, 290), s.Frame);
        s.Tool = Tool.Select;
        Assert.Equal(new(10, 10, 1, 290), s.Document.Crop);
    }
}
