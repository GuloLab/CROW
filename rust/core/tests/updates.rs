//! Recherche et téléchargement d'une nouvelle version, sans réseau : réponses factices de GitHub.
mod common;
use common::Folder;
use crow_core::{Moment, settings::Settings, updates::{self, *}};
use std::{cell::RefCell, fs, io::{self, Cursor, Read}, sync::atomic::{AtomicBool, Ordering}};

const ABC: &str = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"; // empreinte de « abc »

fn release(tag: &str, draft: bool, preview: bool, name: &str, size: &str, digest: &str) -> String {
    format!(r#"{{"tag_name":"{tag}","draft":{draft},"prerelease":{preview},"assets":[{{"name":"SHA256SUMS.txt","size":81,"digest":null}},{{"name":"{name}","size":{size},"digest":"{digest}","browser_download_url":"https://exemple.invalid/x.exe"}}]}}"#)
}
fn good() -> String { release("v0.6.0", false, false, "CROW-0.6.0.exe", "3", &format!("sha256:{ABC}")) }
fn image() -> String { release("v0.6.0", false, false, "CROW-0.6.0-x86_64.AppImage", "3", &format!("sha256:{ABC}")) }
fn says(body: String) -> impl FnOnce(&str) -> Result<Cursor<String>, NetError> { move |_| Ok(Cursor::new(body)) }
fn monday() -> Moment { Moment::new(2026, 12, 21, 9, 30, 0) }

#[test]
fn only_a_newer_well_formed_number_is_offered() {
    let digest = format!("sha256:{ABC}");
    for (tag, offered) in [("v0.6.0", Some("0.6.0")), ("v0.5.10", Some("0.5.10")), ("v0.5.9", None), ("v0.5.8", None), ("0.6.0", None), ("v0.6", None), ("v0.6.0-beta.1", None), ("v0.6.0/../../autre", None), ("v99999.0.0", None)] {
        assert_eq!(newer_of(&release(tag, false, false, "x", "3", &digest), "0.5.9").as_deref(), offered, "{tag}");
    }
}

#[test]
fn drafts_and_previews_are_ignored() {
    let digest = format!("sha256:{ABC}");
    let (draft, preview) = (release("v0.6.0", true, false, "CROW-0.6.0.exe", "3", &digest), release("v0.6.0", false, true, "CROW-0.6.0.exe", "3", &digest));
    assert_eq!((newer_of(&draft, "0.5.9"), newer_of(&preview, "0.5.9"), installer_of(&preview, "0.6.0", INSTALLER)), (None, None, None));
}

#[test]
fn the_address_is_never_taken_from_the_answer() {
    assert_eq!(installer_of(&good(), "0.6.0", INSTALLER), Some(Installer { address: "https://github.com/GuloLab/CROW/releases/download/v0.6.0/CROW-0.6.0.exe".into(), size: 3, sha256: ABC.into() }));
    let (digest, upper) = (format!("sha256:{ABC}"), format!("sha256:{}", ABC.to_uppercase()));
    for (tag, name, size, digest) in [("v0.7.0", "CROW-0.6.0.exe", "3", digest.as_str()), ("v0.6.0", "autre.exe", "3", &digest), ("v0.6.0", "CROW-0.6.0.exe", "0", &digest),
        ("v0.6.0", "CROW-0.6.0.exe", "99999999999", &digest), ("v0.6.0", "CROW-0.6.0.exe", "3", ""), ("v0.6.0", "CROW-0.6.0.exe", "3", "md5:00"), ("v0.6.0", "CROW-0.6.0.exe", "3", &upper)] {
        assert_eq!(installer_of(&release(tag, false, false, name, size, digest), "0.6.0", INSTALLER), None, "{tag} {name} {size} {digest}");
    }
    assert_eq!(page_of(Some("0.6.0/../x")), "https://github.com/GuloLab/CROW/releases/latest");
    assert_eq!(page_of(Some("0.6.0")), "https://github.com/GuloLab/CROW/releases/tag/v0.6.0");
}

#[test]
fn the_app_image_is_found_by_its_own_name() {
    assert_eq!(installer_of(&image(), "0.6.0", APP_IMAGE).unwrap().address, "https://github.com/GuloLab/CROW/releases/download/v0.6.0/CROW-0.6.0-x86_64.AppImage");
    assert_eq!((installer_of(&image(), "0.6.0", INSTALLER), installer_of(&good(), "0.6.0", APP_IMAGE)), (None, None));
}

#[test]
fn nothing_is_asked_until_the_user_turns_it_on_then_once_a_day() {
    let (settings, asked) = (RefCell::new(Settings::default()), RefCell::new(vec![]));
    let start = |day| updates::at_start(|| settings.borrow().clone(), |s| *settings.borrow_mut() = s, "0.5.9", day, |a: &str| { asked.borrow_mut().push(a.to_owned()); Ok(Cursor::new(good())) });
    assert_eq!(start(monday()), None);
    assert!(asked.borrow().is_empty());
    settings.borrow_mut().check_updates = true;
    assert_eq!(start(monday()).as_deref(), Some("0.6.0"));
    assert_eq!(start(monday().plus_seconds(3600.0)), None);
    assert_eq!(settings.borrow().update_found.as_deref(), Some("0.6.0")); // reste proposée dans les réglages
    assert_eq!(*asked.borrow(), ["https://api.github.com/repos/GuloLab/CROW/releases/latest"]);
    assert_eq!(start(monday().plus_seconds(86_400.0)).as_deref(), Some("0.6.0"));
    assert_eq!(asked.borrow().len(), 2);
}

#[test]
fn without_connection_nothing_shows_and_turning_it_off_meanwhile_holds() {
    let checking = Settings { check_updates: true, ..Default::default() };
    let settings = RefCell::new(checking.clone());
    let offline = |_: &str| Err::<Cursor<String>, _>(NetError::Failed("NameResolutionError"));
    assert_eq!(updates::at_start(|| settings.borrow().clone(), |s| *settings.borrow_mut() = s, "0.5.9", monday(), offline), None);
    assert_eq!(*settings.borrow(), checking);
    let turned_off = |_: &str| { settings.borrow_mut().check_updates = false; Ok(Cursor::new(good())) };
    assert_eq!(updates::at_start(|| settings.borrow().clone(), |s| *settings.borrow_mut() = s, "0.5.9", monday(), turned_off), None);
    assert_eq!(*settings.borrow(), Settings::default());
}

#[test]
fn a_bad_answer_is_explained() {
    let explained = |r: Result<(), UpdateError>, cause: &str| assert!(matches!(&r, Err(UpdateError::Message(m)) if m.contains(cause)), "{r:?}");
    for (body, cause) in [("pas du JSON", "JSON"), ("[]", "inattendue"), ("{}", "inattendue")] {
        explained(newer("0.5.9", says(body.into())).map(drop), cause);
        explained(find("0.6.0", INSTALLER, says(body.into())).map(drop), cause);
    }
    for code in [403, 404] {
        explained(newer("0.5.9", |_| Err::<Cursor<String>, _>(NetError::Status(code))).map(drop), &format!("HTTP {code}"));
    }
    explained(newer("0.5.9", says(" ".repeat(2 << 20) + &good())).map(drop), "trop longue"); // une réponse sans fin est coupée
}

fn installer() -> Installer { Installer { address: "https://github.com/x".into(), size: 3, sha256: ABC.into() } }

#[test]
fn only_the_published_file_is_accepted() {
    for (received, accepted) in [("abc", true), ("abd", false), ("ab", false), ("abcd", false)] {
        let (mut target, mut percents) = (Cursor::new(vec![]), vec![]);
        let done = download(&installer(), says(received.into()), &mut target, |p| percents.push(p), &AtomicBool::new(false))
            .and_then(|()| { target.set_position(0); check(&installer(), &mut target) });
        assert_eq!(done.is_ok(), accepted, "{received}");
        assert!(target.get_ref().len() <= 3 && (!accepted || percents.last() == Some(&100)));
    }
}

/// Donne deux octets, puis la connexion tombe.
struct Broken<'a>(bool, &'a dyn Fn());
impl Read for Broken<'_> {
    fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
        if !std::mem::replace(&mut self.0, true) { buffer[..2].copy_from_slice(b"ab"); return Ok(2); }
        (self.1)();
        Err(io::ErrorKind::ConnectionReset.into())
    }
}

#[test]
fn a_download_can_fail_or_be_cancelled() {
    let cancel = AtomicBool::new(false);
    let get = |at_stall| download(&installer(), |_| Ok(Broken(false, at_stall)), &mut io::sink(), |_| {}, &cancel);
    assert!(matches!(get(&|| {}), Err(UpdateError::Message(_))));
    assert_eq!(get(&|| cancel.store(true, Ordering::Relaxed)), Err(UpdateError::Cancelled));
}

#[test]
fn the_app_image_is_replaced_only_by_the_published_file() {
    for (received, replaced) in [("abc", true), ("abd", false)] {
        let folder = Folder::new();
        let path = folder.at("CROW.AppImage");
        fs::write(&path, "old").unwrap();
        let mut asked = vec![];
        let get = |a: &str| { asked.push(a.to_owned()); Ok(Cursor::new(if asked.len() == 1 { image() } else { received.into() })) };
        let done = replace_app_image("0.6.0", &path, get, |_| {}, || Ok(()), &AtomicBool::new(false));
        assert_eq!(done.is_ok(), replaced);
        assert_eq!(fs::read_to_string(&path).unwrap(), if replaced { received } else { "old" });
        assert_eq!(fs::read_dir(&folder.0).unwrap().count(), 1); // rien de laissé à côté
        assert_eq!(asked[1], "https://github.com/GuloLab/CROW/releases/download/v0.6.0/CROW-0.6.0-x86_64.AppImage");
        #[cfg(unix)]
        if replaced {
            use std::os::unix::fs::PermissionsExt;
            assert_ne!(fs::metadata(&path).unwrap().permissions().mode() & 0o100, 0);
        }
    }
}
