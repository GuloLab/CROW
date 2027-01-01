use std::{path::PathBuf, sync::atomic::{AtomicU32, Ordering}};

/// Dossier provisoire, effacé à la fin de l'essai.
pub struct Folder(pub PathBuf);
impl Folder {
    pub fn new() -> Folder {
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let path = std::env::temp_dir().join(format!("crow-media-{}-{}", std::process::id(), NEXT.fetch_add(1, Ordering::Relaxed)));
        std::fs::create_dir_all(&path).unwrap();
        Folder(path)
    }
    pub fn at(&self, name: &str) -> PathBuf { self.0.join(name) }
    pub fn names(&self) -> Vec<String> {
        let mut all: Vec<_> = std::fs::read_dir(&self.0).unwrap().map(|e| e.unwrap().file_name().into_string().unwrap()).collect();
        all.sort();
        all
    }
}
impl Drop for Folder { fn drop(&mut self) { let _ = std::fs::remove_dir_all(&self.0); } }
