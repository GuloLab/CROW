using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Overlay;
using Crow.Shell;
using Crow.Trigger;
using Xunit;

namespace Crow.Tests;

public sealed class SelectorTests
{
    static readonly PixelRect Left = new(-1000, 0, 1000, 800), Right = new(0, 0, 1000, 800);

    static SelectionCursor Cursor(double? ratio) => new([Left, Right], (100, 100), _ => Right) { Ratio = ratio };

    [Fact]
    public void A_ratio_holds_for_a_window_that_overflows_the_screens()
    {
        var c = new SelectionCursor([Right], (100, 100), _ => new(-40, -20, 400, 300)) { Ratio = 1 };
        c.Press((100, 100));
        c.Release((100, 100), false);
        Assert.Equal(c.Selection.Width, c.Selection.Height);
    }

    /// <summary>CAP-15 : proportions tenues dans les quatre sens, sans quitter l'écran.</summary>
    [Theory]
    [InlineData(100, 100, 420, 180, 16.0 / 9)]
    [InlineData(600, 600, 300, 100, 1.0)]
    [InlineData(600, 300, 100, 700, 4.0 / 3)]
    [InlineData(900, 700, 999, 799, 9.0 / 16)]
    [InlineData(-900, 700, -10, 799, 1.0)]
    public void A_ratio_is_kept(int x, int y, int toX, int toY, double ratio)
    {
        var c = Cursor(ratio);
        c.Press((x, y));
        c.To((toX, toY));
        var zone = c.Selection;
        Assert.InRange(zone.Width - zone.Height * ratio, -1.01, 1.01);
        Assert.Equal(zone, zone.Intersect(x < 0 ? Left : Right));
        Assert.True(zone.Contains(x, y));
        c.Release((toX, toY), adjust: true);
        c.SwapCorners();
        Assert.InRange(c.Selection.Width - zone.Width, -2, 2); // même zone, à l'arrondi près
        Assert.True(c.Selection.Intersect(zone).Width >= zone.Width - 2);
    }

    [Fact]
    public void Presets_survive_the_settings_file()
    {
        var f7 = new Hotkey(ModifierKeys.Control, Key.F7);
        var s = new Settings { Presets = [new("Blog") { Shape = new(1280, 720, true), Target = CaptureTarget.File, Hotkey = f7 }, new("Vidéo") { Kind = CaptureKind.Window, Use = CaptureUse.Video }] };
        string path = Path.GetTempFileName();
        try
        {
            s.Save(path);
            var (back, state) = Settings.Load(path);
            Assert.Equal(SettingsState.Ok, state);
            Assert.Equal(s.Presets, back.Presets);
            Assert.Equal(f7, back.HotkeyOf(HotkeyAction.Preset1));
            Assert.Null(back.HotkeyOf(HotkeyAction.Preset2));
            Assert.Null(back.HotkeyOf(HotkeyAction.Preset5));
            Assert.Null(back.With(HotkeyAction.Preset1, null).Presets[0].Hotkey);
            Assert.Equal(new ZoneShape(1280, 720, true), back.Presets[0].Request.Shape);
        }
        finally { File.Delete(path); }
    }

    static BitmapSource Page(int height, params (string Text, double X, double Y)[] lines)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new(0, 0, 900, height));
            foreach (var (text, x, y) in lines) dc.DrawText(new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new("Segoe UI"), 14, Brushes.Black, 1), new(x, y));
        }
        var t = new RenderTargetBitmap(900, height, 96, 96, PixelFormats.Pbgra32);
        t.Render(v);
        t.Freeze();
        return t;
    }

    /// <summary>CAP-19, avec les langues installées sur ce poste ; sans langue, rien à vérifier.</summary>
    [Fact]
    public async Task Text_is_read_once_and_in_order()
    {
        string[] words = ["premier", "second", "suivant", "dernier"]; // sans accent : la langue installée n'est pas toujours le français
        double[] places = [40, 2352, 2380, 4900]; // deux lignes dans le recouvrement des bandes
        var image = Page(5000, [.. words.Select((w, i) => ($"Voici le {w} paragraphe de la page", 60.0, places[i]))]);
        if (await ScreenText.Lines(image) is not { } lines) return;
        Assert.Equal(words, lines.Select(l => l[2].Text));
        for (int i = 0; i < 4; i++) Assert.InRange(lines[i][0].Place.Y, places[i], places[i] + 20);
        Assert.Equal("", await ScreenText.Read(Page(300)));
    }
}
