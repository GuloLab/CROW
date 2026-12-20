using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Crow.Shell;

namespace Crow.Write;

/// <summary>Groupe nommé de la barre de l'éditeur. Replié, il devient un bouton qui ouvre le même contenu.</summary>
sealed class ToolGroup : DockPanel
{
    readonly Control tools;
    readonly Border holder = new() { Margin = new(10, 6, 10, 4), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock title = new() { Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(10, 0, 10, 6) }, folded = new() { Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Button button;
    readonly Flyout menu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };

    /// <param name="order">Le plus petit se replie en premier quand la place manque.</param>
    public ToolGroup(string header, string icon, int order, Control tools)
    {
        (this.tools, Order) = (tools, order);
        var edge = new Border { Width = 1, Margin = new(0, 8), Opacity = 0.2 }.Tinted(Border.BackgroundProperty, Ui.Text);
        SetDock(edge, Dock.Right);
        SetDock(title, Dock.Bottom);
        var arrow = Ui.Icon("M4 1 L8 5 L12 1");
        arrow.Height = 6;
        button = new() { Classes = { "flat" }, Width = ToolGroups.Folded - 9, Margin = new(4, 6), VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, IsVisible = false, Flyout = menu, Content = new StackPanel { Spacing = 5, Children = { Ui.Icon(icon), folded, arrow } } };
        holder.Child = tools;
        Children.AddRange([edge, button, title, holder]);
        Header = header;
    }

    public int Order { get; }
    internal double Full;
    public string Header { get => title.Text!; set { title.Text = folded.Text = value; AutomationProperties.SetName(button, value); } }
    public bool IsOpen { get => menu.IsOpen; set { if (!value) menu.Hide(); else menu.ShowAt(button); } }
    public bool IsFolded
    {
        get => button.IsVisible;
        set
        {
            if (value == IsFolded) return;
            menu.Hide();
            (holder.Child, menu.Content) = (null, null);
            if (value) menu.Content = tools; else holder.Child = tools;
            (button.IsVisible, title.IsVisible, holder.IsVisible) = (value, !value, !value);
        }
    }
}

/// <summary>Range les groupes côte à côte, et replie ce qu'il faut pour que rien ne sorte de la fenêtre.</summary>
sealed partial class ToolGroups : Border
{
    readonly ToolGroup[] groups;

    public ToolGroups(params ToolGroup[] groups)
    {
        this.groups = groups;
        Padding = new(4, 0);
        Child = Ui.Row(0, groups);
        ClipToBounds = true;
        SizeChanged += (_, e) => { if (e.WidthChanged) Fit(e.NewSize.Width - 8); };
    }

    void Fit(double width)
    {
        foreach (var g in groups.Where(g => !g.IsFolded)) { g.Measure(Size.Infinity); g.Full = g.DesiredSize.Width; }
        foreach (var (g, fold) in groups.Zip(Fold([.. groups.Select(g => (g.Full, g.Order))], width))) g.IsFolded = fold;
    }
}
