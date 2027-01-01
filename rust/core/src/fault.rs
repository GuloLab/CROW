use std::{fmt, io};

pub type Result<T> = std::result::Result<T, Fault>;

/// Pourquoi un fichier n'est pas lu. Le journal n'en reçoit que le genre : ni chemin, ni contenu.
#[derive(Debug)]
pub enum Fault {
    /// Écrit par une version plus récente de CROW : à distinguer d'un fichier abîmé.
    Newer,
    /// Contenu illisible ou incohérent.
    Damaged(&'static str),
    /// Fichier absent, ou tenu par un autre programme.
    Io(io::Error),
}

impl fmt::Display for Fault {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Fault::Newer => f.write_str("Version plus récente."),
            Fault::Damaged(why) => f.write_str(why),
            Fault::Io(e) => write!(f, "{:?}", e.kind()),
        }
    }
}
impl std::error::Error for Fault {}
impl From<io::Error> for Fault { fn from(e: io::Error) -> Self { Fault::Io(e) } }
