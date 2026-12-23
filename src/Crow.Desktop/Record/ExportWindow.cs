using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Record;

/// <summary>Format, compression, taille, cadence et son du fichier à écrire (REC-12). Rend null si l'utilisateur renonce.</summary>
sealed partial class ExportWindow : Window
{
    internal readonly ComboBox PresetBox = new(), FormatBox = new(), SizeBox = new(), FpsBox = new(), ModeBox = new(), EncoderBox = new(), SoundRateBox = new(), GifFpsBox = new();
    internal readonly TextBox WidthBox = new() { MaxLength = 7 }, RateBox = new() { MaxLength = 7 }, WeightBox = new() { MaxLength = 7 }, GifWidthBox = new() { MaxLength = 7 };
    internal readonly Slider QualityBar = new() { Minimum = 1, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    internal readonly CheckBox SoundBox = new() { Content = Strings.ExportKeepSound }, LoopBox = new() { Content = Strings.ExportLoop };
    internal readonly Button SaveButton = new() { Content = Strings.ExportSave, IsDefault = true, MinWidth = 110, Classes = { "accent" }, HorizontalContentAlignment = HorizontalAlignment.Center };
    internal readonly TextBlock About = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 56, Margin = new(0, 6) }; // trois lignes : la fenêtre ne saute pas
    readonly TextBlock QualityText = new() { MinWidth = 32, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    internal readonly Control SizeRow, WidthRow, FpsRow, ModeRow, QualityRow, RateRow, WeightRow, EncoderRow, SoundRow, SoundRateRow, GifWidthRow, GifFpsRow, LoopRow;

    public ExportWindow(VideoInfo video, VideoCut cut, VideoExportOptions options)
    {
        (this.video, this.cut, this.options) = (video, cut, options);
        (Title, Width, SizeToContent, CanResize, ShowInTaskbar, WindowStartupLocation) = (Strings.ExportTitle, 600, SizeToContent.Height, false, false, WindowStartupLocation.CenterOwner);
        AutomationProperties.SetLiveSetting(About, AutomationLiveSetting.Polite);
        SaveButton.Click += (_, _) => Close(Options);
        var cancel = new Button { Content = Strings.TagCancel, IsCancel = true, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close(null);
        DockPanel.SetDock(QualityText, Dock.Right);
        var quality = new DockPanel { Children = { QualityText, QualityBar } };
        var buttons = Ui.Row(8, SaveButton, cancel);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new StackPanel
        {
            Margin = new(20), Spacing = 8,
            Children =
            {
                Row(Strings.ExportPreset, PresetBox), Row(Strings.ExportFormat, FormatBox),
                (SizeRow = Row(Strings.ExportSize, SizeBox)), (WidthRow = Row(Strings.ExportWidth, WidthBox)), (FpsRow = Row(Strings.ExportRate, FpsBox)),
                (ModeRow = Row(Strings.ExportMode, ModeBox)), (QualityRow = Row(Strings.ExportQuality, QualityBar, quality)), (RateRow = Row(Strings.ExportMegabits, RateBox)), (WeightRow = Row(Strings.ExportMegabytes, WeightBox)),
                (EncoderRow = Row(Strings.ExportEncoder, EncoderBox)), (SoundRow = Row(null, SoundBox)), (SoundRateRow = Row(Strings.ExportSoundRate, SoundRateBox)),
                (GifWidthRow = Row(Strings.ExportWidth, GifWidthBox)), (GifFpsRow = Row(Strings.ExportRate, GifFpsBox)), (LoopRow = Row(null, LoopBox)),
                About, buttons,
            },
        };
        Opened += (_, _) => PresetBox.Focus();
        Closed += (_, _) => Leave();
        Start();
    }

    /// <param name="holder">Ce qui contient le contrôle, s'il n'est pas seul.</param>
    static Grid Row(string? name, Control control, Control? holder = null)
    {
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        var row = new Grid { ColumnDefinitions = new("250,*") };
        if (name is not null)
        {
            row.Children.Add(new Label { Content = name, Target = control, Padding = new(0), VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(control, name);
        }
        Grid.SetColumn(holder ?? control, 1);
        row.Children.Add(holder ?? control);
        return row;
    }

    /// <param name="items">Texte, et ce qui empêche ce choix.</param>
    static void Fill(ComboBox box, (string Text, string? Why)[] items, int selected)
    {
        if (box.Tag is not (string, string?)[] now || !now.SequenceEqual(items)) // refaite pour rien, la liste ouverte se refermerait
        {
            box.Tag = items;
            box.Items.Clear();
            foreach (var (text, why) in items)
            {
                var item = new ComboBoxItem { Content = text, IsEnabled = why is null };
                ToolTip.SetTip(item, why);
                ToolTip.SetShowOnDisabled(item, true);
                if (why is not null) AutomationProperties.SetHelpText(item, why);
                box.Items.Add(item);
            }
        }
        box.SelectedIndex = selected;
    }

    static void Reveal(bool on, params Control[] rows) { foreach (var row in rows) row.IsVisible = on; }

    static void OnCheck(CheckBox box, Action<bool> change) => box.IsCheckedChanged += (_, _) => change(box.IsChecked == true);

    void Say(string text) => About.Text = text;
}
