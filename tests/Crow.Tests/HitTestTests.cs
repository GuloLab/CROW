using System.Windows;
using System.Windows.Media;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class HitTestTests
{
    static readonly Style Thin = new(Colors.Red, 2), Filled = new(Colors.Red, 2, Colors.Blue);
    static readonly Arrow Arrow = new(new(0, 0), new(100, 0)) { Style = Thin };
    static readonly Shape Line = new(ShapeKind.Line, new(0, 50), new(100, 50)) { Style = Thin };
    static readonly Shape Box = new(ShapeKind.Rectangle, new(200, 100), new(0, 0)) { Style = Thin }; // tracé à l'envers
    static readonly Shape Solid = new(ShapeKind.Ellipse, new(20, 20), new(120, 80)) { Style = Filled };
    static CrowDocument Document(params Annotation[] items) => new(new("", 400, 400), new(0, 0, 400, 400), [.. items]);

    [Theory]
    [InlineData(50, 53, true)] // à côté d'un trait de 2 px, dans la marge de 4
    [InlineData(50, 56, false)]
    [InlineData(103, 50, true)] // juste après l'extrémité
    [InlineData(110, 50, false)]
    public void Thin_line_is_easy_to_grab(double x, double y, bool hit) => Assert.Equal(hit, Document(Line).Hit(new(x, y), 4) is not null);

    [Fact]
    public void Gaps_of_a_dotted_line_are_part_of_it() => Assert.All(Enumerable.Range(0, 100), x => Assert.NotNull(Document(Line with { Style = new(Colors.Red, 8, Dash: Dash.Dotted) }).Hit(new(x, 50), 1)));

    [Fact]
    public void Inside_counts_only_when_filled()
    {
        Assert.Null(Document(Box).Hit(new(100, 50), 4));
        Assert.Equal(Box, Document(Box).Hit(new(100, 2), 4));
        Assert.Equal(Solid, Document(Solid).Hit(new(70, 50), 4));
        Assert.Null(Document(Solid).Hit(new(22, 22), 1)); // coin du cadre, hors de l'ellipse
        Assert.Equal(Arrow, Document(Arrow).Hit(new(95, 1), 1)); // dans la pointe
    }

    [Fact]
    public void Topmost_wins_and_an_empty_shape_lets_through()
    {
        Assert.Equal(Solid, Document(Line, Solid).Hit(new(70, 50), 4));
        Assert.Equal(Line, Document(Solid, Line).Hit(new(70, 50), 4));
        Assert.Equal(Line, Document(Line, Box).Hit(new(70, 50), 4));
    }

    [Fact]
    public void Every_handle_moves_only_its_side()
    {
        foreach (var (i, h) in Box.Handles().Index())
        {
            var moved = (Shape)Box.Resize(i, h + new Vector(7, 9), constrain: false);
            var box = new Rect(moved.From, moved.To);
            Assert.Equal(h.X == 0 ? (7, 200) : h.X == 200 ? (0, 207) : (0, 200), (box.Left, box.Right));
            Assert.Equal(h.Y == 0 ? (9, 100) : h.Y == 100 ? (0, 109) : (0, 100), (box.Top, box.Bottom)); // un milieu ne bouge que dans un sens
            Assert.Equal(Box, moved.Resize(i, h, constrain: false));
        }
    }

    [Theory]
    [InlineData(100, 10, 100, 0)]
    [InlineData(60, 50, 55, 55)]
    [InlineData(-3, 80, 0, 80)]
    public void Shift_snaps_lines_to_45_degrees(double x, double y, double toX, double toY) =>
        Assert.Equal(new Point(toX, toY), ((Arrow)Arrow.Resize(1, new(x, y), constrain: true)).To);

    [Fact]
    public void Shift_keeps_boxes_square()
    {
        var s = (Shape)Box.Resize(7, new(150, 130), constrain: true); // coin de To, l'opposé est (200, 100)
        Assert.Equal((new Point(200, 100), new Point(150, 150)), (s.From, s.To));
    }

    static EditorSession Session(Tool tool, params Annotation[] items) => new(Document(items), Thin) { Tool = tool };
    static void Drag(EditorSession s, Point from, params Point[] to)
    {
        s.Press(from, 8);
        foreach (var p in to) s.MoveTo(p, constrain: false);
        s.Release();
    }

    [Fact]
    public void Drawing_is_one_step_and_selects_the_shape()
    {
        var s = Session(Tool.Arrow);
        Drag(s, new(10.4, 10), new(30, 30), new(50, 40), new(90, 60));
        var arrow = Assert.IsType<Arrow>(Assert.Single(s.Document.Items));
        Assert.Equal((new Point(10, 10), new Point(90, 60)), (arrow.From, arrow.To));
        Assert.Equal(arrow, s.Selected);
        s.Undo();
        Assert.Empty(s.Document.Items);
        Assert.Null(s.Selected);
        Assert.False(s.CanUndo);
        s.Redo();
        Assert.Equal(arrow, Assert.Single(s.Document.Items));
    }

    [Fact]
    public void Shape_just_drawn_can_be_moved_with_the_same_tool()
    {
        var s = Session(Tool.Line);
        Drag(s, new(10, 10), new Point(110, 10));
        Drag(s, new(60, 10), new Point(60, 40));
        Assert.Equal(new Point(10, 40), ((Shape)Assert.Single(s.Document.Items)).From);
    }

    [Fact]
    public void Click_selects_and_changes_nothing()
    {
        foreach (var tool in new[] { Tool.Select, Tool.Rectangle })
        {
            var s = Session(tool, Line);
            Drag(s, new(50, 51), new Point(52, 52)); // main qui tremble
            Assert.Equal(Line, s.Selected);
            Assert.False(s.CanUndo);
            Drag(s, new(300, 300));
            Assert.Null(s.Selected);
        }
    }

    [Fact]
    public void Move_resize_restyle_delete_duplicate()
    {
        var s = Session(Tool.Select, Line);
        Drag(s, new(50, 50), new Point(60, 70));
        Assert.Equal(Line with { From = new(10, 70), To = new(110, 70) }, s.Selected);
        Drag(s, new(110, 70), new Point(120, 100)); // par la poignée
        Assert.Equal(Line with { From = new(10, 70), To = new(120, 100) }, s.Selected);
        s.SetStyle(Filled);
        Assert.Equal(Filled, s.Selected!.Style);
        s.Duplicate();
        Assert.Equal(2, s.Document.Items.Count);
        Assert.Equal(2, s.Document.Items.Select(i => i.Id).Distinct().Count());
        s.Delete();
        Assert.Equal(Line.Id, Assert.Single(s.Document.Items).Id);
        for (int i = 0; i < 5; i++) { Assert.True(s.CanUndo); s.Undo(); }
        Assert.False(s.CanUndo);
        Assert.Equal(Line, Assert.Single(s.Document.Items));
    }

    [Fact]
    public void Escape_abandons_the_gesture()
    {
        var s = Session(Tool.Select, Line);
        s.Press(new(50, 50), 8);
        s.MoveTo(new(90, 90), constrain: false);
        s.Cancel();
        s.MoveTo(new(99, 99), constrain: false); // bouton encore enfoncé
        s.Release();
        Assert.Equal(Line, Assert.Single(s.Document.Items));
        Assert.False(s.CanUndo);
        Assert.Equal(Line, s.Selected);
        s.Cancel();
        Assert.Null(s.Selected);
    }

    [Fact]
    public void Held_arrow_key_is_one_step()
    {
        var s = Session(Tool.Select, Line);
        Drag(s, new(50, 50));
        for (int i = 0; i < 5; i++) s.Nudge(new(1, 0));
        s.Commit();
        s.Nudge(new(0, 10)); // pas encore terminé quand on annule
        s.Undo();
        Assert.Equal(Line with { From = new(5, 50), To = new(105, 50) }, s.Selected);
        s.Undo();
        Assert.Equal(Line, s.Selected);
    }
}
