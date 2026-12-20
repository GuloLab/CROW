using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Crow.Resources;
using Crow.Shell;
using Crow.Write;

namespace Crow.Library;

/// <summary>Étiquettes d'une capture : celles déjà données ailleurs se cochent, une nouvelle s'écrit (LIB-04).</summary>
sealed class TagsDialog : Window
{
    /// <param name="known">Étiquettes déjà employées, les plus courantes d'abord.</param>
    public TagsDialog(IReadOnlyList<string> now, IReadOnlyList<string> known)
    {
        (Title, Width, SizeToContent, ResizeMode, ShowInTaskbar, WindowStartupLocation) = (Strings.Tags, 440, SizeToContent.Height, ResizeMode.NoResize, false, WindowStartupLocation.CenterOwner);
        SetResourceReference(BackgroundProperty, Palette.BackgroundKey);
        var chips = new WrapPanel { Margin = new(0, 0, 0, 12) };
        void Add(string tag, bool on)
        {
            var same = chips.Children.Cast<CheckBox>().FirstOrDefault(c => string.Equals((string)c.Tag, tag, StringComparison.CurrentCultureIgnoreCase));
            if (same is not null) { same.IsChecked = true; return; }
            chips.Children.Add(new CheckBox { Content = new TextBlock { Text = tag }, Tag = tag, IsChecked = on, Margin = new(0, 0, 18, 4), MinWidth = 0 }); // un texte, sans lettre soulignée
        }
        foreach (string tag in now) Add(tag, true);
        foreach (string tag in known.Take(30)) if (!now.Contains(tag, StringComparer.CurrentCultureIgnoreCase)) Add(tag, false);

        var box = new TextBox { MaxLength = CrowDocument.MaxTag, Margin = new(0, 6, 0, 8) };
        var label = new Label { Content = Strings.TagNew, Target = box, Padding = new(0) };
        void Take() { foreach (string tag in box.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) Add(tag, true); box.Clear(); }
        box.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && box.Text.Trim() != "") { Take(); e.Handled = true; } };
        AutomationProperties.SetHelpText(box, Strings.TagHint);
        var ok = new Button { Content = Strings.TagSave, IsDefault = true, MinWidth = 100 };
        ok.Click += (_, _) => { Take(); Chosen = [.. chips.Children.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag)]; DialogResult = true; };
        var cancel = new Button { Content = Strings.TagCancel, IsCancel = true, MinWidth = 100, Margin = new(8, 0, 0, 0) };
        Content = new StackPanel
        {
            Margin = new(20),
            Children = { chips, label, box, new TextBlock { Text = Strings.TagHint, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 16) }, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } } },
        };
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        Loaded += (_, _) => box.Focus();
    }

    public IReadOnlyList<string> Chosen { get; private set; } = [];
}
