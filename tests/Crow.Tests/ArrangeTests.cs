using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Library;
using Crow.Write;
using Xunit;
using Style = Crow.Write.Style;

namespace Crow.Tests;

/// <summary>Plusieurs annotations à la fois, ordre, alignement, groupes, rotation, images ajoutées.</summary>
public class ArrangeTests
{
    static readonly Style Red = new(Colors.Red, 4);
    static Shape Box(double x, double y, double width = 20, double height = 10) => new(ShapeKind.Rectangle, new(x, y), new(x + width, y + height)) { Style = Red };
    static EditorSession Session(params Annotation[] items) => new(new(new("", 400, 300), new(0, 0, 400, 300), [.. items]), Red) { Tool = Tool.Select };
    static void Drag(EditorSession s, Point from, Point to, bool add = false) { s.Press(from, 4, add); s.MoveTo(to, false); s.Release(); }
    static Point At(Annotation a) => ((Span)a).From;

    [Fact]
    public void A_frame_chooses_what_it_contains()
    {
        var s = Session(Box(10, 10), Box(50, 10), Box(200, 200));
        Drag(s, new(1, 1), new(100, 50));
        Assert.Equal(2, s.Selection.Count);
        Assert.Null(s.Selected); // rien de propre à une seule
        Assert.Null(s.Marquee);
        Drag(s, new(190, 190), new(250, 250), add: true);
        Assert.Equal(3, s.Selection.Count);
        s.Press(new(50, 15), 4, add: true); // retire
        s.Release();
        Assert.Equal(2, s.Selection.Count);
        Drag(s, new(300, 10), new(301, 10)); // clic dans le vide
        Assert.Empty(s.Selection);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void Several_annotations_move_in_one_step()
    {
        var s = Session(Box(10, 10), Box(50, 10), Box(200, 200));
        Drag(s, new(1, 1), new(100, 50));
        Drag(s, new(10, 15), new(17, 18));
        Assert.Equal([new(17, 13), new(57, 13), new(200, 200)], s.Document.Items.Select(At));
        Assert.Equal(2, s.Selection.Count);
        s.Press(new(17, 18), 4); // simple clic : n'en garde qu'une
        s.Release();
        Assert.Equal(s.Document.Items[0], s.Selected);
        s.Undo();
        Assert.Equal([new(10, 10), new(50, 10), new(200, 200)], s.Document.Items.Select(At));
    }

    /// <summary>Masquée ou verrouillée après avoir été choisie, elle disparaissait du projet.</summary>
    [Fact]
    public void Reordering_loses_nothing()
    {
        var s = Session(Box(10, 10), Box(50, 10), Box(90, 10));
        s.SelectAll();
        s.SetLayer(s.Document.Items[1].Id, hidden: true, locked: false);
        s.Reorder(front: true);
        Assert.Equal(3, s.Document.Items.Count);
        s.Undo(); s.Undo();
        Assert.Equal([new(10, 10), new(50, 10), new(90, 10)], s.Document.Items.Select(At));
    }

    [Fact]
    public void The_same_finish_is_not_a_step()
    {
        var s = Session(Box(10, 10));
        s.SetFinish(Finish.None);
        Assert.False(s.CanUndo);
        s.SetFinish(Finish.None with { Border = 4 });
        s.SetFinish(Finish.None with { Border = 4 });
        s.Undo();
        Assert.False(s.CanUndo);
    }

    /// <summary>Image reprise pendant un geste : ce qu'il déplaçait appartient à l'ancienne.</summary>
    [Fact]
    public void A_new_start_ends_the_gesture()
    {
        var s = Session(Box(10, 10));
        s.Press(new(10, 15), 4);
        s.MoveTo(new(60, 15), false);
        var renewed = s.Document with { Items = [] };
        s.Restart(renewed);
        s.Release();
        Assert.Empty(s.Document.Items);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void A_style_change_keeps_the_rest_of_each()
    {
        var s = Session(Box(10, 10), Box(50, 10) with { Style = new(Colors.Blue, 12, Colors.White) }, RendererTests.Corner(new(0, 0), new(40, 30)));
        s.SelectAll();
        s.SetStyle(x => x with { Color = Colors.Green });
        Assert.Equal([new(Colors.Green, 4), new(Colors.Green, 12, Colors.White), new(default, 0)], s.Document.Items.Select(i => i.Style));
        s.Undo();
        s.SelectAll();
        s.Delete();
        Assert.Empty(s.Document.Items);
        s.Undo();
        Assert.Equal(3, s.Document.Items.Count);
    }

    [Fact]
    public void A_gauge_makes_one_step_however_far_it_slides()
    {
        static Func<Style, Style> Alpha(byte a) => s => s with { Color = Color.FromArgb(a, s.Color.R, s.Color.G, s.Color.B) };
        var s = Session(Box(10, 10), Box(50, 10) with { Style = new(Colors.Blue, 12) });
        s.SelectAll();
        for (byte a = 250; a > 100; a -= 10) s.SetStyle(Alpha(a), live: true);
        Assert.Equal([110, 110], s.Document.Items.Select(i => (int)i.Style.Color.A)); // visible tout de suite
        s.Commit();
        s.Undo();
        Assert.Equal([Red, new(Colors.Blue, 12)], s.Document.Items.Select(i => i.Style));
        Assert.False(s.CanUndo);
        s.SelectAll();
        s.SetStyle(Alpha(50), live: true);
        s.SetStyle(Alpha(255), live: true);
        s.Commit();
        Assert.False(s.CanUndo); // revenue à son point de départ
    }

    [Fact]
    public void Order_changes_only_for_the_chosen()
    {
        Annotation a = Box(0, 0), b = Box(0, 0), c = Box(0, 0), d = Box(0, 0);
        var s = Session(a, b, c, d);
        s.SelectNext(1);
        s.Reorder(front: true);
        Assert.Equal([b, c, d, a], s.Document.Items);
        s.Reorder(front: true); // déjà devant : pas d'étape pour rien
        s.Undo();
        Assert.Equal([a, b, c, d], s.Document.Items);
        s.SelectNext(-1);
        s.SelectNext(-1);
        s.Reorder(front: false);
        Assert.NotEqual(a, s.Document.Items[0]);
    }

    [Fact]
    public void Aligns_to_the_pixel()
    {
        var s = Session(Box(10, 10), Box(50, 40, 31), Box(100, 90, 20, 30));
        s.SelectAll();
        s.Align(Edge.Left);
        Assert.All(s.Document.Items, i => Assert.Equal(10, At(i).X));
        s.Undo(); s.SelectAll();
        s.Align(Edge.Bottom);
        Assert.All(s.Document.Items, i => Assert.Equal(120, ((Span)i).To.Y));
        s.Undo(); s.SelectAll();
        s.Align(Edge.Center);
        Assert.All(s.Document.Items, i => { Assert.Equal(At(i).X, Math.Round(At(i).X)); Assert.InRange(i.Center().X, 64.5, 65.5); }); // jamais un demi-pixel
        s.Undo();
        s.Press(new(10, 15), 4); s.Release();
        s.Align(Edge.Right); // seule : sur l'image
        Assert.Equal(400, ((Span)s.Selected!).To.X);
    }

    [Fact]
    public void Spreads_gaps_evenly()
    {
        var s = Session(Box(0, 0, 10), Box(20, 0, 30), Box(90, 0, 10), Box(12, 100, 10));
        s.Press(new(0, 5), 4); s.Release();
        s.Press(new(20, 5), 4, add: true); s.Release();
        Assert.False(s.CanSpread);
        s.Press(new(90, 5), 4, add: true); s.Release();
        Assert.True(s.CanSpread);
        s.Spread(across: true);
        Assert.Equal([0, 35, 90, 12], s.Document.Items.Select(i => At(i).X)); // 25 de part et d'autre
    }

    [Fact]
    public void A_group_acts_as_one()
    {
        var s = Session(Box(10, 10), Box(50, 10), Box(200, 200));
        Drag(s, new(1, 1), new(100, 50));
        Assert.False(s.IsGroup);
        s.ToggleGroup();
        Assert.True(s.IsGroup);
        s.Cancel();
        Drag(s, new(50, 15), new(55, 15)); // un seul geste sur l'une déplace les deux
        Assert.Equal([15, 55, 200], s.Document.Items.Select(i => At(i).X));
        s.SelectAll();
        s.Align(Edge.Top); // l'écart dans le groupe ne change pas
        Assert.Equal([new(15, 10), new(55, 10), new(200, 10)], s.Document.Items.Select(At));
        s.Press(new(15, 15), 4); s.Release();
        s.Duplicate();
        Assert.True(s.IsGroup);
        Assert.Equal(2, s.Selection.Count); // les copies, sans les originaux
        Assert.Equal(2, s.Document.Items.Select(i => i.Group).OfType<Guid>().Distinct().Count());
        s.ToggleGroup();
        Assert.All(s.Selection, i => Assert.Null(i.Group));
    }

    [Fact]
    public void The_knob_turns_and_steadies()
    {
        var s = Session(Box(100, 100, 100, 50));
        s.SelectNext(1);
        var knob = s.Selected!.Knob(12, s.Document.Crop)!.Value;
        Assert.Equal(new(150, 88), knob);
        s.Press(knob, 4);
        s.MoveTo(new(250, 127), false); // presque à droite
        Assert.Equal(90, s.Selected!.Angle);
        s.MoveTo(new(190, 85), true);
        Assert.Equal(45, s.Selected!.Angle);
        s.Release();
        Assert.Equal(new(100, 100), At(s.Selected!));
        s.Undo();
        Assert.Equal(0, s.Document.Items[0].Angle);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void The_knob_stays_reachable_at_the_top_and_absent_when_meaningless()
    {
        Assert.Equal(new(110, 22), Box(100, 0).Knob(12, new(0, 0, 400, 300)));
        Assert.Null(new Arrow(new(0, 0), new(50, 50)) { Style = Red }.Knob(12, new(0, 0, 400, 300)));
        Assert.Null(new Redaction(new(0, 0), new(50, 50)) { Style = Red }.Knob(12, new(0, 0, 400, 300)));
    }

    [Fact]
    public void Resizing_a_turned_shape_keeps_the_opposite_corner()
    {
        var shape = Box(100, 100, 100, 50) with { Angle = 30 };
        var before = shape.Handles();
        var after = shape.Resize(7, before[7] + new Vector(20, 35), false).Handles();
        Assert.True((after[0] - before[0]).Length < 1e-9);
        Assert.True((after[7] - before[7] - new Vector(20, 35)).Length < 1e-9);
    }

    [Fact]
    public void Aiming_follows_the_angle()
    {
        var shape = Box(100, 100, 100, 10) with { Angle = 90 };
        Assert.True(shape.Touches(new(155, 60), 2));
        Assert.False(shape.Touches(new(100, 105), 2));
    }

    static BitmapSource Photo() { var p = RendererTests.Corner(default, default); return DocumentRenderer.ImageOf(p); }
    static uint[] Pixels(BitmapSource image)
    {
        var p = new uint[image.PixelWidth * image.PixelHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(p, image.PixelWidth * 4, 0);
        return p;
    }

    /// <summary>Tourner le document puis l'aplatir donne l'image aplatie puis tournée : annotations et masques restent sur ce qu'ils couvrent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_image_turns_with_everything_on_it(bool flip)
    {
        var photo = Photo();
        var patch = PatchMask.Around(photo, new(1, 1), new(Colors.Navy, 4))!;
        var document = new CrowDocument(new("", 40, 30), new(2, 4, 30, 20), [patch, new Redaction(new(5, 6), new(12, 8)) { Style = Red }, new Effect(EffectKind.Pixelate, new(16, 10), new(26, 20), 50) { Style = Red },
            Box(14, 6, 10, 4) with { Style = new(Colors.Lime, 2) }, RendererTests.Corner(new(20, 18), new(60, 48))]);
        var once = document.Turned(flip);
        var expected = DocumentRenderer.Turned(DocumentRenderer.Flatten(document, photo), flip ? 0 : 1, flip);
        var now = DocumentRenderer.Flatten(once, photo);
        Assert.Equal((expected.PixelWidth, expected.PixelHeight), (now.PixelWidth, now.PixelHeight));
        Assert.True(Pixels(expected).Zip(Pixels(now)).All(p => Enumerable.Range(0, 4).All(i => Math.Abs((int)(p.First >> i * 8 & 255) - (int)(p.Second >> i * 8 & 255)) <= 2)));
        var back = flip ? once.Turned(true) : once.Turned(false).Turned(false).Turned(false);
        Assert.Equal((document.Source, document.Crop), (back.Source, back.Crop));
        Assert.Equal(Pixels(DocumentRenderer.Flatten(document, photo)), Pixels(DocumentRenderer.Flatten(back, photo)));
    }

    [Fact]
    public void Any_mix_of_turns_and_flips_stays_coherent()
    {
        var photo = Photo();
        var document = new CrowDocument(new("", 40, 30), new(0, 0, 40, 30), []);
        BitmapSource expected = photo;
        foreach (bool flip in (bool[])[false, true, false, false, true, true, false, true])
        {
            document = document.Turned(flip);
            expected = DocumentRenderer.Turned(expected, flip ? 0 : 1, flip);
            Assert.Equal(Pixels(expected), Pixels(DocumentRenderer.Flatten(document, photo)));
        }
    }

    [Fact]
    public void Text_stays_readable_when_the_image_turns()
    {
        var text = new TextNote(new(100, 100), "Lisible", "Segoe UI", 20) { Style = Red };
        var document = new CrowDocument(new("", 400, 300), new(0, 0, 400, 300), [text]);
        var now = document.Turned(false).Items[0];
        Assert.Equal(0, now.Angle);
        Assert.True((now.Center() - new Point(300 - text.Center().Y, text.Center().X)).Length < 1e-9);
        var corner = document with { Items = [text with { At = new(5, 280) }, text with { At = new(5, 5), Balloon = new(new(50, 60), false) }] };
        foreach (var item in corner.Turned(false).Items) // pas coupé par le bord
            Assert.True(new Rect(0, 0, 300, 400).Contains(DocumentRenderer.BoxOf((TextNote)item)));
        Assert.Equal(new(240, 50), ((TextNote)corner.Turned(false).Items[1]).Balloon!.Tail);
    }

    [Fact]
    public void A_big_picture_fits_and_keeps_its_shape()
    {
        var s = Session();
        Assert.True(s.Insert(PointerTests.Png(800, 400), new(390, 10)));
        Assert.Equal((new(0, 0), new(400, 200)), (At(s.Selected!), ((Span)s.Selected!).To));
        s.Press(new(400, 200), 4);
        s.MoveTo(new(200, 180), false); // par un coin : jamais déformée
        s.Release();
        var size = ((Span)s.Selected!).To - At(s.Selected!);
        Assert.Equal(size.X, size.Y * 2);
        Assert.True(s.Insert(PointerTests.Png(10, 10), new(50, 50)));
        Assert.True(s.Insert(PointerTests.Png(10, 10), new(50, 50)));
        Assert.Equal(new(16, 16), At(s.Document.Items[2]) - At(s.Document.Items[1]));
    }

    [Fact]
    public void A_piece_becomes_an_object_in_place()
    {
        var s = Session();
        PixelCut cut = new();
        s.Cut = cut.Take;
        s.Tool = Tool.Piece;
        Drag(s, new(390.4, 20.2), new(450, 40.5));
        Assert.Equal(new(390, 20, 10, 21), cut.Asked); // pixels entiers, sans sortir de l'image
        var piece = Assert.IsType<Picture>(s.Selected);
        Assert.Equal((new(390, 20), new(400, 41)), (piece.From, piece.To));
        Assert.Equal(Tool.Select, s.Tool);
        s.Undo();
        Assert.Empty(s.Document.Items);
    }
    sealed class PixelCut { public Crow.Capture.PixelRect Asked; public byte[] Take(Crow.Capture.PixelRect r) { Asked = r; return PointerTests.Png(r.Width, r.Height); } }

    [Fact]
    public void Pictures_are_kept_apart_in_the_project_once_each()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".crow");
        try
        {
            var photo = Photo();
            byte[] png = ImageExporter.Png(photo);
            var picture = RendererTests.Corner(new(3, 4), new(23, 19)) with { Angle = 20 };
            var same = Picture.Of(png, new(0, 0), new(10, 10)); // l'image d'origine, ajoutée à elle-même
            var document = new CrowDocument(new("", 40, 30), new(0, 0, 40, 30), [picture, picture with { Id = Guid.NewGuid(), Mirrored = true }, same]).Turned(false);
            CrowFile.Write(path, document, photo, png);
            var back = CrowFile.Read(path);
            Assert.Equal(Pixels(DocumentRenderer.Flatten(document, photo)), Pixels(DocumentRenderer.Flatten(back.Document, back.Image)));
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path)) Assert.Equal(zip.Entries.Count, zip.Entries.Select(e => e.FullName).Distinct().Count());
            using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Update)) zip.GetEntry($"images/{picture.Sha256}.png")!.Delete();
            if (picture.Sha256 != back.Document.Source.Sha256) Assert.Throws<InvalidDataException>(() => CrowFile.Read(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Imported_files_lose_everything_but_their_pixels()
    {
        var photo = Photo();
        // Exif d'un téléphone : nom de l'appareil (étiquette 271), image couchée (274, valeur 6).
        byte[] maker = "Appareil secret\0"u8.ToArray(), jpeg = ImageExporter.Jpeg(photo, 100);
        byte[] exif = [.. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 2, 1, 15, 0, 2, 0, 0, 0, (byte)maker.Length, 0, 0, 0, 38, 1, 18, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0, .. maker];
        using var stream = new MemoryStream([.. jpeg[..2], 0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif, .. jpeg[2..]]);
        var image = PictureImport.Read(stream);
        Assert.Equal((30, 40), (image.PixelWidth, image.PixelHeight));
        Assert.DoesNotContain("secret", System.Text.Encoding.ASCII.GetString(ImageExporter.Png(image)));
        Assert.Throws<InvalidDataException>(() => PictureImport.Read(new MemoryStream([1, 2, 3])));
        using var wide = new MemoryStream(PointerTests.Png(5000, 10));
        Assert.Equal(4096, PictureImport.Read(wide).PixelWidth);
    }
}
