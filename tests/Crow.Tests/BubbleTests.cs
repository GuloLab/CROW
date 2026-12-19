using System.Windows;
using System.Windows.Media;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class BubbleTests
{
    static readonly Style Red = new(Colors.Red, 4), Paper = new(Colors.Red, 4, Colors.White);
    static EditorSession Session(Tool tool, params Annotation[] items) => new(new(new("", 400, 400), new(0, 0, 400, 400), [.. items]), Red, new("Segoe UI", 20), bubble: Paper) { Tool = tool };
    static TextNote Only(EditorSession s) => Assert.IsType<TextNote>(Assert.Single(s.Document.Items));

    [Theory]
    [InlineData(Tool.Bubble, false)]
    [InlineData(Tool.OvalBubble, true)]
    public void Drag_from_the_target_then_type(Tool tool, bool oval)
    {
        var s = Session(tool);
        s.Press(new(50, 300), 8);
        s.MoveTo(new(200, 100), false);
        Assert.Single(s.Document.Items); // visible pendant le geste
        s.Release();
        Assert.NotNull(s.Typing);
        s.SetText("Ici");
        Assert.Equal("Ici", Assert.IsType<TextNote>(Assert.Single(s.Shown.Items)).Text); // et pendant la frappe
        s.Commit();
        Assert.Equal((new(new(50, 300), oval), Paper, "Ici"), (Only(s).Balloon!, Only(s).Style, Only(s).Text));
        s.Undo();
        Assert.Empty(s.Document.Items); // geste et texte : une seule étape
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void Simple_click_places_one_and_an_empty_one_disappears()
    {
        var s = Session(Tool.Bubble);
        s.Press(new(200, 200), 8);
        s.Release();
        Assert.Equal(new(200, 200), s.Typing!.Balloon!.Tail);
        s.Commit();
        Assert.Empty(s.Document.Items);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void Click_on_a_text_edits_it()
    {
        var note = new TextNote(new(100, 100), "Déjà là", "Segoe UI", 20) { Style = Red };
        var s = Session(Tool.Bubble, note);
        s.Press(new(110, 110), 4);
        s.Release();
        Assert.Equal(note, s.Typing);
    }

    [Fact]
    public void Tail_moves_alone_and_the_bubble_moves_whole()
    {
        var note = new TextNote(new(100, 100), "Ici", "Segoe UI", 20, Balloon: new(new(50, 300), false)) { Style = Paper };
        var aimed = (TextNote)note.Resize(1, new(60, 310), false);
        Assert.Equal(note with { Balloon = new(new(60, 310), false) }, aimed);
        Assert.Equal([new(110, 120), new(60, 320)], new[] { ((TextNote)note.Move(new(10, 20))).At, ((TextNote)note.Move(new(10, 20))).Balloon!.Tail });
        var larger = (TextNote)note.Resize(0, note.Handles()[0] + new Vector(40, 30), false);
        Assert.True(larger.Size > note.Size);
        Assert.Equal((note.At, note.Balloon), (larger.At, larger.Balloon));
        Assert.True(note.Touches(new(60, 280), 4)); // par la pointe aussi
    }

    [Fact]
    public void Look_follows_the_chosen_text()
    {
        var s = Session(Tool.Select, new TextNote(new(100, 100), "a", "Segoe UI", 20, Italic: true) { Style = Red });
        s.SelectNext(1);
        Assert.True(s.Look.Italic);
        s.SetLook(s.Look with { Bold = true, Align = TextAlign.Center });
        Assert.Equal((true, true, TextAlign.Center), (Only(s).Bold, Only(s).Italic, Only(s).Align));
    }

    /// <summary>Le texte aligné reste dans son cadre, sans nouveau retour à la ligne.</summary>
    [Theory]
    [InlineData(TextAlign.Left)]
    [InlineData(TextAlign.Center)]
    [InlineData(TextAlign.Right)]
    public void Alignment_keeps_the_box(TextAlign align)
    {
        TextNote Note(TextAlign a) => new(new(50, 50), "court\nune ligne bien plus longue", "Segoe UI", 20, Align: a) { Style = Red };
        Assert.Equal(DocumentRenderer.BoxOf(Note(TextAlign.Left)), DocumentRenderer.BoxOf(Note(align)));
    }
}
