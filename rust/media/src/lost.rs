//! Mise en place des vidéos finies, et reprise de celles qu'un arrêt brutal a laissées en .part.mp4 (REC-06).
//! Les règles de relecture d'un fichier (`placed`, `Track`) servent aussi à la recopie.
use std::{ffi::OsString, fs::{self, File}, io::{self, Read, Seek, SeekFrom}, path::{Path, PathBuf}};

/// Place laissée au système et aux autres programmes : en dessous, on ne filme plus.
pub const RESERVE: u64 = 500_000_000;
/// En octets ; plus gros, un fichier illisible est gardé.
const SMALLEST: u64 = 100_000;
pub const PART: &str = ".part.mp4";
const COPY: &str = ".tmp.mp4";
pub const EXTENSION: &str = ".mp4";

/// Une piste relue sans décoder : nombre d'échantillons codés et fin du dernier.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Track { pub count: u64, pub end: i64 }

/// Ce que le système sait faire d'un fichier vidéo : Media Foundation, ou GStreamer.
pub trait VideoFiles {
    /// Octets libres pour l'utilisateur dans un dossier, même en réseau ; `u64::MAX` si on ne sait pas.
    fn free(&self, folder: &Path) -> u64;
    /// Recopie sans réencoder dans un MP4 ordinaire : la durée annoncée devient juste.
    fn remux(&self, from: &Path, to: &Path) -> io::Result<()>;
    /// L'image d'abord, puis le son s'il y en a. `InvalidData` : le contenu est en cause, et non le disque ou l'accès au fichier.
    fn measure(&self, path: &Path) -> io::Result<Vec<Track>>;
}

/// Heure d'un échantillon. Certains Windows décalent tout un fragment, jusqu'à l'image clé qu'il contient ; dans nos fichiers, chaque échantillon commence à la fin du précédent.
pub fn placed(time: i64, next: Option<i64>) -> i64 {
    match next { Some(n) if (time - n).abs() > 10_000 => n, _ => time } // 1 ms : en dessous, c'est l'arrondi
}

/// Mêmes pistes, avec autant d'échantillons et la même fin. Une piste encore vide au moment d'un arrêt brutal n'est pas recopiée.
fn same(files: &impl VideoFiles, one: &Path, other: &Path) -> io::Result<bool> {
    let filled = |path| -> io::Result<Vec<Track>> { Ok(files.measure(path)?.into_iter().filter(|t| t.count > 0).collect()) };
    let (a, b) = (filled(one)?, filled(other)?);
    Ok(a.len() == b.len() && a.iter().zip(&b).all(|(a, b)| a.count == b.count && (a.end - b.end).abs() <= 100_000)) // 10 ms : les durées sont arrondies
}

/// Fin de la dernière image.
pub fn length(files: &impl VideoFiles, path: &Path) -> io::Result<i64> { Ok(files.measure(path)?.first().map_or(0, |t| t.end)) }

/// Fichier en cours d'écriture : enregistrement, copie finale ou export.
pub fn is_work(path: &Path) -> bool { ends_with(path, PART) || ends_with(path, COPY) }

fn ends_with(path: &Path, suffix: &str) -> bool {
    let name = path.as_os_str().as_encoded_bytes();
    name.len() >= suffix.len() && name[name.len() - suffix.len()..].eq_ignore_ascii_case(suffix.as_bytes())
}

/// Media Foundation rend le même défaut sous un code que `kind` ne traduit pas (`0x8007` : erreur de Windows).
pub fn is_full(e: &io::Error) -> bool { e.kind() == io::ErrorKind::StorageFull || e.raw_os_error().is_some_and(|c| [0x8007_0070, 0x8007_0027].contains(&(c as u32))) }
pub fn full() -> io::Error { io::Error::new(io::ErrorKind::StorageFull, "Disque presque plein.") }

pub fn part_of(path: &Path) -> PathBuf { path.with_extension(&PART[1..]) }

/// `File.Move` du C# : refuse d'écraser, ce que `rename` ne fait pas.
pub(crate) fn move_new(from: &Path, to: &Path) -> io::Result<()> {
    // ponytail: un fichier créé entre le contrôle et le renommage serait écrasé ; les noms de CROW portent la date à la seconde.
    if to.exists() { return Err(io::ErrorKind::AlreadyExists.into()); }
    fs::rename(from, to)
}

/// MP4 ordinaire à la place du fragmenté. Le nom final n'apparaît qu'une fois la copie relue, et l'original ne part qu'après.
/// En cas d'erreur, l'original est intact.
pub fn settle(files: &impl VideoFiles, part: &Path, path: &Path) -> io::Result<()> {
    let copy = path.with_extension(&COPY[1..]);
    if files.free(path.parent().unwrap_or(Path::new("."))).saturating_sub(fs::metadata(part)?.len()) < RESERVE { return Err(full()); }
    let done = files.remux(part, &copy).and_then(|()| {
        if !same(files, part, &copy)? { return Err(io::Error::new(io::ErrorKind::InvalidData, "Copie incomplète.")); }
        move_new(&copy, path)
    });
    if done.is_err() { let _ = fs::remove_file(&copy); }
    done?;
    let _ = fs::remove_file(part); // retenu par un antivirus, il sera reconnu au prochain démarrage
    Ok(())
}

/// Les vidéos interrompues d'un dossier, par nom ; un dossier absent n'en a pas.
pub fn find(folder: &Path) -> io::Result<Vec<PathBuf>> {
    if !folder.is_dir() { return Ok(vec![]); }
    let mut all = vec![];
    for entry in fs::read_dir(folder)? {
        let entry = entry?;
        if entry.file_type()?.is_file() && ends_with(&entry.path(), PART) { all.push(entry.path()); }
    }
    all.sort();
    Ok(all)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Outcome {
    Recovered,
    Damaged,
    Empty,
    /// À reprendre au prochain démarrage, faute de place ou d'accès.
    Waiting,
}

#[derive(Debug)]
pub struct Recovery {
    pub outcome: Outcome,
    /// Le fichier qui reste.
    pub path: PathBuf,
    pub length: i64,
    /// Octets coupés à la fin : pour le journal.
    pub trimmed: u64,
    /// Pour le journal, qui n'en reçoit que le genre.
    pub error: Option<io::ErrorKind>,
}

/// Remet une vidéo interrompue en état de lecture.
pub fn recover(files: &impl VideoFiles, part: &Path) -> Recovery {
    let mut trimmed = 0;
    let done = |outcome, path: PathBuf, length, trimmed, error| Recovery { outcome, path, length, trimmed, error };
    match try_recover(files, part, &mut trimmed) {
        Ok((outcome, path, length)) => done(outcome, path, length, trimmed, None),
        Err(e) => {
            if e.kind() == io::ErrorKind::InvalidData {
                let path = unused(&appended(&stem(part), "_abîmée"), EXTENSION); // gardée, mais plus essayée à chaque démarrage
                if move_new(part, &path).is_ok() { return done(Outcome::Damaged, path, 0, trimmed, Some(e.kind())); }
            }
            done(Outcome::Waiting, part.into(), 0, trimmed, Some(e.kind()))
        }
    }
}

fn try_recover(files: &impl VideoFiles, part: &Path, trimmed: &mut u64) -> io::Result<(Outcome, PathBuf, i64)> {
    let name = stem(part);
    let mut path = appended(&name, EXTENSION);
    *trimmed = trim_zeros(part)?; // refusé si on y filme encore
    let _ = fs::remove_file(appended(&name, COPY));
    if fs::metadata(part)?.len() < SMALLEST && !has_image(files, part)? {
        fs::remove_file(part)?; // arrêtée avant la première image
        return Ok((Outcome::Empty, part.into(), 0));
    }
    if path.exists() {
        if same(files, part, &path)? {
            fs::remove_file(part)?; // il ne manquait que le ménage
            let length = length(files, &path)?;
            return Ok((Outcome::Recovered, path, length));
        }
        path = unused(&name, EXTENSION);
    }
    settle(files, part, &path)?;
    let length = length(files, &path)?;
    Ok((Outcome::Recovered, path, length))
}

fn has_image(files: &impl VideoFiles, path: &Path) -> io::Result<bool> {
    match files.measure(path) {
        Ok(tracks) => Ok(tracks.first().is_some_and(|t| t.count > 0)),
        Err(e) if e.kind() == io::ErrorKind::InvalidData => Ok(false),
        Err(e) => Err(e),
    }
}

/// Après une coupure de courant, la fin du fichier peut n'être que des zéros, et Windows refuse alors de tout lire : coupe avant le dernier fragment entamé,
/// soit moins d'une demi-seconde perdue. Rend le nombre d'octets coupés.
fn trim_zeros(path: &Path) -> io::Result<u64> {
    let mut file = open_alone(path)?;
    let long = file.metadata()?.len();
    let mut head = [0u8; 16]; // taille sur 4 octets, nom sur 4, puis taille sur 8 si la première vaut 1
    let (mut at, mut fragment) = (0u64, 0u64);
    while at + 16 <= long {
        file.seek(SeekFrom::Start(at))?;
        file.read_exact(&mut head)?;
        if head[..8] == [0; 8] {
            if !only_zeros(&mut file, at)? { return Ok(0); } // des images suivent peut-être : rien n'est coupé
            file.set_len(fragment)?;
            return Ok(long - fragment);
        }
        if &head[4..8] == b"moof" { fragment = at; }
        let mut size = u32::from_be_bytes(head[..4].try_into().unwrap()) as u64;
        if size == 1 { size = u64::from_be_bytes(head[8..].try_into().unwrap()); }
        match at.checked_add(size) { Some(next) if size >= 8 && size <= i64::MAX as u64 => at = next, _ => break } // inconnu : laissé à Windows
    }
    Ok(0)
}

/// Un antivirus peut lire ; si un autre écrit, refus.
#[cfg(windows)]
fn open_alone(path: &Path) -> io::Result<File> {
    use std::os::windows::fs::OpenOptionsExt;
    fs::OpenOptions::new().read(true).write(true).share_mode(1 /* FILE_SHARE_READ */).open(path)
}
#[cfg(not(windows))]
fn open_alone(path: &Path) -> io::Result<File> {
    let file = fs::OpenOptions::new().read(true).write(true).open(path)?;
    file.try_lock()?; // verrou consultatif : l'enregistreur doit le prendre aussi
    Ok(file)
}

fn only_zeros(file: &mut File, from: u64) -> io::Result<bool> {
    file.seek(SeekFrom::Start(from))?;
    let mut block = vec![0; 1 << 20];
    loop {
        let read = file.read(&mut block)?;
        if read == 0 { return Ok(true); }
        if block[..read].iter().any(|b| *b != 0) { return Ok(false); }
    }
}

/// Le chemin sans « .part.mp4 ».
fn stem(part: &Path) -> PathBuf { part.with_extension("").with_extension("") }

fn appended(path: &Path, end: &str) -> PathBuf {
    let mut all = OsString::from(path);
    all.push(end);
    all.into()
}

/// `name` : chemin sans extension ; un numéro le suit si le fichier existe déjà.
pub fn unused(name: &Path, extension: &str) -> PathBuf {
    let mut path = appended(name, extension);
    let mut n = 2;
    while path.exists() {
        path = appended(name, &format!("_{n}{extension}"));
        n += 1;
    }
    path
}
