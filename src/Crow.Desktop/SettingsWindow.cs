using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Crow.Capture;
using Crow.Resources;
using Crow.Trigger;
using Core = System.Windows.Input;

namespace Crow.Shell;

/// <summary>Réglages de CROW.</summary>
sealed partial class SettingsWindow : Window
{
    readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    readonly Dictionary<HotkeyAction, (Button Set, Button Clear)> keys = [];
    HotkeyAction? recording;

    public SettingsWindow()
    {
        (Title, Width, SizeToContent, CanResize, WindowStartupLocation) = (Strings.SettingsTitle, 580, SizeToContent.Height, false, WindowStartupLocation.CenterScreen);
        MaxHeight = 900;
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Assertive);
        var all = new StackPanel { Margin = new(24, 20), Spacing = 8 };
        void Section(string text) => all.Children.Add(new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new(0, all.Children.Count == 0 ? 0 : 12, 0, 2) });
        void Note(string text) => all.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        CheckBox Option(string text, bool on, Action<bool> set)
        {
            var box = new CheckBox { Content = text, IsChecked = on };
            box.Click += (_, _) => set(box.IsChecked == true);
            all.Children.Add(box);
            return box;
        }

        Section(Strings.SettingsHotkeys);
        if (Portal.Needed)
        {
            Note(Strings.DeskKeys);
            string program = App.AppImage ?? Environment.ProcessPath ?? "crow";
            foreach (var (name, order) in new[] { (Strings.ActionCapture, "--capture zone"), (Strings.ActionLastRegion, "--capture last"), (Strings.ActionRecord, "--record"), (Strings.ActionPause, "--pause"), (Strings.ActionDraw, "--draw"), (Strings.ActionPins, "--pins") })
            {
                all.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) });
                var line = new TextBox { Text = $"\"{program}\" {order}", IsReadOnly = true };
                AutomationProperties.SetName(line, name);
                all.Children.Add(line);
            }
        }
        else
        {
            Note(Strings.HotkeyHint);
            foreach (var action in App.HotkeyActions)
            {
                var (set, clear) = KeyButtons(action);
                var row = Ui.Row(4, set, clear);
                DockPanel.SetDock(row, Dock.Right);
                all.Children.Add(new DockPanel { Children = { row, new TextBlock { Text = NameOf(action), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) } } });
            }
            ShowKeys();
        }
        all.Children.Add(message);

        Section(Strings.SettingsGeneral);
        var startup = new Startup();
        if (OperatingSystem.IsLinux())
        {
            CheckBox? box = null;
            box = Option(Strings.DeskStartup, startup.Enabled, on =>
            {
                try { startup.Enabled = on; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Lancement au démarrage", e); message.Text = Strings.DeskStartupError; }
                box!.IsChecked = startup.Enabled;
            });
            if (!App.HasTray) Note(Strings.DeskNoTray);
        }
        Option(Strings.SettingsCopy, App.Settings.CopyAfterCapture, on => Save(App.Settings with { CopyAfterCapture = on }));
        Option(Strings.SettingsPointer, App.Settings.ShowPointer, on => Save(App.Settings with { ShowPointer = on }));
        Option(Strings.SettingsRead, App.Settings.ReadCaptures, on => { Save(App.Settings with { ReadCaptures = on }); App.ReadCaptures(); });
        if (ScreenText.Engine() is null) Note(ScreenText.Missing);
        var quality = new ComboBox { ItemsSource = new[] { 60, 70, 80, 90, 95, 100 }.Append(App.Settings.JpegQuality).Distinct().Order().ToArray(), SelectedItem = App.Settings.JpegQuality };
        quality.SelectionChanged += (_, _) => { if (quality.SelectedItem is int q) Save(App.Settings with { JpegQuality = q }); };
        AutomationProperties.SetName(quality, Strings.SettingsJpeg.Replace("_", ""));
        all.Children.Add(Ui.Row(12, quality, new Label { Content = Strings.SettingsJpeg, Target = quality, VerticalAlignment = VerticalAlignment.Center }));

        if (App.Freeze is not null)
        {
            ComboBox Choice(string name, IReadOnlyList<string> texts, int now, Action<int> set)
            {
                var box = new ComboBox { ItemsSource = texts, SelectedIndex = now, MinWidth = 190 };
                box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) set(box.SelectedIndex); };
                AutomationProperties.SetName(box, name);
                DockPanel.SetDock(box, Dock.Right);
                all.Children.Add(new DockPanel { Children = { box, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } });
                return box;
            }
            Section(Strings.SettingsVideo);
            int[] rates = [30, 60];
            Choice(Strings.SettingsVideoFps, ["30", "60"], Math.Max(0, Array.IndexOf(rates, App.Settings.VideoFps)), i => Save(App.Settings with { VideoFps = rates[i] }));
            Choice(Strings.SettingsVideoQuality, [Strings.VideoLight, Strings.VideoNormal, Strings.VideoHigh], (int)App.Settings.VideoQuality, i => Save(App.Settings with { VideoQuality = (Record.VideoQuality)i })); // ordre de VideoQuality
            Option(Strings.SettingsSound, App.Settings.RecordSound, on => Save(App.Settings with { RecordSound = on }));
            Option(Strings.SettingsMicrophone, App.Settings.RecordMicrophone, on => Save(App.Settings with { RecordMicrophone = on }));
            Note(Strings.DeskSoundHint);
            var clicks = Option(Strings.SettingsClicks, App.Settings.ShowClicks && !Portal.Needed, on => Save(App.Settings with { ShowClicks = on }));
            var keys = Option(Strings.SettingsKeys, App.Settings.ShowKeys && !Portal.Needed, on => Save(App.Settings with { ShowKeys = on }));
            (clicks.IsEnabled, keys.IsEnabled) = (!Portal.Needed, !Portal.Needed);
            Note(Portal.Needed ? Strings.DeskNoMarks : Strings.DeskKeysHint);
            List<ComboBox> looks = [];
            void Follow() { foreach (var b in looks) b.IsEnabled = App.Settings.ShowWebcam; }
            Option(Strings.SettingsWebcam, App.Settings.ShowWebcam, on => { Save(App.Settings with { ShowWebcam = on }); Follow(); });
            // Ordres de WebcamCorner et de WebcamSize.
            var camera = Choice(Strings.Webcam, [], -1, _ => { });
            looks.AddRange(camera,
                Choice(Strings.WebcamCorner, [Strings.WebcamBottomRight, Strings.WebcamBottomLeft, Strings.WebcamTopRight, Strings.WebcamTopLeft], (int)App.Settings.Webcam.Corner, i => Save(App.Settings with { Webcam = App.Settings.Webcam with { Corner = (Record.WebcamCorner)i } })),
                Choice(Strings.WebcamSize, [Strings.WebcamSmall, Strings.WebcamMedium, Strings.WebcamLarge], (int)App.Settings.Webcam.Size, i => Save(App.Settings with { Webcam = App.Settings.Webcam with { Size = (Record.WebcamSize)i } })),
                Choice(Strings.WebcamShape, [Strings.WebcamRound, Strings.WebcamRectangle], App.Settings.Webcam.Round ? 0 : 1, i => Save(App.Settings with { Webcam = App.Settings.Webcam with { Round = i == 0 } })));
            Follow();
            Note(string.Format(Strings.SettingsVideoFolder, App.VideoFolder));
            Opened += async (_, _) => // sans en allumer aucune
            {
                var found = await Record.Webcam.All();
                camera.ItemsSource = found.Select(c => c.Name).ToList();
                camera.SelectedIndex = found.Count == 0 ? -1 : Math.Max(0, found.ToList().FindIndex(c => c.Id == App.Settings.WebcamId));
                camera.SelectionChanged += (_, _) => { if (camera.SelectedIndex >= 0) Save(App.Settings with { WebcamId = found[camera.SelectedIndex].Id }); };
            };
        }

        if (App.Freeze is not null)
        {
            Section(Strings.SettingsPresets);
            Note(Strings.PresetHint);
            all.Children.Add(presets);
            FillPresets();
        }

        Section(string.Format(Strings.SettingsVersion, typeof(App).Assembly.GetName().Version?.ToString(3)));
        Note(Strings.SettingsPrivacy);
        ShowUpdates(all, Option);
        var mail = new Button { Content = "crow@gulolab.fr", Classes = { "flat" } };
        mail.Click += (_, _) => _ = Launcher.LaunchUriAsync(new("mailto:crow@gulolab.fr"));
        var logs = new Button { Content = Strings.SettingsOpenLogs };
        logs.Click += async (_, _) =>
        {
            try { if (await Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(Path.Combine(App.Folder, "logs")))) return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Dossier", e); }
            await Ui.Ask(this, Title!, Strings.OpenUnreachable, question: false);
        };
        all.Children.Add(Ui.Row(8, logs, new TextBlock { Text = Strings.SettingsSupport, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) }, mail));
        Content = new ScrollViewer { Content = all };
        Closed += (_, _) => Stop();
        Deactivated += (_, _) => Stop();
    }

    internal static string NameOf(HotkeyAction action) => action switch { >= HotkeyAction.Preset1 => App.Settings.Presets.ElementAtOrDefault(action - HotkeyAction.Preset1)?.Name ?? Strings.SettingsPresets, HotkeyAction.Capture => Strings.ActionCapture, HotkeyAction.LastRegion => Strings.ActionLastRegion, HotkeyAction.Draw => Strings.ActionDraw, HotkeyAction.Record => Strings.ActionRecord, HotkeyAction.Pause => Strings.ActionPause, _ => Strings.ActionPins };
    internal Button KeysOf(HotkeyAction action) => keys[action].Set;
    internal string Message => message.Text ?? "";

    void Save(Settings settings) { if (!App.Update(settings)) message.Text = Strings.SettingsSaveError; }

    (Button Set, Button Clear) KeyButtons(HotkeyAction action)
    {
        var clear = Ui.Flat("M4 4 L12 12 M12 4 L4 12", string.Format(Strings.HotkeyClearFor, NameOf(action)), () => Take(action, null));
        var set = new Button { MinWidth = 190, HorizontalContentAlignment = HorizontalAlignment.Center };
        set.Click += (_, _) => Listen(action);
        return keys[action] = (set, clear);
    }

    readonly StackPanel presets = new() { Spacing = 12 };

    /// <summary>Une carte par capture préparée, changée sur place (CAP-16).</summary>
    void FillPresets()
    {
        foreach (var gone in keys.Keys.Where(a => a >= HotkeyAction.Preset1).ToList()) keys.Remove(gone);
        presets.Children.Clear();
        for (int i = 0; i < App.Settings.Presets.Count; i++) presets.Children.Add(Card(i));
        if (App.Settings.Presets.Count < Overlay.Preset.Max)
        {
            var add = new Button { Content = Strings.PresetAdd.Replace("_", "") };
            add.Click += (_, _) => { Save(App.Settings with { Presets = [.. App.Settings.Presets, new(string.Format(Strings.PresetName, App.Settings.Presets.Count + 1))] }); FillPresets(); };
            presets.Children.Add(add);
        }
        ShowKeys();
    }

    Border Card(int index)
    {
        Overlay.Preset Now() => App.Settings.Presets[index];
        void Keep(Overlay.Preset p) => Save(App.Settings with { Presets = [.. App.Settings.Presets.Select((old, i) => i == index ? p : old)] });
        var name = new TextBox { Text = Now().Name, MaxLength = 40, MinWidth = 220 };
        AutomationProperties.SetName(name, Strings.PresetNameLabel);
        name.LostFocus += (_, _) => { if (name.Text?.Trim() is { Length: > 0 } n && n != Now().Name) { Keep(Now() with { Name = n }); ShowKeys(); } };
        var remove = new Button { Content = Strings.PresetRemove };
        remove.Click += (_, _) => { App.RemovePreset(index); FillPresets(); };
        ComboBox Choice(string label, string[] names, int chosen, Action<int> set)
        {
            var box = new ComboBox { ItemsSource = names, SelectedIndex = chosen, MinWidth = 170 };
            AutomationProperties.SetName(box, label);
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) set(box.SelectedIndex); };
            return box;
        }
        // Ordres de CaptureKind, CaptureUse (sans la mesure) et CaptureTarget.
        Overlay.ZoneShape?[] shapes = [null, .. Overlay.ZoneShape.Choices];
        if (Now().Shape is { } own && !shapes.Contains(own)) shapes = [.. shapes, own]; // saisie dans le fichier de réglages
        var shape = Choice(Strings.Shape, [.. shapes.Select(s => s?.Display() ?? Strings.ShapeFree)], Array.IndexOf(shapes, Now().Shape), i => Keep(Now() with { Shape = shapes[i] }));
        var target = Choice(Strings.PresetTarget, [Strings.PresetEditor, Strings.PresetCopy, Strings.PresetFile], (int)Now().Target, i => Keep(Now() with { Target = (Overlay.CaptureTarget)i }));
        var pointer = new CheckBox { Content = Strings.Pointer, IsChecked = Now().Pointer };
        pointer.Click += (_, _) => Keep(Now() with { Pointer = pointer.IsChecked == true });
        void Fit() // ce qui n'a pas de sens est grisé
        {
            shape.IsEnabled = Now().Kind == Overlay.CaptureKind.Zone;
            target.IsEnabled = Now().Use is Overlay.CaptureUse.Photo or Overlay.CaptureUse.Scroll;
            pointer.IsEnabled = Now().Use is Overlay.CaptureUse.Photo or Overlay.CaptureUse.Pin;
        }
        var kind = Choice(Strings.PresetKind, [Strings.SelectorZone, Strings.ModeScreen, Strings.ModeAll, Strings.ModeLast, Strings.SelectorWindow], (int)Now().Kind, i => { Keep(Now() with { Kind = (Overlay.CaptureKind)i }); Fit(); });
        var use = Choice(Strings.PresetUse, [Strings.ModePhoto, Strings.ModeVideo, Strings.ModePin, Strings.ModeScroll, Strings.ModeText], (int)Now().Use, i => { Keep(Now() with { Use = (Overlay.CaptureUse)i }); Fit(); });
        Fit();
        var grid = new Grid { ColumnDefinitions = new("Auto,Auto,Auto,Auto"), RowDefinitions = new("Auto,Auto,Auto"), Margin = new(0, 8, 0, 0) };
        void Place(int row, int column, string label, Control field, int span = 1)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(column == 0 ? 0 : 20, 4, 10, 4) };
            field.Margin = new(0, 4);
            Grid.SetRow(text, row); Grid.SetColumn(text, column);
            Grid.SetRow(field, row); Grid.SetColumn(field, column + 1); Grid.SetColumnSpan(field, span);
            grid.Children.Add(text);
            grid.Children.Add(field);
        }
        Place(0, 0, Strings.PresetKind, kind);
        Place(0, 2, Strings.PresetUse, use);
        Place(1, 0, Strings.Shape, shape);
        Place(1, 2, Strings.PresetTarget, target);
        Control hotkey;
        if (Portal.Needed) // seul le bureau donne les raccourcis : voici la commande à lui confier
        {
            hotkey = new TextBox { Text = $"\"{App.AppImage ?? Environment.ProcessPath ?? "crow"}\" --preset \"{Now().Name}\"", IsReadOnly = true, MinWidth = 380 };
            AutomationProperties.SetName(hotkey, Strings.PresetHotkey);
        }
        else { var (set, clear) = KeyButtons(HotkeyAction.Preset1 + index); hotkey = Ui.Row(4, set, clear); }
        Place(2, 0, Strings.PresetHotkey, hotkey, 3);
        return new Border { BorderThickness = new(1), CornerRadius = new(5), Padding = new(16, 12), Child = new StackPanel { Spacing = 4, Children = { Ui.Row(8, name, remove), grid, pointer } } }.Tinted(Border.BorderBrushProperty, Ui.Text);
    }

    void ShowKeys()
    {
        foreach (var (action, (set, clear)) in keys)
        {
            string now = action == recording ? Strings.HotkeyPress : App.Hotkeys[action]?.Display() ?? Strings.HotkeyNone;
            set.Content = now;
            AutomationProperties.SetName(set, $"{NameOf(action)} : {now}");
            clear.IsEnabled = App.Hotkeys[action] is not null;
        }
    }

    void Listen(HotkeyAction action)
    {
        (recording, message.Text) = (action, "");
        App.Hotkeys.Recorder = h => Take(action, h);
        ShowKeys();
    }

    void Stop()
    {
        if (recording is null) return;
        (recording, App.Hotkeys.Recorder) = (null, null);
        ShowKeys();
    }

    void Take(HotkeyAction action, Hotkey? hotkey)
    {
        string name = hotkey?.Display() ?? "";
        var result = App.Hotkeys.Set(action, hotkey);
        message.Text = result switch
        {
            HotkeyResult.Ok => "",
            HotkeyResult.Unusable => string.Format(Strings.HotkeyUnusable, name),
            HotkeyResult.UsedByCrow => string.Format(Strings.HotkeyUsedByCrow, name, NameOf(App.Hotkeys.Owner(hotkey!.Value)!.Value)),
            _ => string.Format(Strings.HotkeyUsedElsewhere, name),
        };
        if (result == HotkeyResult.Ok) Save(App.Settings.With(action, hotkey));
        Stop();
        ShowKeys();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (recording is not { } action) { if (e.Key == Key.Escape) Close(); base.OnKeyDown(e); return; }
        e.Handled = true;
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None) return;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) Stop();
        else Take(action, new((Core.ModifierKeys)(int)e.KeyModifiers, (Core.Key)(int)e.Key));
    }
}
