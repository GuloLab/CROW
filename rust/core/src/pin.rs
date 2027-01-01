//! Place et taille d'une capture épinglée (OVL-02), en pixels du bureau.
use crate::{PixelRect, geom::round};

/// Au-delà, Windows garderait plus de 100 Mo pour cette seule fenêtre.
const LONGEST: f64 = 8192.0;

fn sized(width: i32, height: i32, zoom: f64) -> (i32, i32) { ((round(width as f64 * zoom) as i32).max(1), (round(height as f64 * zoom) as i32).max(1)) }

/// Là où elle a été prise. Plus grande qu'un écran, elle est réduite : elle cacherait tout.
pub fn start(width: i32, height: i32, place: Option<PixelRect>, screen: PixelRect, screens: &[PixelRect]) -> PixelRect {
    if let Some(p) = place && !screens.iter().any(|s| s.intersect(p) == *s) { return p; }
    let zoom = (screen.width as f64 * 0.5 / width as f64).min(screen.height as f64 * 0.5 / height as f64).min(1.0);
    let (w, h) = sized(width, height, zoom);
    PixelRect::new(screen.x + (screen.width - w) / 2, screen.y + (screen.height - h) / 2, w, h)
}

/// Le point `at` de l'image ne bouge pas.
pub fn zoomed(now: PixelRect, at: (i32, i32), zoom: f64, width: i32, height: i32) -> PixelRect {
    let longest = width.max(height) as f64;
    let (w, h) = sized(width, height, zoom.clamp((48.0 / longest).min(1.0), (LONGEST / longest).clamp(1.0, 8.0)));
    let keep = |at: i32, from: i32, before: i32, after: i32| at - round((at - from) as f64 / before as f64 * after as f64) as i32;
    PixelRect::new(keep(at.0, now.x, now.width, w), keep(at.1, now.y, now.height, h), w, h)
}

/// Un cran de molette : 100 % s'attrape facilement.
pub fn notched(zoom: f64, notches: i32) -> f64 { let z = zoom * 1.1f64.powi(notches); if (z - 1.0).abs() < 0.04 { 1.0 } else { z } }

/// Une opacité plus basse la rendrait introuvable.
pub fn faded(opacity: f64, by: f64) -> f64 { (round((opacity + by) * 10.0) / 10.0).clamp(0.2, 1.0) }
