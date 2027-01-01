using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

public class CropTests
{
    static readonly Arrow Arrow = new(new(20, 20), new(150, 80)) { Style = new(Colors.Red, 4) };
    static EditorSession Session() => new(new(new("", 200, 100), new(0, 0, 200, 100), [Arrow]), Arrow.Style) { Tool = Tool.Crop };

    static void Drag(EditorSession s, Point from, Point to, bool constrain = false) { s.Press(from, 4); s.MoveTo(to, constrain); s.Release(); }

    [Fact]
    public void Crop_undo_and_restore()
    {
        var source = BitmapSource.Create(200, 100, 96, 96, PixelFormats.Bgra32, null, new byte[200 * 100 * 4], 800);
        (int, int) Exported(EditorSession s) { var i = DocumentRenderer.Flatten(s.Document, source); return (i.PixelWidth, i.PixelHeight); }

        var s = Session();
        Drag(s, new(30, 10), new(130.4, 70.4));
        Assert.Equal(new(30, 10, 100, 60), s.Frame);
        Assert.Equal((200, 100), Exported(s)); // pas encore validé
        Assert.Equal(s.Document.Whole, s.Shown.Crop); // l'image entière reste visible
        s.Tool = Tool.Select;
        Assert.Equal((100, 60), Exported(s));
        Assert.Equal(Arrow, s.Document.Items[0]); // à la même place sur l'image
        Assert.Equal(new(30, 10, 100, 60), s.Shown.Crop);
        Assert.Null(s.Frame);

        s.Undo();
        Assert.Equal((200, 100), Exported(s));
        Assert.False(s.CanUndo);
        s.Redo();
        Assert.Equal((100, 60), Exported(s));

        s.Tool = Tool.Crop;
        s.ResetFrame();
        Assert.Equal((200, 100), Exported(s));
        s.Undo(); // le rétablissement s'annule aussi
        Assert.Equal((100, 60), Exported(s));
    }

    [Fact]
    public void Frame_is_adjusted_by_handles_and_moved_from_inside()
    {
        var s = Session();
        Drag(s, new(0, 50), new(40, 50)); // bord gauche de l'image entière
        Assert.Equal(new(40, 0, 160, 100), s.Frame);
        Drag(s, new(200, 100), new(120, 60)); // coin
        Assert.Equal(new(40, 0, 80, 60), s.Frame);
        Drag(s, new(80, 20), new(90, 25)); // de l'intérieur
        Assert.Equal(new(50, 5, 80, 60), s.Frame);
        Drag(s, new(80, 20), new(900, 900)); // arrêté au bord, sans rétrécir
        Assert.Equal(new(120, 40, 80, 60), s.Frame);
        s.Nudge(new(-10, 0));
        Assert.Equal(new(110, 40, 80, 60), s.Frame);
        Drag(s, new(10, 10), new(50, 30), constrain: true); // de l'extérieur : un autre cadre
        Assert.Equal(new(10, 10, 40, 40), s.Frame);
        Drag(s, new(60, 60), new(60, 60)); // simple clic : rien
        Assert.Equal(new(10, 10, 40, 40), s.Frame);
        Drag(s, new(50, 50), new(-500, 500)); // au-delà du coin opposé, hors de l'image
        Assert.Equal(new(0, 10, 10, 90), s.Frame);
        Drag(s, new(10, 55), new(0, 55)); // jamais vide
        Assert.Equal(new(0, 10, 10, 90), s.Frame);
        s.Commit();
        Assert.Equal(new(0, 10, 10, 90), s.Document.Crop);
        s.Undo();
        Assert.False(s.CanUndo); // tout le réglage : une seule étape
    }

    [Fact]
    public void Escape_drops_the_gesture_then_the_frame()
    {
        var s = Session();
        Drag(s, new(30, 10), new(130, 70));
        s.Press(new(80, 40), 4); s.MoveTo(new(90, 50), false); s.Cancel();
        Assert.Equal(new(30, 10, 100, 60), s.Frame);
        s.Cancel();
        Assert.Equal((Tool.Select, s.Document.Whole, false), (s.Tool, s.Document.Crop, s.CanUndo));
    }

    /// <summary>Le cadre du réglage précédent revenait avec Échap, et la validation suivante recadrait l'image.</summary>
    [Fact]
    public void Escape_during_another_gesture_leaves_the_frame_alone()
    {
        var s = Session();
        Drag(s, new(30, 10), new(130, 70));
        Drag(s, new(80, 40), new(90, 50));
        s.Tool = Tool.Select;
        var crop = s.Document.Crop;
        s.Press(new(20, 20), 4); s.MoveTo(new(60, 50), false); s.Cancel();
        s.Commit();
        Assert.Equal((new(40, 20, 100, 60), crop), (crop, s.Document.Crop));
    }

    [Fact]
    public void Crop_is_kept_in_the_project() => // WRT-08 : l'image d'origine et le cadre sont séparés
        Assert.Equal(new(30, 10, 100, 60), DocumentJson.Read(DocumentJson.Write(Session().Document with { Crop = new(30, 10, 100, 60) })).Crop);
}
