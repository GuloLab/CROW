//! Une seule instance par utilisateur : la seconde transmet sa demande à la première, puis s'arrête.
use super::shell;
use crate::names;
use crow_core::log;
use std::{fs::{File, Permissions}, io::{Read, Write}, os::unix::{fs::{DirBuilderExt, PermissionsExt}, net::{UnixListener, UnixStream}}, path::PathBuf, time::{Duration, Instant}};

const MAX_MESSAGE: u64 = 32767 * 3;
const PATIENCE: Duration = Duration::from_secs(3);
const TURN: Duration = Duration::from_secs(10); // la première instance peut encore démarrer

/// Dans le dossier des captures, celui que deux instances ne doivent pas partager. Il n'est ouvert qu'à l'utilisateur.
fn at(name: &str) -> PathBuf {
    let folder = names::TEST.clone().unwrap_or_else(|| shell::data_folder().join(names::FOLDER));
    let _ = std::fs::DirBuilder::new().recursive(true).mode(0o700).create(&folder);
    folder.join(name.rsplit('\\').next().unwrap_or(name))
}

/// Signal partagé entre les instances. Le système rend ce fichier à la fin du programme, même brutale.
pub struct Event { name: String, _alone: Option<File> }

impl Event {
    /// Son existence désigne l'instance active. Rend aussi vrai s'il vient d'être créé.
    pub fn new(name: &str) -> Option<(Event, bool)> {
        let file = File::options().create(true).append(true).open(at(&format!("{name}.lock"))).inspect_err(|e| log::error("Instance unique", e)).ok()?;
        let first = file.try_lock().is_ok();
        Some((Event { name: name.into(), _alone: first.then_some(file) }, first))
    }
    pub fn set(&self) { send(&self.name, "1"); }
    /// Appelle la fonction à chaque signal, sur un fil réservé.
    pub fn listen(self, mut heard: impl FnMut() + Send + 'static) {
        let name = self.name.clone();
        std::thread::spawn(move || { let _kept = self; receive(&name, |_| heard()); });
    }
}

/// Le bureau laisse passer devant une fenêtre que l'utilisateur vient de demander.
pub fn let_others_lead() {}
pub fn session() -> u32 { 0 }

/// Transmet un chemin ou un ordre à l'instance active.
pub fn send(name: &str, message: &str) {
    let (path, start) = (at(name), Instant::now());
    let sent = loop {
        match UnixStream::connect(&path) {
            Err(_) if start.elapsed() < TURN => std::thread::sleep(Duration::from_millis(50)),
            other => break other.and_then(|mut s| s.write_all(message.as_bytes())),
        }
    };
    if let Err(e) = sent { log::error("Demande non transmise", &e); }
}

/// Reçoit les demandes des autres instances, l'une après l'autre, sur un fil réservé.
pub fn listen(name: &str, open: impl Fn(String) + Send + 'static) {
    let name = name.to_owned();
    std::thread::spawn(move || receive(&name, |text| if !text.is_empty() { open(text); }));
}

fn receive(name: &str, mut heard: impl FnMut(String)) {
    let path = at(name);
    let _ = std::fs::remove_file(&path); // reste d'une instance tuée : celle-ci est la seule
    let server = match UnixListener::bind(&path).and_then(|s| { std::fs::set_permissions(&path, Permissions::from_mode(0o600))?; Ok(s) }) { Ok(s) => s, Err(e) => { log::error("Réception des demandes", &e); return; } };
    for client in server.incoming() {
        let mut bytes = vec![];
        // Un client muet ne doit pas bloquer les suivants.
        match client.and_then(|c| { c.set_read_timeout(Some(PATIENCE))?; c.take(MAX_MESSAGE).read_to_end(&mut bytes) }) {
            Ok(_) => heard(String::from_utf8_lossy(&bytes).into_owned()),
            Err(e) => { log::error("Réception d'une demande", &e); std::thread::sleep(Duration::from_millis(100)); }
        }
    }
}

/// Un programme Linux écrit déjà dans le terminal d'où il est lancé.
pub fn attach_console() {}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::mpsc;

    #[test]
    fn a_second_instance_speaks_to_the_first() {
        let name = format!("essai-{}", crow_core::Guid::new());
        let (first, alone) = Event::new(&name).unwrap();
        let (second, again) = Event::new(&name).unwrap();
        assert!(alone && !again);
        let (say, heard) = mpsc::channel();
        let told = say.clone();
        first.listen(move || { let _ = told.send("signal".to_owned()); });
        second.set();
        assert_eq!(heard.recv_timeout(PATIENCE).unwrap(), "signal");
        let open = format!("{name}.Open");
        listen(&open, move |text| { let _ = say.send(text); });
        send(&open, "/tmp/à ouvrir.crow");
        assert_eq!(heard.recv_timeout(PATIENCE).unwrap(), "/tmp/à ouvrir.crow");
        assert_eq!(std::fs::metadata(at(&open)).unwrap().permissions().mode() & 0o777, 0o600);
        for file in [name.clone(), format!("{name}.lock"), open] { std::fs::remove_file(at(&file)).unwrap(); }
    }
}
