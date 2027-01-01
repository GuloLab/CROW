//! Barre de titre : celle du bureau, avec ses boutons et ses gestes. Il ne reste ici que la taille de la fenêtre.
use super::{snapshot, surface::{ratio, scaled}, x11::{done, x}};
use crow_core::PixelRect;
use slint::winit_030::winit::event::WindowEvent;
use std::{cell::{Cell, RefCell}, rc::Rc};
use x11rb::protocol::xproto::*;

/// Le bureau dessine déjà le nom et les trois boutons.
pub const FRAMED: bool = true;

pub enum Said {
    #[expect(dead_code, reason = "le bureau dessine les boutons")]
    Button(i32, bool),
    Moving(bool),
}

pub struct Titlebar { pub clickable: Cell<(f64, f64)>, pub least: Least, window: isize, height: Cell<i32>, before: Cell<Option<PixelRect>>, heard: Box<dyn Fn(Said)> }

thread_local!(static BARS: RefCell<Vec<Rc<Titlebar>>> = const { RefCell::new(vec![]) });
fn bar(window: isize) -> Option<Rc<Titlebar>> { BARS.with_borrow(|b| b.iter().find(|b| b.window == window).cloned()) }

impl Titlebar {
    pub fn attach(window: isize, least: (f64, f64), heard: impl Fn(Said) + 'static) -> Rc<Titlebar> {
        let bar = Rc::new(Titlebar { clickable: Cell::default(), least: Least(window), window, height: Cell::new(inside(window)), before: Cell::new(None), heard: Box::new(heard) });
        bar.least.set(least);
        BARS.with_borrow_mut(|b| { b.retain(|b| b.window != window); b.push(bar.clone()); });
        bar
    }
}

/// Une hauteur que CROW n'a pas demandée est un geste de l'utilisateur, qui vient de finir : le bureau n'annonce pas son début.
pub(super) fn heard(window: isize, event: &WindowEvent) {
    match event {
        WindowEvent::Destroyed => BARS.with_borrow_mut(|b| b.retain(|b| b.window != window)),
        WindowEvent::Resized(size) => if let Some(b) = bar(window) && b.height.replace(size.height as i32) != size.height as i32 && is_free(window) {
            b.before.set(Some(PixelRect::default()));
            (b.heard)(Said::Moving(true));
            b.before.set(None);
            (b.heard)(Said::Moving(false));
        },
        _ => {}
    }
}

/// Plus petite taille, en unités d'affichage.
pub struct Least(isize);
impl Least {
    pub fn set(&self, least: (f64, f64)) {
        let (Some(x), window, scale) = (x(), self.0 as Window, super::screens::scale()) else { return };
        let mut hints = x.values(window, AtomEnum::WM_NORMAL_HINTS.into());
        hints.resize(18, 0);
        hints[0] |= 16; // PMinSize
        (hints[5], hints[6]) = ((least.0 * scale).round().max(1.0) as u32, (least.1 * scale).round().max(1.0) as u32);
        x.set(window, AtomEnum::WM_NORMAL_HINTS.into(), AtomEnum::WM_SIZE_HINTS, &hints);
    }
}

/// Place de la fenêtre, bordure comprise.
pub fn place(window: isize) -> Option<PixelRect> { bar(window).and_then(|b| b.before.get()).or_else(|| snapshot::bounds(window)) }
/// Hauteur de son contenu.
pub fn inside(window: isize) -> i32 { x().and_then(|x| x.rect(window as Window)).map_or(0, |r| scaled(r.0, ratio()).height) }
pub fn put(window: isize, r: PixelRect) {
    let (Some(x), id) = (x(), window as Window) else { return };
    let (Some((inner, _)), Some(outer)) = (x.rect(id), snapshot::place(x, id)) else { return };
    let r = scaled(r, 1.0 / ratio());
    let (width, height) = ((r.width - outer.width + inner.width).max(1), (r.height - outer.height + inner.height).max(1));
    if let Some(b) = bar(window) { b.height.set(height); }
    done(x.c.configure_window(id, &ConfigureWindowAux::new().x(r.x).y(r.y).width(width as u32).height(height as u32)));
}
/// Ni agrandie, ni réduite : sa taille est celle de CROW ou de l'utilisateur.
pub fn is_free(window: isize) -> bool {
    x().is_some_and(|x| { let states = x.values(window as Window, x.atoms._NET_WM_STATE); !states.contains(&x.atoms._NET_WM_STATE_MAXIMIZED_VERT) && !states.contains(&x.atoms._NET_WM_STATE_HIDDEN) && !states.contains(&x.atoms._NET_WM_STATE_FULLSCREEN) })
}
