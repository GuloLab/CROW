//! Journal local : 5 fichiers de 1 Mo. Jamais de titre de fenêtre, de chemin, de texte ni d'image.
//! Rien ici n'accepte un texte fait à l'exécution : ce qu'on écrit est fixé à la compilation, et d'une erreur on ne garde que le genre.
use crate::{Fault, Moment};
use std::{any::type_name, error::Error, fmt::Write as _, fs, io::{self, Write as _}, panic::Location, path::{Path, PathBuf}, sync::Mutex};

const FILES: usize = 5;
static FILE: Mutex<Option<(PathBuf, u64)>> = Mutex::new(None);

pub fn start(folder: &Path) { start_limited(folder, 1 << 20); }
pub fn start_limited(folder: &Path, max_bytes: u64) { *FILE.lock().unwrap_or_else(|e| e.into_inner()) = Some((folder.join("crow.log"), max_bytes)); }

pub fn info(what: &'static str) { write("INFO", what); }

/// Des nombres seulement, par exemple un code de sortie ou les trois d'une version.
pub fn info_numbers(what: &'static str, numbers: &[i64]) { write("INFO", &format!("{what} {numbers:?}")); }

/// Le message de l'erreur est omis : il contient souvent un chemin ou un nom de document.
/// Faute de pile d'appels, la ligne de CROW qui signale l'erreur est notée.
#[track_caller]
pub fn error<E: Error + 'static>(what: &'static str, error: &E) {
    let at = Location::caller();
    let mut text = format!("{what}\n{} ({}:{})", type_name::<E>(), at.file(), at.line());
    let mut next: Option<&(dyn Error + 'static)> = Some(error);
    while let Some(e) = next {
        describe(&mut text, e);
        next = e.source();
    }
    write("ERREUR", &text);
}

/// Genre et code des erreurs connues, jamais leur message.
fn describe(text: &mut String, e: &(dyn Error + 'static)) {
    let io = |text: &mut String, e: &io::Error| _ = write!(text, "\nio {:?} {}", e.kind(), e.raw_os_error().unwrap_or(0));
    if let Some(e) = e.downcast_ref::<io::Error>() {
        io(text, e);
    } else if let Some(fault) = e.downcast_ref::<Fault>() {
        match fault {
            Fault::Newer => text.push_str("\nNewer"),
            Fault::Damaged(why) => _ = write!(text, "\nDamaged {why}"),
            Fault::Io(e) => io(text, e),
        }
    } else if let Some(e) = e.downcast_ref::<serde_json::Error>() {
        _ = write!(text, "\njson {:?} {}:{}", e.classify(), e.line(), e.column());
    }
}

fn write(level: &str, text: &str) {
    let file = FILE.lock().unwrap_or_else(|e| e.into_inner());
    let Some((path, limit)) = file.as_ref() else { return };
    let now = Moment::now();
    let ((y, mo, d), (h, mi, s), ms) = (now.date(), now.time(), now.millis());
    // Un journal indisponible ne doit jamais arrêter CROW.
    let _ = (|| {
        if let Some(folder) = path.parent() { fs::create_dir_all(folder)?; }
        if fs::metadata(path).is_ok_and(|m| m.len() >= *limit) { rotate(path)?; }
        let line = format!("{y:04}-{mo:02}-{d:02} {h:02}:{mi:02}:{s:02}.{ms:03} {level} {text}\n");
        fs::OpenOptions::new().append(true).create(true).open(path)?.write_all(line.as_bytes())
    })();
}

fn rotate(current: &Path) -> io::Result<()> {
    let old = |i: usize| if i == 0 { current.to_owned() } else { current.with_extension(format!("{i}.log")) };
    for i in (1..FILES).rev() {
        if old(i - 1).exists() { fs::rename(old(i - 1), old(i))?; }
    }
    Ok(())
}
