//! Suit les fichiers d'un dossier, par inotify.
use std::{ffi::{CString, c_char, c_int}, fs::File, io::Read, os::{fd::{AsRawFd, FromRawFd, RawFd}, unix::{ffi::OsStrExt, net::UnixStream}}, path::Path};

unsafe extern "C" {
    fn inotify_init1(flags: c_int) -> c_int;
    fn inotify_add_watch(from: c_int, path: *const c_char, mask: u32) -> c_int;
    fn poll(all: *mut Ready, count: std::ffi::c_ulong, milliseconds: c_int) -> c_int;
}
#[repr(C)]
struct Ready { from: RawFd, wanted: i16, got: i16 }

const CLOSE_ON_EXEC: c_int = 0o2000000;
const CHANGED: u32 = 0x8 | 0x40 | 0x80 | 0x100 | 0x200; // écrit puis fermé, sorti, entré, créé, supprimé
const LOST: u32 = 0x4000;

/// Lâché, il ne suit plus rien.
pub struct Watch(#[expect(dead_code, reason = "sa fermeture arrête le fil")] UnixStream);

impl Watch {
    /// `heard` : appelée sur un autre fil avec le nom d'un fichier touché ; vide si le système a perdu le compte. `None` si le dossier n'existe pas.
    pub fn new(folder: &Path, heard: impl Fn(&str) + Send + 'static) -> Option<Watch> {
        if !folder.is_dir() { return None; }
        let name = CString::new(folder.as_os_str().as_bytes()).ok()?;
        let mut said = unsafe {
            let from = inotify_init1(CLOSE_ON_EXEC);
            if from < 0 { return None; }
            File::from_raw_fd(from)
        };
        if unsafe { inotify_add_watch(said.as_raw_fd(), name.as_ptr(), CHANGED) } < 0 { return None; }
        let (mine, other) = UnixStream::pair().ok()?;
        std::thread::Builder::new().name("CROW dossier".into()).spawn(move || {
            let mut buffer = [0; 16384];
            loop {
                let mut ready = [said.as_raw_fd(), other.as_raw_fd()].map(|from| Ready { from, wanted: 1, got: 0 });
                if unsafe { poll(ready.as_mut_ptr(), 2, -1) } < 0 && std::io::Error::last_os_error().kind() != std::io::ErrorKind::Interrupted || ready[1].got != 0 { return; }
                if ready[0].got == 0 { continue; }
                let Ok(size) = said.read(&mut buffer) else { return };
                for name in names(&buffer[..size]) { heard(&name); }
            }
        }).ok()?;
        Some(Watch(mine))
    }
}

/// Noms d'une suite de `inotify_event`.
fn names(mut bytes: &[u8]) -> Vec<String> {
    let mut found = vec![];
    while let Some((head, rest)) = bytes.split_at_checked(16) {
        let number = |at: usize| u32::from_le_bytes([head[at], head[at + 1], head[at + 2], head[at + 3]]);
        let Some((name, next)) = rest.split_at_checked(number(12) as usize) else { break };
        let name = String::from_utf8_lossy(&name[..name.iter().position(|b| *b == 0).unwrap_or(name.len())]).into_owned();
        if !name.is_empty() || number(4) & LOST != 0 { found.push(name); }
        bytes = next;
    }
    found
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{fs, sync::mpsc::channel, time::Duration};

    #[test]
    fn a_followed_folder_names_what_changes_until_it_is_dropped() {
        let folder = std::env::temp_dir().join(format!("crow-suivi-{}", std::process::id()));
        fs::create_dir_all(&folder).unwrap();
        let (say, heard) = channel();
        let watch = Watch::new(&folder, move |name| { let _ = say.send(name.to_string()); }).unwrap();
        fs::write(folder.join("été.crow"), [1]).unwrap();
        fs::rename(folder.join("été.crow"), folder.join("b.crow")).unwrap();
        let mut seen = vec![];
        while !seen.contains(&"b.crow".to_string()) { seen.push(heard.recv_timeout(Duration::from_secs(5)).unwrap()); }
        assert!(seen.contains(&"été.crow".to_string()), "{seen:?}");
        drop(watch);
        while heard.recv_timeout(Duration::from_secs(5)).is_ok() {}
        assert!(heard.recv().is_err(), "le fil s'est arrêté");
        fs::remove_dir_all(&folder).unwrap();
        assert!(Watch::new(&folder, |_| {}).is_none());
    }
}
