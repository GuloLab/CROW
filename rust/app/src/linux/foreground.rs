//! Premier plan et clavier.
use super::{fake, snapshot, surface::{self, lock, ratio, scaled}, x11::{X, done, x}};
use crate::names::TEST;
use crow_core::PixelRect;
use slint::winit_030::winit::event::{ElementState, WindowEvent};
use std::{collections::HashSet, sync::Mutex, time::{Duration, Instant}};
use x11rb::{CURRENT_TIME, NONE, protocol::{xproto::*, xtest::ConnectionExt as _}};

static QUIET: Mutex<Option<HashSet<isize>>> = Mutex::new(None); // ne prennent jamais le clavier
static BLOCKED: Mutex<Option<HashSet<isize>>> = Mutex::new(None); // attendent la réponse à une question
static HIDDEN: Mutex<Option<Instant>> = Mutex::new(None);

fn focus(x: &X) -> Window { x.c.get_input_focus().ok().and_then(|f| f.reply().ok()).map_or(NONE, |f| f.focus) }

/// Une barre de CROW prend le clavier sans que le gestionnaire de fenêtres le sache.
pub fn current() -> isize {
    let Some(x) = x() else { return 0 };
    let now = focus(x);
    if now > 1 && x.is_free(now) && x.process_of(now) == std::process::id() { return now as isize; }
    if x.has_manager() { x.values(x.root, x.atoms._NET_ACTIVE_WINDOW).first().map_or(0, |w| *w as isize) } else if now > 1 { now as isize } else { 0 }
}

pub fn give(window: isize) {
    let (Some(x), id) = (x(), window as Window) else { return };
    if id == NONE { return; }
    if !x.is_free(id) && !x.ask(id, x.atoms._NET_ACTIVE_WINDOW, [2, 0, 0, 0, 0]) { done(x.c.configure_window(id, &ConfigureWindowAux::new().stack_mode(StackMode::ABOVE))); } // 2 : demande de l'utilisateur
    done(x.c.set_input_focus(InputFocus::PARENT, id, CURRENT_TIME)); // le gestionnaire de fenêtres croit peut-être que cette fenêtre l'a encore
}

/// Met une fenêtre de CROW au premier plan, clavier compris. Faux si le bureau refuse ; d'une fenêtre ordinaire, il ne répond pas.
pub fn take(window: isize) -> bool { give(window); x().is_some_and(|x| !x.is_free(window as Window) || focus(x) == window as Window) }

/// Une fenêtre posée par-dessus tout. `quiet` : elle ne prend jamais le clavier, même cliquée. `cross` : le curseur du sélecteur.
pub fn overlay(window: isize, quiet: bool, cross: bool) {
    if quiet { lock(&QUIET).get_or_insert_default().insert(window); }
    if cross && super::pointer::give_cross(window).is_none() { crow_core::log::info("Croix du sélecteur refusée par le bureau"); }
}

/// À appeler pour chaque événement d'une fenêtre. Vrai s'il ne doit pas lui parvenir : elle attend la réponse à une question.
pub fn heard(window: isize, event: &WindowEvent) -> bool {
    super::titlebar::heard(window, event);
    if lock(&BLOCKED).as_ref().is_some_and(|b| b.contains(&window)) { return matches!(event, WindowEvent::KeyboardInput { .. } | WindowEvent::MouseInput { .. } | WindowEvent::MouseWheel { .. } | WindowEvent::CursorMoved { .. } | WindowEvent::CloseRequested); }
    // Hors du gestionnaire de fenêtres, personne ne lui donnerait le clavier.
    if matches!(event, WindowEvent::MouseInput { state: ElementState::Pressed, .. }) && !lock(&QUIET).as_ref().is_some_and(|q| q.contains(&window)) && let Some(x) = x() && x.is_free(window as Window) && focus(x) != window as Window { give(window); }
    false
}

/// Une question appartient à sa fenêtre : elle reste devant, et la fenêtre attend la réponse.
pub fn own(dialog: isize, owner: isize) {
    if let Some(r) = surface::frame(owner) { surface::center(dialog, r); }
    lock(&BLOCKED).get_or_insert_default().insert(owner);
    let Some(x) = x() else { return };
    x.set(dialog as Window, AtomEnum::WM_TRANSIENT_FOR.into(), AtomEnum::WINDOW, &[owner as Window]);
    x.ask(dialog as Window, x.atoms._NET_WM_STATE, [1, x.atoms._NET_WM_STATE_MODAL, 0, 1, 0]);
}
pub fn free(owner: isize) { if let Some(b) = &mut *lock(&BLOCKED) { b.remove(&owner); } give(owner); }
/// Faux pour une fenêtre qui attend la réponse à une question.
pub fn is_enabled(window: isize) -> bool { !lock(&BLOCKED).as_ref().is_some_and(|b| b.contains(&window)) }

/// Retire des fenêtres de l'écran. Le bureau donne lui-même le clavier à la suivante.
pub fn hide(windows: &[isize], _leave: bool) {
    for w in windows { surface::cloak(*w, true); }
    if !windows.is_empty() { *lock(&HIDDEN) = Some(Instant::now()); }
}
pub fn show(windows: &[isize]) { for w in windows { surface::cloak(*w, false); } }

/// Attend que les fenêtres retirées ne se voient plus.
// ponytail: durée fixe, celle des fondus de GNOME et de KDE ; aucun signal ne dit que l'écran est redessiné.
pub(super) fn settle() { if let Some(since) = lock(&HIDDEN).take() { std::thread::sleep(Duration::from_millis(250).saturating_sub(since.elapsed())); } }

/// Si cette fenêtre a le clavier, le rend à la fenêtre ordinaire la plus haute.
pub fn leave(window: isize) {
    let Some(x) = x().filter(|_| current() == window) else { return };
    let next = snapshot::take().into_iter().find(|w| w.handle != window && !x.values(w.handle as Window, x.atoms._NET_WM_STATE).contains(&x.atoms._NET_WM_STATE_ABOVE) && !x.values(w.handle as Window, x.atoms._NET_WM_WINDOW_TYPE).contains(&x.atoms._NET_WM_WINDOW_TYPE_DOCK));
    if let Some(next) = next { give(next.handle); }
}

/// Sans effet sous Wayland.
pub fn set_mouse(px: i32, py: i32) {
    if TEST.is_some() { fake::set_mouse(px, py); return; }
    let r = scaled(PixelRect::new(px, py, 0, 0), 1.0 / ratio());
    if let Some(x) = x() { done(x.c.warp_pointer(NONE, x.root, 0, 0, 0, 0, r.x as i16, r.y as i16)); }
}
/// Crans de molette vers le bas, à l'endroit du pointeur.
pub fn wheel(notches: i32) {
    if TEST.is_some() { fake::wheel(notches); return; }
    let Some(x) = x() else { return };
    for _ in 0..notches.abs() { for kind in [BUTTON_PRESS_EVENT, BUTTON_RELEASE_EVENT] { done(x.c.xtest_fake_input(kind, if notches > 0 { 5 } else { 4 }, CURRENT_TIME, NONE, 0, 0, 0)); } }
}
