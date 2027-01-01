//! Raccourci clavier. Enregistré sous la forme « Control+Shift+F11 », affiché en français.
//! Les touches gardent les noms et les valeurs de WPF : ce sont eux que portent les réglages.
use crate::strings;
use std::{fmt, ops::BitOr};

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub struct Modifiers(u8);

impl Modifiers {
    pub const NONE: Modifiers = Modifiers(0);
    pub const ALT: Modifiers = Modifiers(1);
    pub const CONTROL: Modifiers = Modifiers(2);
    pub const SHIFT: Modifiers = Modifiers(4);
    pub const WINDOWS: Modifiers = Modifiers(8);
    /// Dans l'ordre d'écriture et d'affichage.
    const ORDER: [(Modifiers, &str, &str); 4] = [
        (Self::WINDOWS, "Windows", strings::KEY_WINDOWS), (Self::CONTROL, "Control", strings::KEY_CONTROL),
        (Self::ALT, "Alt", strings::KEY_ALT), (Self::SHIFT, "Shift", strings::KEY_SHIFT),
    ];
    /// De 0 à 15, les bits de WPF : Alt 1, Ctrl 2, Maj 4, Win 8.
    pub const fn from_bits(bits: u8) -> Modifiers { Modifiers(bits & 15) }
    pub const fn bits(self) -> u8 { self.0 }
    pub const fn intersects(self, o: Modifiers) -> bool { self.0 & o.0 != 0 }
}
impl BitOr for Modifiers { type Output = Modifiers; fn bitor(self, o: Modifiers) -> Modifiers { Modifiers(self.0 | o.0) } }

/// Noms écrits par le C#, dans l'ordre des valeurs.
const NAMES: [&str; 173] = [
    "None", "Cancel", "Back", "Tab", "LineFeed", "Clear", "Return", "Pause", "Capital", "KanaMode", "JunjaMode", "FinalMode", "HanjaMode", "Escape",
    "ImeConvert", "ImeNonConvert", "ImeAccept", "ImeModeChange", "Space", "PageUp", "Next", "End", "Home", "Left", "Up", "Right", "Down", "Select",
    "Print", "Execute", "Snapshot", "Insert", "Delete", "Help", "D0", "D1", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9", "A", "B", "C", "D", "E",
    "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z", "LWin", "RWin", "Apps", "Sleep", "NumPad0",
    "NumPad1", "NumPad2", "NumPad3", "NumPad4", "NumPad5", "NumPad6", "NumPad7", "NumPad8", "NumPad9", "Multiply", "Add", "Separator", "Subtract",
    "Decimal", "Divide", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "F13", "F14", "F15", "F16", "F17", "F18", "F19",
    "F20", "F21", "F22", "F23", "F24", "NumLock", "Scroll", "LeftShift", "RightShift", "LeftCtrl", "RightCtrl", "LeftAlt", "RightAlt", "BrowserBack",
    "BrowserForward", "BrowserRefresh", "BrowserStop", "BrowserSearch", "BrowserFavorites", "BrowserHome", "VolumeMute", "VolumeDown", "VolumeUp",
    "MediaNextTrack", "MediaPreviousTrack", "MediaStop", "MediaPlayPause", "LaunchMail", "SelectMedia", "LaunchApplication1", "LaunchApplication2",
    "Oem1", "OemPlus", "OemComma", "OemMinus", "OemPeriod", "OemQuestion", "Oem3", "AbntC1", "AbntC2", "OemOpenBrackets", "Oem5", "Oem6", "OemQuotes",
    "Oem8", "OemBackslash", "ImeProcessed", "System", "OemAttn", "OemFinish", "OemCopy", "DbeSbcsChar", "OemEnlw", "OemBackTab", "DbeNoRoman",
    "DbeEnterWordRegisterMode", "DbeEnterImeConfigureMode", "EraseEof", "Play", "DbeNoCodeInput", "NoName", "Pa1", "OemClear", "DeadCharProcessed",
];
/// Code que Windows donne à chacune de ces touches ; 0 : aucun.
const CODES: [u8; 173] = [
    0x00, 0x03, 0x08, 0x09, 0x00, 0x0C, 0x0D, 0x13, 0x14, 0x15, 0x17, 0x18, 0x19, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25,
    0x26, 0x27, 0x28, 0x29, 0x2A, 0x2B, 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x41, 0x42, 0x43, 0x44,
    0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x4B, 0x4C, 0x4D, 0x4E, 0x4F, 0x50, 0x51, 0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x5B, 0x5C,
    0x5D, 0x5F, 0x60, 0x61, 0x62, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6A, 0x6B, 0x6C, 0x6D, 0x6E, 0x6F, 0x70, 0x71, 0x72, 0x73, 0x74, 0x75,
    0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B, 0x7C, 0x7D, 0x7E, 0x7F, 0x80, 0x81, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87, 0x90, 0x91, 0xA0, 0xA1, 0xA2, 0xA3,
    0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xBA, 0xBB, 0xBC, 0xBD,
    0xBE, 0xBF, 0xC0, 0xC1, 0xC2, 0xDB, 0xDC, 0xDD, 0xDE, 0xDF, 0xE2, 0xE5, 0x00, 0xF0, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8, 0xF9, 0xFA,
    0xFB, 0xFC, 0xFD, 0xFE, 0x00,
];
/// Autres noms de ces touches, lus mais jamais écrits.
const ALIASES: &[(&str, u8)] = &[
    ("Enter", 6), ("CapsLock", 8), ("HangulMode", 9), ("KanjiMode", 12), ("Prior", 19), ("PageDown", 20), ("PrintScreen", 30), ("OemSemicolon", 140),
    ("Oem2", 145), ("OemTilde", 146), ("Oem4", 149), ("OemPipe", 150), ("OemCloseBrackets", 151), ("Oem7", 152), ("Oem102", 154),
    ("DbeAlphanumeric", 157), ("DbeKatakana", 158), ("DbeHiragana", 159), ("OemAuto", 160), ("DbeDbcsChar", 161), ("DbeRoman", 162), ("Attn", 163),
    ("CrSel", 164), ("ExSel", 165), ("DbeFlushString", 166), ("DbeCodeInput", 167), ("Zoom", 168), ("DbeDetermineString", 169),
    ("DbeEnterDialogConversionMode", 170),
];

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct Key(u8);

impl Key {
    pub const NONE: Key = Key(0);
    pub const BACK: Key = Key(2);
    pub const TAB: Key = Key(3);
    pub const RETURN: Key = Key(6);
    pub const ESCAPE: Key = Key(13);
    pub const SPACE: Key = Key(18);
    pub const PAGE_UP: Key = Key(19);
    pub const PAGE_DOWN: Key = Key(20);
    pub const END: Key = Key(21);
    pub const HOME: Key = Key(22);
    pub const LEFT: Key = Key(23);
    pub const UP: Key = Key(24);
    pub const RIGHT: Key = Key(25);
    pub const DOWN: Key = Key(26);
    pub const SNAPSHOT: Key = Key(30);
    pub const INSERT: Key = Key(31);
    pub const DELETE: Key = Key(32);
    pub const D0: Key = Key(34);
    pub const D5: Key = Key(39);
    pub const D9: Key = Key(43);
    pub const A: Key = Key(44);
    pub const NUM_PAD0: Key = Key(74);
    pub const NUM_PAD9: Key = Key(83);
    pub const F1: Key = Key(90);
    pub const F8: Key = Key(97);
    pub const F9: Key = Key(98);
    pub const F11: Key = Key(100);
    pub const F23: Key = Key(112);
    pub const F24: Key = Key(113);

    pub fn from_value(value: u8) -> Option<Key> { ((value as usize) < NAMES.len()).then_some(Key(value)) }
    pub const fn value(self) -> u8 { self.0 }
    pub fn name(self) -> &'static str { NAMES[self.0 as usize] }
    pub fn from_name(name: &str) -> Option<Key> {
        NAMES.iter().position(|n| *n == name).map(|i| Key(i as u8)).or_else(|| ALIASES.iter().find(|a| a.0 == name).map(|a| Key(a.1)))
    }
    /// Code de Windows, et l'inverse.
    pub fn code(self) -> u8 { CODES[self.0 as usize] }
    pub fn from_code(code: u8) -> Option<Key> { CODES.iter().position(|c| *c == code && code != 0).map(|i| Key(i as u8)) }
    const fn is_within(self, first: Key, last: Key) -> bool { self.0 >= first.0 && self.0 <= last.0 }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub struct Hotkey {
    pub modifiers: Modifiers,
    pub key: Key,
}

impl Hotkey {
    pub const fn new(modifiers: Modifiers, key: Key) -> Hotkey { Hotkey { modifiers, key } }
    pub fn is_print_screen(self) -> bool { self.key == Key::SNAPSHOT }

    /// Alt ou Win avec Impr. écran restent à Windows ; sous Linux, le bureau refuse lui-même les touches qu'il garde.
    pub fn is_reserved(self) -> bool { cfg!(windows) && self.is_print_screen() && self.modifiers.intersects(Modifiers::ALT | Modifiers::WINDOWS) }

    /// Faux pour une touche de saisie seule : « A » deviendrait inutilisable dans toutes les applications.
    pub fn is_usable(self) -> bool {
        self.key != Key::NONE && (self.is_print_screen() || self.key.is_within(Key::F1, Key::F24) || self.modifiers.intersects(Modifiers::ALT | Modifiers::CONTROL | Modifiers::WINDOWS))
    }

    /// Forme enregistrée dans les réglages ; `None` si elle est illisible ou inutilisable.
    pub fn parse(text: &str) -> Option<Hotkey> {
        let (before, name) = text.rsplit_once('+').map_or((None, text), |(b, n)| (Some(b), n));
        let mut modifiers = Modifiers::NONE;
        for part in before.into_iter().flat_map(|b| b.split('+')) {
            modifiers = modifiers | Modifiers::ORDER.iter().find(|m| m.1 == part)?.0;
        }
        let hotkey = Hotkey::new(modifiers, Key::from_name(name.trim_end())?);
        hotkey.is_usable().then_some(hotkey)
    }

    /// Texte affiché. `os_name` donne le nom que le clavier du poste porte pour les touches sans nom ici
    /// (`GetKeyNameText` sous Windows) ; à défaut, le nom de WPF.
    pub fn label(self, os_name: impl FnOnce(Key) -> Option<String>) -> String {
        let held: String = Modifiers::ORDER.iter().filter(|m| self.modifiers.intersects(m.0)).map(|m| format!("{}+", m.2)).collect();
        held + &french_name(self.key).unwrap_or_else(|| os_name(self.key).unwrap_or_else(|| self.key.name().into()))
    }
}

/// Touches que Windows nomme mal : en capitales, sans accent, ou d'après le pavé numérique pour les flèches.
fn french_name(key: Key) -> Option<String> {
    let name = match key {
        Key::SNAPSHOT => strings::KEY_PRINT_SCREEN,
        Key::RETURN => strings::KEY_ENTER,
        Key::ESCAPE => strings::KEY_ESCAPE,
        Key::SPACE => strings::KEY_SPACE,
        Key::BACK => strings::KEY_BACK,
        Key::TAB => "Tab",
        Key::DELETE => strings::KEY_DELETE,
        Key::INSERT => strings::KEY_INSERT,
        Key::HOME => strings::KEY_HOME,
        Key::END => strings::KEY_END,
        Key::PAGE_UP => strings::KEY_PRIOR,
        Key::PAGE_DOWN => strings::KEY_NEXT,
        Key::LEFT => "←",
        Key::UP => "↑",
        Key::RIGHT => "→",
        Key::DOWN => "↓",
        k if k.is_within(Key::D0, Key::D9) => return Some((k.0 - Key::D0.0).to_string()), // et non le signe de la même touche, « & » pour 1
        k if k.is_within(Key::NUM_PAD0, Key::NUM_PAD9) => return Some(strings::format(strings::KEY_NUMPAD, &[&(k.0 - Key::NUM_PAD0.0)])),
        _ => return None,
    };
    Some(name.into())
}

/// La forme enregistrée, pas le texte affiché.
impl fmt::Display for Hotkey {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        for m in Modifiers::ORDER.iter().filter(|m| self.modifiers.intersects(m.0)) { write!(f, "{}+", m.1)?; }
        f.write_str(if self.is_print_screen() { "PrintScreen" } else { self.key.name() })
    }
}
impl serde::Serialize for Hotkey { fn serialize<S: serde::Serializer>(&self, s: S) -> Result<S::Ok, S::Error> { s.collect_str(self) } }
impl<'de> serde::Deserialize<'de> for Hotkey {
    fn deserialize<D: serde::Deserializer<'de>>(d: D) -> Result<Self, D::Error> {
        Hotkey::parse(&<std::borrow::Cow<'de, str>>::deserialize(d)?).ok_or_else(|| serde::de::Error::custom("raccourci"))
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub enum HotkeyAction { Capture, LastRegion, Record, Draw, Pins, Pause, Preset1, Preset2, Preset3, Preset4, Preset5 }

impl HotkeyAction {
    pub const PRESETS: [HotkeyAction; 5] = [Self::Preset1, Self::Preset2, Self::Preset3, Self::Preset4, Self::Preset5];
    /// Rang de son préréglage, si c'en est un.
    pub fn preset(self) -> Option<usize> { (self as usize).checked_sub(Self::Preset1 as usize) }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum HotkeyResult { Ok, Unusable, ReservedByWindows, UsedByCrow, UsedElsewhere }

/// Ce qui se décide avant de demander un raccourci au système ; `owner` : l'action de CROW qui le tient déjà.
/// `None` : il reste à le prendre, et seul le système sait s'il est libre.
pub fn check(action: HotkeyAction, wanted: Hotkey, owner: Option<HotkeyAction>) -> Option<HotkeyResult> {
    if !wanted.is_usable() { return Some(HotkeyResult::Unusable); }
    if wanted.is_reserved() { return Some(HotkeyResult::ReservedByWindows); }
    owner.map(|o| if o == action { HotkeyResult::Ok } else { HotkeyResult::UsedByCrow })
}

/// Combinaisons de modificateurs prises, un bit par combinaison : c'est ce que CROW publie pour le relais.
pub fn taken_mask(taken: impl IntoIterator<Item = Modifiers>) -> u16 { taken.into_iter().fold(0, |mask, m| mask | 1 << m.0) }
/// Toutes les combinaisons, pendant la saisie d'un raccourci.
pub const ALL_TAKEN: u16 = 0xFFFF;

/// Décide du sort d'un appui sur Impr. écran. Sans appel à Windows, donc testable.
#[derive(Debug, Default)]
pub struct PrintScreenRules {
    held: bool,
    mine: bool, // appui en cours pris par CROW
    last_time: u32,
}

impl PrintScreenRules {
    const MAX_REPEAT_GAP: u32 = 1100; // le délai de répétition le plus long réglable dans Windows est d'environ 1 s

    /// `time` : heure de l'événement, en ms ; `taken` : voir [`taken_mask`].
    /// Rend (ne pas transmettre à Windows, premier appui à signaler).
    pub fn decide(&mut self, down: bool, modifiers: Modifiers, time: u32, taken: u16) -> (bool, bool) {
        if !down {
            let consume = self.held && self.mine; // le relâchement suit le sort de l'appui
            self.held = false;
            return (consume, false);
        }
        // Un relâchement peut se perdre, par exemple sur l'écran d'autorisation de Windows : passé ce délai, c'est un nouvel appui.
        let repeat = self.held && time.wrapping_sub(self.last_time) < Self::MAX_REPEAT_GAP;
        self.last_time = time;
        if repeat { return (self.mine, false); } // même si Alt a été relâché entre-temps
        self.held = true;
        self.mine = taken & 1 << modifiers.0 != 0;
        (self.mine, self.mine)
    }
}

/// Noms du contrat avec le relais administrateur (ARCH § 5), à ne pas changer : le relais C# installé les attend.
pub mod relay {
    /// Fenêtre « message seul » de CROW.
    pub const WINDOW: &str = "CROW raccourcis";
    /// Propriété de cette fenêtre qui publie les combinaisons prises.
    pub const TAKEN: &str = "CROW.Taken";
    pub const MESSAGE: &str = "CROW.Relay";
    /// Détenu par le relais tant qu'il tourne dans cette session.
    pub const MUTEX: &str = r"Local\CROW.Relay";
}
