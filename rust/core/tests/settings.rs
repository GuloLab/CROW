mod common;
use common::Folder;
use crow_core::{Color, PixelRect, Style, hotkey::*, settings::*};
use std::fs;
#[cfg(windows)]
use std::{thread, time::Duration};

// Écrits par la version C# (`Settings.Save`) avec des valeurs inventées, fins de ligne ramenées à LF.
const FULL: &str = include_str!("data/settings-full.json");
const DEFAULT: &str = include_str!("data/settings-default.json");

fn written(s: &Settings) -> String {
    let folder = Folder::new();
    s.save(&folder.at("settings.json")).unwrap();
    fs::read_to_string(folder.at("settings.json")).unwrap()
}
fn read(content: &str) -> (Settings, SettingsState) {
    let folder = Folder::new();
    fs::write(folder.at("settings.json"), content).unwrap();
    Settings::load(&folder.at("settings.json"))
}
/// Le jeton n'existe que hors de Windows, où le fichier en porte un de plus.
#[cfg(windows)]
fn as_written(json: &str) -> String { json.replace("\r\n", "\n").trim_end().into() }
#[cfg(not(windows))]
fn as_written(json: &str) -> String { json.replace("\r\n", "\n").trim_end().replace("\"VideoTab\": true\n", "\"VideoTab\": true,\n  \"ScreenCastToken\": null\n").replace("\"VideoTab\": false\n", "\"VideoTab\": false,\n  \"ScreenCastToken\": null\n") }

#[test]
fn a_file_written_by_the_csharp_version_is_written_back_identically() {
    for file in [FULL, DEFAULT] {
        let (settings, state) = read(file);
        assert_eq!(state, SettingsState::Ok);
        assert_eq!(written(&settings), as_written(file));
    }
    assert_eq!(read(DEFAULT).0, Settings::default());
    let full = read(FULL).0;
    assert_eq!((full.theme, full.video_quality, full.webcam.size, full.presets[0].usage), (AppTheme::MonoInk, VideoQuality::High, WebcamSize::Large, CaptureUse::Scroll));
    assert_eq!(full.hotkey_of(HotkeyAction::Preset1).unwrap().to_string(), "Control+D5");
}

#[test]
fn missing_file_gives_defaults() {
    let folder = Folder::new();
    assert_eq!(Settings::load(&folder.at("absent").join("settings.json")), (Settings::default(), SettingsState::Ok));
}

#[test]
fn saved_settings_are_read_back() {
    let folder = Folder::new();
    let path = folder.at("settings.json");
    let s = Settings { format_version: 7, video_tab: true, last_region: Some(PixelRect::new(-200, 10, 300, 40)), style: Style::new(Color::argb(1, 2, 3, 4), 6.0), ..Default::default() };
    s.save(&path).unwrap();
    s.save(&path).unwrap();
    assert_eq!(Settings::load(&path), (s, SettingsState::Ok));
    assert_eq!(fs::read_dir(&folder.0).unwrap().count(), 1); // aucun fichier temporaire oublié
}

#[test]
fn unreadable_file_is_kept_aside() {
    for content in ["", "null", "[]", "{ \"FormatVersion\": ", "{ \"FormatVersion\": \"x\" }", "{ \"ShowPointer\": null }", "{ \"CaptureHotkey\": \"A\" }", "{ \"Theme\": \"Rose\" }", "{ \"JpegQuality\": 90.5 }"] {
        let folder = Folder::new();
        let path = folder.at("settings.json");
        fs::write(&path, content).unwrap();
        assert_eq!(Settings::load(&path), (Settings::default(), SettingsState::Reset), "{content}");
        assert_eq!(fs::read_to_string(folder.at("settings.json.bak")).unwrap(), content);
        assert!(!path.exists());
    }
}

#[test]
fn unknown_missing_and_repeated_fields_are_tolerated_as_by_the_csharp_version() {
    let (s, state) = read(r#"{"Futur":{"a":1},"jpegQuality":1,"JpegQuality":2,"JpegQuality":42,"Themes":null,"Style":{"Thickness":2},
        "Theme":"monoink","VideoQuality":0,"Stamp":99,"Presets":[{"Name":"x","Kind":4}]}"#);
    assert_eq!(state, SettingsState::Ok);
    assert_eq!((s.jpeg_quality, s.theme, s.video_quality, s.presets[0].kind), (42, AppTheme::MonoInk, VideoQuality::Light, CaptureKind::Window));
    assert_eq!(s.style, Style::new(Color::default(), 2.0)); // un style incomplet vaut ce que le C# en lit, pas le style par défaut
    assert_eq!(s.highlighter, Settings::default().highlighter);
    assert!(!written(&s).contains("Futur"));
}

/// Tient le fichier comme le ferait un autre programme : personne d'autre ne peut l'ouvrir.
#[cfg(windows)]
fn hold(path: &std::path::Path) -> fs::File {
    use std::os::windows::fs::OpenOptionsExt;
    fs::File::options().read(true).share_mode(0).open(path).unwrap()
}

#[cfg(windows)]
#[test]
fn settings_that_could_not_be_read_are_never_overwritten() {
    let folder = Folder::new();
    let path = folder.at("settings.json");
    Settings { jpeg_quality: 42, ..Default::default() }.save(&path).unwrap();
    let held = hold(&path);
    let (mut session, state) = Settings::load(&path);
    assert_eq!(state, SettingsState::Locked);
    drop(held);
    session.last_region = Some(PixelRect::new(1, 2, 3, 4)); // la première capture
    assert!(session.save(&path).is_err());
    assert_eq!(Settings::load(&path).0.jpeg_quality, 42);
}

#[cfg(windows)]
#[test]
fn settings_held_for_a_moment_are_still_read() {
    let folder = Folder::new();
    let path = folder.at("settings.json");
    Settings { jpeg_quality: 42, ..Default::default() }.save(&path).unwrap();
    let held = hold(&path);
    let release = thread::spawn(move || { thread::sleep(Duration::from_millis(150)); drop(held); });
    let (settings, state) = Settings::load(&path);
    release.join().unwrap();
    assert_eq!((settings.jpeg_quality, state), (42, SettingsState::Ok));
}
