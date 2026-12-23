using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Crow.Resources;
using Crow.Shell;

namespace Crow.Record;

/// <summary>Format, compression, taille, cadence et son du fichier à écrire (REC-12).</summary>
sealed partial class ExportWindow : Window
{
    internal readonly ComboBox PresetBox = new(), FormatBox = new(), SizeBox = new(), FpsBox = new(), ModeBox = new(), EncoderBox = new(), SoundRateBox = new(), GifFpsBox = new();
    internal readonly TextBox WidthBox = new() { MaxLength = 7 }, RateBox = new() { MaxLength = 7 }, WeightBox = new() { MaxLength = 7 }, GifWidthBox = new() { MaxLength = 7 };
    internal readonly Slider QualityBar = new() { Minimum = 1, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    internal readonly CheckBox SoundBox = new() { Content = Strings.ExportKeepSound }, LoopBox = new() { Content = Strings.ExportLoop };
    internal readonly Button SaveButton = new() { Content = Strings.ExportSave, IsDefault = true, MinWidth = 110 };
    internal readonly TextBlock About = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 56, Margin = new(0, 14, 0, 14) }; // trois lignes : la fenêtre ne saute pas
    readonly TextBlock QualityText = new() { MinWidth = 32, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    internal readonly FrameworkElement SizeRow, WidthRow, FpsRow, ModeRow, QualityRow, RateRow, WeightRow, EncoderRow, SoundRow, SoundRateRow, GifWidthRow, GifFpsRow, LoopRow;

    public ExportWindow(VideoInfo video, VideoCut cut, VideoExportOptions options)
    {
        (this.video, this.cut, this.options) = (video, cut, options);
        (Title, Width, SizeToContent, ResizeMode, ShowInTaskbar, WindowStartupLocation) = (Strings.ExportTitle, 600, SizeToContent.Height, ResizeMode.NoResize, false, WindowStartupLocation.CenterOwner);
        SetResourceReference(BackgroundProperty, Palette.BackgroundKey);
        AutomationProperties.SetLiveSetting(About, AutomationLiveSetting.Polite);
        SaveButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
        SaveButton.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = Strings.TagCancel, IsCancel = true, MinWidth = 110, Margin = new(8, 0, 0, 0) };
        var quality = new DockPanel();
        DockPanel.SetDock(QualityText, Dock.Right);
        quality.Children.Add(QualityText);
        quality.Children.Add(QualityBar);
        Content = new StackPanel
        {
            Margin = new(20),
            Children =
            {
                Row(Strings.ExportPreset, PresetBox), Row(Strings.ExportFormat, FormatBox),
                (SizeRow = Row(Strings.ExportSize, SizeBox)), (WidthRow = Row(Strings.ExportWidth, WidthBox)), (FpsRow = Row(Strings.ExportRate, FpsBox)),
                (ModeRow = Row(Strings.ExportMode, ModeBox)), (QualityRow = Row(Strings.ExportQuality, QualityBar, quality)), (RateRow = Row(Strings.ExportMegabits, RateBox)), (WeightRow = Row(Strings.ExportMegabytes, WeightBox)),
                (EncoderRow = Row(Strings.ExportEncoder, EncoderBox)), (SoundRow = Row(null, SoundBox)), (SoundRateRow = Row(Strings.ExportSoundRate, SoundRateBox)),
                (GifWidthRow = Row(Strings.ExportWidth, GifWidthBox)), (GifFpsRow = Row(Strings.ExportRate, GifFpsBox)), (LoopRow = Row(null, LoopBox)),
                About, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { SaveButton, cancel } },
            },
        };
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        Loaded += (_, _) => PresetBox.Focus();
        Closed += (_, _) => Leave();
        Start();
    }

    /// <param name="holder">Ce qui contient le contrôle, s'il n'est pas seul.</param>
    static Grid Row(string? name, Control control, FrameworkElement? holder = null)
    {
        var row = new Grid { Margin = new(0, 0, 0, 8), ColumnDefinitions = { new() { Width = new(250) }, new() } };
        if (name is not null)
        {
            var label = new Label { Content = name, Target = control, Padding = new(0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetLabeledBy(control, label);
            row.Children.Add(label);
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
                var item = new ComboBoxItem { Content = text, IsEnabled = why is null, ToolTip = why };
                ToolTipService.SetShowOnDisabled(item, true);
                if (why is not null) AutomationProperties.SetHelpText(item, why);
                box.Items.Add(item);
            }
        }
        box.SelectedIndex = selected;
    }

    static void Reveal(bool on, params FrameworkElement[] rows) { foreach (var row in rows) row.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

    static void OnCheck(CheckBox box, Action<bool> change) { box.Checked += (_, _) => change(true); box.Unchecked += (_, _) => change(false); }

    void Say(string text)
    {
        if (About.Text == text) return;
        About.Text = text;
        UIElementAutomationPeer.CreatePeerForElement(About).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // lecteur d'écran
    }
}
