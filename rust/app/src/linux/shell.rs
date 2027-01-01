//! Dossiers, corbeille, boîtes de fichier, couleurs, horloge et démarrage d'un bureau Linux.
use super::{bus, portal, screens, tray, x11::{done, keyboard, x}};
use crate::names::TEST;
use crow_core::{Color, Moment, Result, log, strings};
use std::{env, ffi::{OsStr, OsString, c_char, c_int, c_long}, fs, os::unix::ffi::{OsStrExt, OsStringExt}, path::{Path, PathBuf}, process::{Command, Stdio}, sync::{Once, atomic::{AtomicU8, Ordering::Relaxed}}, time::Duration};
use x11rb::{protocol::xproto::{PropMode, Window}, wrapper::ConnectionExt as _};
use zbus::zvariant::{OwnedValue, Value};

/// Aide de `--help` : ce système a des ordres de plus.
pub const HELP: &str = strings::DESK_COMMAND_HELP;

/// À faire une fois, avant les fenêtres.
pub fn start() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        if TEST.is_none() { tray::hold_end(); }
        // winit chercherait une échelle par écran ; CROW n'en a qu'une, celle du bureau.
        unsafe { env::set_var("WINIT_X11_SCALE_FACTOR", screens::scale().to_string()); } // aucun autre fil ne tourne encore
        if TEST.is_none() { bus::within(Duration::from_millis(500), read_look); } // pas plus longtemps : `follow_look` corrigera
    });
}

fn home() -> PathBuf { env::home_dir().unwrap_or_else(|| "/".into()) }
fn from(variable: &str, otherwise: &str) -> PathBuf { env::var_os(variable).map(PathBuf::from).filter(|p| p.is_absolute()).unwrap_or_else(|| home().join(otherwise)) }

pub fn data_folder() -> PathBuf { from("XDG_DATA_HOME", ".local/share") }
pub fn videos() -> PathBuf { user_folder("XDG_VIDEOS_DIR", "Videos") }
pub fn pictures() -> PathBuf { user_folder("XDG_PICTURES_DIR", "Pictures") }
fn user_folder(name: &str, otherwise: &str) -> PathBuf {
    let all = fs::read_to_string(from("XDG_CONFIG_HOME", ".config").join("user-dirs.dirs")).unwrap_or_default();
    folder_in(&all, name, &home()).unwrap_or_else(|| home().join(otherwise))
}
/// « XDG_VIDEOS_DIR="$HOME/Vidéos" ».
fn folder_in(all: &str, name: &str, home: &Path) -> Option<PathBuf> {
    let value = all.lines().find_map(|l| l.trim().strip_prefix(name)?.strip_prefix('=')?.strip_prefix('"')?.strip_suffix('"'))?;
    Some(match value.strip_prefix("$HOME") { Some(rest) => home.join(rest.trim_start_matches('/')), None => value.into() }).filter(|p| p.is_absolute())
}

// --- Autres programmes ---

/// Ouvre un dossier de CROW, créé au besoin. Faux si le bureau ne sait pas faire.
pub fn open_folder(folder: &Path) -> bool { fs::create_dir_all(folder).inspect_err(|e| log::error("Dossier", e)).is_ok() && open(folder.as_os_str()) }
pub fn open_page(url: &str) -> bool { url.starts_with("https://") && open(url.as_ref()) }
/// Ouvre la messagerie.
pub fn write_to(address: &str) -> bool { open(format!("mailto:{address}").as_ref()) }
fn open(what: &OsStr) -> bool {
    if TEST.is_some() { return true; }
    match tray::freed(&mut Command::new("xdg-open")).arg(what).stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null()).spawn() {
        Ok(mut child) => { std::thread::spawn(move || child.wait()); true } // attendu, pour que le système oublie ce programme
        Err(e) => { log::error("Dossier non ouvert", &e); false }
    }
}

/// Montre le dossier d'un fichier, faute de commande commune à tous les bureaux pour y choisir le fichier.
pub fn reveal(path: &Path) { if let Some(folder) = path.parent() { open(folder.as_os_str()); } }

// --- Corbeille ---

/// Met un fichier à la corbeille. Faux s'il est toujours là.
pub fn recycle(path: &Path) -> bool {
    if TEST.is_some() { return fs::remove_file(path).is_ok(); } // pas dans la corbeille de l'utilisateur
    if let Err(e) = throw(path, &data_folder().join("Trash")) { log::error("Suppression d'une capture", &e); }
    !path.exists()
}

/// Corbeille du dossier personnel, selon freedesktop.org : le fichier d'un côté, son origine de l'autre.
// ponytail: un fichier d'un autre disque est copié puis effacé ; la corbeille propre à chaque disque si quelqu'un déplace sa bibliothèque.
fn throw(path: &Path, trash: &Path) -> std::io::Result<()> {
    let (files, info) = (trash.join("files"), trash.join("info"));
    fs::create_dir_all(&files)?;
    fs::create_dir_all(&info)?;
    let (origin, name) = (std::path::absolute(path)?, path.file_name().unwrap_or_default());
    let (kept, note) = (1..).map(|i| {
        let mut kept = OsString::from(if i == 1 { name } else { path.file_stem().unwrap_or_default() });
        if i > 1 { kept.push(format!(".{i}")); if let Some(e) = path.extension() { kept.push("."); kept.push(e); } }
        let mut note = kept.clone();
        note.push(".trashinfo");
        (files.join(kept), info.join(note))
    }).find(|(kept, note)| !kept.exists() && !note.exists()).expect("nom libre");
    let now = Moment::now();
    let ((y, mo, d), (h, mi, s)) = (now.date(), now.time());
    fs::write(&note, format!("[Trash Info]\nPath={}\nDeletionDate={y:04}-{mo:02}-{d:02}T{h:02}:{mi:02}:{s:02}\n", escape(origin.as_os_str().as_bytes())))?;
    fs::rename(path, &kept).or_else(|_| { fs::copy(path, &kept)?; fs::remove_file(path) }).inspect_err(|_| { let _ = fs::remove_file(&note); if path.exists() { let _ = fs::remove_file(&kept); } })
}

/// Chemin tel que l'écrit une adresse.
fn escape(path: &[u8]) -> String { path.iter().map(|b| if b.is_ascii_alphanumeric() || b"-_.~/".contains(b) { (*b as char).to_string() } else { format!("%{b:02X}") }).collect() }
pub(super) fn uri_of(path: &Path) -> String { format!("file://{}", escape(path.as_os_str().as_bytes())) }
/// Fichier de ce poste que désigne cette adresse.
pub(super) fn path_of(uri: &str) -> Option<PathBuf> {
    let rest = uri.strip_prefix("file://")?;
    let (mut bytes, mut out) = (rest[rest.find('/')?..].bytes(), vec![]); // un nom de machine peut précéder le chemin
    while let Some(b) = bytes.next() {
        let mut digit = || (bytes.next()? as char).to_digit(16);
        out.push(if b == b'%' { (digit()? * 16 + digit()?) as u8 } else { b });
    }
    Some(OsString::from_vec(out).into())
}

/// Linux laisse supprimer un fichier encore lu.
pub fn is_free(_path: &Path) -> bool { true }

// --- Boîtes de fichier : elles attendent la réponse, à appeler hors du fil d'interface ---

/// Filtres : un nom, puis des extensions comme « *.png;*.jpg ». `None` si l'utilisateur renonce.
pub fn pick_save(owner: isize, name: &str, filters: &[(String, String)], chosen: usize) -> Option<(PathBuf, usize)> {
    if let Some(t) = &*TEST { return Some((t.join(name), chosen)); }
    let (path, used) = pick(owner, Some(name), None, false, filters, chosen);
    path.into_iter().next().map(|p| (p, used))
}
pub fn pick_open(owner: isize, filters: &[(String, String)], folder: Option<&Path>) -> Option<PathBuf> {
    if let Some(t) = &*TEST { return Some(t.join("ouvrir.png")); }
    pick(owner, None, folder, false, filters, 0).0.into_iter().next()
}
/// Comme `pick_open`, pour plusieurs fichiers ; aucun si l'utilisateur renonce.
pub fn pick_many(owner: isize, filters: &[(String, String)]) -> Vec<PathBuf> {
    if let Some(t) = &*TEST { return vec![t.join("ouvrir.png")]; }
    pick(owner, None, None, true, filters, 0).0
}
fn pick(owner: isize, save: Option<&str>, folder: Option<&Path>, many: bool, filters: &[(String, String)], chosen: usize) -> (Vec<PathBuf>, usize) {
    portal::pick(owner, save, folder, many, filters, chosen).unwrap_or_else(|_| {
        // Un bureau sans portail a d'habitude zenity.
        let mut ask = Command::new("zenity");
        tray::freed(&mut ask).args(["--file-selection", "--separator=\n"]).stdin(Stdio::null()).stderr(Stdio::null());
        if let Some(name) = save { ask.args(["--save", "--filename", name]); }
        if let Some(f) = folder { ask.arg("--filename").arg(f.join("")); } // avec sa barre finale : un dossier
        if many { ask.arg("--multiple"); }
        for (name, kinds) in filters { ask.arg(format!("--file-filter={name} | {}", kinds.replace(';', " "))); }
        let said = ask.output().inspect_err(|e| log::error("Boîte de fichier indisponible", e)).map(|o| o.stdout).unwrap_or_default();
        (said.split(|b| *b == b'\n').filter(|l| !l.is_empty()).map(|l| OsString::from_vec(l.to_vec()).into()).collect(), chosen)
    })
}

// --- Couleurs et mouvements ---

static LOOK: AtomicU8 = AtomicU8::new(0); // 1 : sombre ; 2 : sans animation

/// Relit ce que veut le bureau. Vrai si cela a changé.
fn read_look() -> bool {
    let read = |group: &str, name: &str| -> Option<OwnedValue> { bus::session().ok()?.call_method(Some("org.freedesktop.portal.Desktop"), "/org/freedesktop/portal/desktop", Some("org.freedesktop.portal.Settings"), "Read", &(group, name)).ok()?.body().deserialize().ok() };
    fn plain<'a>(mut v: &'a Value<'a>) -> &'a Value<'a> { while let Value::Value(inner) = v { v = inner; } v } // enveloppée deux fois
    let dark = read("org.freedesktop.appearance", "color-scheme").is_some_and(|v| matches!(plain(&v), Value::U32(1)));
    let still = read("org.gnome.desktop.interface", "enable-animations").is_some_and(|v| matches!(plain(&v), Value::Bool(false)));
    let now = u8::from(dark) | u8::from(still) << 1;
    LOOK.swap(now, Relaxed) != now
}
/// Prévient `tray` à chaque changement, et une fois si la première lecture a été trop lente.
pub(super) fn follow_look() {
    let Ok(rule) = zbus::MatchRule::builder().msg_type(zbus::message::Type::Signal).sender(portal::DESKTOP).and_then(|r| r.member("SettingChanged")).and_then(|r| r.interface("org.freedesktop.portal.Settings")) else { return };
    let look = || if read_look() { tray::tell(tray::TrayEvent::Colors); };
    bus::watch(rule.build(), look, move |_| look());
}
pub fn is_dark() -> bool { LOOK.load(Relaxed) & 1 != 0 }
/// Animations désactivées dans le bureau.
pub fn reduces_motion() -> bool { LOOK.load(Relaxed) & 2 != 0 }
/// Un bureau Linux ne donne pas ces couleurs aux programmes.
pub fn contrast() -> Option<[Color; 4]> { None }

/// La barre de titre est celle du bureau : il n'en choisit que la version claire ou sombre.
pub fn paint_title(window: isize, _caption: Option<Color>, _words: Option<Color>, dark: bool) {
    if let Some(x) = x() { done(x.c.change_property8(PropMode::REPLACE, window as Window, x.atoms._GTK_THEME_VARIANT, x.atoms.UTF8_STRING, if dark { b"dark" } else { b"light" })); }
}

// --- Clavier et horloge ---

/// X11 ne nomme les touches qu'en anglais : CROW a ses propres noms.
pub fn key_name(_code: u32) -> Option<String> { None }
/// Code Windows de la touche à cette place du clavier : winit ne donne que la place.
pub fn key_at(scan: u32) -> u8 {
    let Some(keys) = x().and_then(|x| keyboard(&x.c)) else { return 0 };
    (1..=254).find(|c| crow_core::hotkey::Key::from_code(*c).and_then(|k| keys.code_of(k)).is_some_and(|k| k as u32 == scan + 8)).unwrap_or(0) // X11 ajoute 8 aux places du noyau
}

#[repr(C)]
struct Clock { parts: [c_int; 9], offset: c_long, zone: *const c_char }
unsafe extern "C" { fn localtime_r(time: *const i64, to: *mut Clock) -> *mut Clock; }
/// Écart avec l'heure universelle, en minutes, à cet instant : il change avec l'heure d'été.
pub fn local_offset(unix: i64) -> i32 {
    let mut clock = Clock { parts: [0; 9], offset: 0, zone: std::ptr::null() };
    unsafe { localtime_r(&unix, &mut clock); }
    (clock.offset / 60) as i32
}

/// Message simple, quand plus aucune fenêtre de CROW ne peut se montrer.
pub fn last_words(title: &str, words: &str) {
    eprintln!("{title} : {words}");
    if TEST.is_none() { let (title, words) = (title.to_owned(), words.to_owned()); bus::within(Duration::from_secs(1), move || tray::message(&title, &words, false).is_ok()); }
}

// --- Programme ---

/// L'AppImage d'où tourne CROW, et non le dossier provisoire où elle s'ouvre.
pub fn app_image() -> Option<PathBuf> { image_of(env::var_os("APPIMAGE").map(PathBuf::from), env::var_os("APPDIR").map(PathBuf::from), &env::current_exe().ok()?) }
/// Ces variables restent à un programme lancé du terminal d'une autre AppImage : seule compte celle dont le dossier provisoire porte CROW. Il peut être atteint par un lien.
fn image_of(image: Option<PathBuf>, mounted: Option<PathBuf>, program: &Path) -> Option<PathBuf> {
    let (image, mounted) = (image?, mounted?);
    (image.is_file() && mounted.file_name().is_some_and(|name| program.components().any(|c| c.as_os_str() == name))).then_some(image)
}
/// Ce qu'il faut lancer pour ouvrir CROW.
pub fn program() -> PathBuf { app_image().or_else(|| env::current_exe().ok()).unwrap_or_default() }
/// CROW peut se remplacer lui-même ; un paquet s'installe par le système.
pub fn is_installed() -> bool { app_image().is_some() }

/// Rouvre l'AppImage une fois CROW arrêté.
pub fn reopen(image: &Path) {
    let mut sh = Command::new("/bin/sh");
    tray::freed(&mut sh).args(["-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; exec \"$2\"", "crow"]).arg(std::process::id().to_string()).arg(image).stdin(Stdio::null());
    for name in ["APPDIR", "APPIMAGE", "ARGV0", "OWD"] { sh.env_remove(name); } // posées à nouveau par la nouvelle AppImage
    if let Err(e) = sh.spawn() { log::error("Réouverture après la mise à jour", &e); }
}

/// Lancement à l'ouverture de session, par un fichier que lisent tous les bureaux.
pub struct Startup { path: PathBuf, name: String, program: PathBuf }
/// Dit à CROW qu'il est lancé par le bureau : il reste alors près de l'horloge, sans ouvrir sa fenêtre.
pub const AT_STARTUP: &str = "--startup";

impl Startup {
    pub fn new() -> Startup { let folder = match &*TEST { Some(t) => t.clone(), None => from("XDG_CONFIG_HOME", ".config") }; Startup::at(&folder.join("autostart").to_string_lossy(), crate::names::STARTUP) }
    /// `root` : dossier « autostart ».
    pub fn at(root: &str, name: &str) -> Startup { Startup { path: Path::new(root).join(format!("{}.desktop", name.to_lowercase().replace(' ', "-"))), name: name.into(), program: program() } }

    /// Deux écritures l'une dans l'autre : celle de la commande, entre guillemets, puis celle du fichier, qui double les barres obliques inverses.
    fn command(&self) -> String {
        let quoted: String = self.program.to_string_lossy().chars().flat_map(|c| ["\"`$\\".contains(c).then_some('\\'), Some(c)]).flatten().collect();
        format!("Exec=\"{}\" {AT_STARTUP}", quoted.replace('\\', r"\\").replace('%', "%%"))
    }
    pub fn enabled(&self) -> bool {
        fs::read_to_string(&self.path).is_ok_and(|all| { let has = |line: &str| all.lines().any(|l| l == line); has(&self.command()) && !has("Hidden=true") && !has("X-GNOME-Autostart-enabled=false") }) // les deux façons dont un bureau le désactive
    }
    pub fn enable(&self, on: bool) -> Result<()> {
        if !on { return match fs::remove_file(&self.path) { Err(e) if e.kind() != std::io::ErrorKind::NotFound => Err(e.into()), _ => Ok(()) }; }
        if let Some(folder) = self.path.parent() { fs::create_dir_all(folder)?; }
        Ok(fs::write(&self.path, format!("[Desktop Entry]\nType=Application\nName={}\n{}\nTerminal=false\n", self.name, self.command()))?)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn folder(name: &str) -> PathBuf { let f = env::temp_dir().join(format!("crow-{name}-{}", crow_core::Guid::new())); fs::create_dir_all(&f).unwrap(); f }

    #[test]
    fn startup_is_a_file_that_the_desktop_can_turn_off() {
        let folder = folder("démarrage");
        let mut startup = Startup::at(&folder.join("autostart").to_string_lossy(), "CROW essai");
        startup.program = r#"/opt/mon $dossier/100%/cr"ow"#.into();
        assert!(!startup.enabled());
        startup.enable(true).unwrap();
        let file = folder.join("autostart/crow-essai.desktop");
        let written = fs::read_to_string(&file).unwrap();
        assert!(written.contains(r#"Exec="/opt/mon \\$dossier/100%%/cr\\"ow" --startup"#), "{written}");
        assert!(startup.enabled());
        fs::write(&file, written + "X-GNOME-Autostart-enabled=false\n").unwrap();
        assert!(!startup.enabled(), "désactivé dans les réglages du bureau");
        startup.enable(true).unwrap();
        assert!(startup.enabled());
        startup.enable(false).unwrap();
        startup.enable(false).unwrap();
        assert!(!startup.enabled());
        fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn the_trash_keeps_the_file_and_where_it_came_from() {
        let folder = folder("corbeille");
        let (path, trash) = (folder.join("été 1.crow"), folder.join("Trash"));
        for text in ["un", "deux"] { fs::write(&path, text).unwrap(); throw(&path, &trash).unwrap(); assert!(!path.exists()); }
        assert_eq!(["été 1.crow", "été 1.2.crow"].map(|n| fs::read_to_string(trash.join("files").join(n)).unwrap()), ["un", "deux"]);
        let note = fs::read_to_string(trash.join("info/été 1.2.crow.trashinfo")).unwrap();
        let lines: Vec<&str> = note.lines().collect();
        assert!(lines[0] == "[Trash Info]" && lines[1].ends_with("/%C3%A9t%C3%A9%201.crow") && lines[2].len() == "DeletionDate=2026-01-01T00:00:00".len(), "{note}");
        fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn an_address_gives_back_its_path() {
        let path = Path::new("/home/a b/été #1%.png");
        assert_eq!(uri_of(path), "file:///home/a%20b/%C3%A9t%C3%A9%20%231%25.png");
        assert_eq!(path_of(&uri_of(path)).as_deref(), Some(path));
        assert_eq!(path_of("file://machine/tmp/a.png").as_deref(), Some(Path::new("/tmp/a.png")));
        assert_eq!((path_of("https://exemple.fr/a"), path_of("file:///a%2")), (None, None));
    }

    #[test]
    fn folders_have_the_name_the_desktop_gives_them() {
        let all = "# commentaire\nXDG_PICTURES_DIR=\"$HOME/Images\"\nXDG_VIDEOS_DIR=\"/données/Vidéos\"\nXDG_MUSIC_DIR=\"relatif\"\n";
        let of = |name| folder_in(all, name, Path::new("/home/moi"));
        assert_eq!([of("XDG_PICTURES_DIR"), of("XDG_VIDEOS_DIR")], [Some("/home/moi/Images".into()), Some("/données/Vidéos".into())]);
        assert_eq!((of("XDG_MUSIC_DIR"), of("XDG_ABSENT_DIR")), (None, None));
    }

    #[test]
    fn an_app_image_is_found_only_if_crow_comes_from_it() {
        let (image, inside) = (env::current_exe().unwrap(), Path::new("/tmp/.mount_CROWab12/usr/lib/crow/crow"));
        let of = |image: &Path, mounted: Option<&str>, program: &str| image_of(Some(image.into()), mounted.map(Into::into), Path::new(program));
        assert_eq!(of(&image, Some("/tmp/.mount_CROWab12"), inside.to_str().unwrap()).as_ref(), Some(&image));
        assert_eq!(of(&image, Some("/lien/.mount_CROWab12/"), inside.to_str().unwrap()).as_ref(), Some(&image), "dossier provisoire atteint par un lien");
        for mounted in [Some("/tmp/.mount_codeXY34"), Some("/"), None] { assert_eq!(of(&image, mounted, "/usr/lib/crow/crow"), None); }
        assert_eq!(of(Path::new("/absente.AppImage"), Some("/tmp/.mount_CROWab12"), inside.to_str().unwrap()), None);
    }

    #[test]
    fn the_local_clock_follows_daylight_saving() {
        let (winter, summer) = (local_offset(1_735_689_600), local_offset(1_751_328_000)); // 1er janvier et 1er juillet 2025
        assert!(winter.abs() <= 14 * 60 && summer.abs() <= 14 * 60 && (summer - winter).abs() <= 60, "{winter} {summer}");
    }
}
