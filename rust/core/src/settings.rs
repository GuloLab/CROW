//! Réglages de l'utilisateur. `settings.json` garde les champs des versions en C# (jusqu'à la 0.5.12), pour relire ceux d'avant la mise à jour.
//! Un champ inconnu est ignoré, un champ absent prend sa valeur par défaut. Le chemin est toujours donné par l'appelant.
use crate::{
    Color, Dash, EffectKind, Moment, PixelRect, StampKind, Style, TextAlign,
    hotkey::{Hotkey, HotkeyAction, Key, Modifiers},
    log,
    text::DEFAULT_FONT,
    theme::StyleTheme,
};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{fs, io::{self, Write}, path::{Path, PathBuf}, thread, time::Duration};

/// Les énumérations des réglages s'écrivent sous leur nom (« BottomRight »), lu sans tenir compte de la casse.
trait Choice: Copy + Default + std::fmt::Debug + 'static { const ALL: &'static [Self]; }

/// Variantes dans l'ordre du C#, dont le rang vaut le nombre qu'il accepte aussi ; après « = », la valeur par défaut.
macro_rules! choices { ($($(#[$meta:meta])* $name:ident = $default:ident { $($variant:ident),* })*) => { $(
    $(#[$meta])*
    #[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
    pub enum $name { $($variant),* }
    impl Default for $name { fn default() -> Self { $name::$default } }
    impl $name { pub const ALL: &'static [Self] = &[$($name::$variant),*]; }
    impl Choice for $name { const ALL: &'static [Self] = $name::ALL; }
)* } }
choices! {
    AppTheme = Auto { Auto, Plume, Ink, Amber, MonoInk, MonoWhite }
    VideoQuality = Normal { Light, Normal, High }
    CaptureKind = Zone { Zone, Screen, AllScreens, LastZone, Window }
    /// Ce que l'on fait de la zone choisie. Même ordre que les boutons du sélecteur.
    CaptureUse = Photo { Photo, Video, Pin, Scroll, Text, Measure }
    /// Où va l'image. Dans tous les cas, elle est gardée dans l'historique.
    CaptureTarget = Editor { Editor, Clipboard, File }
    WebcamCorner = BottomRight { BottomRight, BottomLeft, TopRight, TopLeft }
    WebcamSize = Medium { Small, Medium, Large }
    VideoFormat = H264 { H264, Hevc, Av1, Gif, Sound }
    /// Ce que l'utilisateur fixe : la qualité, le débit ou la taille du fichier.
    RateMode = Quality { Quality, Bitrate, Size }
    EncoderChoice = Auto { Auto, Hardware, Software }
}
macro_rules! borrowed { ($($name:ident),*) => { $( impl Choice for $name { const ALL: &'static [Self] = $name::ALL; } )* } }
borrowed!(Dash, EffectKind, StampKind, TextAlign);

mod choice {
    use super::Choice;
    use serde::{Deserialize, Deserializer, Serializer, de::Error};
    use serde_json::Value;

    pub fn serialize<T: Choice, S: Serializer>(v: &T, s: S) -> Result<S::Ok, S::Error> { s.collect_str(&format_args!("{v:?}")) }
    /// Un nombre est admis, comme par le C# ; hors de la liste, il redevient la valeur par défaut.
    pub fn deserialize<'de, T: Choice, D: Deserializer<'de>>(d: D) -> Result<T, D::Error> {
        match Value::deserialize(d)? {
            Value::String(s) => T::ALL.iter().find(|v| format!("{v:?}").eq_ignore_ascii_case(s.trim())).copied().ok_or_else(|| D::Error::custom("choix")),
            Value::Number(n) => n.as_i64().map(|n| usize::try_from(n).ok().and_then(|n| T::ALL.get(n)).copied().unwrap_or_default()).ok_or_else(|| D::Error::custom("choix")),
            _ => Err(D::Error::custom("choix")),
        }
    }
}

/// [`Style`] tel que les réglages l'écrivent : noms en majuscule, et champs absents admis.
mod style {
    use super::{Color, Dash, Style};
    use serde::{Deserialize, Deserializer, Serialize, Serializer};

    #[derive(Default, Serialize, Deserialize)]
    #[serde(default, rename_all = "PascalCase")]
    struct Saved {
        color: Color,
        #[serde(serialize_with = "crate::json::number")]
        thickness: f64,
        fill: Option<Color>,
        #[serde(with = "super::choice", skip_serializing_if = "crate::annotation::is_default")]
        dash: Dash,
        #[serde(skip_serializing_if = "crate::annotation::is_default")]
        shadow: bool,
    }
    pub fn serialize<S: Serializer>(v: &Style, s: S) -> Result<S::Ok, S::Error> {
        Saved { color: v.color, thickness: v.thickness, fill: v.fill, dash: v.dash, shadow: v.shadow }.serialize(s)
    }
    pub fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<Style, D::Error> {
        Saved::deserialize(d).map(|v| Style { color: v.color, thickness: v.thickness, fill: v.fill, dash: v.dash, shadow: v.shadow })
    }
}

mod region {
    use super::PixelRect;
    use serde::{Deserialize, Deserializer, Serialize, Serializer};

    #[derive(Default, Serialize, Deserialize)]
    #[serde(default, rename_all = "PascalCase")]
    struct Saved { x: i32, y: i32, width: i32, height: i32 }
    pub fn serialize<S: Serializer>(v: &Option<PixelRect>, s: S) -> Result<S::Ok, S::Error> {
        v.map(|r| Saved { x: r.x, y: r.y, width: r.width, height: r.height }).serialize(s)
    }
    pub fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<Option<PixelRect>, D::Error> {
        Ok(Option::<Saved>::deserialize(d)?.map(|r| PixelRect::new(r.x, r.y, r.width, r.height)))
    }
}

/// Un jour seul, « 2026-12-21 », comme `DateOnly`.
mod day {
    use super::Moment;
    use serde::{Deserialize, Deserializer, Serialize, Serializer, de::Error};

    pub fn serialize<S: Serializer>(v: &Option<Moment>, s: S) -> Result<S::Ok, S::Error> {
        v.map(|m| { let (y, mo, d) = m.date(); format!("{y:04}-{mo:02}-{d:02}") }).serialize(s)
    }
    pub fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<Option<Moment>, D::Error> {
        Option::<String>::deserialize(d)?.map(|t| t.parse().ok().filter(|_| t.len() == 10).ok_or_else(|| D::Error::custom("jour"))).transpose()
    }
}

/// Dernier style de texte choisi dans l'éditeur.
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct TextLook {
    pub font: String,
    #[serde(serialize_with = "crate::json::number")]
    pub size: f64,
    pub bold: bool,
    pub italic: bool,
    #[serde(with = "choice")]
    pub align: TextAlign,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct EffectLook {
    #[serde(with = "choice")]
    pub kind: EffectKind,
    #[serde(serialize_with = "crate::json::number")]
    pub strength: f64,
}

/// Contrainte de la zone à tracer (CAP-15). `fixed` : taille exacte en pixels, sinon seulement le rapport.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct ZoneShape { pub width: i32, pub height: i32, pub fixed: bool }

/// Capture préparée d'avance, avec son raccourci (CAP-16).
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct Preset {
    pub name: String,
    #[serde(with = "choice")]
    pub kind: CaptureKind,
    #[serde(rename = "Use", with = "choice")]
    pub usage: CaptureUse,
    pub shape: Option<ZoneShape>,
    pub pointer: bool,
    #[serde(with = "choice")]
    pub target: CaptureTarget,
    pub hotkey: Option<Hotkey>,
}
impl Preset { pub const MAX: usize = 5; }

/// Place, taille et forme de la webcam dans la vidéo (OVL-05).
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct WebcamLook {
    #[serde(with = "choice")]
    pub corner: WebcamCorner,
    #[serde(with = "choice")]
    pub size: WebcamSize,
    pub round: bool,
}
impl Default for WebcamLook { fn default() -> Self { WebcamLook { corner: WebcamCorner::BottomRight, size: WebcamSize::Medium, round: true } } }

/// Réglages de l'export d'une vidéo (REC-12), tels qu'enregistrés : les limites sont à appliquer par qui s'en sert.
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct VideoExportOptions {
    #[serde(with = "choice")]
    pub format: VideoFormat,
    #[serde(with = "choice")]
    pub mode: RateMode,
    pub quality: i32,
    #[serde(serialize_with = "crate::json::number")]
    pub megabits: f64,
    #[serde(serialize_with = "crate::json::number")]
    pub megabytes: f64,
    #[serde(with = "choice")]
    pub encoder: EncoderChoice,
    pub height: Option<i32>,
    pub width: Option<i32>,
    pub fps: Option<i32>,
    pub sound: bool,
    pub sound_rate: i32,
    pub gif_width: i32,
    pub gif_fps: i32,
    pub gif_loop: bool,
}
impl Default for VideoExportOptions {
    fn default() -> Self {
        VideoExportOptions {
            format: VideoFormat::H264, mode: RateMode::Quality, quality: 75, megabits: 8.0, megabytes: 10.0, encoder: EncoderChoice::Auto,
            height: None, width: None, fps: None, sound: true, sound_rate: 192, gif_width: 800, gif_fps: 10, gif_loop: true,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SettingsState { Ok, Reset, Locked }

const DEFAULT_RECORD: Hotkey = Hotkey::new(Modifiers::CONTROL, Key::SNAPSHOT);

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct Settings {
    pub format_version: i32,
    /// Dernière zone ou fenêtre capturée, en pixels du bureau.
    #[serde(with = "region")]
    pub last_region: Option<PixelRect>,
    pub show_magnifier: bool,
    pub show_pointer: bool,
    /// Page qui défile : l'utilisateur la fait défiler lui-même.
    pub scroll_by_hand: bool,
    pub copy_after_capture: bool,
    /// Thèmes enregistrés dans l'éditeur, dix au plus.
    pub themes: Vec<StyleTheme>,
    pub show_history: bool,
    pub show_days: bool,
    /// Lire le texte des captures, sur ce poste, pour les retrouver par un mot.
    pub read_captures: bool,
    /// De 1 à 100.
    pub jpeg_quality: i32,
    pub text_look: TextLook,
    #[serde(with = "style")]
    pub style: Style,
    #[serde(with = "style")]
    pub highlighter: Style,
    #[serde(with = "style")]
    pub mask: Style,
    #[serde(with = "style")]
    pub bubble: Style,
    #[serde(with = "style")]
    pub fill: Style,
    pub effect_look: EffectLook,
    #[serde(with = "choice")]
    pub stamp: StampKind,
    pub show_layers: bool,

    /// L'utilisateur a choisi ses raccourcis. Aucun n'existe avant : Impr. écran n'est jamais prise sans accord.
    pub first_run_done: bool,
    pub capture_hotkey: Option<Hotkey>,
    pub last_region_hotkey: Option<Hotkey>,
    pub record_hotkey: Option<Hotkey>,
    pub draw_hotkey: Option<Hotkey>,
    pub pins_hotkey: Option<Hotkey>,
    pub pause_hotkey: Option<Hotkey>,
    /// Captures préparées, cinq au plus.
    pub presets: Vec<Preset>,

    #[serde(with = "choice")]
    pub theme: AppTheme,

    /// Chercher une nouvelle version au lancement : jamais sans que l'utilisateur l'ait demandé.
    pub check_updates: bool,
    /// Jour de la dernière réponse de GitHub à la vérification du lancement.
    #[serde(with = "day")]
    pub update_checked: Option<Moment>,
    pub update_found: Option<String>,

    /// 30 ou 60 images par seconde.
    pub video_fps: i32,
    #[serde(with = "choice")]
    pub video_quality: VideoQuality,
    pub record_sound: bool,
    /// Jamais sans que l'utilisateur l'ait demandé, comme la webcam.
    pub record_microphone: bool,
    pub show_clicks: bool,
    pub show_keys: bool,
    pub show_webcam: bool,
    /// Webcam choisie ; absente : la première trouvée.
    pub webcam_id: Option<String>,
    pub webcam: WebcamLook,
    /// Derniers réglages d'export ; `None` tant qu'aucun export n'a été réglé.
    pub video_export: Option<VideoExportOptions>,
    pub video_tab: bool,
    /// Accord déjà donné au bureau Wayland pour filmer ces écrans.
    #[cfg(not(windows))]
    pub screen_cast_token: Option<String>,

    /// Valeurs par défaut prises faute d'avoir pu lire le fichier : elles ne valent que pour la session, et ne le remplacent pas.
    /// Public pour que `Settings { …, ..autre }` reste possible ailleurs ; seul [`Settings::load`] le lève.
    #[serde(skip)]
    pub unread: bool,
}

impl Default for Settings {
    fn default() -> Self {
        let style = |rgb: u32, thickness| Style::new(Color::from_u32(0xFF00_0000 | rgb), thickness);
        Settings {
            format_version: 1, last_region: None, show_magnifier: true, show_pointer: false, scroll_by_hand: false, copy_after_capture: true,
            themes: vec![], show_history: true, show_days: true, read_captures: true, jpeg_quality: 90,
            text_look: TextLook { font: DEFAULT_FONT.into(), size: 24.0, ..Default::default() },
            style: style(0xE53935, 4.0), highlighter: style(0xFFB000, 24.0), mask: style(0x15181E, 4.0),
            bubble: Style { fill: Some(Color::WHITE), ..style(0xE53935, 4.0) }, fill: style(0xFFB000, 4.0),
            effect_look: EffectLook { kind: EffectKind::Blur, strength: 12.0 }, stamp: StampKind::default(), show_layers: false,
            first_run_done: false, capture_hotkey: None, last_region_hotkey: None, record_hotkey: Some(DEFAULT_RECORD),
            draw_hotkey: Some(Settings::DEFAULT_DRAW), pins_hotkey: Some(Settings::DEFAULT_PINS), pause_hotkey: Some(Settings::DEFAULT_PAUSE), presets: vec![],
            theme: AppTheme::Auto, check_updates: false, update_checked: None, update_found: None,
            video_fps: 60, video_quality: VideoQuality::Normal, record_sound: true, record_microphone: false, show_clicks: false, show_keys: false,
            show_webcam: false, webcam_id: None, webcam: WebcamLook::default(), video_export: None, video_tab: false,
            #[cfg(not(windows))]
            screen_cast_token: None,
            unread: false,
        }
    }
}

impl Settings {
    /// Filmer, ou arrêter la vidéo.
    pub const DEFAULT_RECORD: Hotkey = DEFAULT_RECORD;
    /// Dessiner à l'écran, ou rendre la souris en gardant les traits.
    pub const DEFAULT_DRAW: Hotkey = Hotkey::new(Modifiers::from_bits(6), Key::SNAPSHOT); // Ctrl+Maj
    /// Laisser passer les clics à travers les captures épinglées, ou les reprendre.
    pub const DEFAULT_PINS: Hotkey = Hotkey::new(Modifiers::from_bits(6), Key::F9);
    /// Suspendre la vidéo en cours, ou la reprendre.
    pub const DEFAULT_PAUSE: Hotkey = Hotkey::new(Modifiers::from_bits(6), Key::F8);

    /// N'échoue jamais : un fichier illisible est gardé en `.bak` et les valeurs par défaut sont rendues.
    pub fn load(path: &Path) -> (Settings, SettingsState) {
        let bytes = match read(path) {
            Ok(bytes) => bytes,
            Err(e) if e.kind() == io::ErrorKind::NotFound => return (Settings::default(), SettingsState::Ok),
            Err(e) => {
                log::error("Réglages inaccessibles", &e);
                return (Settings { unread: true, ..Default::default() }, SettingsState::Locked);
            }
        };
        match parse(&bytes) {
            Ok(settings) => (settings, SettingsState::Ok),
            Err(e) => {
                log::error("Réglages illisibles", &e);
                match fs::rename(path, beside(path, ".bak")) {
                    Ok(()) => (Settings::default(), SettingsState::Reset),
                    Err(e) => {
                        log::error("Réglages illisibles, copie impossible", &e);
                        (Settings { unread: true, ..Default::default() }, SettingsState::Locked)
                    }
                }
            }
        }
    }

    /// Écrit à côté puis remplace : une coupure laisse l'ancien fichier ou le nouveau, jamais un fichier tronqué.
    /// Refuse d'écrire sur un fichier que cette session n'a pas pu lire : il est gardé tel quel.
    pub fn save(&self, path: &Path) -> io::Result<()> {
        if self.unread { return Err(io::Error::other("Réglages non lus au démarrage : fichier gardé.")); }
        let json = serde_json::to_vec_pretty(self)?;
        if let Some(folder) = path.parent() { fs::create_dir_all(folder)?; }
        let temp = beside(path, ".tmp");
        let mut file = fs::File::create(&temp)?;
        file.write_all(&json)?;
        file.sync_all()?;
        drop(file);
        fs::rename(&temp, path)
    }

    pub fn hotkey_of(&self, action: HotkeyAction) -> Option<Hotkey> {
        use HotkeyAction::*;
        let agreed = |h: Option<Hotkey>| h.filter(|_| self.first_run_done); // pas avant l'accord donné au premier lancement
        match action {
            Capture => self.capture_hotkey,
            LastRegion => self.last_region_hotkey,
            Record => agreed(self.record_hotkey),
            Draw => agreed(self.draw_hotkey),
            Pins => agreed(self.pins_hotkey),
            Pause => agreed(self.pause_hotkey),
            _ => self.presets.get(action.preset()?)?.hotkey,
        }
    }

    /// Les mêmes réglages avec ce raccourci ; le choisir vaut accord, sauf pour un préréglage.
    pub fn with_hotkey(&self, action: HotkeyAction, hotkey: Option<Hotkey>) -> Settings {
        use HotkeyAction::*;
        let mut s = self.clone();
        let slot = match action {
            Capture => &mut s.capture_hotkey,
            LastRegion => &mut s.last_region_hotkey,
            Record => &mut s.record_hotkey,
            Draw => &mut s.draw_hotkey,
            Pins => &mut s.pins_hotkey,
            Pause => &mut s.pause_hotkey,
            _ => {
                if let Some(preset) = action.preset().and_then(|i| s.presets.get_mut(i)) { preset.hotkey = hotkey; }
                return s;
            }
        };
        *slot = hotkey;
        s.first_run_done = true;
        s
    }
}

fn parse(bytes: &[u8]) -> serde_json::Result<Settings> {
    // Par `Value` : un champ écrit deux fois garde le dernier, comme pour le C#.
    let mut value: Value = serde_json::from_slice(bytes)?;
    let Some(fields) = value.as_object_mut() else { return Err(serde::de::Error::custom("objet attendu")) };
    // Le C# accepte « null » pour ces objets, puis bute dessus : la valeur par défaut vaut mieux que tout perdre.
    for name in ["Themes", "Presets", "TextLook", "Style", "Highlighter", "Mask", "Bubble", "Fill", "EffectLook", "Webcam"] {
        if fields.get(name).is_some_and(Value::is_null) { fields.remove(name); }
    }
    Settings::deserialize(value)
}

/// Le même chemin, suivi d'une extension de plus.
fn beside(path: &Path, extension: &str) -> PathBuf {
    let mut name = path.as_os_str().to_owned();
    name.push(extension);
    name.into()
}

fn read(path: &Path) -> io::Result<Vec<u8>> {
    let mut tries = 0;
    loop {
        match fs::read(path) {
            // Tenu un instant par une sauvegarde ou un antivirus.
            Err(e) if !matches!(e.kind(), io::ErrorKind::NotFound | io::ErrorKind::PermissionDenied) && tries < 10 => { tries += 1; thread::sleep(Duration::from_millis(100)); }
            read => return read,
        }
    }
}
