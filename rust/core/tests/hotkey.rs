//! La partie de `HotkeyTests` sans fenêtre ; le service qui prend les raccourcis auprès de Windows est à l'application.
use crow_core::{hotkey::*, settings::Settings};

fn taken() -> u16 { taken_mask([Modifiers::NONE, Modifiers::SHIFT]) }
const NONE: Modifiers = Modifiers::NONE;

#[test]
fn every_modifier_combination_is_decided() {
    for m in 0..16 {
        let (mut rules, m) = (PrintScreenRules::default(), Modifiers::from_bits(m));
        let mine = m == Modifiers::NONE || m == Modifiers::SHIFT;
        assert_eq!(rules.decide(true, m, 0, taken()), (mine, mine));
        assert_eq!(rules.decide(false, NONE, 50, taken()), (mine, false)); // même si les modificateurs ont été relâchés avant
    }
}

#[test]
fn holding_the_key_triggers_once() {
    let mut r = PrintScreenRules::default();
    assert_eq!(r.decide(true, NONE, 0, taken()), (true, true));
    assert_eq!(r.decide(true, NONE, 500, taken()), (true, false));
    assert_eq!(r.decide(true, Modifiers::CONTROL, 530, taken()), (true, false));
    assert_eq!(r.decide(false, NONE, 560, taken()), (true, false));
    assert_eq!(r.decide(true, NONE, 600, taken()), (true, true));
}

#[test]
fn releasing_alt_first_does_not_turn_a_windows_press_into_ours() {
    let mut r = PrintScreenRules::default();
    assert_eq!(r.decide(true, Modifiers::ALT, 0, taken()), (false, false));
    assert_eq!(r.decide(true, NONE, 500, taken()), (false, false));
    assert_eq!(r.decide(false, NONE, 530, taken()), (false, false));
    assert_eq!(r.decide(true, NONE, 560, taken()), (true, true));
}

#[test]
fn a_lost_release_does_not_swallow_the_next_press() {
    let mut r = PrintScreenRules::default();
    r.decide(true, NONE, u32::MAX - 100, taken()); // l'heure de Windows revient à zéro tous les 49 jours
    assert_eq!(r.decide(true, NONE, 5000, taken()), (true, true));
}

#[test]
fn recording_takes_everything() {
    assert_eq!(PrintScreenRules::default().decide(true, Modifiers::ALT, 0, ALL_TAKEN), (true, true));
}

#[test]
fn text_form_round_trips() {
    for (text, modifiers, key) in [
        ("PrintScreen", NONE, Key::SNAPSHOT),
        ("Control+Alt+Shift+F11", Modifiers::CONTROL | Modifiers::ALT | Modifiers::SHIFT, Key::F11),
        ("Windows+D5", Modifiers::WINDOWS, Key::D5),
    ] {
        let h = Hotkey::parse(text).unwrap();
        assert_eq!((h, h.to_string().as_str()), (Hotkey::new(modifiers, key), text));
        assert_eq!(serde_json::from_str::<Hotkey>(&serde_json::to_string(&h).unwrap()).unwrap(), h);
    }
    // Les autres noms de WPF sont lus ; ce qui est écrit est celui que le C# écrit.
    assert_eq!(Hotkey::parse("Control+Enter").unwrap().to_string(), "Control+Return");
    assert_eq!(Hotkey::parse("Control+Prior").unwrap().to_string(), "Control+PageUp");
    for value in 1..=172 {
        let key = Key::from_value(value).unwrap();
        assert_eq!(Key::from_name(key.name()), Some(key));
    }
}

#[test]
fn unusable_text_is_refused() {
    for text in ["", "A", "Shift+A", "Control+", "Control+5", "None+F11", "Foo+F11", "control+F11", "Control+f11"] {
        assert_eq!(Hotkey::parse(text), None, "{text}");
    }
}

#[test]
fn display_is_french() {
    let label = |text| Hotkey::parse(text).unwrap().label(|_| None);
    assert_eq!(label("Control+Shift+PrintScreen"), "Ctrl+Maj+Impr. écran");
    assert_eq!(label("Control+D1"), "Ctrl+1");
    assert_eq!(label("Control+NumPad3"), "Ctrl+3 (pavé num.)");
    assert_eq!(Hotkey::parse("Control+A").unwrap().label(|_| Some("Q".into())), "Ctrl+Q");
    assert_eq!(label("Control+A"), "Ctrl+A");
}

#[test]
fn conflicts_are_decided_before_asking_the_system() {
    use {HotkeyAction::*, HotkeyResult::*};
    let f = Hotkey::new(Modifiers::CONTROL, Key::F23);
    assert_eq!(check(Capture, f, None), None);
    assert_eq!(check(Capture, f, Some(Capture)), Some(Ok));
    assert_eq!(check(LastRegion, f, Some(Capture)), Some(UsedByCrow));
    assert_eq!(check(Capture, Hotkey::new(Modifiers::SHIFT, Key::A), None), Some(Unusable));
    #[cfg(windows)]
    assert_eq!(check(Capture, Hotkey::new(Modifiers::ALT, Key::SNAPSHOT), None), Some(ReservedByWindows));
}

#[test]
fn settings_keep_removed_and_default_hotkeys() {
    use HotkeyAction::*;
    let back = |s: &Settings| serde_json::from_str::<Settings>(&serde_json::to_string(s).unwrap()).unwrap();
    let mut s = Settings::default().with_hotkey(Capture, None);
    assert_eq!(back(&s), s);
    assert_eq!(serde_json::from_str::<Settings>("{}").unwrap(), Settings::default());
    assert_eq!(Settings::default().hotkey_of(Record), None); // pas avant le premier lancement
    for (action, text) in [(Record, "Control+PrintScreen"), (Draw, "Control+Shift+PrintScreen"), (Pins, "Control+Shift+F9"), (Pause, "Control+Shift+F8")] {
        assert_eq!(Settings::default().hotkey_of(action), None);
        assert_eq!(s.hotkey_of(action).unwrap().to_string(), text);
        assert_eq!(s.with_hotkey(action, None).hotkey_of(action), None);
    }
    assert_eq!(s.hotkey_of(Preset3), None);
    assert_eq!(Settings::default().with_hotkey(Preset1, None), Settings::default());
    s = s.with_hotkey(Record, None);
    assert_eq!(back(&s).hotkey_of(Record), None); // retiré, il le reste
}

#[test]
fn keys_have_the_codes_windows_knows_them_by() {
    for (name, code) in [("A", 0x41), ("Z", 0x5A), ("D0", 0x30), ("F12", 0x7B), ("F24", 0x87), ("PrintScreen", 0x2C), ("NumPad9", 0x69), ("LWin", 0x5B), ("VolumeUp", 0xAF), ("Oem1", 0xBA), ("Oem3", 0xC0), ("OemBackslash", 0xE2), ("OemClear", 0xFE), ("PageDown", 0x22)] {
        let key = Key::from_name(name).unwrap();
        assert_eq!(key.code(), code, "{name}");
        assert_eq!(Key::from_code(code), Some(key), "{name}");
    }
    assert_eq!(Key::from_code(0), None);
}
