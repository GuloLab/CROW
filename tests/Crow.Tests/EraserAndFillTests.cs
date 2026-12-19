using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class EraserAndFillTests
{
    static readonly Style Red = new(Colors.Red, 4), Amber = new(Color.FromRgb(0xFF, 0xB0, 0), 4);
    static readonly Stroke Line = new(false, [new(0, 100), new(200, 100)]) { Style = Red };
    static readonly Shape Box = new(ShapeKind.Rectangle, new(20, 20), new(180, 180)) { Style = Red };
    static CrowDocument Document(params Annotation[] items) => new(new("", 200, 200), new(0, 0, 200, 200), [.. items]);
    static EditorSession Session(Tool tool, params Annotation[] items) => new(Document(items), Red, fill: Amber) { Tool = tool };
    static Patch? None(Style style) => null;

    [Fact]
    public void A_hole_cuts_a_stroke_in_two()
    {
        var rest = Line.Erase(new(100, 100), 8)!;
        Assert.Equal([0, 90, 110, 200], rest.SelectMany(s => s.Points).Select(p => Math.Round(p.X, 6))); // gomme et demi-épaisseur
        Assert.Equal(Line.Id, rest[0].Id);
        Assert.NotEqual(Line.Id, rest[1].Id);
        Assert.Null(Line.Erase(new(100, 111), 8)); // à côté
        Assert.Equal([10, 200], Assert.Single(Line.Erase(new(0, 100), 8)!).Points.Select(p => p.X)); // un bout
    }

    [Fact]
    public void Brushing_past_a_wide_stroke_never_makes_its_ends_overlap()
    {
        var wide = Line with { Highlighter = true, Style = new(Colors.Yellow, 24) };
        Assert.Null(wide.Erase(new(100, 117), 8));
        var rest = wide.Erase(new(100, 115), 8)!;
        Assert.True(rest[1].Points[0].X - rest[0].Points[^1].X >= 24); // deux bouts ronds de 12
    }

    [Fact]
    public void Small_strokes_disappear()
    {
        Assert.Empty(new Stroke(false, [new(5, 5)]) { Style = Red }.Erase(new(6, 6), 8)!);
        Assert.Empty(new Stroke(false, [new(5, 5), new(5, 5), new(8, 5)]) { Style = Red }.Erase(new(6, 6), 8)!); // deux points confondus
    }

    [Fact]
    public void A_fast_gesture_erases_everything_on_its_way_in_one_step()
    {
        var other = Line with { Id = Guid.NewGuid(), Points = [new(0, 50), new(200, 50)] };
        var s = Session(Tool.Eraser, Line, Box, other);
        s.Press(new(100, 5), 8); // rien ici : le geste emporte les dessins, pas le cadre qu'il croise
        s.MoveTo(new(100, 195), false);
        s.Release();
        Assert.Equal([0, 90, 110, 200, 0, 90, 110, 200], s.Document.Items.OfType<Stroke>().SelectMany(i => i.Points).Select(p => Math.Round(p.X)));
        Assert.Equal(Box, s.Document.Items[2]); // l'ordre est gardé
        s.Undo();
        Assert.Equal([Line, Box, other], s.Document.Items);
    }

    [Fact]
    public void A_click_removes_another_annotation_and_only_it()
    {
        var s = Session(Tool.Eraser, Line, Box);
        s.Press(new(20, 60), 8);
        s.MoveTo(new(100, 100), false); // passe sur le trait
        s.Release();
        Assert.Equal([Line], s.Document.Items);
        s.Press(new(150, 10), 8); // dans le vide
        s.Release();
        s.Undo();
        Assert.Equal([Line, Box], s.Document.Items); // aucune étape pour rien
    }

    [Fact]
    public void Escape_gives_back_what_was_erased()
    {
        var s = Session(Tool.Eraser, Line);
        s.Press(new(100, 100), 8);
        Assert.Equal(2, s.Document.Items.Count);
        s.Cancel();
        s.Release();
        Assert.Equal([Line], s.Document.Items);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void Fill_reaches_inside_an_empty_shape()
    {
        var s = Session(Tool.Fill, Line, Box);
        s.FillAt(new(60, 60), 4, None);
        Assert.Equal((Amber.Color, Red.Color), (s.Document.Items[1].Style.Fill!.Value, s.Document.Items[1].Style.Color));
        s.Undo();
        var line = Session(Tool.Fill, Line);
        line.FillAt(new(60, 100), 4, None);
        Assert.Equal((Amber.Color, null), (line.Document.Items[0].Style.Color, line.Document.Items[0].Style.Fill));
    }

    /// <summary>Deux carrés blancs séparés par une colonne noire, avec un trou noir dans le premier.</summary>
    static BitmapSource Picture()
    {
        var p = new uint[21 * 10];
        for (int i = 0; i < p.Length; i++) p[i] = i % 21 == 10 || i == 4 * 21 + 4 ? 0xFF000000 : i % 2 == 0 ? 0xFFFFFFFF : 0xFFF0F0F0; // blanc pas tout à fait uni
        var image = BitmapSource.Create(21, 10, 96, 96, PixelFormats.Bgra32, null, p, 21 * 4);
        image.Freeze();
        return image;
    }

    [Fact]
    public void Fill_covers_one_zone_of_the_image_and_nothing_else()
    {
        var picture = Picture();
        var document = new CrowDocument(new("", 21, 10), new(0, 0, 21, 10), []);
        var s = new EditorSession(document, Red, fill: Amber) { Tool = Tool.Fill };
        s.FillAt(new(2.5, 3.5), 0, style => PatchMask.Around(picture, new(2.5, 3.5), style));
        var patch = Assert.IsType<Patch>(Assert.Single(s.Document.Items));
        Assert.Equal((new(0, 0), new(10, 10)), (patch.From, patch.To));
        Color At(int x, int y) => DocumentRenderer.ColorAt(s.Document, picture, new(x, y))!.Value;
        Assert.Equal([Amber.Color, Amber.Color, Colors.Black, Colors.Black, Colors.White], new[] { At(0, 0), At(9, 9), At(4, 4), At(10, 5), At(12, 0) });
        Assert.True(patch.Touches(new(0.5, 0.5), 0));
        Assert.False(patch.Touches(new(4.5, 4.5), 3)); // son trou laisse passer
        var back = DocumentJson.Read(DocumentJson.Write(s.Document));
        Assert.Equal(Amber.Color, DocumentRenderer.ColorAt(back, picture, new(0, 0)));
        Assert.Null(PatchMask.Around(picture, new(-1, 3), Amber));
        Assert.Null(PatchMask.Around(picture, new(3, 10), Amber));
        s.FillAt(new(2.5, 3.5), 0, None); // la même zone : sa couleur change, rien ne s'ajoute
        Assert.Single(s.Document.Items);
    }

    [Fact]
    public void Picked_color_is_the_shown_one_never_the_hidden_one()
    {
        var mask = new Redaction(new(0, 0), new(5, 5)) { Style = new(Colors.Navy, 4) };
        var document = new CrowDocument(new("", 21, 10), new(2, 2, 10, 8), [mask]);
        Assert.Equal(Colors.Navy, DocumentRenderer.ColorAt(document, Picture(), new(4.9, 4.9)));
        Assert.Equal(Colors.White, DocumentRenderer.ColorAt(document, Picture(), new(5, 5)));
        Assert.Null(DocumentRenderer.ColorAt(document, Picture(), new(1, 5))); // hors du cadre
        Assert.Null(DocumentRenderer.ColorAt(document, Picture(), new(-1e300, double.MaxValue)));
    }
}
