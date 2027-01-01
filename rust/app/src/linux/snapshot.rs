//! Fenêtres visibles à un instant donné, de la plus haute à la plus basse, d'après ce qu'en dit le gestionnaire de fenêtres.
use super::{is_wayland, screens, surface::{is_ours, ratio, scaled}, x11::{X, x}};
use crate::frozen::WindowInfo;
use crow_core::PixelRect;
use x11rb::{NONE, protocol::xproto::{MapState, Window}};

/// Vide sous Wayland : le bureau ne dit pas où elles sont.
pub fn take() -> Vec<WindowInfo> {
    let Some(x) = x().filter(|_| !is_wayland()) else { return vec![] };
    let a = &x.atoms;
    let here = x.values(x.root, a._NET_CURRENT_DESKTOP).first().copied().unwrap_or(0);
    x.values(x.root, a._NET_CLIENT_LIST_STACKING).into_iter().rev().filter(|w| {
        x.is_viewable(*w) && !is_ours(*w as isize) && !x.values(*w, a._NET_WM_STATE).contains(&a._NET_WM_STATE_HIDDEN) && !x.values(*w, a._NET_WM_WINDOW_TYPE).contains(&a._NET_WM_WINDOW_TYPE_DESKTOP)
            && x.values(*w, a._NET_WM_DESKTOP).first().is_none_or(|d| *d == here || *d == u32::MAX) // un autre bureau virtuel
    }).filter_map(|w| Some(WindowInfo { handle: w as isize, bounds: bounds(w as isize)?, protected: false })).collect()
}

/// Cadre visible : avec la barre de titre que le bureau dessine, sans l'ombre que l'application dessine.
pub fn bounds(window: isize) -> Option<PixelRect> { place(x()?, window as Window).map(|r| scaled(r, ratio())) }

/// Le même, en pixels des fenêtres.
pub(super) fn place(x: &X, window: Window) -> Option<PixelRect> {
    let (r, _) = x.rect(window)?;
    let edges = |property, sign: i32| match x.values(window, property)[..] { [l, o, t, b] => Some(PixelRect::from_edges(r.x + sign * l as i32, r.y + sign * t as i32, r.right() - sign * o as i32, r.bottom() - sign * b as i32)), _ => None };
    edges(x.atoms._GTK_FRAME_EXTENTS, 1).or_else(|| edges(x.atoms._NET_FRAME_EXTENTS, -1)).or(Some(r)).filter(|r| !r.is_empty())
}

/// Une session verrouillée se voit autrement : voir `Signal`.
pub fn desktop_is_shown() -> bool { true }

/// Fenêtre de premier niveau sous la souris.
pub(super) fn over(x: &X) -> Window { x.pointer().map_or(NONE, |p| p.child) }

/// Fenêtre cliquée, et ce qu'en dit le bureau.
pub(super) struct Clicked { pub window: Window, pub process: u32, pub menu: bool }
pub(super) fn clicked(x: &X) -> Option<Clicked> {
    let top = over(x);
    if top == NONE { return None; }
    let client = x.values(x.root, x.atoms._NET_CLIENT_LIST_STACKING).into_iter().find(|c| x.frame_of(*c) == top);
    let window = client.unwrap_or(top);
    Some(Clicked { window, process: x.process_of(window), menu: client.is_none() })
}

/// Ce que montre l'étape d'un guide : la fenêtre cliquée, avec celle d'où vient un menu ; sur le bureau ou l'une de ses barres, l'écran. `None` pour une fenêtre de CROW (CAP-20).
pub fn shown_at((px, py): (i32, i32)) -> Option<PixelRect> {
    let x = x().filter(|_| !is_wayland())?;
    let screen = screens::all().into_iter().find(|d| d.bounds.contains(px, py))?.bounds;
    let Some(c) = clicked(x) else { return Some(screen) };
    if c.process == std::process::id() { return None; }
    let kinds = x.values(c.window, x.atoms._NET_WM_WINDOW_TYPE);
    let Some(mut zone) = place(x, c.window).filter(|_| !kinds.contains(&x.atoms._NET_WM_WINDOW_TYPE_DESKTOP) && !kinds.contains(&x.atoms._NET_WM_WINDOW_TYPE_DOCK)) else { return Some(screen) };
    let active = x.values(x.root, x.atoms._NET_ACTIVE_WINDOW).first().copied().unwrap_or(NONE);
    if active != NONE && active != c.window && c.process != 0 && x.process_of(active) == c.process && x.attributes(active).is_some_and(|a| a.map_state == MapState::VIEWABLE) && let Some(from) = place(x, active) { zone = zone.union(from); }
    Some(zone.intersect(screen)).filter(|z| !z.is_empty())
}
