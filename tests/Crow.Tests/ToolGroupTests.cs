using Crow.Write;
using Xunit;

namespace Crow.Tests;

public class ToolGroupTests
{
    static readonly (double, int)[] Groups = [(57, 1), (165, 6), (93, 3), (267, 5), (133, 4), (55, 2)]; // 770 en tout

    [Theory]
    [InlineData(770, "")] // tout tient
    [InlineData(double.PositiveInfinity, "")]
    [InlineData(765, "2")] // le premier dans l'ordre, sans toucher aux groupes plus étroits que leur bouton
    [InlineData(720, "2,4")]
    [InlineData(624, "2,3,4")]
    [InlineData(100, "1,2,3,4")]
    public void Groups_fold_in_order_only_as_needed(double width, string expected)
    {
        var folded = ToolGroups.Fold(Groups, width);
        Assert.Equal(expected, string.Join(",", folded.Index().Where(f => f.Item).Select(f => f.Index)));
        if (width >= 480) Assert.True(Groups.Zip(folded, (g, f) => f ? ToolGroups.Folded : g.Item1).Sum() <= width);
    }
}
