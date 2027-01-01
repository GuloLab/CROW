#![allow(dead_code)]
use crow_core::{geom::pt, *};
use std::{path::PathBuf, sync::atomic::{AtomicU32, Ordering}};

pub fn red() -> Style { Style::new(Color::RED, 4.0) }
pub fn rect(x: f64, y: f64, width: f64, height: f64) -> Annotation { Annotation::shape(ShapeKind::Rectangle, pt(x, y), pt(x + width, y + height), red()) }
pub fn doc(width: i32, height: i32, items: impl Into<Vec<Annotation>>) -> Document { Document::sized(width, height, items.into()) }

/// Chaque pixel a sa couleur : un décalage d'un seul se voit.
pub fn photo(width: i32, height: i32) -> Bitmap {
    Bitmap::from_pixels(&(0..(width * height) as u32).map(|i| 0xFF00_0040 | ((i % width as u32 * 5) & 255) << 16 | ((i / width as u32 * 5) & 255) << 8).collect::<Vec<_>>(), width)
}
pub fn plain(color: u32, width: i32, height: i32) -> Bitmap { Bitmap::from_pixels(&vec![color; (width * height) as usize], width) }
/// Bruit toujours pareil pour une même graine, avec un vide transparent à droite.
pub fn noise(seed: u64, width: i32, height: i32) -> Bitmap {
    let mut s = seed.wrapping_mul(0x9E37_79B9_7F4A_7C15) | 1;
    Bitmap::from_pixels(&(0..width * height).map(|i| { s ^= s << 13; s ^= s >> 7; s ^= s << 17; if i % width > width - 10 { 0 } else { 0xFF00_0000 | s as u32 & 0xFF_FFFF } }).collect::<Vec<_>>(), width)
}

/// Dossier provisoire, effacé à la fin de l'essai.
pub struct Folder(pub PathBuf);
impl Folder {
    pub fn new() -> Folder {
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let path = std::env::temp_dir().join(format!("crow-rust-{}-{}", std::process::id(), NEXT.fetch_add(1, Ordering::Relaxed)));
        std::fs::create_dir_all(&path).unwrap();
        Folder(path)
    }
    pub fn at(&self, name: &str) -> PathBuf { self.0.join(name) }
}
impl Drop for Folder { fn drop(&mut self) { let _ = std::fs::remove_dir_all(&self.0); } }
