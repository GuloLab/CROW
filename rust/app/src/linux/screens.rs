use super::{surface::{ratio, scaled}, x11::{X, x}};
use crate::frozen::Display;
use crow_core::PixelRect;
use std::sync::LazyLock;
use x11rb::protocol::{randr::ConnectionExt as _, xproto::KeyButMask};

/// Une seule échelle pour tous les écrans, comme le veut X11.
pub(super) fn scale() -> f64 {
    static SCALE: LazyLock<f64> = LazyLock::new(|| {
        let given = std::env::var("WINIT_X11_SCALE_FACTOR").ok().and_then(|v| v.parse::<f64>().ok());
        // « Xft.dpi: 144 », dans les ressources que le bureau règle
        let dpi = || { let x = x()?; let all = x.c.get_property(false, x.root, AtomEnum::RESOURCE_MANAGER, AtomEnum::ANY, 0, 1 << 20).ok()?.reply().ok()?; String::from_utf8_lossy(&all.value).lines().find_map(|l| l.strip_prefix("Xft.dpi:")?.trim().parse::<f64>().ok()) };
        given.or_else(|| Some(dpi()? / 96.0)).filter(|s| (0.5..=8.0).contains(s)).unwrap_or(1.0)
    });
    *SCALE
}
use x11rb::protocol::xproto::{AtomEnum, ConnectionExt as _};

/// État actuel des écrans, l'écran principal d'abord ; deux écrans en miroir n'en font qu'un.
pub fn all() -> Vec<Display> {
    let Some(x) = x() else { return vec![] };
    let mut found: Vec<Display> = vec![];
    for (name, bounds) in monitors(x) {
        let bounds = scaled(bounds, ratio());
        if found.iter().all(|d| d.bounds != bounds) { found.push(Display { handle: name as isize, name: format!("X{name}"), bounds, scale: scale() * ratio(), white: None }); }
    }
    found
}

/// Nom et place, en pixels des fenêtres.
fn monitors(x: &X) -> Vec<(u32, PixelRect)> {
    let mut all = x.c.randr_get_monitors(x.root, true).ok().and_then(|m| m.reply().ok()).map(|m| m.monitors).unwrap_or_default();
    all.sort_by_key(|m| !m.primary);
    let mut all: Vec<_> = all.iter().map(|m| (m.name, PixelRect::new(m.x as i32, m.y as i32, m.width as i32, m.height as i32))).filter(|m| !m.1.is_empty()).collect();
    if all.is_empty() && let Some((whole, _)) = x.rect(x.root) { all.push((0, whole)); }
    all
}
/// Tout ce que couvrent les écrans, en pixels des fenêtres.
pub(super) fn whole() -> PixelRect { x().map_or(PixelRect::default(), |x| monitors(x).iter().fold(PixelRect::default(), |all, m| all.union(m.1))) }

pub fn mouse() -> (i32, i32) { if crate::names::TEST.is_some() { return super::fake::mouse(); } x().and_then(X::pointer).map_or((0, 0), |p| at(p.root_x, p.root_y)) }
pub(super) fn at(x: i16, y: i16) -> (i32, i32) { let r = scaled(PixelRect::new(x as i32, y as i32, 0, 0), ratio()); (r.x, r.y) }

/// Écran du pointeur.
pub fn under_pointer() -> Option<Display> {
    let (x, y) = mouse();
    let mut all = all();
    let i = all.iter().position(|d| d.bounds.contains(x, y)).unwrap_or(0);
    (i < all.len()).then(|| all.swap_remove(i))
}

/// Écran où se trouve l'essentiel de cette fenêtre.
pub fn of(window: isize) -> Option<Display> {
    let b = super::snapshot::bounds(window)?;
    all().into_iter().max_by_key(|d| { let p = d.bounds.intersect(b); p.width as i64 * p.height as i64 })
}

/// Faux si l'écran a été débranché, déplacé ou redimensionné depuis sa lecture.
pub fn is_current(d: &Display) -> bool { all().iter().any(|now| (now.handle, now.bounds) == (d.handle, d.bounds)) }

/// Cet écran sans les barres du bureau. Le bureau n'en donne qu'une place pour tous les écrans réunis.
pub fn work_area(display: &Display) -> Option<PixelRect> {
    let x = x()?;
    let desk = x.values(x.root, x.atoms._NET_CURRENT_DESKTOP).first().copied().unwrap_or(0) as usize;
    let all = x.values(x.root, x.atoms._NET_WORKAREA);
    let [l, t, w, h] = *all.as_chunks::<4>().0.get(desk).or(all.as_chunks::<4>().0.first())?;
    Some(scaled(PixelRect::new(l as i32, t as i32, w as i32, h as i32), ratio()).intersect(display.bounds)).filter(|r| !r.is_empty())
}

/// Boutons gauche et droit de la souris : enfoncé, et pressé depuis le relevé précédent, ce que X11 ne dit pas. Il les donne déjà échangés pour un gaucher.
pub struct Buttons { pub at: (i32, i32), pub buttons: [(bool, bool); 2], pub swapped: bool }
pub fn buttons() -> Buttons {
    if crate::names::TEST.is_some() { let pressed = super::fake::click(); return Buttons { at: mouse(), buttons: [(false, pressed), (false, false)], swapped: false }; }
    let held = x().and_then(X::pointer).map_or(KeyButMask::default(), |p| p.mask);
    Buttons { at: mouse(), buttons: [KeyButMask::BUTTON1, KeyButMask::BUTTON3].map(|b| (held.contains(b), false)), swapped: false }
}
