//! Copie d'une image aplatie, d'un fichier ou d'un texte, pour toute application. X11 ne garde rien lui-même : CROW tient ce qu'il a copié, et le donne quand une application le demande.
use super::{shell, surface::lock, x11::{X, done}};
use crate::names::TEST;
use crow_core::{Bitmap, document::MAX_SIDE, log, picture_import};
use std::{path::{Path, PathBuf}, sync::{LazyLock, Mutex}, time::{Duration, Instant}};
use x11rb::{CURRENT_TIME, NONE, connection::Connection, protocol::{Event, xproto::*}, wrapper::ConnectionExt as _};

const PART: usize = 1 << 18; // au-delà, par morceaux : le serveur limite la taille d'un envoi
const PATIENCE: Duration = Duration::from_secs(3);

/// Seul Windows attend une image sans compression.
pub fn dib(_image: &Bitmap) -> Vec<u8> { vec![] }

/// Faux si le bureau refuse.
pub fn image(png: &[u8], _dib: &[u8]) -> bool { put("png", png, |a| vec![a.PNG]) }

/// Texte lu dans une image.
pub fn words(text: &str) -> bool { put("txt", text.as_bytes(), |a| vec![a.UTF8_STRING, a.PLAIN, a.TEXT]) }

/// Le fichier lui-même, à coller dans un dossier, un message ou une conversation.
pub fn file(path: &Path) -> bool { put("drop", &dropped(&[path]), |a| vec![a.URIS, a.GNOME_FILES]) }

/// Liste de fichiers, telle que les bureaux la donnent.
pub fn dropped(paths: &[&Path]) -> Vec<u8> { paths.iter().map(|p| shell::uri_of(p) + "\r\n").collect::<String>().into_bytes() }

/// Ce que CROW a copié, sous tous ces noms.
struct Kept { kinds: Vec<Atom>, bytes: Vec<u8> }
struct Holder { x: X, window: Window, kept: Mutex<Option<Kept>> }

static HOLDER: LazyLock<Option<Holder>> = LazyLock::new(|| {
    let x = X::open()?;
    let window = hidden(&x)?;
    std::thread::spawn(|| if let Some(h) = &*HOLDER { h.serve(); });
    Some(Holder { x, window, kept: Mutex::new(None) })
});

pub(super) fn hidden(x: &X) -> Option<Window> {
    let window = x.c.generate_id().ok()?;
    done(x.c.create_window(0, window, x.root, 0, 0, 1, 1, 0, WindowClass::INPUT_ONLY, 0, &CreateWindowAux::new().event_mask(EventMask::PROPERTY_CHANGE))).then_some(window)
}

/// Une application collerait encore ce que CROW a copié : s'arrêter le lui retirerait.
pub fn holds() -> bool { HOLDER.as_ref().is_some_and(|h| lock(&h.kept).is_some()) }

/// Ce qu'un essai automatique copie va dans un fichier, comme sous Windows.
fn put(test: &str, bytes: &[u8], kinds: impl FnOnce(&super::x11::Atoms) -> Vec<Atom>) -> bool {
    if let Some(t) = &*TEST { return std::fs::write(t.join(format!("presse-papiers.{test}")), bytes).is_ok(); }
    let Some(h) = &*HOLDER else { log::info("Presse-papiers indisponible"); return false };
    *lock(&h.kept) = Some(Kept { kinds: kinds(&h.x.atoms), bytes: bytes.to_vec() });
    done(h.x.c.set_selection_owner(h.window, h.x.atoms.CLIPBOARD, CURRENT_TIME)) && h.owns()
}

impl Holder {
    fn owns(&self) -> bool { self.x.c.get_selection_owner(self.x.atoms.CLIPBOARD).ok().and_then(|o| o.reply().ok()).is_some_and(|o| o.owner == self.window) }

    fn serve(&self) {
        let mut sent: Vec<Sending> = vec![]; // en cours, par morceaux
        while let Ok(event) = self.x.c.wait_for_event() {
            match event {
                Event::SelectionClear(_) => { let mut kept = lock(&self.kept); if !self.owns() { *kept = None; } }
                Event::SelectionRequest(r) => {
                    let property = if r.property == NONE { r.target } else { r.property }; // ancienne façon de demander
                    let given = self.answer(&r, property, &mut sent);
                    done(self.x.c.send_event(false, r.requestor, EventMask::NO_EVENT, SelectionNotifyEvent { response_type: SELECTION_NOTIFY_EVENT, sequence: 0, time: r.time, requestor: r.requestor, selection: r.selection, target: r.target, property: if given { property } else { NONE } }));
                }
                Event::PropertyNotify(p) if p.state == Property::DELETE => if let Some(i) = sent.iter().position(|s| (s.to, s.property) == (p.window, p.atom)) {
                    let s = &mut sent[i];
                    let part = &s.bytes[s.at..(s.at + PART).min(s.bytes.len())];
                    s.at += part.len();
                    if !done(self.x.c.change_property8(PropMode::REPLACE, s.to, s.property, s.kind, part)) || part.is_empty() { sent.swap_remove(i); } // un morceau vide dit la fin
                },
                _ => {}
            }
        }
    }

    fn answer(&self, r: &SelectionRequestEvent, property: Atom, sent: &mut Vec<Sending>) -> bool {
        let (kept, a, c) = (lock(&self.kept), &self.x.atoms, &self.x.c);
        let Some(kept) = &*kept else { return false };
        if r.target == a.TARGETS { let all: Vec<Atom> = kept.kinds.iter().copied().chain([a.TARGETS]).collect(); return done(c.change_property32(PropMode::REPLACE, r.requestor, property, AtomEnum::ATOM, &all)); }
        if !kept.kinds.contains(&r.target) { return false; }
        let bytes = if r.target == a.GNOME_FILES { format!("copy\n{}", String::from_utf8_lossy(&kept.bytes).trim_end().replace("\r\n", "\n")).into_bytes() } else { kept.bytes.clone() };
        if bytes.len() <= PART { return done(c.change_property8(PropMode::REPLACE, r.requestor, property, r.target, &bytes)); }
        sent.retain(|s| (s.to, s.property) != (r.requestor, property));
        if !done(c.change_window_attributes(r.requestor, &ChangeWindowAttributesAux::new().event_mask(EventMask::PROPERTY_CHANGE))) { return false; }
        let started = done(c.change_property32(PropMode::REPLACE, r.requestor, property, a.INCR, &[bytes.len() as u32]));
        if started { sent.push(Sending { to: r.requestor, property, kind: r.target, bytes, at: 0 }); }
        started
    }
}
struct Sending { to: Window, property: Atom, kind: Atom, bytes: Vec<u8>, at: usize }

/// Ce que l'application qui a copié donne sous l'un de ces noms, le premier d'abord.
fn read(kinds: impl FnOnce(&super::x11::Atoms) -> Vec<Atom>) -> Option<Vec<u8>> {
    let x = X::open()?;
    let (window, a) = (hidden(&x)?, &x.atoms);
    let offered: Vec<Atom> = ask(&x, window, a.TARGETS)?.as_chunks::<4>().0.iter().map(|b| u32::from_le_bytes(*b)).collect();
    kinds(a).into_iter().filter(|k| offered.contains(k)).find_map(|k| ask(&x, window, k))
}

fn ask(x: &X, window: Window, kind: Atom) -> Option<Vec<u8>> {
    let (a, mut until) = (&x.atoms, Instant::now() + PATIENCE);
    let mut wait = |wanted: &dyn Fn(&Event) -> bool, more: bool| {
        if more { until = Instant::now() + PATIENCE; }
        loop { match x.c.poll_for_event().ok()? { Some(e) if wanted(&e) => return Some(e), Some(_) => {} None if Instant::now() > until => return None, None => std::thread::sleep(Duration::from_millis(1)) } }
    };
    done(x.c.convert_selection(window, a.CLIPBOARD, kind, a.CROW_CLIPBOARD, CURRENT_TIME));
    let Event::SelectionNotify(given) = wait(&|e| matches!(e, Event::SelectionNotify(_)), false)? else { return None };
    if given.property == NONE { return None; }
    let take = || x.c.get_property(true, window, a.CROW_CLIPBOARD, AtomEnum::ANY, 0, u32::MAX / 4).ok()?.reply().ok();
    let first = take()?;
    if first.type_ != a.INCR { return Some(first.value); }
    let mut all = vec![];
    loop { // par morceaux, jusqu'à un morceau vide
        wait(&|e| matches!(e, Event::PropertyNotify(p) if p.atom == a.CROW_CLIPBOARD && p.state == Property::NEW_VALUE), true)?;
        let part = take()?;
        if part.value.is_empty() && part.type_ != NONE { return Some(all); }
        all.extend(part.value);
        if all.len() > 1 << 30 { return None; }
    }
}

/// Image du presse-papiers.
pub fn read_image() -> std::io::Result<Option<Bitmap>> {
    let bytes = match &*TEST { Some(t) => std::fs::read(t.join("presse-papiers.png")).ok(), None => read(|a| vec![a.PNG, a.BMP]) };
    Ok(bytes.and_then(|b| picture_import::read(&b, MAX_SIDE).ok()))
}

/// Fichiers copiés dans un dossier.
pub fn read_files() -> std::io::Result<Vec<PathBuf>> {
    if TEST.is_some() { return Ok(vec![]); }
    Ok(read(|a| vec![a.URIS]).map(|b| String::from_utf8_lossy(&b).lines().filter_map(|l| shell::path_of(l.trim())).collect()).unwrap_or_default())
}
