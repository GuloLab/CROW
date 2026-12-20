using System.IO;
using Crow.Shell;
using Microsoft.Win32;
using Xunit;

namespace Crow.Tests;

public sealed class StartupTests : IDisposable
{
    readonly string root = $@"Software\CROW.Tests.{Guid.NewGuid():N}"; // jamais la vraie clé de démarrage
    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);

    [Fact]
    public void Off_by_default_then_follows_the_choice()
    {
        var startup = new Startup(root);
        Assert.False(startup.Enabled);
        startup.Enabled = true;
        Assert.True(startup.Enabled);
        startup.Enabled = false;
        Assert.False(startup.Enabled);
    }

    [Fact]
    public void Task_manager_refusal_is_shown_until_enabled_again()
    {
        var startup = new Startup(root) { Enabled = true };
        using (var key = Registry.CurrentUser.CreateSubKey(root + @"\Explorer\StartupApproved\Run")) key.SetValue("CROW", new byte[] { 3, 0, 0, 0 });
        Assert.False(startup.Enabled);
        startup.Enabled = true;
        Assert.True(startup.Enabled);
    }

    /// <summary>Sans dossier, Windows prendrait d'abord un explorer.exe posé à côté du projet ouvert.</summary>
    [Fact]
    public void Explorer_is_the_one_of_Windows()
    {
        Assert.True(Path.IsPathFullyQualified(App.Explorer));
        Assert.True(File.Exists(App.Explorer));
    }

    [Fact]
    public void No_hotkey_before_consent()
    {
        var s = new Settings();
        Assert.False(s.FirstRunDone);
        Assert.Null(s.CaptureHotkey);
        Assert.Null(s.LastRegionHotkey);
    }
}
