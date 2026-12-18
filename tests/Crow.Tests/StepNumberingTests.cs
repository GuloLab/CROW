using System.Windows;
using System.Windows.Media;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class StepNumberingTests
{
    static readonly Style Red = new(Colors.Red, 4);
    static EditorSession Session(Tool tool) => new(new(new("", 400, 400), new(0, 0, 400, 400), []), Red) { Tool = tool };
    static void Click(EditorSession s, double x, double y) { s.Press(new(x, y), 8); s.Release(); }
    static int[] Numbers(EditorSession s) => [.. s.Document.Items.OfType<Step>().Select(s.Document.NumberOf)];

    [Fact]
    public void Deleting_the_second_step_renumbers_the_third()
    {
        var s = Session(Tool.Step);
        Click(s, 50, 50); Click(s, 150, 50); Click(s, 250, 50);
        Assert.Equal([1, 2, 3], Numbers(s));
        var third = (Step)s.Selected!;
        Click(s, 150, 50); // avec l'outil étape, cliquer sur une étape la choisit
        s.Delete();
        Assert.Equal([1, 2], Numbers(s));
        Assert.Equal(2, s.Document.NumberOf(third));
        s.Undo();
        Assert.Equal(3, s.Document.NumberOf(third));
    }

    [Fact]
    public void Step_goes_on_top_of_a_selected_shape()
    {
        var s = Session(Tool.Rectangle);
        s.SetStyle(Red with { Fill = Colors.Blue });
        s.Press(new(10, 10), 8); s.MoveTo(new(200, 200), false); s.Release();
        s.Tool = Tool.Step;
        Click(s, 100, 100);
        Assert.IsType<Step>(s.Selected);
        s.Undo();
        Assert.Single(s.Document.Items); // une seule étape d'annulation
    }

    [Fact]
    public void Step_and_text_resize_from_their_handle()
    {
        Annotation step = new Step(new(100, 100), 40) { Style = Red }, text = new TextNote(new(10, 10), "abc", "Segoe UI", 20) { Style = Red };
        Assert.Equal(80, ((Step)step.Resize(0, new(140, 100), false)).Size);
        Assert.Equal(16, ((Step)step.Resize(0, new(100, 100), false)).Size);
        var corner = text.Handles()[0];
        Assert.Equal(40, ((TextNote)text.Resize(0, new Point(10, 10) + (corner - new Point(10, 10)) * 2, false)).Size);
        Assert.Equal(8, ((TextNote)text.Resize(0, new(-50, -50), false)).Size);
    }

    [Fact]
    public void Number_is_readable_on_any_color()
    {
        static double Light(Color c) { static double L(byte v) => v <= 10 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4); return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B) + 0.05; }
        for (int i = 0; i < 4096; i++)
        {
            var back = Color.FromRgb((byte)((i >> 8) * 17), (byte)((i >> 4 & 15) * 17), (byte)((i & 15) * 17));
            double a = Light(back), b = Light(DocumentRenderer.Readable(back));
            Assert.True(Math.Max(a, b) / Math.Min(a, b) >= 4.5, back.ToString());
        }
    }

    [Fact]
    public void Typing_is_one_step()
    {
        var s = Session(Tool.Text);
        Click(s, 50, 100);
        Assert.NotNull(s.Typing);
        Assert.Empty(s.Shown.Items);
        s.SetText("É"); s.SetText("Éléphant\r\nœuvre");
        s.SetStyle(Red with { Color = Colors.Blue }); // pendant la saisie
        s.SetLook(new("Arial", 32));
        s.Commit();
        var note = Assert.IsType<TextNote>(Assert.Single(s.Document.Items));
        Assert.Equal(("Éléphant\nœuvre", "Arial", 32, Colors.Blue), (note.Text, note.Font, note.Size, note.Style.Color));
        Click(s, note.At.X + 5, note.At.Y + 5); // reprendre le texte, sans rien changer
        Assert.Equal(note, s.Typing);
        s.Commit();
        s.Undo();
        Assert.Empty(s.Document.Items);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void Empty_text_leaves_nothing()
    {
        var s = Session(Tool.Text);
        Click(s, 50, 100);
        s.SetText("  \n");
        s.Commit();
        Assert.False(s.CanUndo);
        Click(s, 50, 100);
        s.SetText("abc");
        s.Type((TextNote)s.Selected!); // valide puis rouvre
        s.SetText("");
        s.Commit();
        Assert.Empty(s.Document.Items);
        s.Undo();
        Assert.Single(s.Document.Items);
    }

    [Theory]
    [InlineData("file:///C:/Windows/Fonts/#Arial")]
    [InlineData(@"\\serveur\partage\#Police")]
    [InlineData("Police absente")]
    public void Font_that_is_not_installed_falls_back(string font)
    {
        static TextNote With(string font) => new(new(0, 0), "Texte", font, 20) { Style = Red };
        Assert.Equal(DocumentRenderer.Outline(With(DocumentRenderer.DefaultFont)).Bounds, DocumentRenderer.Outline(With(font)).Bounds);
    }
}
