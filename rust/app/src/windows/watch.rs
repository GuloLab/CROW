//! Suit les fichiers d'un dossier, comme le fait l'Explorateur.
use crow_core::log;
use std::{path::Path, sync::Arc};
use windows::{Win32::{Foundation::*, Storage::FileSystem::*, System::{IO::*, Threading::*}}, core::{HSTRING, Owned, PCWSTR}};

/// Lâché, il ne suit plus rien.
pub struct Watch(Arc<Stop>);
struct Stop(Owned<HANDLE>);
unsafe impl Send for Stop {} // une poignée d'événement vaut pour tout le processus
unsafe impl Sync for Stop {}
impl Drop for Watch { fn drop(&mut self) { unsafe { let _ = SetEvent(*self.0.0); } } }

impl Watch {
    /// `heard` : appelée sur un autre fil avec le nom d'un fichier touché ; vide si Windows a perdu le compte. `None` si le dossier n'existe pas.
    pub fn new(folder: &Path, heard: impl Fn(&str) + Send + 'static) -> Option<Watch> {
        if !folder.is_dir() { return None; }
        let stop = Arc::new(Stop(unsafe { Owned::new(CreateEventW(None, true, false, PCWSTR::null()).ok()?) }));
        let (name, over) = (HSTRING::from(folder.as_os_str()), stop.clone());
        std::thread::Builder::new().name("CROW dossier".into()).spawn(move || if let Err(e) = follow(&name, &over, heard) { log::error("Suivi de l'historique", &e); }).ok()?;
        Some(Watch(stop))
    }
}

fn follow(folder: &HSTRING, stop: &Stop, heard: impl Fn(&str)) -> windows::core::Result<()> {
    unsafe {
        let folder = Owned::new(CreateFileW(folder, FILE_LIST_DIRECTORY.0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, None, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OVERLAPPED, None)?);
        let said = Owned::new(CreateEventW(None, false, false, PCWSTR::null())?);
        let mut buffer = vec![0u32; 4096]; // aligné comme ce que Windows y écrit
        loop {
            let (mut state, mut size) = (OVERLAPPED { hEvent: *said, ..Default::default() }, 0);
            ReadDirectoryChangesW(*folder, buffer.as_mut_ptr() as _, size_of_val(&buffer[..]) as u32, false, FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE, None, Some(&mut state), None)?;
            if WaitForMultipleObjects(&[*stop.0, *said], false, INFINITE) != WAIT_EVENT(1) {
                let _ = CancelIo(*folder);
                let _ = GetOverlappedResult(*folder, &state, &mut size, true); // Windows a fini d'écrire dans `buffer`
                return Ok(());
            }
            GetOverlappedResult(*folder, &state, &mut size, true)?;
            if size == 0 { heard(""); continue; } // trop de changements à la fois : tout est à relire
            let bytes = std::slice::from_raw_parts(buffer.as_ptr() as *const u8, size as usize);
            for name in names(bytes) { heard(&name); }
        }
    }
}

/// Noms d'une suite de FILE_NOTIFY_INFORMATION.
fn names(bytes: &[u8]) -> Vec<String> {
    let (mut at, mut found) = (0, vec![]);
    let number = |at: usize| bytes.get(at..at + 4).map_or(0, |b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]) as usize);
    loop {
        let Some(name) = bytes.get(at + 12..at + 12 + number(at + 8)) else { return found };
        found.push(String::from_utf16_lossy(&name.as_chunks::<2>().0.iter().map(|b| u16::from_le_bytes(*b)).collect::<Vec<_>>()));
        match number(at) { 0 => return found, next => at += next }
    }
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
        std::thread::sleep(Duration::from_millis(200));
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
