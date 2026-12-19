using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Crow.Write;

/// <summary>Groupe nommé de la barre de l'éditeur. Replié, il devient un bouton qui ouvre le même contenu.</summary>
sealed class ToolGroup : GroupBox
{
    public static readonly DependencyProperty IsFoldedProperty = DependencyProperty.Register(nameof(IsFolded), typeof(bool), typeof(ToolGroup), new((d, _) => ((ToolGroup)d).IsOpen = false));
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(ToolGroup), new((d, e) => { if ((bool)e.NewValue) ((ToolGroup)d).Enter(); }));
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(ToolGroup));

    public bool IsFolded { get => (bool)GetValue(IsFoldedProperty); set => SetValue(IsFoldedProperty, value); }
    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }
    public Geometry? Icon { get => (Geometry?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>Le plus petit se replie en premier quand la place manque.</summary>
    public int Order { get; set; }
    internal double Full;

    /// <summary>Le clavier entre dans le groupe ouvert, une fois celui-ci affiché.</summary>
    void Enter() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsOpen) (Content as UIElement)?.MoveFocus(new(FocusNavigationDirection.First)); });

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsOpen)
        {
            IsOpen = false;
            (GetTemplateChild("Toggle") as UIElement)?.Focus();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}

/// <summary>Range les groupes côte à côte, et replie ce qu'il faut pour que rien ne sorte de la fenêtre.</summary>
sealed class ToolGroups : Panel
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

    protected override Size MeasureOverride(Size available)
    {
        ToolGroup[] groups = [.. InternalChildren.OfType<ToolGroup>()];
        Size free = new(double.PositiveInfinity, available.Height);
        foreach (var g in groups.Where(g => !g.IsFolded)) { g.Measure(free); g.Full = g.DesiredSize.Width; }
        var folded = Fold([.. groups.Select(g => (g.Full, g.Order))], available.Width);
        foreach (var (i, g) in groups.Index()) { g.IsFolded = folded[i]; g.Measure(free); }
        return new(Math.Min(available.Width, groups.Sum(g => g.DesiredSize.Width)), groups.Max(g => g.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        foreach (UIElement g in InternalChildren) { g.Arrange(new(x, 0, g.DesiredSize.Width, final.Height)); x += g.DesiredSize.Width; }
        return final;
    }
}
