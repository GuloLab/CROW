using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

[Collection(typeof(TimedTests))]
public class StrokeTests
{
    static readonly Style Red = new(Colors.Red, 4), Marker = new(Colors.Yellow, 24);
    static EditorSession Session(Tool tool) => new(new(new("", 400, 400), new(0, 0, 400, 400), []), Red, marker: Marker) { Tool = tool };

    static void Draw(EditorSession s, bool constrain, params Point[] points)
    {
        s.Press(points[0], 8);
        foreach (var p in points.Skip(1)) s.MoveTo(p, constrain);
        s.Release();
    }

    [Fact]
    public void A_highlighter_crossing_itself_keeps_one_tint()
    {
        var white = BitmapSource.Create(200, 200, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat((byte)255, 200 * 200 * 4).ToArray(), 800);
        var stroke = new Stroke(true, [new(20, 100), new(180, 100), new(180, 20), new(100, 20), new(100, 180), new(100, 60)]) { Style = Marker }; // croisement et aller-retour
        var pixels = new int[200 * 200];
        DocumentRenderer.Flatten(new(new("", 200, 200), new(0, 0, 200, 200), [stroke]), white).CopyPixels(pixels, 800, 0);
        int At(int x, int y) => pixels[y * 200 + x];
        Assert.NotEqual(-1, At(50, 100));
        Assert.Equal(At(50, 100), At(100, 100)); // au croisement
        Assert.Equal(At(50, 100), At(100, 150)); // repassé
        Assert.Equal(At(50, 100), At(180, 100)); // à l'angle
        Assert.InRange(At(50, 100) & 255, 140, 165); // l'image reste visible dessous
    }

    [Fact]
    public void Simplified_stroke_stays_within_half_a_pixel()
    {
        Point[] raw = [.. Enumerable.Range(0, 5000).Select(i => new Point(Math.Round(200 + i / 30.0 * Math.Cos(i * 0.01)), Math.Round(200 + i / 30.0 * Math.Sin(i * 0.01))))]; // souris : pixels entiers
        var kept = AnnotationEditing.Simplify([.. raw], 0.5);
        Assert.InRange(kept.Length, 10, 1500);
        Assert.Equal((raw[0], raw[^1]), (kept[0], kept[^1]));
        Assert.All(raw, p => Assert.True(Enumerable.Range(1, kept.Length - 1).Min(i => Distance(p, kept[i - 1], kept[i])) <= 0.5 + 1e-9));
        Assert.Equal((IEnumerable<Point>)[new(0, 0), new(100, 0), new(50, 0)], AnnotationEditing.Simplify([new(0, 0), new(40, 0), new(100, 0), new(70, 0), new(50, 0)], 0.5).AsEnumerable()); // aller-retour

        static double Distance(Point p, Point a, Point b) { var ab = b - a; return (p - (a + ab * (ab.LengthSquared == 0 ? 0 : Math.Clamp((p - a) * ab / ab.LengthSquared, 0, 1)))).Length; }
    }

    [Fact]
    public void One_gesture_is_one_undo_and_crossing_strokes_stay_in_place()
    {
        var s = Session(Tool.Pen);
        Draw(s, false, new(50, 50), new(70, 80), new(100, 50));
        Draw(s, false, new(70, 80), new(70, 120)); // part du premier trait
        Draw(s, false, new Point(72, 82)); // simple clic : un point
        Assert.Equal([3, 2, 1], s.Document.Items.Select(i => ((Stroke)i).Points.Length));
        Assert.Null(s.Selected);
        s.Undo(); s.Undo(); s.Undo();
        Assert.Empty(s.Document.Items);
        Assert.False(s.CanUndo);

        s.Press(new(10, 10), 8); s.MoveTo(new(90, 90), false); s.Cancel(); s.Release(); // Échap pendant le geste
        Assert.Empty(s.Document.Items);
        Draw(s, true, new(10, 100), new(60, 120), new(200, 106)); // Maj : ligne droite
        Assert.Equal((IEnumerable<Point>)[new(10, 100), new(200, 100)], ((Stroke)s.Document.Items[0]).Points.AsEnumerable());
    }

    [Fact]
    public void Highlighter_has_its_own_style()
    {
        var s = Session(Tool.Highlighter);
        Assert.Equal(Marker, s.Style);
        Draw(s, false, new(50, 50), new(150, 50));
        s.SetStyle(Marker with { Thickness = 16 }); // pour le prochain : aucun n'est choisi
        Assert.Equal(Marker, s.Document.Items[0].Style);
        s.Tool = Tool.Arrow;
        Assert.Equal(Red, s.Style);
        Draw(s, false, new(50, 200), new(150, 200));
        Assert.Equal(Red, s.Document.Items[1].Style);
        s.Tool = Tool.Select;
        Draw(s, false, new Point(100, 50));
        Assert.Equal((s.Document.Items[0], Marker), (s.Selected, s.Style));
        s.SetStyle(Marker with { Color = Colors.Lime });
        Assert.Equal(Colors.Lime, s.Document.Items[0].Style.Color);
        s.Tool = Tool.Rectangle;
        Assert.Equal((null, Red), (s.Selected, s.Style));
    }

    [Fact]
    public void Stroke_is_moved_and_stretched()
    {
        var s = new Stroke(false, [new(10, 10), new(50, 30), new(90, 10), new(50, 50)]) { Style = Red with { Fill = Colors.Blue } };
        Assert.True(s.Touches(new(30, 22), 4));
        Assert.False(s.Touches(new(50, 18), 4)); // entouré, mais un trait n'a pas d'intérieur
        Assert.Equal(new(15, 17), ((Stroke)s.Move(new(5, 7))).Points[0]);
        foreach (var (i, h) in s.Handles().Index())
        {
            var big = (Stroke)s.Resize(i, h + new Vector(8, 8), false);
            Assert.Equal(s.Points.AsEnumerable(), ((Stroke)big.Resize(i, h, false)).Points.Select(p => new Point(Math.Round(p.X, 6), Math.Round(p.Y, 6))));
        }
        var wide = (Stroke)s.Resize(7, new(170, 60), constrain: true); // deux fois plus large : deux fois plus haut
        Assert.Equal((IEnumerable<Point>)[new(10, 10), new(90, 50), new(170, 10), new(90, 90)], wide.Points.AsEnumerable());
        var line = new Stroke(true, [new(10, 10), new(90, 10)]) { Style = Marker };
        Assert.Equal((IEnumerable<Point>)[new(10, 10), new(120, 10)], ((Stroke)line.Resize(1, new(120, 14), constrain: true)).Points.AsEnumerable());
        var flat = new Stroke(true, [new(10, 10), new(90, 10), new(40, 10)]) { Style = Marker };
        Assert.All(((Stroke)flat.Resize(7, new(120, 40), false)).Points, p => Assert.Equal(10, p.Y)); // sans hauteur : rien à étirer
    }

    /// <summary>Le coût de chaque point ajouté à un tracé déjà long, sans l'affichage.</summary>
    [Fact]
    public void Long_stroke_is_cheap_to_extend()
    {
        var s = Session(Tool.Pen);
        s.Press(new(0, 0), 8);
        s.MoveTo(default, false, Enumerable.Range(0, 5000).Select(i => new Point(i % 400, i / 13.0)));
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) s.MoveTo(new(i, 399), false);
        Assert.True(watch.ElapsedMilliseconds < 300, $"{watch.ElapsedMilliseconds} ms pour 100 points");
        s.Release();
        Assert.Single(s.Document.Items);
    }
}
