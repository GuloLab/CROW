using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Library;
using Crow.Resources;

namespace Crow.Write;

/// <summary>Panneaux de l'éditeur : calques, thèmes, cadre de l'image, réglages des tampons et de la loupe.</summary>
sealed partial class EditorWindow
{
    static readonly double[] Darkness = [30, 45, 60, 75, 90], Zooms = [1.5, 2, 3, 4, 6], Borders = [0, 1, 2, 4, 8, 16, 32], Scales = [25, 50, 75, 100, 150, 200];
    sealed record StampChoice(string Name, ImageSource Look) { public override string ToString() => Name; } // lu par les lecteurs d'écran

    void PreparePanels()
    {
        Describe(FinishButton, Strings.FinishName);
        Describe(ThemeButton, Strings.Themes);
        ThemeButton.ToolTip += "\n" + Strings.ThemesHint;
        Describe(LayersButton, Strings.Layers);
        LayersButton.ToolTip += "\n" + Strings.LayersHint;
        string[] names = [Strings.StampCheck, Strings.StampCross, Strings.StampWarning, Strings.StampQuestion, Strings.StampInfo, Strings.StampStar, Strings.StampHeart, Strings.StampBolt]; // ordre de StampKind
        StampBox.ItemsSource = names.Select((name, i) => new StampChoice(name, Look((StampKind)i))).ToList();
        foreach (var (name, color) in new[] { Choices[0], Choices[1], Choices[8], Choices[4], Choices[2], Choices[6] })
        {
            var swatch = new RadioButton { Style = (System.Windows.Style)Resources["Swatch"], Background = new SolidColorBrush(color), ToolTip = name, Tag = color };
            AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => Finish(f => f with { Color = color });
            BorderColors.Children.Add(swatch);
        }
        ShowLayers(App.Settings.ShowLayers);

        static ImageSource Look(StampKind kind)
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open()) DocumentRenderer.Draw(dc, CrowDocument.Of(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4), default), new Stamp(kind, new(0, 0), new(16, 16)) { Style = new(EditorSession.ColorOf(kind), 0) });
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }
    }

    static void Open(Popup menu)
    {
        menu.IsOpen = true;
        menu.PlacementTarget.IsHitTestVisible = false; // sans cela, le clic qui referme le menu le rouvrirait aussitôt
    }
    void OnMenuClosed(object? sender, EventArgs e) => ((Popup)sender!).PlacementTarget.IsHitTestVisible = true;
    void OnMenuKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        var menu = (Popup)sender;
        menu.IsOpen = false;
        menu.PlacementTarget.Focus();
        e.Handled = true;
    }

    void OnStamp(object sender, SelectionChangedEventArgs e)
    {
        if (showing || StampBox.SelectedIndex < 0) return;
        session.SetStamp((StampKind)StampBox.SelectedIndex);
        App.Update(App.Settings with { Stamp = session.StampKind });
        Refresh();
    }

    void OnLens(object sender, SelectionChangedEventArgs e)
    {
        if (showing || LensBox.SelectedItem is not double zoom) return;
        session.SetZoom(zoom);
        Refresh();
    }

    // Cadre, ombre et taille en sortie. Le menu reste ouvert : on règle souvent plusieurs choses.
    void OnFinish(object sender, RoutedEventArgs e) { Open(FinishMenu); WidthBox.Focus(); WidthBox.SelectAll(); }
    void Finish(Func<Finish, Finish> change) { session.SetFinish(change(session.Document.Finish ?? Crow.Write.Finish.None)); Refresh(); }
    void OnScale(object sender, SelectionChangedEventArgs e) { if (!showing && ScaleBox.SelectedItem is double percent) Finish(f => f with { Scale = Usable(percent / 100) }); }
    void OnBorder(object sender, SelectionChangedEventArgs e) { if (!showing && BorderBox.SelectedItem is double border) Finish(f => f with { Border = (int)border }); }
    void OnFrameShadow(object sender, RoutedEventArgs e) => Finish(f => f with { Shadow = FrameShadowBox.IsChecked == true });
    void OnWidthKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { OnWidth(sender, e); e.Handled = true; } }
    void OnWidth(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(WidthBox.Text, out int width) && width > 0 && width != DocumentRenderer.SizeOf(session.Document).Width) Finish(f => f with { Scale = Usable((double)width / (session.Document.Crop.Width + 2 * f.Margin)) });
        else Refresh();
    }

    /// <summary>Échelle que la mémoire supporte.</summary>
    double Usable(double scale)
    {
        double pixels = (double)session.Document.Crop.Width * session.Document.Crop.Height;
        return Math.Clamp(scale, Crow.Write.Finish.MinScale, Math.Min(Crow.Write.Finish.MaxScale, Math.Max(1, Math.Sqrt(CrowFile.MaxPixels / 2 / pixels))));
    }

    void ShowFinish()
    {
        var finish = session.Document.Finish ?? Crow.Write.Finish.None;
        var (width, height) = DocumentRenderer.SizeOf(session.Document);
        WidthBox.Text = width.ToString();
        HeightText.Text = string.Format(Strings.FinishHeight, height);
        Offer(ScaleBox, Scales, Math.Round(finish.Scale * 100));
        Offer(BorderBox, Borders, finish.Border);
        BorderColors.IsEnabled = finish.Border > 0;
        foreach (RadioButton swatch in BorderColors.Children) swatch.IsChecked = finish.Border > 0 && (Color)swatch.Tag == finish.Color;
        FrameShadowBox.IsChecked = finish.Shadow;
    }

    void OnTheme(object sender, RoutedEventArgs e) { FillThemes(); Open(ThemeMenu); ThemePanel.Children[0].MoveFocus(new(FocusNavigationDirection.First)); }

    void FillThemes()
    {
        ThemePanel.Children.Clear();
        foreach (var theme in StyleTheme.BuiltIn.Concat(App.Settings.Themes))
        {
            var letter = new TextBlock { Text = theme.Name[..1], FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(theme.Ink), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, -4, 0, -2) };
            var look = new StackPanel { Orientation = Orientation.Horizontal };
            look.Children.Add(new Border { Width = 32, Height = 22, CornerRadius = new(3), BorderThickness = new(3), BorderBrush = new SolidColorBrush(theme.Line), Background = new SolidColorBrush(theme.Fill), Margin = new(0, 0, 6, 0), Child = letter });
            look.Children.Add(new System.Windows.Shapes.Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(theme.Accent), Margin = new(0, 0, 10, 0) });
            look.Children.Add(new TextBlock { Text = theme.Name, VerticalAlignment = VerticalAlignment.Center });
            var apply = new Button { Style = (System.Windows.Style)Resources["Flat"], Content = look, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(apply, theme.Name);
            apply.Click += (_, _) => Do(() => ApplyTheme(theme));
            var row = new DockPanel();
            if (!StyleTheme.BuiltIn.Contains(theme))
            {
                var remove = new Button { Style = (System.Windows.Style)Resources["Flat"], Padding = new(8), Content = new System.Windows.Shapes.Path { Style = (System.Windows.Style)FindResource("Icon"), Data = Geometry.Parse("M4 4 L12 12 M12 4 L4 12") } };
                Describe(remove, string.Format(Strings.ThemeRemove, theme.Name));
                remove.Click += (_, _) => { App.Update(App.Settings with { Themes = [.. App.Settings.Themes.Where(t => t != theme)] }); FillThemes(); };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
            }
            row.Children.Add(apply);
            ThemePanel.Children.Add(row);
        }
        if (App.Settings.Themes.Count >= StyleTheme.Max) return;
        var keep = new Button { Content = Strings.ThemeKeep, ToolTip = Strings.ThemeKeepHint, Margin = new(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        keep.Click += (_, _) => { KeepTheme(); FillThemes(); };
        ThemePanel.Children.Add(keep);
    }

    static void KeepTheme()
    {
        int n = 1;
        while (App.Settings.Themes.Exists(t => t.Name == string.Format(Strings.ThemeMine, n))) n++;
        var (s, bubble) = (App.Settings.Style, App.Settings.Bubble);
        App.Update(App.Settings with { Themes = [.. App.Settings.Themes, new(string.Format(Strings.ThemeMine, n), DocumentRenderer.Opaque(s.Color), DocumentRenderer.Opaque(s.Fill ?? bubble.Fill ?? Colors.White), DocumentRenderer.Opaque(bubble.Color), DocumentRenderer.Opaque(App.Settings.Highlighter.Color), s.Thickness, s.Shadow, App.Settings.TextLook.Font)] });
    }

    void ApplyTheme(StyleTheme theme)
    {
        session.Apply(theme);
        var s = App.Settings;
        App.Update(s with { TextLook = s.TextLook with { Font = theme.Font }, Style = theme.OnShapes(s.Style), Bubble = theme.OnBubbles(s.Bubble), Highlighter = s.Highlighter with { Color = theme.Accent } }); // aussi pour les prochaines captures
        Say(session.Document, string.Format(Strings.ThemeDone, theme.Name));
    }

    /// <summary>Ligne de la liste des calques.</summary>
    sealed record LayerRow(Guid Id, string Name, bool Hidden, bool Locked)
    {
        const string Eye = "M1 8 C3.5 4 5.8 3.2 8 3.2 C10.2 3.2 12.5 4 15 8 C12.5 12 10.2 12.8 8 12.8 C5.8 12.8 3.5 12 1 8 Z ";
        static readonly Geometry seen = Geometry.Parse(Eye + "M5.8 8 A2.2 2.2 0 1 0 10.2 8 A2.2 2.2 0 1 0 5.8 8 Z"), unseen = Geometry.Parse(Eye + "M2.5 14 L13.5 2"),
            closed = Geometry.Parse("M3 7 H13 V14 H3 Z M5 7 V4.8 A3 3 0 0 1 11 4.8 V7"), open = Geometry.Parse("M3 7 H13 V14 H3 Z M5 7 V4.8 A3 3 0 0 1 10.6 3.6");
        public Geometry EyeIcon => Hidden ? unseen : seen;
        public Geometry LockIcon => Locked ? closed : open;
        public double Opacity => Hidden ? 0.6 : 1;
        public override string ToString() => Name;
    }

    void OnLayers(object sender, RoutedEventArgs e) => Do(() => ShowLayers(LayersButton.IsChecked == true));
    void ShowLayers(bool shown)
    {
        if (App.Settings.ShowLayers != shown) App.Update(App.Settings with { ShowLayers = shown });
        LayersButton.IsChecked = shown;
        LayersPanel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>La plus haute en premier, comme sur l'image.</summary>
    void ShowLayerList()
    {
        if (LayersPanel.Visibility != Visibility.Visible) return;
        List<LayerRow> rows = [.. session.Document.Stacked().Reverse().Select(a => new LayerRow(a.Id, NameOf(a), a.Hidden, a.Locked))];
        if (Layers.ItemsSource is not List<LayerRow> old || !old.SequenceEqual(rows)) Layers.ItemsSource = rows;
        NoLayer.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HashSet<Guid> chosen = [.. session.Selection.Select(a => a.Id)];
        foreach (LayerRow row in Layers.Items)
            if (chosen.Contains(row.Id) == Layers.SelectedItems.Contains(row)) continue;
            else if (chosen.Contains(row.Id)) Layers.SelectedItems.Add(row);
            else Layers.SelectedItems.Remove(row);
    }

    void OnLayerChosen(object sender, SelectionChangedEventArgs e)
    {
        if (showing) return;
        session.Choose(Layers.SelectedItems.Cast<LayerRow>().Select(r => r.Id));
        Refresh();
    }
    void OnLayerHide(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is LayerRow r) { session.SetLayer(r.Id, !r.Hidden, r.Locked); Refresh(); } }
    void OnLayerLock(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is LayerRow r) { session.SetLayer(r.Id, r.Hidden, !r.Locked); Refresh(); } }

    /// <summary>Annotation dite en quelques mots.</summary>
    string NameOf(Annotation a) => a switch
    {
        TextNote t when t.Text.Trim() is { Length: > 0 } text => text.ReplaceLineEndings(" ") is var one && one.Length > 40 ? one[..40] + "…" : one,
        Step s => $"{Strings.ToolStep} {session.Document.NumberOf(s)}",
        Crow.Write.Effect e => e.Kind switch { EffectKind.Blur => Strings.EffectBlur, EffectKind.Pixelate => Strings.EffectPixelate, _ => Strings.EffectSpotlight },
        Stamp s => ((List<StampChoice>)StampBox.ItemsSource)[(int)s.Kind].Name,
        Pointer => Strings.Pointer,
        Picture => Strings.Picture,
        _ => toolNames[(int)KindOf(a)].Split(',')[0], // sans la mise en garde
    };
}
