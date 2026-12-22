using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Crow.Capture;
using Crow.Library;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;
using Crow.Trigger;
using Crow.Write;
using Core = System.Windows.Input;
using Xunit;

namespace Crow.Tests;

/// <summary>Raccourcis, démarrage et ligne de commande.</summary>
public class TriggerTests
{
    [Fact]
    public void Keys_are_those_of_avalonia()
    {
        foreach (string name in Enum.GetNames<Core.Key>())
            if (Enum.TryParse(name, out Key same)) Assert.Equal((int)same, (int)Enum.Parse<Core.Key>(name));
        foreach (var (mine, theirs) in new[] { (Core.ModifierKeys.Alt, KeyModifiers.Alt), (Core.ModifierKeys.Control, KeyModifiers.Control), (Core.ModifierKeys.Shift, KeyModifiers.Shift), (Core.ModifierKeys.Windows, KeyModifiers.Meta) }) Assert.Equal((int)theirs, (int)mine);
    }

    [Theory]
    [InlineData("PrintScreen", "Impr. écran", 0xFF61)]
    [InlineData("Control+Shift+F9", "Ctrl+Maj+F9", 0xFFC6)]
    [InlineData("Windows+D5", "Win+5", '5')]
    [InlineData("Alt+Down", "Alt+↓", 0xFF54)]
    [InlineData("Control+Z", "Ctrl+Z", 'z')]
    public void A_hotkey_reads_the_same_as_on_windows(string saved, string shown, int symbol)
    {
        Assert.True(Hotkey.TryParse(saved, out var h));
        Assert.Equal((saved, shown, (nuint)symbol), (JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(h)), h.Display(), X11Keys.Symbol(h.Key)));
    }

    static Hotkey Key_(string text) => Hotkey.TryParse(text, out var h) ? h : throw new FormatException(text);

    [Fact]
    public void A_refused_hotkey_leaves_the_old_one()
    {
        var run = new List<HotkeyAction>();
        var given = new List<Hotkey>();
        var keys = new HotkeyService(run.Add, h => h != Key_("F12"), given.Add);
        Assert.Equal(HotkeyResult.Ok, keys.Set(HotkeyAction.Capture, Key_("PrintScreen")));
        Assert.Equal(HotkeyResult.Ok, keys.Set(HotkeyAction.Capture, Key_("PrintScreen")));
        Assert.Equal(HotkeyResult.UsedElsewhere, keys.Set(HotkeyAction.Capture, Key_("F12")));
        Assert.Equal(HotkeyResult.UsedByCrow, keys.Set(HotkeyAction.Draw, Key_("PrintScreen")));
        Assert.Equal(HotkeyResult.Unusable, keys.Set(HotkeyAction.Draw, new(Core.ModifierKeys.Shift, Core.Key.A)));
        Assert.Empty(given);
        keys.Press(Key_("PrintScreen"));
        keys.Recorder = given.Add;
        keys.Press(Key_("PrintScreen")); // pendant la saisie : rendue, sans capturer
        Assert.Equal([HotkeyAction.Capture], run);
        Assert.Equal(HotkeyResult.Ok, keys.Set(HotkeyAction.Capture, Key_("F11")));
        Assert.Equal([Key_("PrintScreen"), Key_("PrintScreen")], given); // la seconde fois, rendue au bureau
    }

    [Fact]
    public Task Startup_is_a_file_that_the_desktop_can_disable() => Screen.Run(() =>
    {
        string folder = Path.Combine(App.Folder, "autostart"), file = Path.Combine(folder, "crow.desktop");
        var startup = new Startup(folder, "/opt/mon $dossier/100%/cr\"ow");
        Assert.False(startup.Enabled);
        startup.Enabled = true;
        Assert.True(startup.Enabled);
        Assert.Contains("""Exec="/opt/mon \\$dossier/100%%/cr\\"ow" --startup""", File.ReadAllLines(file));
        Assert.False(new Startup(folder, "/autre/crow").Enabled); // déplacé depuis : à refaire
        File.AppendAllText(file, "X-GNOME-Autostart-enabled=false\n");
        Assert.False(startup.Enabled);
        startup.Enabled = true;
        Assert.True(startup.Enabled);
        startup.Enabled = false;
        Assert.False(File.Exists(file));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Print_screen_is_taken_only_if_the_user_agrees() => Screen.Run(async () =>
    {
        var owner = new Window();
        owner.Show();
        foreach (bool yes in new[] { false, true })
        {
            var asked = App.AskKeys(owner);
            await Screen.Until(() => owner.OwnedWindows.Count == 1, "question");
            var dialog = owner.OwnedWindows[0];
            Assert.Null(App.Hotkeys.Owner(Key_("PrintScreen")));
            dialog.Keep("premier-lancement");
            dialog.Click(dialog.All<Button>().First(b => Equals(b.Content, yes ? Strings.Yes : Strings.No)));
            await asked;
            Assert.Equal(yes ? "PrintScreen" : "Control+Shift+F11", App.Settings.CaptureHotkey.ToString());
            Assert.Equal(yes, App.Settings.DrawHotkey is not null);
            Assert.True(App.Settings.FirstRunDone);
        }
        owner.Close();
    });

    [Fact]
    public Task A_desktop_that_keeps_print_screen_leaves_another_way_to_capture() => Screen.Run(async () =>
    {
        App.Hotkeys = new(_ => { }, h => !h.IsPrintScreen, _ => { });
        var owner = new Window();
        owner.Show();
        var asked = App.AskKeys(owner);
        foreach (string answer in new[] { Strings.Yes, Strings.Ok })
        {
            await Screen.Until(() => owner.OwnedWindows.Any(w => w.All<Button>().Any(b => Equals(b.Content, answer))), answer);
            owner.OwnedWindows[0].Click(owner.OwnedWindows[0].All<Button>().First(b => Equals(b.Content, answer)));
        }
        await asked;
        Assert.Equal(("Control+Shift+F11", null, "Control+Shift+F9"), (App.Settings.CaptureHotkey.ToString(), App.Settings.DrawHotkey, App.Settings.PinsHotkey.ToString()));
        owner.Close();
    });

    [Fact]
    public Task Settings_record_a_hotkey() => Screen.Run(() =>
    {
        var window = new SettingsWindow();
        window.Show();
        Screen.Jobs();
        window.Keep("reglages");
        var button = window.KeysOf(HotkeyAction.Capture);
        void Record(Key key, RawInputModifiers with) { window.Click(button); Assert.Equal(Strings.HotkeyPress, button.Content); window.Press(Key.LeftCtrl, RawInputModifiers.Control); window.Press(key, with); }
        Record(Key.F10, RawInputModifiers.Control);
        Assert.Equal(("Ctrl+F10", "Control+F10"), (button.Content, App.Settings.CaptureHotkey.ToString()));
        Record(Key.F12, RawInputModifiers.None);
        Assert.Equal(("Ctrl+F10", string.Format(Strings.HotkeyUsedElsewhere, "F12")), (button.Content, window.Message));
        Record(Key.A, RawInputModifiers.None);
        Assert.Equal(string.Format(Strings.HotkeyUnusable, "A"), window.Message);
        Record(Key.Escape, RawInputModifiers.None);
        Assert.True(window.IsVisible);
        Assert.Equal("Control+F10", Settings.Load(Path.Combine(App.Folder, "settings.json")).Settings.CaptureHotkey.ToString());
        Assert.Null(App.Hotkeys.Recorder);
        window.Press(Key.Escape);
        Assert.False(window.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Settings_show_a_new_version_and_how_to_install_it() => Screen.Run(() =>
    {
        App.Update(App.Settings with { UpdateFound = "99.0.0" });
        var window = new SettingsWindow();
        window.Show();
        Screen.Jobs();
        window.All<ScrollViewer>().First().ScrollToEnd();
        window.Keep("mise-a-jour");
        Assert.Contains(string.Format(Strings.UpdateFound, "99.0.0") + "\n" + Strings.DeskUpdatePackage, window.All<TextBlock>().Select(t => t.Text));
        Assert.False(window.All<Button>().Single(b => Equals(b.Content, Strings.UpdateInstall)).IsVisible); // paquet Debian : aucune AppImage à remplacer
        Assert.True(window.All<Button>().Single(b => Equals(b.Content, Strings.UpdatePage)).IsVisible);
        App.Update(App.Settings with { UpdateFound = null });
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public void Only_its_own_AppImage_is_replaced()
    {
        string image = typeof(TriggerTests).Assembly.Location; // un fichier qui existe
        Assert.Equal(image, App.ImageOf(image, "/tmp/.mount_CROWab12", "/tmp/.mount_CROWab12/usr/lib/crow/"));
        Assert.Equal(image, App.ImageOf(image, "/lien/.mount_CROWab12/", "/tmp/.mount_CROWab12/usr/lib/crow/")); // dossier provisoire atteint par un lien
        Assert.Null(App.ImageOf(image, "/tmp/.mount_codeXY34", "/usr/lib/crow/")); // paquet Debian, lancé du terminal d'une autre AppImage
        Assert.Null(App.ImageOf(image, null, "/usr/lib/crow/"));
        Assert.Null(App.ImageOf(image, "/", "/usr/lib/crow/"));
        Assert.Null(App.ImageOf(image + ".absente", "/tmp/.mount_CROWab12", "/tmp/.mount_CROWab12/usr/lib/crow/"));
        Assert.Null(App.ImageOf(null, null, "/usr/lib/crow/"));
    }

    [Fact]
    public Task A_command_sends_the_image_where_it_says() => Screen.Run(async () =>
    {
        string file = Path.Combine(App.Folder, "sortie", "écran.png");
        App.Receive(CommandLine.Pack(["--capture", "screen", "--output", file, "--pointer", "no"], App.Folder));
        await Screen.Until(() => Screen.Asked.Contains(Strings.PresetFiled), "fichier écrit");
        var image = PictureImport.Read(new MemoryStream(File.ReadAllBytes(file)));
        Assert.Equal((1400, 800), (image.PixelWidth, image.PixelHeight));
        Assert.Single(RecentCaptures.List(App.LibraryFolder)); // gardée aussi dans l'historique
        Assert.Empty(App.Windows);
        App.Receive("--capture\nscreen\n--to\nclipboard");
        await Screen.Until(() => Screen.Asked.Contains(Strings.PresetCopied), "image copiée");
        App.Receive("--capture\nlune");
        Assert.Equal(Strings.CommandFailed, Screen.Asked[^1]);
    });
}
