//! Versions de CROW publiées sur GitHub : lire la réponse, choisir le fichier, le contrôler.
//! Rien ici n'accède au réseau : l'appelant fournit `get`, qui demande une adresse et rend le corps de la réponse.
//! Il envoie [`USER_AGENT`] et rien d'autre, abandonne une demande après 15 s, et un téléchargement après 60 s de silence.
//! Lancer l'installeur de Windows et reconnaître une installation restent à l'application.
use crate::{Moment, log, settings::Settings, strings};
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::{fmt, fs, io::{self, Read, Seek, Write}, path::Path, sync::atomic::{AtomicBool, Ordering::Relaxed}};

const PAGE: &str = "https://github.com/GuloLab/CROW/releases";
const API: &str = "https://api.github.com/repos/GuloLab/CROW/releases";
const MAX_ANSWER: u64 = 1 << 20;
const MAX_INSTALLER: u64 = 300 << 20;

/// Exigé par GitHub ; la version installée n'est pas envoyée.
pub const USER_AGENT: &str = "CROW";
/// Numéro de ce programme.
pub const CURRENT: &str = env!("CROW_VERSION");
/// Fin du nom du fichier publié, après « CROW-numéro ».
pub const INSTALLER: &str = ".exe";
pub const APP_IMAGE: &str = "-x86_64.AppImage";

/// Échec d'une demande, tel que l'appelant le voit.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NetError {
    /// Code HTTP autre qu'un succès.
    Status(u16),
    /// Nom court et fixe de la cause, sans texte venu du système.
    Failed(&'static str),
}

#[derive(Debug, PartialEq, Eq)]
pub enum UpdateError {
    /// S'affiche tel quel.
    Message(String),
    /// Arrêté par l'utilisateur.
    Cancelled,
}
impl fmt::Display for UpdateError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result { f.write_str(match self { UpdateError::Message(m) => m, UpdateError::Cancelled => "Annulé." }) }
}
impl std::error::Error for UpdateError {}
fn message(text: &str) -> UpdateError { UpdateError::Message(text.into()) }

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Installer {
    pub address: String,
    pub size: u64,
    /// Empreinte calculée par GitHub à la publication, en minuscules.
    pub sha256: String,
}

/// Seule cette forme est admise, « 1.2.3 » : le numéro finit dans une adresse et dans un nom de fichier.
fn numbers(text: &str) -> Option<[u16; 3]> {
    let mut parts = text.split('.').map(|p| if (1..=4).contains(&p.len()) && p.bytes().all(|b| b.is_ascii_digit()) { p.parse().ok() } else { None });
    let version = [parts.next()??, parts.next()??, parts.next()??];
    parts.next().is_none().then_some(version)
}
pub fn is_version(text: &str) -> bool { numbers(text).is_some() }
pub fn is_newer(version: &str, current: &str) -> bool { matches!((numbers(version), numbers(current)), (Some(v), Some(c)) if v > c) }

/// Version trouvée plus tôt et pas encore installée.
pub fn waiting(settings: &Settings) -> Option<&str> { settings.update_found.as_deref().filter(|v| is_newer(v, CURRENT)) }

pub fn page_of(version: Option<&str>) -> String {
    match version.filter(|v| is_version(v)) { Some(v) => format!("{PAGE}/tag/v{v}"), None => format!("{PAGE}/latest") }
}

/// Ce qu'il faut d'une publication ; `None` si la réponse n'a pas la forme attendue.
fn release(json: &str) -> Result<(Value, String, bool), &'static str> {
    let release: Value = serde_json::from_str(json).map_err(|_| "JSON")?;
    let shape = "réponse inattendue";
    let tag = match release.get("tag_name") { Some(Value::String(t)) => t.clone(), Some(Value::Null) => String::new(), _ => return Err(shape) };
    let flag = |name| release.get(name).and_then(Value::as_bool).ok_or(shape);
    let published = !flag("draft")? && !flag("prerelease")?;
    Ok((release, tag, published))
}

/// La version plus récente qu'annonce cette réponse.
fn newer_in(json: &str, current: &str) -> Result<Option<String>, &'static str> {
    let (_, tag, published) = release(json)?;
    Ok(tag.strip_prefix('v').filter(|v| published && is_newer(v, current)).map(str::to_owned))
}

/// Le fichier de cette version, si la réponse le publie avec une taille et une empreinte admises.
fn installer_in(json: &str, version: &str, ending: &str) -> Result<Option<Installer>, &'static str> {
    let shape = "réponse inattendue";
    let (release, tag, published) = release(json)?;
    let file = format!("CROW-{version}{ending}");
    if !is_version(version) || tag != format!("v{version}") || !published { return Ok(None); }
    for asset in release.get("assets").and_then(Value::as_array).ok_or(shape)? {
        if asset.get("name").ok_or(shape)?.as_str() != Some(&file) { continue; }
        let size = asset.get("size").and_then(Value::as_i64).ok_or(shape)?;
        let digest = match asset.get("digest") { Some(Value::String(d)) => d.as_str(), Some(Value::Null) => "", _ => return Err(shape) };
        let digest = digest.strip_prefix("sha256:").filter(|d| d.len() == 64 && d.bytes().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f')));
        // L'adresse est construite ici, jamais reprise de la réponse.
        return Ok(digest.filter(|_| size > 0 && size as u64 <= MAX_INSTALLER).map(|d| Installer { address: format!("{PAGE}/download/{tag}/{file}"), size: size as u64, sha256: d.into() }));
    }
    Ok(None)
}

/// `None` aussi pour une réponse illisible : voir [`newer`] pour en connaître la cause.
pub fn newer_of(json: &str, current: &str) -> Option<String> { newer_in(json, current).ok().flatten() }
pub fn installer_of(json: &str, version: &str, ending: &str) -> Option<Installer> { installer_in(json, version, ending).ok().flatten() }

fn unread(cause: &str) -> UpdateError { UpdateError::Message(strings::format(strings::UPDATE_UNREAD, &[&cause])) }
fn cause(e: NetError) -> UpdateError {
    match e { NetError::Status(code) => unread(&format!("HTTP {code}")), NetError::Failed(name) => unread(name) }
}

/// Une réponse sans fin est coupée.
fn answer<R: Read>(get: impl FnOnce(&str) -> Result<R, NetError>, address: &str) -> Result<String, UpdateError> {
    let mut text = String::new();
    get(address).map_err(cause)?.take(MAX_ANSWER + 1).read_to_string(&mut text).map_err(|_| unread("IOException"))?;
    if text.len() as u64 > MAX_ANSWER { return Err(unread("réponse trop longue")); }
    Ok(text)
}

/// La version plus récente, ou `None` si `current` est la dernière.
pub fn newer<R: Read>(current: &str, get: impl FnOnce(&str) -> Result<R, NetError>) -> Result<Option<String>, UpdateError> {
    newer_in(&answer(get, &format!("{API}/latest"))?, current).map_err(unread)
}

/// Vérification du lancement : au plus une réponse par jour, et rien à l'écran en cas d'échec.
/// Rend la version plus récente qui vient d'être trouvée. Les réglages sont relus après la réponse, qui peut tarder.
pub fn at_start<R: Read>(settings: impl Fn() -> Settings, save: impl FnOnce(Settings), current: &str, today: Moment, get: impl FnOnce(&str) -> Result<R, NetError>) -> Option<String> {
    let (y, m, d) = today.date();
    let today = Moment::new(y, m, d, 0, 0, 0);
    let before = settings();
    if !before.check_updates || before.update_checked == Some(today) { return None; }
    match newer(current, get) {
        Ok(found) => {
            let mut s = settings();
            if !s.check_updates { return None; } // coupée pendant la réponse
            s.update_checked = Some(today);
            s.update_found = found.clone();
            save(s);
            found
        }
        Err(e) => {
            log::error("Recherche d'une nouvelle version", &e);
            None
        }
    }
}

/// Relu chez GitHub au moment d'installer.
pub fn find<R: Read>(version: &str, ending: &str, get: impl FnOnce(&str) -> Result<R, NetError>) -> Result<Installer, UpdateError> {
    let missing = || message(strings::UPDATE_NO_INSTALLER);
    if !is_version(version) { return Err(missing()); }
    installer_in(&answer(get, &format!("{API}/tags/v{version}"))?, version, ending).map_err(unread)?.ok_or_else(missing)
}

/// S'arrête à la taille annoncée. L'empreinte reste à contrôler sur le fichier écrit.
pub fn download<R: Read>(
    installer: &Installer,
    get: impl FnOnce(&str) -> Result<R, NetError>,
    target: &mut impl Write,
    mut percent: impl FnMut(u32),
    cancel: &AtomicBool,
) -> Result<(), UpdateError> {
    let stopped = || cancel.load(Relaxed).then_some(UpdateError::Cancelled);
    let mut source = get(&installer.address).map_err(|e| stopped().unwrap_or_else(|| cause(e)))?;
    let (mut buffer, mut done, mut shown) = (vec![0; 1 << 17], 0, None);
    loop {
        if let Some(e) = stopped() { return Err(e); }
        let read = match source.read(&mut buffer) {
            Ok(0) => break,
            Ok(read) => read,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => continue,
            Err(_) => return Err(stopped().unwrap_or_else(|| unread("IOException"))),
        };
        done += read as u64;
        if done > installer.size { break; }
        target.write_all(&buffer[..read]).map_err(|e| not_written(&e))?;
        let now = (done * 100 / installer.size) as u32;
        if shown != Some(now) { shown = Some(now); percent(now); }
    }
    if done == installer.size { Ok(()) } else { Err(message(strings::UPDATE_DAMAGED)) }
}

fn not_written(e: &io::Error) -> UpdateError {
    log::error("Mise à jour : fichier non écrit", e);
    message(strings::UPDATE_NOT_WRITTEN)
}

/// Compare le contenu, depuis la position courante, à l'empreinte publiée.
pub fn check(installer: &Installer, file: &mut impl Read) -> Result<(), UpdateError> {
    let (mut hash, mut buffer) = (Sha256::new(), vec![0; 1 << 17]);
    loop {
        match file.read(&mut buffer) {
            Ok(0) => break,
            Ok(read) => hash.update(&buffer[..read]),
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(not_written(&e)),
        }
    }
    let found: String = hash.finalize().iter().map(|b| format!("{b:02x}")).collect();
    if found == installer.sha256 { Ok(()) } else { Err(message(strings::UPDATE_DAMAGED)) }
}

/// Linux : remplace l'AppImage par celle de la nouvelle version, contrôlée avant. `ready` est appelée juste avant le
/// remplacement et peut le refuser. Le fichier en cours d'usage reste lisible jusqu'à l'arrêt de CROW.
pub fn replace_app_image<R: Read>(
    version: &str,
    app_image: &Path,
    mut get: impl FnMut(&str) -> Result<R, NetError>,
    percent: impl FnMut(u32),
    ready: impl FnOnce() -> Result<(), UpdateError>,
    cancel: &AtomicBool,
) -> Result<(), UpdateError> {
    let mut name = app_image.as_os_str().to_owned();
    name.push(".nouvelle"); // même dossier : le remplacement est un simple renommage
    let path = Path::new(&name);
    let done = (|| {
        let installer = find(version, APP_IMAGE, &mut get)?;
        // Le même fichier ouvert, de l'écriture au renommage.
        let mut file = fs::File::options().read(true).write(true).create(true).truncate(true).open(path).map_err(|e| not_written(&e))?;
        download(&installer, &mut get, &mut file, percent, cancel)?;
        file.rewind().map_err(|e| not_written(&e))?;
        check(&installer, &mut file)?;
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            file.set_permissions(fs::Permissions::from_mode(0o755)).map_err(|e| not_written(&e))?;
        }
        ready()?;
        fs::rename(path, app_image).map_err(|e| not_written(&e))?;
        if let (Some(from), Some(to)) = (numbers(CURRENT), numbers(version)) {
            log::info_numbers("Mise à jour : de, vers", &[from, to].concat().iter().map(|&n| i64::from(n)).collect::<Vec<_>>());
        }
        Ok(())
    })();
    let _ = fs::remove_file(path); // rien de laissé à côté ; déjà renommé en cas de succès
    done
}
