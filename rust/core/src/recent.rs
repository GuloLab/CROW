//! Projets du dossier de CROW. Les fichiers font foi : aucune liste n'est tenue à part.
use crate::{Moment, export};
use std::{fs, path::{Path, PathBuf}, time::SystemTime};

pub const EXTENSION: &str = ".crow";
const MARKER: &str = ".open";
// Noms des vidéos, comme LostVideos.cs.
const VIDEO: &str = ".mp4";
const VIDEO_WORK: [&str; 2] = [".part.mp4", ".tmp.mp4"]; // enregistrement, copie finale ou export en cours

/// Une capture, ou une vidéo.
#[derive(Clone, Debug, PartialEq)]
pub struct SavedCapture {
    pub path: PathBuf,
    /// Date de la capture ; à défaut, celle du fichier. Heure locale, sans décalage.
    pub taken: Moment,
    /// La date vient du nom du fichier.
    pub named: bool,
    /// Change à chaque enregistrement.
    pub written: SystemTime,
}

fn file_name(path: &Path) -> String { path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default() }
fn ends_with(name: &str, end: &str) -> bool { name.to_lowercase().ends_with(end) }
/// Comme la recherche de fichiers du système : sans égard à la casse sous Windows seulement.
fn has_extension(name: &str, extension: &str) -> bool { if cfg!(windows) { ends_with(name, extension) } else { name.ends_with(extension) } }
fn sort_key(path: &Path) -> String { path.to_string_lossy().to_uppercase() }

pub fn marker_of(path: &Path) -> PathBuf {
    let mut name = path.as_os_str().to_owned();
    name.push(MARKER);
    name.into()
}

/// Nom libre pour une nouvelle capture.
pub fn new_path(folder: &Path, captured: Moment) -> PathBuf {
    let name = export::file_name(captured);
    (1..)
        .map(|i| folder.join(if i == 1 { format!("{name}{EXTENSION}") } else { format!("{name}_{i}{EXTENSION}") }))
        .find(|path| !path.exists() && !marker_of(path).exists())
        .expect("nom libre")
}

/// Les dix derniers projets modifiés, du plus récent au plus ancien.
pub fn list(folder: &Path) -> Vec<PathBuf> {
    let mut found = files(folder, EXTENSION);
    found.sort_by_key(|f| std::cmp::Reverse(f.1));
    found.into_iter().take(10).map(|f| f.0).collect()
}

pub fn is_video(path: &Path) -> bool { ends_with(&file_name(path), VIDEO) }

/// Ce fichier figure dans l'historique : un projet, ou une vidéo terminée.
pub fn is_listed(name: &str) -> bool { has_extension(name, EXTENSION) || has_extension(name, VIDEO) && !VIDEO_WORK.iter().any(|w| ends_with(name, w)) }

/// Projets et vidéos, du plus récent au plus ancien : annoter une capture ne la déplace pas. `videos` : dossier des vidéos ; celles en cours d'écriture n'y comptent pas.
pub fn all(folder: &Path, videos: Option<&Path>) -> Vec<SavedCapture> {
    let mut found = files(folder, EXTENSION);
    if let Some(videos) = videos {
        found.extend(files(videos, VIDEO).into_iter().filter(|(path, _)| is_listed(&file_name(path))));
    }
    let mut all: Vec<SavedCapture> = found.into_iter().map(|(path, written)| {
        let date = date_of(&path);
        SavedCapture { taken: date.unwrap_or_else(|| local(written.into())), named: date.is_some(), written, path }
    }).collect();
    all.sort_by_cached_key(|c| std::cmp::Reverse((c.taken, sort_key(&c.path))));
    all
}

/// Fichiers de cette extension et leur date d'écriture ; rien si le dossier n'existe pas encore ou ne se lit pas.
fn files(folder: &Path, extension: &str) -> Vec<(PathBuf, SystemTime)> {
    let Ok(entries) = fs::read_dir(folder) else { return vec![] };
    entries
        .filter_map(|e| {
            let e = e.ok()?;
            let data = e.metadata().ok()?;
            (data.is_file() && has_extension(&e.file_name().to_string_lossy(), extension)).then(|| (e.path(), data.modified().unwrap_or(SystemTime::UNIX_EPOCH)))
        })
        .collect()
}

/// La même heure d'horloge sans son décalage : les dates lues dans les noms n'en ont pas, et elles se comparent entre elles.
fn local(m: Moment) -> Moment {
    let ((year, month, day), (hour, minute, second)) = (m.date(), m.time());
    Moment::new(year, month, day, hour, minute, second).plus_seconds(m.millis() as f64 / 1000.0)
}

/// `CROW_yyyy-MM-dd_HHmmss` au début du nom.
fn date_of(path: &Path) -> Option<Moment> {
    let stem = path.file_stem()?.to_str()?;
    let n = stem.get(..22)?.as_bytes();
    if !stem.starts_with("CROW_") || n[15] != b'_' { return None; }
    format!("{}T{}:{}:{}", &stem[5..15], stem.get(16..18)?, stem.get(18..20)?, stem.get(20..22)?).parse().ok()
}

/// Date de la capture, lue dans le nom du fichier ; le nom lui-même si l'utilisateur l'a changé.
pub fn title(path: &Path) -> String { title_with(path, short_date) }

/// `date` : met la date en forme.
pub fn title_with(path: &Path, date: impl FnOnce(Moment) -> String) -> String {
    let name = path.file_stem().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
    let Some(taken) = date_of(path) else { return name };
    let rest = name[22..].replace('_', " "); // « coupée », ou ce que l'utilisateur a ajouté ; un simple numéro n'apprend rien
    let rest = rest.trim();
    if rest.chars().any(char::is_alphabetic) { format!("{}, {rest}", date(taken)) } else { date(taken) }
}

// ponytail: dates écrites en français, comme l'interface ; le C# suivait la langue du système, que `core` ne connaît pas.
/// « 14/03/2026 10:15 », le format « g ».
pub fn short_date(m: Moment) -> String {
    let ((year, month, day), (hour, minute, _)) = (m.date(), m.time());
    format!("{day:02}/{month:02}/{year:04} {hour:02}:{minute:02}")
}

/// « samedi 14 mars 2026 », le format « D ».
pub fn long_date(m: Moment) -> String {
    const DAYS: [&str; 7] = ["lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche"];
    const MONTHS: [&str; 12] = ["janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre"];
    let (year, month, day) = m.date();
    format!("{} {day} {} {year}", DAYS[m.weekday() as usize], MONTHS[month as usize - 1])
}

/// Projets ouverts lors d'un arrêt brutal. À n'appeler qu'au démarrage : efface les marqueurs et les écritures inachevées.
pub fn interrupted(folder: &Path) -> Vec<PathBuf> {
    let mut found = vec![];
    let marked = format!("{EXTENSION}{MARKER}");
    // Une erreur arrête le ménage sans perdre ce qui est déjà trouvé.
    let _ = (|| -> std::io::Result<()> {
        for (marker, _) in files(folder, &marked) {
            let project = marker.with_extension(""); // « x.crow.open » → « x.crow »
            if project.is_file() { found.push(project); }
            fs::remove_file(marker)?;
        }
        for (rest, _) in files(folder, ".tmp") {
            if file_name(&rest).to_lowercase().contains(".crow.") { fs::remove_file(rest)?; }
        }
        Ok(())
    })();
    found
}
