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
sealed class SettingsWindow : Window
{
    readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    readonly Dictionary<HotkeyAction, (Button Set, Button Clear)> keys = [];
    HotkeyAction? recording;

    public SettingsWindow()
    {
        (Title, Width, SizeToContent, CanResize, WindowStartupLocation) = (Strings.SettingsTitle, 560, SizeToContent.Height, false, WindowStartupLocation.CenterScreen);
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
            string program = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath ?? "crow";
            foreach (var (name, order) in new[] { (Strings.ActionCapture, "--capture zone"), (Strings.ActionLastRegion, "--capture last"), (Strings.ActionDraw, "--draw"), (Strings.ActionPins, "--pins") })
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
                var clear = Ui.Flat("M4 4 L12 12 M12 4 L4 12", string.Format(Strings.HotkeyClearFor, NameOf(action)), () => Take(action, null));
                var set = new Button { MinWidth = 190, HorizontalContentAlignment = HorizontalAlignment.Center };
                set.Click += (_, _) => Record(action);
                keys[action] = (set, clear);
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
        var quality = new ComboBox { ItemsSource = new[] { 60, 70, 80, 90, 95, 100 }.Append(App.Settings.JpegQuality).Distinct().Order().ToArray(), SelectedItem = App.Settings.JpegQuality };
        quality.SelectionChanged += (_, _) => { if (quality.SelectedItem is int q) Save(App.Settings with { JpegQuality = q }); };
        AutomationProperties.SetName(quality, Strings.SettingsJpeg.Replace("_", ""));
        all.Children.Add(Ui.Row(12, quality, new Label { Content = Strings.SettingsJpeg, Target = quality, VerticalAlignment = VerticalAlignment.Center }));

        Section(string.Format(Strings.SettingsVersion, typeof(App).Assembly.GetName().Version?.ToString(3)));
        Note(Strings.SettingsPrivacy);
        var mail = new Button { Content = "crow@gulolab.fr", Classes = { "flat" } };
        mail.Click += (_, _) => _ = Launcher.LaunchUriAsync(new("mailto:crow@gulolab.fr"));
        var logs = new Button { Content = Strings.SettingsOpenLogs };
        logs.Click += (_, _) => _ = Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(Path.Combine(App.Folder, "logs")));
        all.Children.Add(Ui.Row(8, logs, new TextBlock { Text = Strings.SettingsSupport, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) }, mail));
        Content = new ScrollViewer { Content = all };
        Closed += (_, _) => Stop();
        Deactivated += (_, _) => Stop();
    }

    internal static string NameOf(HotkeyAction action) => action switch { HotkeyAction.Capture => Strings.ActionCapture, HotkeyAction.LastRegion => Strings.ActionLastRegion, HotkeyAction.Draw => Strings.ActionDraw, _ => Strings.ActionPins };
    internal Button KeysOf(HotkeyAction action) => keys[action].Set;
    internal string Message => message.Text ?? "";

    void Save(Settings settings) { if (!App.Update(settings)) message.Text = Strings.SettingsSaveError; }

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

    void Record(HotkeyAction action)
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
