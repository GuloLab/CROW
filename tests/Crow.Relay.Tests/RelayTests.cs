using Crow.Trigger;
using Xunit;

namespace Crow.Tests;

public class RelayTests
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

    [Fact]
    public void Taken_combinations_round_trip()
    {
        var taken = new HashSet<ModifierKeys> { ModifierKeys.None, ModifierKeys.Control | ModifierKeys.Shift };
        Assert.Equal(taken, RelayLink.Unpack(RelayLink.Pack(taken)));
        Assert.Empty(RelayLink.Unpack(RelayLink.Pack(new HashSet<ModifierKeys>())));
        Assert.Equal(16, RelayLink.Unpack(RelayLink.Pack(null)).Count); // saisie d'un raccourci : toutes
    }
}
