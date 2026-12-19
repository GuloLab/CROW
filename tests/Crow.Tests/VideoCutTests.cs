using Crow.Record;
using Xunit;

namespace Crow.Tests;

public class VideoCutTests
{
    static string Show(VideoCut c) => string.Join(" ", c.Kept.Select(r => $"{r.From}-{r.To}"));

    [Fact]
    public void Passages_join_and_come_back()
    {
        var c = new VideoCut(100).Remove(new(10, 20)).Remove(new(40, 50));
        Assert.Equal("0-10 20-40 50-100", Show(c));
        Assert.Equal(80, c.KeptFrames);
        Assert.Equal("0-10 50-100", Show(c.Remove(new(20, 40))));
        Assert.Equal("0-5 60-100", Show(c.Remove(new(5, 60))));
        Assert.Equal("0-10 20-40 45-100", Show(c.Restore(new(45, 50))));
        Assert.Equal("0-10 12-15 20-40 50-100", Show(c.Restore(new(12, 15))));
        Assert.Equal("0-100", Show(c.Restore(new(0, 100))));
        Assert.Equal(c, c.Remove(new(0, 100))); // il resterait une vidéo vide
        Assert.Equal(c, c.Remove(new(30, 30)));
        Assert.Equal("0-10 20-40 50-90", Show(c.Remove(new(90, 5000))));
    }

    [Fact]
    public void Ends_move_without_touching_the_middle()
    {
        var c = new VideoCut(100).Remove(new(40, 50)).MoveStart(10).MoveEnd(90);
        Assert.Equal("10-40 50-90", Show(c));
        Assert.Equal(new FrameRange(10, 90), c.Span);
        Assert.Equal("3-40 50-90", Show(c.MoveStart(3)));
        Assert.Equal("0-40 50-100", Show(c.MoveStart(-5).MoveEnd(500)));
        Assert.Equal("60-90", Show(c.MoveStart(60)));
        Assert.Equal("89-90", Show(c.MoveStart(95))); // il reste toujours une image
        Assert.Equal("10-11", Show(c.MoveEnd(0)));
    }

    [Fact]
    public void Playback_skips_what_is_removed()
    {
        var c = new VideoCut(100).Remove(new(0, 10)).Remove(new(40, 50)).Remove(new(90, 100));
        Assert.Equal([10, 39, 50, null], new[] { 0, 39, 40, 90 }.Select(c.NextKept));
        Assert.Equal([0, 0, 29, 30, 30, 70], new[] { 0, 10, 39, 45, 50, 99 }.Select(c.RankOf));
    }
}

public class VideoSessionTests
{
    static string Show(VideoSession s) => string.Join(" ", s.Cut.Kept.Select(r => $"{r.From}-{r.To}"));

    [Fact]
    public void Selecting_and_removing_works_like_text()
    {
        var s = new VideoSession(100);
        s.MoveTo(20);
        s.MoveTo(25, extend: true); s.MoveTo(10, extend: true);
        Assert.Equal(new FrameRange(10, 20), s.Selection);
        Assert.False(s.Restorable.HasValue);
        s.Remove();
        Assert.Equal(("0-10 20-100", 10, null), (Show(s), s.Position, s.Selection));
        Assert.Equal(new FrameRange(10, 20), s.Restorable);
        s.MoveTo(0); s.MoveTo(100, extend: true);
        Assert.False(s.CanRemove); // plus rien ne resterait
        s.MoveTo(12); s.MoveTo(18, extend: true);
        Assert.False(s.CanRemove); // déjà retiré
        s.Restore();
        Assert.Equal("0-10 12-18 20-100", Show(s));
        s.Undo(); Assert.Equal("0-10 20-100", Show(s));
        s.Undo(); Assert.Equal("0-100", Show(s));
        Assert.False(s.CanUndo);
        s.Redo(); s.Redo(); Assert.Equal("0-10 12-18 20-100", Show(s));
        s.MoveTo(50); s.MoveTo(60, extend: true); s.Remove();
        Assert.False(s.CanRedo);
    }

    [Fact]
    public void Dragging_an_end_is_one_step()
    {
        var s = new VideoSession(100);
        s.Grab();
        for (int f = 0; f <= 30; f++) s.Trim(start: true, f);
        s.Drop();
        Assert.Equal(("30-100", 30), (Show(s), s.Position));
        s.Grab(); s.Drop(); // cliqué sans bouger
        s.Undo();
        Assert.Equal("0-100", Show(s));
        Assert.False(s.CanUndo);
        s.Grab(); s.Trim(start: false, 80); s.Drop();
        Assert.Equal(("0-80", 80), (Show(s), s.Position));
        Assert.Equal(new FrameRange(80, 100), s.Restorable);
    }

    [Fact]
    public void Playback_keeps_the_selection()
    {
        var s = new VideoSession(100);
        s.MoveTo(20); s.MoveTo(30, extend: true);
        s.Follow(55);
        Assert.Equal(new FrameRange(20, 30), s.Selection);
        s.MoveTo(60, extend: true); // repart du repère
        Assert.Equal(new FrameRange(55, 60), s.Selection);
    }
}
