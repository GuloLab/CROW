using System.IO;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

public sealed class SettingsTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("crow-").FullName;
    string Path1 => Path.Combine(folder, "settings.json");
    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void Missing_file_gives_defaults() => Assert.Equal((new Settings(), SettingsState.Ok), Settings.Load(Path1));

    [Fact]
    public void Saved_settings_are_read_back()
    {
        var s = new Settings { FormatVersion = 7, VideoTab = true, LastRegion = new(-200, 10, 300, 40), Style = new(System.Windows.Media.Color.FromArgb(1, 2, 3, 4), 6) };
        s.Save(Path1); s.Save(Path1);
        Assert.Equal((s, SettingsState.Ok), Settings.Load(Path1));
        Assert.Single(Directory.GetFiles(folder)); // aucun fichier temporaire oublié
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"FormatVersion\": ")]
    [InlineData("{ \"FormatVersion\": \"x\" }")]
    public void Unreadable_file_is_kept_aside(string content)
    {
        File.WriteAllText(Path1, content);
        Assert.Equal((new Settings(), SettingsState.Reset), Settings.Load(Path1));
        Assert.Equal(content, File.ReadAllText(Path1 + ".bak"));
        Assert.False(File.Exists(Path1));
    }

    /// <summary>Un fichier retouché à la main : CROW s'arrêtait plus tard, en lisant la liste ou le style absent.</summary>
    [Fact]
    public void Nothing_where_a_value_is_needed_keeps_the_default()
    {
        File.WriteAllText(Path1, """{"JpegQuality":42,"Themes":null,"Presets":null,"Style":null,"TextLook":null,"EffectLook":null,"Webcam":null,"CaptureHotkey":null,"RecordHotkey":null}""");
        Assert.Equal((new Settings { JpegQuality = 42, RecordHotkey = null }, SettingsState.Ok), Settings.Load(Path1)); // un raccourci, lui, peut être retiré
        File.WriteAllText(Path1, """{"Themes":[null,{"Line":"#FF000000"}],"Presets":[{"Kind":"Screen"},{"Name":"Écran"}],"TextLook":{"Size":30}}""");
        var (read, state) = Settings.Load(Path1);
        Assert.Equal((SettingsState.Ok, 0, "Écran", new Settings().TextLook with { Size = 30 }), (state, read.Themes.Count, Assert.Single(read.Presets).Name, read.TextLook));
    }

    [Fact]
    public void Locked_file_is_left_untouched()
    {
        File.WriteAllText(Path1, "{}");
        using (new FileStream(Path1, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(SettingsState.Locked, Settings.Load(Path1).State);
        Assert.Equal("{}", File.ReadAllText(Path1));
    }

    [Fact]
    public void Settings_that_could_not_be_read_are_never_overwritten()
    {
        new Settings { JpegQuality = 42 }.Save(Path1);
        Settings session;
        using (new FileStream(Path1, FileMode.Open, FileAccess.Read, FileShare.None)) (session, _) = Settings.Load(Path1);
        Assert.Throws<IOException>(() => (session with { LastRegion = new(1, 2, 3, 4) }).Save(Path1)); // la première capture
        Assert.Equal(42, Settings.Load(Path1).Settings.JpegQuality);
    }

    [Fact]
    public void Settings_held_for_a_moment_are_still_read()
    {
        new Settings { JpegQuality = 42 }.Save(Path1);
        var held = new FileStream(Path1, FileMode.Open, FileAccess.Read, FileShare.None);
        new Thread(() => { Thread.Sleep(150); held.Dispose(); }).Start(); // son propre fil : sur un ordinateur chargé, un fil partagé rendrait le fichier trop tard
        var (settings, state) = Settings.Load(Path1);
        Assert.Equal((42, SettingsState.Ok), (settings.JpegQuality, state));
    }

    [Fact]
    public void Log_rotates_and_never_writes_exception_messages()
    {
        Log.Start(folder, maxBytes: 200);
        for (int i = 0; i < 60; i++) Log.Info($"ligne {i} {new string('x', 50)}");
        Log.Error("échec", new InvalidOperationException(@"C:\Users\secret", new IOException("secret")));
        Log.Start(Environment.ProcessPath!); // un fichier, donc plus aucune écriture : les autres essais partagent ce journal et le feraient tourner pendant la lecture
        var files = Directory.GetFiles(folder);
        Assert.Equal(5, files.Length);
        string all = string.Concat(files.Select(File.ReadAllText));
        Assert.Contains("ligne 59", all);
        Assert.Contains("System.IO.IOException", all);
        Assert.DoesNotContain("secret", all);
    }
}
