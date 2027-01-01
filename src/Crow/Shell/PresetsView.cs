using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Crow.Overlay;
using Crow.Resources;
using Crow.Trigger;

namespace Crow.Shell;

/// <summary>Page des préréglages : une carte par capture préparée, changée sur place (CAP-16).</summary>
/// <param name="hotkeyField">Champ de raccourci, partagé avec la page des raccourcis.</param>
/// <param name="clear">Libère le raccourci d'une place.</param>
sealed class PresetsView(Func<HotkeyAction, UIElement> hotkeyField, Action changed) : StackPanel
{
    static App App => (App)Application.Current;
    Action? rename; // nom tapé, pas encore enregistré

    /// <summary>Enregistre le nom en cours de frappe : une écriture par nom, et non par lettre.</summary>
    public void KeepName() { var keep = rename; rename = null; keep?.Invoke(); }

    public void Refresh()
    {
        KeepName();
        Children.Clear();
        Children.Add(new TextBlock { Text = Strings.PresetHint, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 16) });
        for (int i = 0; i < App.Settings.Presets.Count; i++) Children.Add(Card(i));
        if (App.Settings.Presets.Count == Preset.Max) return;
        var add = new Button { Content = Strings.PresetAdd, HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            App.Update(App.Settings with { Presets = [.. App.Settings.Presets, new(string.Format(Strings.PresetName, App.Settings.Presets.Count + 1))] });
            changed();
        };
        Children.Add(add);
    }

    Border Card(int index)
    {
        Preset Now() => App.Settings.Presets[index];
        void Keep(Preset p) => App.Update(App.Settings with { Presets = [.. App.Settings.Presets.Select((old, i) => i == index ? p : old)] });

        var name = new TextBox { Text = Now().Name, MaxLength = 40, MinWidth = 220 };
        name.TextChanged += (_, _) => rename = () => { if (name.Text.Trim() is { Length: > 0 } n && n != Now().Name) Keep(Now() with { Name = n }); };
        name.LostKeyboardFocus += (_, _) => KeepName(); // aussi quand une autre fenêtre le prend
        var remove = new Button { Content = Strings.PresetRemove, Margin = new(8, 0, 0, 0) };
        remove.Click += (_, _) => { KeepName(); App.RemovePreset(index); changed(); };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, remove } };
        AutomationProperties.SetName(name, Strings.PresetNameLabel);

        ComboBox Choice(string label, string[] names, int chosen, Action<int> set)
        {
            var box = new ComboBox { ItemsSource = names, SelectedIndex = chosen, MinWidth = 150 };
            AutomationProperties.SetName(box, label);
            box.SelectionChanged += (_, _) => set(box.SelectedIndex);
            return box;
        }
        // Ordres de CaptureKind, CaptureUse (sans la mesure) et CaptureTarget.
        ZoneShape?[] shapes = [null, .. ZoneShape.Choices];
        if (Now().Shape is { } own && !shapes.Contains(own)) shapes = [.. shapes, own]; // saisie dans le fichier de réglages
        var shape = Choice(Strings.Shape, [.. shapes.Select(s => s?.Display() ?? Strings.ShapeFree)], Array.IndexOf(shapes, Now().Shape), i => Keep(Now() with { Shape = shapes[i] }));
        var target = Choice(Strings.PresetTarget, [Strings.PresetEditor, Strings.PresetCopy, Strings.PresetFile], (int)Now().Target, i => Keep(Now() with { Target = (CaptureTarget)i }));
        var pointer = new CheckBox { Content = Strings.Pointer, IsChecked = Now().Pointer };
        pointer.Click += (_, _) => Keep(Now() with { Pointer = pointer.IsChecked == true });
        void Fit() // ce qui n'a pas de sens est grisé
        {
            shape.IsEnabled = Now().Kind == CaptureKind.Zone;
            target.IsEnabled = Now().Use is CaptureUse.Photo or CaptureUse.Scroll;
            pointer.IsEnabled = Now().Use is CaptureUse.Photo or CaptureUse.Pin;
        }
        var kind = Choice(Strings.PresetKind, [Strings.SelectorZone, Strings.ModeScreen, Strings.ModeAll, Strings.ModeLast, Strings.SelectorWindow], (int)Now().Kind, i => { Keep(Now() with { Kind = (CaptureKind)i }); Fit(); });
        var use = Choice(Strings.PresetUse, [Strings.ModePhoto, Strings.ModeVideo, Strings.ModePin, Strings.ModeScroll, Strings.ModeText], (int)Now().Use, i => { Keep(Now() with { Use = (CaptureUse)i }); Fit(); });
        Fit();

        var grid = new Grid { Margin = new(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var _ in "1234") grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        foreach (var _ in "123") grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        void Place(int row, int column, string label, FrameworkElement field)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(column == 0 ? 0 : 24, 4, 12, 4) };
            field.Margin = new(0, 4, 0, 4);
            Grid.SetRow(text, row); Grid.SetColumn(text, column);
            Grid.SetRow(field, row); Grid.SetColumn(field, column + 1);
            grid.Children.Add(text);
            grid.Children.Add(field);
        }
        Place(0, 0, Strings.PresetKind, kind);
        Place(0, 2, Strings.PresetUse, use);
        Place(1, 0, Strings.Shape, shape);
        Place(1, 2, Strings.PresetTarget, target);
        Place(2, 0, Strings.PresetHotkey, (FrameworkElement)hotkeyField(HotkeyAction.Preset1 + index));
        Grid.SetColumnSpan(grid.Children[^1], 3);

        var card = new Border { BorderThickness = new(1), CornerRadius = new(5), Padding = new(16, 12, 16, 12), Margin = new(0, 0, 0, 12), Child = new StackPanel { Children = { top, grid, pointer } } };
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        pointer.Margin = new(0, 8, 0, 0);
        return card;
    }
}
