using System.IO;
using System.Text;
using System.Windows.Media;
using Crow.Write;
using Xunit;

namespace Crow.Tests;

public class DocumentJsonTests
{
    static readonly Style Style = new(Color.FromArgb(0x80, 0xFF, 0xB0, 0x01), 2.5, Colors.White);

    static readonly Annotation[] All =
    [
        new Arrow(new(1.25, -2), new(3, 4)) { Style = Style with { Dash = Dash.Dotted } },
        new Shape(ShapeKind.Line, new(1, 2), new(3, 4)) { Style = Style },
        new Shape(ShapeKind.Rectangle, new(1, 2), new(3, 4)) { Style = Style with { Fill = null } },
        new Shape(ShapeKind.Ellipse, new(1, 2), new(3, 4)) { Style = Style },
        new TextNote(new(5, 6), "Éléphant œuvre ça\nligne « 2 » </script> 🐦", "Segoe UI", 24) { Style = Style },
        new Step(new(7, 8), 32) { Style = Style with { Shadow = true } },
        new Arrow(new(1, 2), new(3, 4), Both: true) { Style = Style },
        new Shape(ShapeKind.Star, new(1, 2), new(3, 4)) { Style = Style },
        new TextNote(new(5, 6), "gras", "Segoe UI", 24, Bold: true) { Style = Style },
        new TextNote(new(5, 6), "penché", "Segoe UI", 24, Italic: true) { Style = Style },
        new TextNote(new(5, 6), "à droite", "Segoe UI", 24, Align: TextAlign.Right) { Style = Style },
        new TextNote(new(5, 6), "bulle", "Segoe UI", 24, Balloon: new(new(-7, 8), Oval: true)) { Style = Style },
        new Stroke(true, [new(0, 0), new(0.1, 1e-9), new(1 / 3.0, 12345.678)]) { Style = Style },
        new Arrow(new(1, 2), new(3, 4)) { Style = Style, Start = Guid.NewGuid(), End = Guid.NewGuid(), Hidden = true },
        new Stamp(StampKind.Bolt, new(1, 2), new(3, 4)) { Style = Style, Locked = true },
        new Lens(new(1, 2), new(3, 4), new(-5, 6), 2.5) { Style = Style },
        new Effect(EffectKind.Spotlight, new(1, 2), new(3, 4), 60) { Style = Style },
        new Redaction(new(9, 10), new(11, 12)) { Style = Style },
        new Effect(EffectKind.Blur, new(1, 2), new(3, 4), 8) { Style = Style },
        new Effect(EffectKind.Pixelate, new(1, 2), new(3, 4), 12) { Style = Style },
        new Shape(ShapeKind.Diamond, new(1, 2), new(3, 4)) { Style = Style, Angle = -33.5, Group = Guid.NewGuid() },
        new Picture(new(1, 2), new(3, 4), "cd34", Mirrored: true) { Style = Style, Angle = 90 },
        new Patch(new(1, 2), new(3, 4), PointerTests.Png(2, 2)) { Style = Style },
        new Pointer(new(1, 2), new(3, 4), PointerTests.Png(2, 2)) { Style = Style },
    ];

    static readonly CrowDocument Full = new(new("ab12", 3440, 1440, 3, true), new(10, 20, 300, 200), [.. All]) { Captured = new(2026, 12, 19, 1, 2, 3) };
    static readonly ImageRef Plain = new("ab12", 3440, 1440);
    static string Text(CrowDocument d) => Encoding.UTF8.GetString(DocumentJson.Write(d));
    static CrowDocument Read(string json) => DocumentJson.Read(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Every_type_survives_a_round_trip()
    {
        // Un type ajouté au modèle doit l'être aussi dans ce test.
        Assert.Equal(typeof(Annotation).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(Annotation))).ToHashSet(), All.Select(a => a.GetType()).ToHashSet());
        var back = DocumentJson.Read(DocumentJson.Write(Full));
        Assert.Equal((Full.Source, Full.Crop, Full.FormatVersion), (back.Source, back.Crop, back.FormatVersion));
        Assert.Equal(All.Length, back.Items.Count);
        for (int i = 0; i < All.Length; i++)
        {
            if (All[i] is Stroke a)
            {
                var b = Assert.IsType<Stroke>(back.Items[i]);
                Assert.Equal(a.Points.AsEnumerable(), b.Points.AsEnumerable()); // un tableau se compare par référence dans un record
                Assert.Equal(a, b with { Points = a.Points });
            }
            else if (All[i] is Patch c)
            {
                var b = Assert.IsType<Patch>(back.Items[i]);
                Assert.Equal(c.Png, b.Png);
                Assert.Equal(c, b with { Png = c.Png });
            }
            else if (All[i] is Pointer p)
            {
                var b = Assert.IsType<Pointer>(back.Items[i]);
                Assert.Equal(p.Png, b.Png);
                Assert.Equal(p, b with { Png = p.Png });
            }
            else Assert.Equal(All[i], back.Items[i]);
        }
    }

    /// <summary>Le format est un engagement : les projets de l'utilisateur en dépendent. Le changer impose une nouvelle version.</summary>
    [Fact]
    public void Format_is_stable() => Assert.Equal(
        """{"source":{"sha256":"ab12","width":3440,"height":1440},"crop":{"x":10,"y":20,"width":300,"height":200},"items":[{"type":"shape","kind":"line","from":{"x":1,"y":2},"to":{"x":3,"y":4},"id":"00000000-0000-0000-0000-000000000000","style":{"color":"#80FFB001","thickness":2.5,"fill":"#FFFFFFFF"}}],"formatVersion":1,"captured":"2026-12-19T01:02:03"}""",
        Text(Full with { Source = Plain, Items = [All[1] with { Id = Guid.Empty }] }));

    /// <summary>Sans ce qui est nouveau, un projet reste lisible par un CROW plus ancien.</summary>
    [Fact]
    public void Version_is_the_oldest_that_can_read_it() => Assert.Equal([1, 2, 3, 5, 6, 6, 6, 4, 4, 4, 4, 4, 4, 4, 7, 7, 7, 7], new Annotation[][] { [All[1]], [All[1], All[^1]], [All[0], All[^1]], [All[1], All[^2]], [All[^3]], [All[^4] with { Group = null }], [All[^4] with { Angle = 0 }] }.Concat(All[5..12].Concat(All[13..17]).Select(a => new[] { All[1], a })).Select(items => DocumentJson.Read(DocumentJson.Write(Full with { Source = Plain, Items = [.. items] })).FormatVersion));

    [Fact]
    public void A_turned_image_needs_the_new_version() => Assert.Equal((6, 6), ((Full with { Items = [], Source = Plain with { Turns = 1 } }).FormatVersion, (Full with { Items = [], Source = Plain with { Mirrored = true } }).FormatVersion));

    [Fact]
    public void Nonsense_turns_are_refused()
    {
        CrowDocument With(Annotation a) => new(new("", 10, 10), new(0, 0, 10, 10), [a]);
        foreach (var bad in new[] { With(new Redaction(new(0, 0), new(5, 5)) { Style = Style, Angle = 45 }), With(new Stroke(false, [new(0, 0), new(1, 1), new(2, 0)]) { Style = Style, Angle = 45 }), With(All[^4] with { Angle = 1e9 }), With(All[1]) with { Source = new("", 10, 10, 4) } })
            Assert.Throws<InvalidDataException>(() => Read(Text(bad)));
    }

    [Fact]
    public void A_patch_larger_than_the_image_is_refused() => Assert.Throws<InvalidDataException>(() => Read(Text(new(new("", 10, 10), new(0, 0, 10, 10), [new Patch(new(0, 0), new(10, 10), PointerTests.Png(40, 40)) { Style = Style }]))));

    [Fact]
    public void A_bubble_out_of_reach_is_refused() => Assert.Throws<InvalidDataException>(() => Read(Text(Full with { Items = [new TextNote(new(5, 6), "", "Segoe UI", 24, Balloon: new(new(1e300, 0), false)) { Style = Style }] })));

    [Theory]
    [InlineData("\"type\":\"arrow\"", "\"type\":\"hologram\"")] // type inconnu
    [InlineData("\"type\":\"arrow\",", "")] // sans type
    [InlineData("\"thickness\":2.5", "\"thickness\":1e999")] // infini
    [InlineData("\"thickness\":2.5", "\"thickness\":-1")]
    [InlineData("\"thickness\":2.5", "\"thickness\":2.5,\"glow\":1")] // champ inconnu
    [InlineData("\"thickness\":2.5,", "")] // champ absent
    [InlineData("#80FFB001", "sc#1,1,1,1")]
    [InlineData("\"from\":{\"x\":1.25,\"y\":-2}", "\"from\":null")]
    [InlineData("\"crop\":{\"x\":10", "\"crop\":{\"x\":4000")] // hors de l'image
    [InlineData("\"crop\":{\"x\":10", "\"crop\":{\"x\":2147483600")]
    [InlineData("\"items\":[", "\"items\":[null,")]
    [InlineData("\"formatVersion\":1", "\"formatVersion\":0")]
    [InlineData("\"formatVersion\":1", "\"formatVersion\":\"1\"")]
    [InlineData("\"captured\":\"2026-12-19T01:02:03\"}", "")] // tronqué
    public void Damaged_document_is_refused(string from, string to)
    {
        string good = Text(Full with { Source = Plain, Items = [All[0] with { Style = Style }] });
        Assert.Contains(from, good);
        Read(good);
        Assert.Throws<InvalidDataException>(() => Read(good.Replace(from, to)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Anything_else_is_refused(string json) => Assert.Throws<InvalidDataException>(() => Read(json));

    [Fact]
    public void Duplicate_ids_are_refused() => Assert.Throws<InvalidDataException>(() => Read(Text(Full with { Items = [All[0], All[0]] })));

    [Fact]
    public void Newer_version_is_told_apart_from_damage() => Assert.Throws<NotSupportedException>(() => Read("""{"formatVersion":99,"items":"autre chose"}"""));
}
