namespace Crow.Write;

/// <summary>Choix des groupes à replier, commun à Windows et à Avalonia.</summary>
sealed partial class ToolGroups
{
    /// <summary>Largeur d'un groupe replié ; un groupe plus étroit ne se replie jamais.</summary>
    public const double Folded = 84;

    /// <param name="full">Largeur de chaque groupe ouvert, avec son ordre de repli.</param>
    internal static bool[] Fold(IReadOnlyList<(double Full, int Order)> groups, double width)
    {
        var folded = new bool[groups.Count];
        double total = groups.Sum(g => g.Full);
        foreach (var (i, g) in groups.Index().OrderBy(g => g.Item.Order))
        {
            if (total <= width) break;
            if (g.Full <= Folded) continue;
            folded[i] = true;
            total -= g.Full - Folded;
        }
        return folded;
    }
}
