//! Bus de session : ce que CROW demande au bureau. Sans réponse, il s'en passe.
use super::surface::lock;
use std::{sync::{Mutex, mpsc}, time::Duration};
use zbus::{Message, blocking::{Connection, MessageIterator, connection::Builder}, zvariant::DynamicType};

/// Un service présent répond tout de suite ; un service absent ne doit rien bloquer.
const PATIENCE: Duration = Duration::from_secs(3);

/// Connexion gardée, pour les demandes courtes.
pub fn session() -> zbus::Result<Connection> {
    static KEPT: Mutex<Option<Connection>> = Mutex::new(None);
    let mut kept = lock(&KEPT);
    if let Some(c) = kept.as_ref().filter(|c| !c.is_closed()) { return Ok(c.clone()); }
    Ok(kept.insert(Builder::session()?.method_timeout(PATIENCE).build()?).clone())
}

/// `service` : aussi le nom de l'interface.
pub fn call<B: zbus::export::serde::Serialize + DynamicType>(service: &str, path: &str, member: &str, body: &B) -> zbus::Result<Message> { session()?.call_method(Some(service), path, Some(service), member, body) }

/// Filmer sans toucher à rien ne laisse pas l'écran s'éteindre. Le bureau oublie la demande avec la connexion.
pub fn stay_awake() -> zbus::Result<Connection> {
    const SERVER: &str = "org.freedesktop.ScreenSaver";
    let own = Builder::session()?.method_timeout(PATIENCE).build()?;
    own.call_method(Some(SERVER), "/org/freedesktop/ScreenSaver", Some(SERVER), "Inhibit", &(crow_core::strings::APP_NAME, crow_core::strings::MODE_VIDEO))?;
    Ok(own)
}

/// Rend ce que trouve la fonction, sans l'attendre plus longtemps que cela.
pub fn within<T: Send + 'static>(time: Duration, work: impl FnOnce() -> T + Send + 'static) -> Option<T> {
    let (say, heard) = mpsc::channel();
    std::thread::spawn(move || { let _ = say.send(work()); });
    heard.recv_timeout(time).ok()
}

/// Appelle la fonction à chaque signal de ce nom, jusqu'à l'arrêt de CROW, sur un fil réservé. `ready` : une fois à l'écoute.
pub fn watch(rule: zbus::MatchRule<'static>, ready: impl FnOnce() + Send + 'static, mut heard: impl FnMut(Message) + Send + 'static) {
    std::thread::spawn(move || {
        let signals = session().and_then(|bus| MessageIterator::for_match_rule(rule, &bus, None));
        ready();
        match signals { Ok(all) => for m in all.flatten() { heard(m); }, Err(_) => crow_core::log::info("Signal du bureau non suivi") }
    });
}
