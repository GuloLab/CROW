//! Image venue d'ailleurs → PNG du projet : pixels seuls, sans le lieu ni l'appareil d'une photo.
use crate::{Bitmap, Fault, Result, document, render};
use skia_safe::{AlphaType, Codec, Data, Paint, Rect, codec, surfaces};
use std::{fs::File, io::Read, path::Path};

/// Skia ne lit pas le TIFF : sous Windows, le programme le confie au système.
const EXTENSIONS: &[&str] = if cfg!(windows) { &["png", "jpg", "jpeg", "bmp", "gif", "tif", "tiff", "webp"] } else { &["png", "jpg", "jpeg", "bmp", "gif", "webp"] };
/// « *.png;*.jpg », pour choisir un fichier.
pub fn kinds() -> String { EXTENSIONS.iter().map(|x| format!("*.{x}")).collect::<Vec<_>>().join(";") }
/// Une photo de 48 mégapixels n'apporte rien de plus, posée sur une capture.
pub const MAX_SIDE: i32 = 4096;
/// Pour une image qui devient elle-même une capture.
pub const WHOLE: i32 = document::MAX_SIDE;
/// Comme l'image d'un projet.
const MAX_FILE: u64 = 1 << 30;

pub fn is_picture(path: &Path) -> bool { path.extension().is_some_and(|e| EXTENSIONS.iter().any(|x| e.eq_ignore_ascii_case(x))) }

/// `Fault::Damaged` : illisible ou démesurée ; `Fault::Io` : absente ou tenue par un autre programme.
pub fn open(path: &Path, max_side: i32) -> Result<Bitmap> { read(&bytes(path)?, max_side) }
/// Contenu d'un fichier image, s'il n'est pas démesuré.
pub fn bytes(path: &Path) -> Result<Vec<u8>> {
    let mut bytes = vec![];
    File::open(path)?.take(MAX_FILE + 1).read_to_end(&mut bytes)?;
    if bytes.len() as u64 > MAX_FILE { return Err(Fault::Damaged("Image trop grande.")); }
    Ok(bytes)
}

pub fn read(bytes: &[u8], max_side: i32) -> Result<Bitmap> {
    let damaged = Fault::Damaged("Image illisible.");
    let Some(mut codec) = Codec::from_data(Data::new_copy(bytes)) else { return Err(damaged) };
    let (width, height) = (codec.dimensions().width, codec.dimensions().height);
    if width <= 0 || height <= 0 { return Err(damaged); }
    if width as i64 * height as i64 > document::MAX_PIXELS { return Err(Fault::Damaged("Image trop grande.")); } // avant de décoder
    // Un téléphone enregistre ses photos couchées et note ici comment les redresser.
    let turns = match codec.origin() { codec::EncodedOrigin::RightTop => 1, codec::EncodedOrigin::BottomRight => 2, codec::EncodedOrigin::LeftBottom => 3, _ => 0 };
    let opaque = codec.info().alpha_type() == AlphaType::Opaque;
    let info = Bitmap::info(width, height, opaque);
    let mut pixels = vec![0; info.compute_min_byte_size()];
    if codec.get_pixels_with_options(&info, &mut pixels, info.min_row_bytes(), None) != codec::Result::Success { return Err(damaged); }
    Ok(render::turned(&fitted(&Bitmap::from_bytes(&pixels, width, height, opaque), max_side), turns, false))
}

/// Image standard du presse-papiers : un fichier BMP sans ses 14 premiers octets. Opaque : son opacité est souvent à zéro par erreur.
pub fn from_dib(dib: &[u8]) -> Option<Bitmap> {
    let number = |at: usize| dib.get(at..at + 4).map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]));
    let (head, bits, packing, colors) = (number(0)?, number(12)? >> 16, number(16)?, number(32)?);
    if head < 40 { return None; }
    let masks = match (head, packing) { (40, 3) => 12, (40, 6) => 16, _ => 0 };
    let palette = if colors == 0 && bits <= 8 { 1 << bits } else { colors };
    let pixels = palette.checked_mul(4)?.checked_add(head)?.checked_add(14 + masks)?;
    let file = [b"BM", &(dib.len() as u32).wrapping_add(14).to_le_bytes()[..], &[0; 4], &pixels.to_le_bytes(), dib].concat();
    let image = read(&file, WHOLE).ok()?;
    if image.is_opaque() { return Some(image); }
    let bytes = image.with_bytes(|b| b.as_chunks::<4>().0.iter().flat_map(|p| [p[0], p[1], p[2], 255]).collect::<Vec<_>>());
    Some(Bitmap::from_bytes(&bytes, image.width(), image.height(), true))
}

/// Réduite à ce côté si elle le dépasse ; aussi pour une image du presse-papiers.
pub fn fitted(image: &Bitmap, max_side: i32) -> Bitmap {
    let scale = max_side as f64 / image.width().max(image.height()) as f64;
    if scale >= 1.0 { return image.clone(); }
    let side = |v: i32| ((v as f64 * scale).round() as i32).max(1);
    let (w, h) = (side(image.width()), side(image.height()));
    let info = Bitmap::info(w, h, image.is_opaque());
    let mut surface = surfaces::raster(&if image.is_opaque() { info } else { info.with_alpha_type(AlphaType::Premul) }, None, None).expect("surface");
    surface.canvas().draw_image_rect_with_sampling_options(image.skia(), None, Rect::from_wh(w as f32, h as f32), render::smooth(), &Paint::default());
    Bitmap::from_skia(&surface.image_snapshot()).expect("image")
}
