using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Crow.Resources;

namespace Crow.Shell;

/// <summary>Nouvelle version : la chercher, puis remplacer l'AppImage depuis cette fenêtre. Le paquet Debian s'installe à la main.</summary>
sealed partial class SettingsWindow
{
    readonly TextBlock updateText = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    readonly ProgressBar updateBar = new() { IsVisible = false };
    readonly Button install = new() { Content = Strings.UpdateInstall, Classes = { "accent" } }, cancelUpdate = new() { Content = Strings.UpdateCancel, IsVisible = false },
        look = new() { Content = Strings.UpdateLook }, page = new() { Content = Strings.UpdatePage };
    CancellationTokenSource? download;

    void ShowUpdates(StackPanel all, Func<string, bool, Action<bool>, CheckBox> option)
    {
        AutomationProperties.SetLiveSetting(updateText, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(updateBar, Strings.UpdateProgress);
        all.Children.Add(updateText);
        all.Children.Add(updateBar);
        all.Children.Add(Ui.Row(8, install, cancelUpdate, look, page));
        option(Strings.SettingsUpdates, App.Settings.CheckUpdates, on => Save(App.Settings with { CheckUpdates = on }));
        look.Click += (_, _) => Look();
        install.Click += (_, _) => Install();
        cancelUpdate.Click += (_, _) => download?.Cancel();
        page.Click += (_, _) => _ = Launcher.LaunchUriAsync(new(Updates.PageOf(Updates.Waiting(App.Settings))));
        Closed += (_, _) => download?.Cancel();
        ShowUpdate(Updates.Waiting(App.Settings), Strings.UpdateHint);
    }

    /// <param name="otherwise">Texte quand il n'y a rien à installer.</param>
    void ShowUpdate(string? version, string otherwise)
    {
        updateText.Text = version is null ? otherwise : string.Format(Strings.UpdateFound, version) + (App.AppImage is null ? "\n" + Strings.DeskUpdatePackage : "");
        install.IsVisible = version is not null && App.AppImage is not null;
        page.IsVisible = version is not null;
    }

    async void Look()
    {
        look.IsEnabled = false;
        try
        {
            string? newer = await Updates.Newer(Updates.Current);
            if (newer != App.Settings.UpdateFound) Save(App.Settings with { UpdateFound = newer });
            ShowUpdate(newer, Strings.UpdateNone);
        }
        catch (UpdateException x) { Failed(x); }
        look.IsEnabled = true;
    }

    async void Install()
    {
        if (Updates.Waiting(App.Settings) is not { } version || App.AppImage is not { } appImage) return;
        if (App.IsWritingVideo) { updateText.Text = Strings.UpdateFilming; return; }
        using var cancel = download = new CancellationTokenSource();
        updateText.Text = string.Format(Strings.UpdateDownloading, version);
        Working(true);
        cancelUpdate.Focus(); // le bouton qui avait le focus vient de disparaître
        try
        {
            await Updates.ReplaceAppImage(version, appImage, p => updateBar.Value = p, () =>
            {
                if (App.IsWritingVideo) throw new UpdateException(Strings.UpdateFilming);
                cancelUpdate.IsVisible = false;
            }, cancel.Token);
            updateText.Text = Strings.DeskUpdateInstalling;
            App.Restart(appImage);
            return;
        }
        catch (OperationCanceledException) { ShowUpdate(version, ""); }
        catch (UpdateException x) { Failed(x); }
        download = null;
        Working(false);
        install.Focus();
    }

    void Working(bool on)
    {
        updateBar.Value = 0;
        updateBar.IsVisible = cancelUpdate.IsVisible = on;
        look.IsVisible = !on;
        install.IsVisible = !on && App.AppImage is not null;
    }

    void Failed(UpdateException e)
    {
        Log.Error("Mise à jour", e);
        updateText.Text = e.Message;
        page.IsVisible = true;
    }
}
