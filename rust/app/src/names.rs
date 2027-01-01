//! Noms par lesquels CROW se fait connaître du système. La version d'essai a les siens : elle vit à côté de la version C# sans toucher à ses captures ni à ses réglages (PLAN-RUST § 7).
use std::{path::PathBuf, sync::LazyLock};

/// Seuls les scripts d'`installer/` fabriquent le programme livré : tout le reste ne touche jamais aux vraies captures.
pub const TRIAL: bool = !cfg!(feature = "publie");

const fn pick(trial: &'static str, real: &'static str) -> &'static str { if TRIAL { trial } else { real } }

/// Dossier d'un essai automatique, à la place de ceux de l'utilisateur. Version d'essai seulement.
pub static TEST: LazyLock<Option<PathBuf>> = LazyLock::new(|| std::env::var_os("CROW_ESSAI").filter(|_| TRIAL).map(PathBuf::from));
/// Un essai ne parle qu'à lui-même.
fn mine(name: &str) -> String { match &*TEST { Some(_) => format!("{name}.Essai{}", std::env::var("CROW_ESSAI_NOM").unwrap_or_default()), None => name.into() } }

pub const FOLDER: &str = pick("CROW Rust", "CROW");
/// Signal qui ouvre la fenêtre de CROW ; son existence désigne l'instance active.
pub fn show() -> String { mine(pick(r"Local\CROWRust.ShowSettings", r"Local\CROW.ShowSettings")) }
/// Signal de l'installeur, qui remplace ou retire les fichiers.
pub fn quit() -> String { mine(pick(r"Local\CROWRust.Quit", r"Local\CROW.Quit")) }
/// Canal des projets ouverts depuis l'Explorateur.
pub fn open() -> String { format!("{}.{}", mine(pick("CROWRust.Open", "CROW.Open")), crate::windows::single::session()) }
/// Fenêtre que cherche le relais administrateur.
pub fn ears() -> String { mine(pick("CROW Rust raccourcis", crow_core::hotkey::relay::WINDOW)) }
/// Valeur du registre qui lance CROW avec la session.
pub const STARTUP: &str = pick("CROW Rust", "CROW");
