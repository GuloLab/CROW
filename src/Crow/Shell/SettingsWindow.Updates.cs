using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Crow.Resources;

namespace Crow.Shell;

/// <summary>Nouvelle version : la chercher, puis l'installer depuis cette fenêtre.</summary>
public partial class SettingsWindow
{
    CancellationTokenSource? download;

    void PrepareUpdates()
    {
        ShowUpdate(Updates.Waiting(App.Settings), Strings.UpdateHint);
        Closed += (_, _) => download?.Cancel(); // l'installeur lancé, il n'y a plus rien à annuler
    }

    /// <param name="otherwise">Texte quand il n'y a rien à installer.</param>
    void ShowUpdate(string? version, string otherwise)
    {
        UpdateText.Text = version is null ? otherwise : string.Format(Strings.UpdateFound, version);
        InstallButton.Visibility = version is not null && Updates.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        PageButton.Visibility = version is null ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnCheckUpdates(object sender, RoutedEventArgs e) => App.Update(App.Settings with { CheckUpdates = UpdateBox.IsChecked == true });

    async void OnLookForUpdate(object sender, RoutedEventArgs e)
    {
        LookButton.IsEnabled = false;
        try
        {
            string? newer = await Updates.Newer(Updates.Current);
            if (newer != App.Settings.UpdateFound) App.Update(App.Settings with { UpdateFound = newer });
            ShowUpdate(newer, Strings.UpdateNone);
        }
        catch (UpdateException x) { Failed(x); }
        LookButton.IsEnabled = true;
    }

    async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (Updates.Waiting(App.Settings) is not { } version) return;
        if (App.IsWritingVideo) { UpdateText.Text = Strings.UpdateFilming; return; }
        using var cancel = download = new CancellationTokenSource();
        UpdateText.Text = string.Format(Strings.UpdateDownloading, version);
        Working(true);
        CancelButton.Focus(); // le bouton qui avait le focus vient de disparaître
        try
        {
            await Updates.Install(version, System.IO.Path.Combine(App.TempFolder, "update"), p => UpdateBar.Value = p, () =>
            {
                if (App.IsWritingVideo) throw new UpdateException(Strings.UpdateFilming);
                CancelButton.Visibility = Visibility.Collapsed;
                UpdateText.Text = Strings.UpdateInstalling;
            }, cancel.Token);
        }
        catch (OperationCanceledException) { ShowUpdate(version, ""); }
        catch (UpdateException x) { Failed(x); }
        download = null;
        Working(false);
        InstallButton.Focus();
    }

    void OnCancelUpdate(object sender, RoutedEventArgs e) => download?.Cancel();

    void Working(bool on)
    {
        UpdateBar.Value = 0;
        UpdateBar.Visibility = CancelButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Visibility = LookButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    void Failed(UpdateException e)
    {
        Log.Error("Mise à jour", e);
        UpdateText.Text = e.Message;
        PageButton.Visibility = Visibility.Visible;
    }

    void OnUpdatePage(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Updates.PageOf(Updates.Waiting(App.Settings))) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception x) { Log.Error("Navigateur", x); }
    }
}
