using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Crow.Resources;
using Crow.Trigger;

namespace Crow.Shell;

/// <summary>Premier lancement : demande l'accord pour Impr. écran, puis fait essayer le raccourci retenu. Fermée sans choix, elle revient au lancement suivant.</summary>
public partial class FirstRunWindow : Window
{
    static readonly Hotkey PrintScreen = new(ModifierKeys.None, Key.Snapshot), Replacement = new(ModifierKeys.Control | ModifierKeys.Shift, Key.F11);
    readonly HotkeyService hotkeys;
    readonly Action chooseKeys;
    readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(30) };
    Action primary = () => { }, secondary = () => { };
    Hotkey? tried;
    bool trying;

    /// <param name="chooseKeys">Ouvre la page des raccourcis.</param>
    public FirstRunWindow(HotkeyService hotkeys, Action chooseKeys)
    {
        this.hotkeys = hotkeys;
        this.chooseKeys = chooseKeys;
        InitializeComponent();
        SourceInitialized += (_, _) => Palette.PaintTitleBar(this);
        timeout.Tick += (_, _) => NotReceived();
        Activated += (_, _) => { if (trying && hotkeys[HotkeyAction.Capture] != tried) Try(); }; // changé dans les réglages
        Closed += (_, _) => timeout.Stop();
        Step(Strings.FirstRunWelcome, Strings.FirstRunOffer,
            Strings.FirstRunAccept, () => Choose(PrintScreen, new Hotkey(ModifierKeys.Shift, Key.Snapshot), Settings.DefaultRecord, Settings.DefaultDraw, Settings.DefaultPins, Settings.DefaultPause),
            Strings.FirstRunRefuse, () => Choose(Replacement, null));
    }

    /// <summary>Le raccourci de capture est arrivé jusqu'à CROW.</summary>
    public void Received()
    {
        if (!trying) return;
        trying = false;
        timeout.Stop();
        Step(Strings.FirstRunDone, string.Format(Strings.FirstRunDoneText, tried?.Display()), Strings.FirstRunFinish, Close);
    }

    void Choose(Hotkey capture, Hotkey? lastRegion, Hotkey? record = null, Hotkey? draw = null, Hotkey? pins = null, Hotkey? pause = null)
    {
        // Tout est rendu d'abord : après un refus, Impr. écran ne doit rester prise par aucune action.
        foreach (var action in Enum.GetValues<HotkeyAction>()) hotkeys.Set(action, null);
        hotkeys.Set(HotkeyAction.Capture, capture);
        hotkeys.Set(HotkeyAction.LastRegion, lastRegion);
        hotkeys.Set(HotkeyAction.Record, record);
        hotkeys.Set(HotkeyAction.Draw, draw);
        hotkeys.Set(HotkeyAction.Pins, pins);
        hotkeys.Set(HotkeyAction.Pause, pause);
        bool saved = App.Update(App.Settings with { FirstRunDone = true, CaptureHotkey = hotkeys[HotkeyAction.Capture], LastRegionHotkey = hotkeys[HotkeyAction.LastRegion], RecordHotkey = hotkeys[HotkeyAction.Record], DrawHotkey = hotkeys[HotkeyAction.Draw], PinsHotkey = hotkeys[HotkeyAction.Pins], PauseHotkey = hotkeys[HotkeyAction.Pause] });
        if (!saved) MessageBox.Show(this, Strings.SettingsSaveError, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        Try();
    }

    void Try()
    {
        trying = true;
        tried = hotkeys[HotkeyAction.Capture];
        timeout.Stop();
        if (tried is not { } hotkey)
        {
            Step(Strings.FirstRunNoKey, Strings.FirstRunNoKeyText, Strings.FirstRunChoose, chooseKeys, Strings.FirstRunLater, Close);
            return;
        }
        Step(string.Format(Strings.FirstRunTry, hotkey.Display()), Strings.FirstRunTryText, Strings.FirstRunSkip, Close, Strings.FirstRunChoose, chooseKeys);
        timeout.Start();
    }

    void NotReceived()
    {
        timeout.Stop();
        string title = string.Format(Strings.FirstRunMissed, tried?.Display());
        if (tried is { IsPrintScreen: true })
            Step(title, string.Format(Strings.FirstRunMissedText, Replacement.Display()),
                string.Format(Strings.FirstRunUse, Replacement.Display()), () => Choose(Replacement, null), Strings.FirstRunRetry, Try);
        else Step(title, Strings.FirstRunMissedOther, Strings.FirstRunChoose, chooseKeys, Strings.FirstRunRetry, Try);
    }

    void Step(string heading, string body, string first, Action onFirst, string? second = null, Action? onSecond = null)
    {
        (Heading.Text, Body.Text, primary, secondary) = (heading, body, onFirst, onSecond ?? (() => { }));
        Label(Primary, first);
        Label(Secondary, second ?? "");
        Secondary.Visibility = second is null ? Visibility.Collapsed : Visibility.Visible;
        UIElementAutomationPeer.FromElement(Body)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); // lecteur d'écran
    }

    // Le style du bouton accentué afficherait le « _ » de la touche d'accès : AccessText l'interprète.
    static void Label(Button button, string text)
    {
        button.Content = new AccessText { Text = text };
        AutomationProperties.SetName(button, text.Replace("_", ""));
    }

    void OnPrimary(object sender, RoutedEventArgs e) => primary();
    void OnSecondary(object sender, RoutedEventArgs e) => secondary();
}
