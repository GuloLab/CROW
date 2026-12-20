using System.Text.Json;
using System.Windows.Input;
using Crow.Shell;
using Crow.Trigger;
using Xunit;

namespace Crow.Tests;

public class HotkeyTests
{
    static PrintScreenRules Rules() => new() { Taken = new HashSet<ModifierKeys> { ModifierKeys.None, ModifierKeys.Shift } };

    [Fact]
    public void Every_modifier_combination_is_decided()
    {
        for (int m = 0; m < 16; m++)
        {
            var rules = Rules();
            bool mine = (ModifierKeys)m is ModifierKeys.None or ModifierKeys.Shift;
            Assert.Equal((mine, mine), rules.Decide(true, (ModifierKeys)m, 0));
            Assert.Equal((mine, false), rules.Decide(false, ModifierKeys.None, 50)); // même si les modificateurs ont été relâchés avant
        }
    }

    [Fact]
    public void Holding_the_key_triggers_once()
    {
        var rules = Rules();
        Assert.Equal((true, true), rules.Decide(true, 0, 0));
        Assert.Equal((true, false), rules.Decide(true, 0, 500));
        Assert.Equal((true, false), rules.Decide(true, ModifierKeys.Control, 530));
        Assert.Equal((true, false), rules.Decide(false, 0, 560));
        Assert.Equal((true, true), rules.Decide(true, 0, 600));
    }

    [Fact]
    public void Releasing_Alt_first_does_not_turn_a_Windows_press_into_ours()
    {
        var rules = Rules();
        Assert.Equal((false, false), rules.Decide(true, ModifierKeys.Alt, 0));
        Assert.Equal((false, false), rules.Decide(true, ModifierKeys.None, 500));
        Assert.Equal((false, false), rules.Decide(false, ModifierKeys.None, 530));
        Assert.Equal((true, true), rules.Decide(true, ModifierKeys.None, 560));
    }

    [Fact]
    public void A_lost_release_does_not_swallow_the_next_press()
    {
        var rules = Rules();
        rules.Decide(true, 0, uint.MaxValue - 100); // l'heure de Windows revient à zéro tous les 49 jours
        Assert.Equal((true, true), rules.Decide(true, 0, 5000));
    }

    [Fact]
    public void Recording_takes_everything()
    {
        var rules = new PrintScreenRules { Taken = null };
        Assert.Equal((true, true), rules.Decide(true, ModifierKeys.Alt, 0));
    }

    [Theory]
    [InlineData("PrintScreen", ModifierKeys.None, Key.Snapshot)]
    [InlineData("Control+Alt+Shift+F11", ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.F11)]
    [InlineData("Windows+D5", ModifierKeys.Windows, Key.D5)]
    public void Text_form_round_trips(string text, ModifierKeys modifiers, Key key)
    {
        Assert.True(Hotkey.TryParse(text, out var h));
        Assert.Equal(new Hotkey(modifiers, key), h);
        Assert.Equal(text, h.ToString());
        Assert.Equal(h, JsonSerializer.Deserialize<Hotkey>(JsonSerializer.Serialize(h)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("Control+")]
    [InlineData("Control+5")]
    [InlineData("None+F11")]
    [InlineData("Foo+F11")]
    public void Unusable_text_is_refused(string? text) => Assert.False(Hotkey.TryParse(text, out _));

    [Fact]
    public void Settings_keep_removed_and_default_hotkeys()
    {
        var s = new Settings().With(HotkeyAction.Capture, null);
        Assert.Equal(s, JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s)));
        Assert.Equal(new Settings(), JsonSerializer.Deserialize<Settings>("{}"));
        Assert.Null(new Settings().HotkeyOf(HotkeyAction.Record)); // pas avant le premier lancement
        Assert.Equal("Control+PrintScreen", s.HotkeyOf(HotkeyAction.Record).ToString()); // réglages d'avant la vidéo
        Assert.Null(new Settings().HotkeyOf(HotkeyAction.Pins));
        Assert.Equal("Control+Shift+PrintScreen", s.HotkeyOf(HotkeyAction.Draw).ToString()); // PRD § 7
        Assert.Equal("Control+Shift+F9", s.HotkeyOf(HotkeyAction.Pins).ToString());
        Assert.Null(new Settings().HotkeyOf(HotkeyAction.Pause));
        Assert.Equal("Control+Shift+F8", s.HotkeyOf(HotkeyAction.Pause).ToString());
        Assert.Null(s.With(HotkeyAction.Pause, null).HotkeyOf(HotkeyAction.Pause));
        Assert.Null(s.With(HotkeyAction.Draw, null).HotkeyOf(HotkeyAction.Draw));
        Assert.Null(s.With(HotkeyAction.Pins, null).HotkeyOf(HotkeyAction.Pins));
        s = s.With(HotkeyAction.Record, null);
        Assert.Null(JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!.HotkeyOf(HotkeyAction.Record)); // retiré, il le reste
    }

    [Fact]
    public void Service_refuses_conflicts_and_keeps_the_old_hotkey() => Sta(() =>
    {
        using var a = new HotkeyService(_ => { });
        using var other = new HotkeyService(_ => { });
        Hotkey f = new(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.F23), g = f with { Key = Key.F24 };
        Assert.Equal(HotkeyResult.Ok, other.Set(HotkeyAction.Capture, g));
        Assert.Equal(HotkeyResult.Ok, a.Set(HotkeyAction.Capture, f));
        Assert.Equal(HotkeyResult.Ok, a.Set(HotkeyAction.Capture, f));
        Assert.Equal(HotkeyResult.UsedElsewhere, a.Set(HotkeyAction.Capture, g));
        Assert.Equal(HotkeyResult.UsedByCrow, a.Set(HotkeyAction.LastRegion, f));
        Assert.Equal(HotkeyResult.ReservedByWindows, a.Set(HotkeyAction.Capture, new(ModifierKeys.Alt, Key.Snapshot)));
        Assert.Equal(HotkeyResult.Unusable, a.Set(HotkeyAction.Capture, new(ModifierKeys.Shift, Key.A)));
        Assert.Equal(f, a[HotkeyAction.Capture]);
        Assert.Equal(HotkeyResult.UsedElsewhere, other.Set(HotkeyAction.LastRegion, f)); // l'ancien est toujours tenu
        Assert.Equal(HotkeyResult.Ok, a.Set(HotkeyAction.Capture, null));
        Assert.Equal(HotkeyResult.Ok, other.Set(HotkeyAction.LastRegion, f)); // rendu
    });

    [Fact]
    public void RelayLinkRoundTrip()
    {
        var taken = new HashSet<ModifierKeys> { ModifierKeys.None, ModifierKeys.Control | ModifierKeys.Shift };
        Assert.Equal(taken, RelayLink.Unpack(RelayLink.Pack(taken)));
        Assert.Empty(RelayLink.Unpack(RelayLink.Pack(new HashSet<ModifierKeys>())));
        Assert.Equal(16, RelayLink.Unpack(RelayLink.Pack(null)).Count); // saisie d'un raccourci : toutes
    }

    static void Sta(Action test)
    {
        Exception? error = null;
        var t = new Thread(() => { try { test(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
