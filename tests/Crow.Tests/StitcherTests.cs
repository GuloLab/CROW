using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Xunit;

namespace Crow.Tests;

/// <summary>CAP-12 : une longue page fabriquée, vue par une fenêtre qui défile.</summary>
public sealed class StitcherTests
{
    const int Width = 640, View = 480, Header = 50, Footer = 30;

    static uint[] Pixels(BitmapSource b) { var p = new uint[b.PixelWidth * b.PixelHeight]; b.CopyPixels(p, b.PixelWidth * 4, 0); return p; }

    static BitmapSource Draw(int height, Action<DrawingContext> draw)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { dc.DrawRectangle(Brushes.White, null, new(0, 0, Width, height)); draw(dc); }
        var t = new RenderTargetBitmap(Width, height, 96, 96, PixelFormats.Pbgra32);
        t.Render(v);
        return new FormatConvertedBitmap(t, PixelFormats.Bgra32, null, 0);
    }

    /// <summary>Paragraphes, vides et tableau aux lignes semblables.</summary>
    static readonly uint[] Page = Pixels(Draw(Tall, dc =>
    {
        var random = new Random(5);
        for (int y = 20; y < Tall - 20; y += 18)
        {
            if (y % 900 < 160) continue; // blancs
            if (y % 1400 > 1100) { dc.DrawRectangle(null, new Pen(Brushes.Gray, 1), new(40.5, y + .5, 500, 18)); dc.DrawText(Text($"{y / 18}"), new(60, y)); continue; }
            dc.DrawText(Text(new string([.. Enumerable.Range(0, 40 + random.Next(30)).Select(_ => (char)('a' + random.Next(26)))])), new(30, y));
        }
    }));
    const int Tall = 2600;

    static FormattedText Text(string s) => new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new("Segoe UI"), 13, Brushes.Black, 1);

    /// <param name="bars">En-tête et pied fixes, et barre de défilement qui avance.</param>
    static Stitcher.Frame See(int at, bool bars, int blink = 0) => new(Screen(at, bars, blink));

    static BitmapSource Screen(int at, bool bars, int blink = 0)
    {
        int room = View - (bars ? Header + Footer : 0), top = bars ? Header : 0;
        var p = new uint[Width * View];
        Page.AsSpan(at * Width, room * Width).CopyTo(p.AsSpan(top * Width));
        for (int y = 0; bars && y < View; y++)
            for (int x = 0; x < Width; x++)
                if (y < Header || y >= View - Footer) p[y * Width + x] = y < Header ? 0xFF204060 + (uint)(x / 40) : 0xFF806040 + (uint)(x / 50);
                else if (x >= Width - 14) p[y * Width + x] = y - Header >= at * room / Tall && y - Header < (at + room) * room / Tall ? 0xFF777777 : 0xFFDDDDDD;
        for (int y = 0; y < blink; y++) p[(top + 60 + y) * Width + 300] = 0xFF000000;
        return BitmapSource.Create(Width, View, 96, 96, PixelFormats.Bgra32, null, p, Width * 4);
    }

    [Fact]
    public void A_whole_page_is_rebuilt()
    {
        var s = new Stitcher(See(0, bars: false));
        int at = 0;
        foreach (int step in new[] { 100, 320, 7, 330, 250, 400, 300, 413 }) { at += step; Assert.Equal(step, s.Add(See(at, bars: false))); }
        Assert.Equal(at + View, s.Height);
        Assert.Equal(Page[..((at + View) * Width)], Pixels(s.Result()));
    }

    [Fact]
    public void Fixed_bars_appear_once()
    {
        var s = new Stitcher(See(0, bars: true));
        int at = 0, room = View - Header - Footer;
        while (at + room < Tall) { int step = Math.Min(200, Tall - room - at); at += step; Assert.Equal(step, s.Add(See(at, bars: true))); }
        var result = Pixels(s.Result());
        Assert.Equal(Tall + Header + Footer, s.Height);
        for (int y = 0; y < Tall; y++) Assert.True(Page.AsSpan(y * Width, Width - 14).SequenceEqual(result.AsSpan((y + Header) * Width, Width - 14)), $"ligne {y}");
        Assert.Equal(0xFF806040, result[(Tall + Header) * Width]);
    }

    [Fact]
    public void The_end_and_a_lost_thread_are_told_apart()
    {
        var s = new Stitcher(See(300, bars: true));
        Assert.Equal(0, s.Add(See(300, bars: true)));
        Assert.Equal(0, s.Add(See(300, bars: true, blink: 14))); // curseur qui clignote
        Assert.Null(s.Add(See(1200, bars: true))); // trop loin : rien n'est ajouté
        Assert.Equal(-100, s.Add(See(200, bars: true))); // remonté au-dessus : connu, rien n'est ajouté
        Assert.Equal(200, s.Add(See(500, bars: true))); // revenu à portée, la suite reprend
        Assert.Equal(View + 200, s.Height);
    }

    /// <summary>Un long tableau où le nom et les chiffres changent d'une ligne à l'autre, mais pas le reste : deux vues sans rien en commun ne se raccordent pas, dans aucun sens.</summary>
    [Fact]
    public void Rows_that_look_alike_are_not_taken_for_the_same()
    {
        const int Row = 69, High = 2600;
        var random = new Random(3);
        var table = Pixels(Draw(High, dc =>
        {
            for (int y = 0; y < High; y += Row)
            {
                dc.DrawRectangle(Brushes.Gray, null, new(0, y, Width, 1));
                dc.DrawText(Text(new string([.. Enumerable.Range(0, 14).Select(_ => (char)('a' + random.Next(26)))])), new(90, y + 24));
                dc.DrawText(Text($"+{random.Next(99)} ATK / +{random.Next(99)} HP / +{random.Next(99)} DEF"), new(230, y + 12));
                dc.DrawText(Text("per level"), new(230, y + 38));
                dc.DrawText(Text("Shop, any tier"), new(430, y + 24));
            }
        }));
        Stitcher.Frame Look(int at) => new(BitmapSource.Create(Width, View, 96, 96, PixelFormats.Bgra32, null, table[(at * Width)..((at + View) * Width)], Width * 4));
        for (int at = 0; at < 200; at += 31)
            for (int far = at + View; far + View < High; far += 37)
            {
                Assert.True(Stitcher.Shift(Look(at), Look(far), out _) is null, $"{at} puis {far}");
                Assert.True(Stitcher.Shift(Look(far), Look(at), out _) is null, $"{far} puis {at}");
            }
        Assert.Equal(300, Stitcher.Shift(Look(100), Look(400), out _));
    }

    /// <summary>La barre des tâches, prise dans la zone, change au premier écran : CROW n'y est plus l'application active.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(150)]
    public void A_fixed_bar_that_changes_appears_once(int step)
    {
        var begin = Screen(0, bars: true);
        var p = Pixels(begin);
        p.AsSpan((View - 10) * Width + 200, 40).Fill(0xFFFFFFFF);
        var s = new Stitcher(new(BitmapSource.Create(Width, View, 96, 96, PixelFormats.Bgra32, null, p, Width * 4)));
        int at = 0, room = View - Header - Footer;
        while (at < 900) Assert.Equal(step, s.Add(See(at += step, bars: true)));
        var result = Pixels(s.Result());
        for (int y = 0; y < at + room; y++) Assert.True(Page.AsSpan(y * Width, Width - 14).SequenceEqual(result.AsSpan((y + Header) * Width, Width - 14)), $"ligne {y}");
        Assert.Equal(0xFF806040, result[(at + room + Header) * Width]);
    }

    /// <summary>Navigateur simulé : chaque cran avance d'une hauteur donnée, en douceur.</summary>
    /// <param name="push">Ce que l'utilisateur ajoute avec sa molette, sans bouger la souris, au énième tour de CROW.</param>
    static (ScrollCapture Capture, Func<int> At) Browse(int notch, Func<int, bool>? hand = null, int start = 0, int bottom = Tall - (View - Header - Footer), Func<int, int>? push = null)
    {
        double at = start, to = start;
        int seen = 0, turns = 0;
        return (new(Screen(start, bars: true), () =>
        {
            at = Math.Abs(to - at) < 8 ? to : (at + to) / 2; // l'animation avance d'une image à l'autre
            return Screen((int)at, bars: true, blink: ++seen % 30 < 15 ? 14 : 0);
        }, notches =>
        {
            if (hand?.Invoke(seen) == true) return false;
            to = Math.Clamp(to + notches * notch + (push?.Invoke(++turns) ?? 0), 0, bottom);
            return true;
        }) { Pause = 1 }, () => (int)at);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(57)]
    [InlineData(150)]
    public void Scrolling_takes_the_whole_page(int notch) => Whole(Browse(notch).Capture);

    /// <summary>L'utilisateur tourne aussi la molette : la page part plus loin que la hauteur de la zone, ou remonte.</summary>
    [Theory]
    [InlineData(1, 500)]
    [InlineData(1, 1100)]
    [InlineData(4, 700)]
    [InlineData(4, -250)]
    public void A_page_also_pushed_by_hand_is_found_again(int turn, int push) => Whole(Browse(100, push: n => n == turn ? push : 0).Capture);

    static void Whole(ScrollCapture capture)
    {
        var (image, end) = capture.Run();
        Assert.Equal(ScrollEnd.Bottom, end);
        Assert.Equal(Tall + Header + Footer, image.PixelHeight);
        var result = Pixels(image);
        int wrong = 0;
        for (int y = 0; y < Tall; y++) if (!Page.AsSpan(y * Width, Width - 14).SequenceEqual(result.AsSpan((y + Header) * Width, Width - 14))) wrong++;
        Assert.InRange(wrong, 0, 14); // le curseur qui clignote au premier écran
    }

    /// <summary>Tout l'écran est pris, mais seule une fenêtre au milieu défile, et ses lignes se ressemblent : un faux raccord à moitié juste ne doit pas l'emporter.</summary>
    [Theory]
    [InlineData(57)]
    [InlineData(100)]
    public void A_window_smaller_than_the_zone_scrolls_too(int notch)
    {
        const int Wide = 1200, High = 800, Left = 280, Top = 228, Room = 430;
        var around = new uint[Wide * High];
        var random = new Random(9);
        for (int i = 0; i < around.Length; i++) around[i] = (i / Wide) % 20 < 12 && random.Next(4) == 0 ? 0xFF000000 : 0xFFF0F0F0; // un bureau chargé
        var lines = new uint[Width * Tall]; // comme des lignes de texte presque pareilles : la gauche se répète toutes les 6 rangées, la droite jamais
        for (int y = 0; y < Tall; y++)
            for (int x = 0; x < Width; x++)
                lines[y * Width + x] = x < 400 ? ((y % 6) * 7 + x / 5) % 3 == 0 ? 0xFF000000 : 0xFFFFFFFF : random.Next(3) == 0 ? 0xFF303030 : 0xFFFFFFFF;
        double at = 0, to = 0;
        BitmapSource Desk()
        {
            var p = (uint[])around.Clone();
            for (int y = 0; y < Room; y++) lines.AsSpan(((int)at + y) * Width, Width).CopyTo(p.AsSpan((Top + y) * Wide + Left));
            return BitmapSource.Create(Wide, High, 96, 96, PixelFormats.Bgra32, null, p, Wide * 4);
        }
        var capture = new ScrollCapture(Desk(), () => { at = Math.Abs(to - at) < 8 ? to : (at + to) / 2; return Desk(); },
            notches => { to = Math.Clamp(to + notches * notch, 0, Tall - Room); return true; }) { Pause = 1 };
        var (image, end) = capture.Run();
        Assert.Equal(ScrollEnd.Bottom, end);
        Assert.Equal(High + Tall - Room, image.PixelHeight);
        var result = Pixels(image);
        int wrong = 0;
        for (int y = 0; y < Tall; y++) if (!lines.AsSpan(y * Width, Width).SequenceEqual(result.AsSpan((Top + y) * Wide + Left, Width))) wrong++;
        Assert.Equal(0, wrong);
    }

    [Fact]
    public void A_lost_page_keeps_what_was_taken()
    {
        var (image, end) = Browse(390).Capture.Run(); // un seul cran dépasse presque l'écran
        Assert.Equal(ScrollEnd.Lost, end);
        Assert.True(image.PixelHeight >= View);
        Assert.Equal(Pixels(Screen(0, bars: true))[..(Header * Width)], Pixels(image)[..(Header * Width)]);
    }

    [Theory]
    [InlineData(true)] // CROW essaie, la souris est reprise
    [InlineData(false)] // choisi d'avance : il ne touche pas à la molette
    public async Task The_user_can_scroll_instead(bool auto)
    {
        int at = 0, turns = 0;
        var capture = new ScrollCapture(Screen(0, bars: true), () => Screen(Volatile.Read(ref at), bars: true), _ => { turns++; return false; }) { Pause = 4, Auto = auto };
        var run = Task.Run(capture.Run, TestContext.Current.CancellationToken);
        foreach (int to in new[] { 60, 150, 260, 420, 300, 520, 700 }) // un retour en arrière au milieu
        {
            Volatile.Write(ref at, to);
            int wanted = View + to;
            for (int i = 0; i < 200 && capture.Height < wanted; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.False(capture.Auto);
        capture.Stop();
        var (image, end) = await run;
        Assert.Equal((ScrollEnd.Stopped, View + 700, auto ? 1 : 0), (end, image.PixelHeight, turns));
    }

    [Fact]
    public async Task A_window_that_does_not_move_is_left_to_the_user()
    {
        var capture = new ScrollCapture(Screen(0, bars: true), () => Screen(0, bars: true), _ => true) { Pause = 1 };
        var run = Task.Run(capture.Run, TestContext.Current.CancellationToken);
        for (int i = 0; i < 500 && capture.Auto; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.False(capture.Auto);
        capture.Stop();
        Assert.Equal(View, (await run).Image.PixelHeight);
    }
}
