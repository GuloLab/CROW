//! Nouvelle version de CROW, sur GitHub. Le réseau n'est utilisé qu'ici, et seulement si l'utilisateur l'a demandé.
//! Ce qui se lit et se contrôle est dans `crow_core::updates`.
use crate::{app::app, names::{TEST, TRIAL}, ui, windows::shell};
use crow_core::{strings, updates::{self, NetError, USER_AGENT, UpdateError}};
use std::{io::Read, path::Path, sync::{LazyLock, atomic::{AtomicBool, Ordering::Relaxed}}, time::Duration};
use ureq::{Agent, Error, tls::{RootCerts, TlsConfig, TlsProvider}};

/// La version d'essai n'est pas publiée : elle ne cherche ni n'installe rien.
pub fn allowed() -> bool { !TRIAL || TEST.is_some() }

/// Un essai parle au serveur de ce poste dont il donne l'adresse, jamais à GitHub.
static SERVER: LazyLock<Option<String>> = LazyLock::new(|| std::fs::read_to_string(TEST.as_ref()?.join("serveur.txt")).ok().map(|s| s.trim().to_owned()).filter(|s| s.starts_with("http://127.0.0.1:")));

/// Faux pour une compilation de développement : l'installeur ne remplacerait pas ce programme-là.
pub fn is_installed() -> bool { if TEST.is_some() { return SERVER.is_some(); } !TRIAL && shell::is_installed() }

/// Demande une adresse de GitHub. À appeler hors du fil d'interface.
pub fn get(address: &str) -> Result<impl Read + use<>, NetError> {
    if !allowed() || TEST.is_some() && SERVER.is_none() { return Err(NetError::Failed("TRIAL")); }
    let (short, soon) = (address.starts_with("https://api."), Duration::from_secs(15));
    let agent: Agent = Agent::config_builder()
        .https_only(TEST.is_none()) // redirections comprises
        .tls_config(TlsConfig::builder().provider(TlsProvider::NativeTls).root_certs(RootCerts::PlatformVerifier).build()) // le TLS et les certificats du système
        .user_agent(USER_AGENT).accept("")
        .timeout_connect(Some(soon)).timeout_recv_response(Some(soon)).timeout_global(short.then_some(soon))
        .timeout_per_read(Some(Duration::from_secs(60))) // une connexion lente continue, une connexion morte s'arrête
        .build().into();
    let asked = match &*SERVER { Some(s) => format!("{s}/{}", address.splitn(4, '/').nth(3).unwrap_or_default()), None => address.into() };
    match agent.get(asked).call() {
        Ok(answer) => Ok(answer.into_body().into_reader()),
        Err(Error::StatusCode(code)) => Err(NetError::Status(code)),
        Err(e) => Err(NetError::Failed(match e { Error::HostNotFound => "NameResolutionError", Error::Timeout(_) => "Timeout", Error::NativeTls(_) | Error::Tls(_) => "SecureConnectionError", Error::RequireHttpsOnly(_) => "HTTPS", _ => "ConnectionError" })),
    }
}

/// Télécharge, contrôle, puis lance l'installeur de cette version. `ready` est appelée juste avant et peut refuser.
/// Ne se termine que par un échec : l'installeur ferme CROW. Bloque : à appeler hors du fil d'interface.
#[cfg(windows)]
pub fn install(version: &str, folder: &Path, cancel: &AtomicBool, percent: impl FnMut(u32), ready: impl FnOnce() -> Result<(), UpdateError>) -> UpdateError {
    use crow_core::log;
    use std::{fs::File, sync::atomic::AtomicU32};
    static TURN: AtomicU32 = AtomicU32::new(1); // un téléchargement annulé peut tenir le sien encore un instant
    let path = folder.join(format!("CROW-installation-{}.exe", TURN.fetch_add(1, Relaxed)));
    let not_written = |e: std::io::Error| { log::error("Mise à jour : fichier non écrit", &e); UpdateError::Message(strings::UPDATE_NOT_WRITTEN.into()) };
    let done: Result<(), UpdateError> = (|| {
        let installer = updates::find(version, updates::INSTALLER, get)?;
        std::fs::create_dir_all(folder).map_err(not_written)?;
        updates::download(&installer, get, &mut File::create(&path).map_err(not_written)?, percent, cancel)?;
        // Gardé ouvert du contrôle à la fin de l'installation : personne ne peut remplacer le fichier entre les deux.
        let mut file = shell::hold(&path).map_err(not_written)?;
        updates::check(&installer, &mut file)?;
        let held = shell::place_of(&file).map_err(not_written)?; // celui du fichier contrôlé, même si le dossier mène maintenant ailleurs
        ready()?;
        log::info_numbers("Mise à jour : vers", &version.split('.').filter_map(|n| n.parse().ok()).collect::<Vec<i64>>());
        let ended = shell::run(&held, "/SILENT /SUPPRESSMSGBOXES /NORESTART /reopen");
        drop(file);
        let (Ok(code) | Err(code)) = ended;
        log::info_numbers(if ended.is_ok() { "Mise à jour : installeur terminé, code" } else { "Mise à jour : installeur non lancé" }, &[code as i64]);
        Err(UpdateError::Message(if ended == Err(shell::REFUSED) { strings::UPDATE_REFUSED } else { strings::UPDATE_NOT_DONE }.into()))
    })();
    let _ = std::fs::remove_file(&path); // le dossier est vidé au prochain lancement
    done.err().unwrap_or(UpdateError::Cancelled)
}

/// Remplace l'AppImage d'où tourne CROW, puis la rouvre. Ouverte avant l'arrêt, elle confierait son ouverture à ce CROW-ci.
#[cfg(not(windows))]
pub fn install(version: &str, _folder: &Path, cancel: &AtomicBool, percent: impl FnMut(u32), ready: impl FnOnce() -> Result<(), UpdateError>) -> UpdateError {
    let Some(image) = shell::app_image() else { return UpdateError::Message(strings::UPDATE_NOT_DONE.into()) };
    if let Err(e) = updates::replace_app_image(version, &image, get, percent, ready, cancel) { return e; }
    cancel.store(true, Relaxed); // plus rien à dire : la fenêtre annonce déjà la fermeture
    ui::post(move || app().quit_then(move || shell::reopen(&image)));
    UpdateError::Cancelled
}

/// Demande au fil d'interface, depuis un autre. `None` si CROW s'arrête.
pub fn asked<T: Send + 'static>(what: impl FnOnce() -> T + Send + 'static) -> Option<T> {
    let (say, heard) = std::sync::mpsc::channel();
    ui::post(move || { let _ = say.send(what()); });
    heard.recv().ok()
}

/// Si l'utilisateur l'a activé, cherche une nouvelle version et l'annonce ; pendant une vidéo, elle n'apparaît que dans les réglages.
pub fn look_at_start() {
    if !allowed() { return; }
    ui::spawn(async {
        let settings = || asked(|| app().settings.borrow().clone()).unwrap_or_default();
        let save = |s: crow_core::settings::Settings| { asked(move || app().change(|now| { now.update_checked = s.update_checked; now.update_found = s.update_found; })); };
        let Some(version) = ui::job(move || updates::at_start(settings, save, updates::CURRENT, crow_core::Moment::now(), get)).await else { return };
        if !crate::film::is_filming() { app().tell_then(&strings::format(strings::UPDATE_FOUND, &[&version]), if cfg!(windows) { strings::UPDATE_NOTICE } else { strings::DESK_UPDATE_NOTICE }, || app().show_settings(false)); }
    });
}
