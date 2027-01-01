//! Glisse un fichier vers une autre application, par le protocole XDND.
use super::{clipboard, x11::{X, done}};
use crate::names::TEST;
use crow_core::log;
use std::{path::Path, time::{Duration, Instant}};
use x11rb::{CURRENT_TIME, NONE, connection::Connection, protocol::{Event, xproto::*}, wrapper::ConnectionExt as _};

const PATIENCE: Duration = Duration::from_secs(1);
const READING: Duration = Duration::from_secs(10);

/// Jusqu'au dépôt : le fil d'interface attend. Faux si rien n'a pris le fichier.
pub fn file(_window: isize, path: &Path) -> bool {
    if let Some(t) = &*TEST { return std::fs::write(t.join("glisser.txt"), path.to_string_lossy().as_bytes()).is_ok(); } // la souris est celle de l'utilisateur
    give(path).unwrap_or_else(|| { log::info("Glisser refusé par le bureau"); false })
}

fn give(path: &Path) -> Option<bool> {
    let x = X::open()?; // à elle : ses messages ne se mêlent à aucun autre
    let source = clipboard::hidden(&x)?;
    let [selection, aware, enter, position, status, leave, drop, finished, copy] = ["XdndSelection", "XdndAware", "XdndEnter", "XdndPosition", "XdndStatus", "XdndLeave", "XdndDrop", "XdndFinished", "XdndActionCopy"].map(|n| x.atom(n));
    let uris = clipboard::dropped(&[path]);
    let held = |p: &QueryPointerReply| p.mask.intersects(KeyButMask::BUTTON1 | KeyButMask::BUTTON3);
    if !held(&x.pointer()?) || !done(x.c.set_selection_owner(source, selection, CURRENT_TIME)) { return Some(false); } // relâché pendant la lecture du fichier : il tomberait n'importe où
    let tell = |to: Window, kind, data: [u32; 4]| to != NONE && done(x.c.send_event(false, to, EventMask::NO_EVENT, ClientMessageEvent::new(32, to, kind, [source, data[0], data[1], data[2], data[3]])));
    let mut version = 0;
    let (mut over, mut at, mut taken, mut asked, mut released, mut dropped) = (NONE, (0, 0), false, None::<Instant>, None::<Instant>, None::<Instant>);
    loop {
        while let Ok(Some(event)) = x.c.poll_for_event() {
            match event {
                Event::SelectionRequest(r) => {
                    let property = if r.property == NONE { r.target } else { r.property };
                    let given = if r.target == x.atoms.URIS { done(x.c.change_property8(PropMode::REPLACE, r.requestor, property, r.target, &uris)) } else { r.target == x.atoms.TARGETS && done(x.c.change_property32(PropMode::REPLACE, r.requestor, property, AtomEnum::ATOM, &[x.atoms.URIS])) };
                    done(x.c.send_event(false, r.requestor, EventMask::NO_EVENT, SelectionNotifyEvent { response_type: SELECTION_NOTIFY_EVENT, sequence: 0, time: r.time, requestor: r.requestor, selection: r.selection, target: r.target, property: if given { property } else { NONE } }));
                }
                Event::ClientMessage(m) if m.type_ == status && m.data.as_data32()[0] == over => { taken = m.data.as_data32()[1] & 1 != 0; asked = None; }
                Event::ClientMessage(m) if m.type_ == finished && dropped.is_some() => return Some(version < 5 || m.data.as_data32()[1] & 1 != 0), // avant la version 5, rien ne dit un refus
                _ => {}
            }
        }
        let p = x.pointer()?;
        if let Some(since) = dropped { if since.elapsed() > READING { return Some(true); } } // elle a le fichier, sans le dire
        else if escaped(&x) { tell(over, leave, [0; 4]); return Some(false); }
        else if !held(&p) {
            let since = *released.get_or_insert_with(Instant::now);
            if over == NONE || asked.is_none() && !taken || since.elapsed() > PATIENCE { tell(over, leave, [0; 4]); return Some(false); }
            if asked.is_none() { tell(over, drop, [0, CURRENT_TIME, 0, 0]); dropped = Some(Instant::now()); }
        } else {
            let now = under(&x, aware);
            if now != over { tell(over, leave, [0; 4]); over = now; (at, taken, asked) = ((0, 0), false, None); version = x.values(over, aware).first().map_or(0, |v| (*v).min(5)); tell(over, enter, [version << 24, x.atoms.URIS, 0, 0]); }
            if over != NONE && asked.is_none() && at != (p.root_x, p.root_y) { at = (p.root_x, p.root_y); asked = Some(Instant::now()); tell(over, position, [0, (at.0 as u32) << 16 | at.1 as u16 as u32, CURRENT_TIME, copy]); } // une place à la fois, après sa réponse
        }
        std::thread::sleep(Duration::from_millis(8));
    }
}

/// Fenêtre qui accepte un dépôt sous la souris. Celles de CROW attendent la fin de ce geste : elles ne répondraient pas.
fn under(x: &X, aware: Atom) -> Window {
    let mut w = x.root;
    while let Some(p) = x.c.query_pointer(w).ok().and_then(|p| p.reply().ok()).filter(|p| p.child != NONE) {
        w = p.child;
        if !x.values(w, aware).is_empty() { return if x.process_of(w) == std::process::id() { NONE } else { w }; }
    }
    NONE
}

fn escaped(x: &X) -> bool { x.c.query_keymap().ok().and_then(|k| k.reply().ok()).is_some_and(|k| k.keys[1] & 2 != 0) } // touche 9, la même sur tous les claviers
