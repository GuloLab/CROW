using System.Windows;
using System.Windows.Media;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

/// <summary>Flèches reliées aux formes, et aimantation (WRT-16, WRT-17).</summary>
public class ConnectorTests
{
    static readonly Style Red = new(Colors.Red, 4);
    static Shape Box(double x, double y, double width = 100, double height = 60, Color? fill = null) => new(ShapeKind.Rectangle, new(x, y), new(x + width, y + height)) { Style = Red with { Fill = fill } };
    static EditorSession Session(params Annotation[] items) => new(new(new("", 1000, 800), new(0, 0, 1000, 800), [.. items]), Red) { Tool = Tool.Select, Magnetic = true };
    static void Drag(EditorSession s, Point from, Point to) { s.Press(from, 8); s.MoveTo(to, false); s.Release(); }
    static Arrow TheArrow(EditorSession s) => s.Document.Items.OfType<Arrow>().Single();

    /// <summary>Deux boîtes côte à côte et une flèche tracée de l'une à l'autre.</summary>
    static EditorSession Pair()
    {
        var s = Session(Box(100, 100, fill: Colors.White), Box(400, 100, fill: Colors.White));
        s.Tool = Tool.Arrow;
        Drag(s, new(150, 120), new(450, 140));
        s.Tool = Tool.Select;
        return s;
    }

    [Fact]
    public void An_arrow_drawn_from_shape_to_shape_is_linked_and_follows()
    {
        var s = Pair();
        var items = s.Document.Items;
        Assert.Equal((items[0].Id, items[1].Id), (TheArrow(s).Start, TheArrow(s).End));
        Assert.Equal((new Point(202, 130), new Point(398, 130)), (TheArrow(s).From, TheArrow(s).To)); // au bord du contour, épaisseur comprise
        Drag(s, new(450, 150), new(450, 550));
        var arrow = TheArrow(s);
        Assert.True(arrow.To.Y > 450 && arrow.From.Y > 130, arrow.ToString());
        s.Undo();
        Assert.Equal(new(398, 130), TheArrow(s).To);
        Assert.Equal(7, s.Document.FormatVersion);
    }

    [Fact]
    public void A_deleted_shape_frees_the_end()
    {
        var s = Pair();
        Drag(s, new(120, 150), new(120, 150));
        s.Delete();
        Assert.Equal((null, new Point(202, 130), new Point(398, 130)), (TheArrow(s).Start, TheArrow(s).From, TheArrow(s).To));
        Assert.NotNull(TheArrow(s).End);
        s.Undo();
        Assert.NotNull(TheArrow(s).Start);
    }

    [Fact]
    public void A_moved_group_keeps_its_links()
    {
        var s = Session([.. Enumerable.Range(0, 5).Select(i => Box(50 + 150 * i, 100))]);
        s.SelectAll();
        s.Connect();
        Assert.Equal(4, s.Document.Items.OfType<Arrow>().Count());
        s.SelectAll();
        s.ToggleGroup();
        var links = s.Document.Items.OfType<Arrow>().Select(a => (a.Start, a.End)).ToList();
        s.Nudge(new(10, 33));
        s.Commit();
        Assert.Equal(links, s.Document.Items.OfType<Arrow>().Select(a => (a.Start, a.End)));
        Assert.Equal((new Point(162, 163), new Point(208, 163)), s.Document.Items.OfType<Arrow>().Select(a => (a.From, a.To)).First());
    }

    [Fact]
    public void Copies_are_linked_to_each_other()
    {
        var s = Pair();
        s.SelectAll();
        s.Duplicate();
        var copies = s.Selection;
        var arrow = Assert.IsType<Arrow>(copies[2]);
        Assert.Equal((copies[0].Id, copies[1].Id), (arrow.Start, arrow.End));
        Drag(s, new(1, 1), new(1, 1));
        Drag(s, new(300, 130), new(300, 130)); // la flèche d'origine seule : sa copie est libre
        s.Duplicate();
        Assert.Equal((null, null), (((Arrow)s.Selected!).Start, ((Arrow)s.Selected!).End));
    }

    [Fact]
    public void An_arrow_moved_alone_comes_off()
    {
        var s = Pair();
        Drag(s, new(300, 130), new(300, 330));
        Assert.Equal((null, null, new Point(202, 330)), (TheArrow(s).Start, TheArrow(s).End, TheArrow(s).From));
    }

    [Fact]
    public void An_arrow_may_point_inside_an_empty_frame()
    {
        var s = Session(Box(100, 100, 600, 400));
        s.Tool = Tool.Arrow;
        Drag(s, new(300, 300), new(400, 350));
        Assert.Equal((null, null, new Point(400, 350)), (TheArrow(s).Start, TheArrow(s).End, TheArrow(s).To));
        s.Undo();
        s.Magnetic = false; // Ctrl maintenu
        Drag(s, new(300, 300), new(702, 300));
        Assert.Null(TheArrow(s).End);
    }

    [Theory]
    [InlineData(ShapeKind.Ellipse)]
    [InlineData(ShapeKind.Diamond)]
    [InlineData(ShapeKind.Star)]
    public void Ends_stop_at_any_outline(ShapeKind kind)
    {
        Shape a = new(kind, new(100, 100), new(200, 200)) { Style = Red, Angle = kind == ShapeKind.Star ? 20 : 0 }, b = Box(600, 420);
        var arrow = new Arrow(default, default) { Style = Red, Start = a.Id, End = b.Id };
        var linked = (Arrow)new CrowDocument(new("", 1000, 800), new(0, 0, 1000, 800), [a, b, arrow]).Relinked().Items[2];
        Assert.True(DocumentRenderer.Outline(a).StrokeContains(new Pen(Brushes.Black, 8), linked.From), linked.ToString());
        Assert.False(DocumentRenderer.Outline(a).FillContains(linked.From));
    }

    [Fact]
    public void Moving_aligns_with_a_neighbour()
    {
        var s = Session(Box(100, 100), Box(400, 300));
        s.Press(new(400, 320), 8);
        s.MoveTo(new(300, 124), false); // 104 au lieu de 100
        Assert.Equal(new(300, 100), ((Shape)s.Document.Items[1]).From);
        Assert.NotEmpty(s.Guides);
        s.Magnetic = false;
        s.MoveTo(new(300, 124), false);
        Assert.Equal(new(300, 104), ((Shape)s.Document.Items[1]).From);
        Assert.Empty(s.Guides);
        s.Release();
    }

    /// <summary>S'aligner ou se relier à ce que l'on ne voit pas ne s'explique pas.</summary>
    [Fact]
    public void Hidden_annotations_attract_nothing()
    {
        var hidden = Box(100, 100, fill: Colors.White) with { Hidden = true };
        var s = Session(hidden, Box(400, 300));
        s.Press(new(400, 320), 8);
        s.MoveTo(new(300, 124), false);
        Assert.Equal(new(300, 104), ((Shape)s.Document.Items[1]).From);
        s.Cancel();
        s.Tool = Tool.Arrow;
        Drag(s, new(700, 700), new(150, 120));
        Assert.Null(TheArrow(s).End);
    }

    [Fact]
    public void Aligning_keeps_the_links_of_what_was_already_in_place()
    {
        var s = Pair();
        Drag(s, new(700, 300), new(700, 300));
        var arrow = TheArrow(s);
        double left = DocumentRenderer.Outline(arrow).Bounds.Left;
        var far = Box(600, 500);
        s = Session([.. s.Document.Items, far]);
        s.Choose([arrow.Id, far.Id]);
        s.Align(Edge.Left);
        Assert.Equal(left, DocumentRenderer.Outline(s.Document.Items[3]).Bounds.Left, 1.0);
        Assert.Equal((arrow.Start, arrow.End), (TheArrow(s).Start, TheArrow(s).End));
    }

    [Fact]
    public void Drawing_and_resizing_align_too()
    {
        var s = Session(Box(100, 100));
        s.Tool = Tool.Rectangle;
        Drag(s, new(300, 100), new(380, 157));
        Assert.Equal(new(380, 160), ((Shape)s.Document.Items[1]).To);
        Drag(s, new(380, 130), new(497, 133)); // poignée de droite : seule la largeur change, attirée par le milieu de l'image
        Assert.Equal(new(500, 160), ((Shape)s.Document.Items[1]).To);
    }

    [Fact]
    public void A_link_survives_the_project_and_belongs_to_lines_only()
    {
        var d = Pair().Document;
        Assert.Equal(d.Items, DocumentJson.Read(DocumentJson.Write(d)).Items);
        var bad = d with { Items = [Box(0, 0) with { Start = Guid.NewGuid() }] };
        Assert.Throws<System.IO.InvalidDataException>(() => DocumentJson.Read(DocumentJson.Write(bad)));
    }
}
