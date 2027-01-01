//! Écran et souris d'un essai automatique (`names::TEST`) : il ne lit pas l'écran de l'utilisateur et ne bouge pas sa souris.
use crate::{frozen::{Display, Screen}, windows::screens};
use std::sync::atomic::{AtomicI32, Ordering::Relaxed};

static X: AtomicI32 = AtomicI32::new(200);
static Y: AtomicI32 = AtomicI32::new(200);
static TOP: AtomicI32 = AtomicI32::new(0); // lignes défilées

pub fn mouse() -> (i32, i32) { (X.load(Relaxed), Y.load(Relaxed)) }
pub fn set_mouse(x: i32, y: i32) { X.store(x, Relaxed); Y.store(y, Relaxed); }
/// Un clic pour chaque fichier « clic » (« x y ») déposé dans le dossier d'essai.
pub fn click() -> bool {
    let Some(file) = crate::names::TEST.as_ref().map(|t| t.join("clic")) else { return false };
    let Some((x, y)) = std::fs::read_to_string(&file).ok().and_then(|t| { let (x, y) = t.trim().split_once(' ')?; Some((x.parse().ok()?, y.parse().ok()?)) }) else { return false };
    set_mouse(x, y);
    std::fs::remove_file(file).is_ok()
}
pub fn wheel(notches: i32) { TOP.store((TOP.load(Relaxed) + notches * 100).clamp(0, 3000), Relaxed); }

/// Une page sans motif répété, qui défile : une couleur par écran et des traits de longueurs différentes.
pub fn screen(d: &Display) -> Screen {
    let (w, h, top) = (d.bounds.width, d.bounds.height, TOP.load(Relaxed));
    let tint = screens::all().iter().position(|s| s.name == d.name).map_or(0, |i| [0xFFEFF3F8, 0xFFF8F0E8, 0xFFEAF6EC][i % 3]);
    let mut pixels = vec![tint; w as usize * h as usize];
    for y in 0..h {
        let line = y + top;
        let (row, seed) = (line.rem_euclid(28), (line.div_euclid(28) as u32).wrapping_mul(2654435761) >> 8);
        if row < 16 { for x in 60..(60 + 200 + (seed % 900) as i32).min(w) { if (x as u32 * 7 + row as u32 * 3 + seed) % 11 < 6 { pixels[(y * w + x) as usize] = 0xFF1F2933 | (seed & 0x3F) << 16; } } }
    }
    Screen { display: d.clone(), pixels }
}
