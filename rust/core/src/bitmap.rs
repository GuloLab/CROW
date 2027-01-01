use crate::{Fault, Result};
use sha2::{Digest, Sha256};
use skia_safe::{AlphaType, ColorType, Data, Image, ImageInfo, images};
use std::{fmt, sync::{Arc, OnceLock}};

/// Image en mémoire, jamais modifiée : copiée, elle partage ses pixels. Toujours en BGRA 8 bits, opacité non multipliée, ou opaque.
#[derive(Clone)]
pub struct Bitmap(Image);

impl Bitmap {
    /// Pixels BGRA non multipliés, ligne après ligne sans trou.
    pub fn from_bytes(bytes: &[u8], width: i32, height: i32, opaque: bool) -> Bitmap {
        assert!(width > 0 && height > 0 && bytes.len() == width as usize * height as usize * 4);
        Bitmap(images::raster_from_data(&Self::info(width, height, opaque), Data::new_copy(bytes), width as usize * 4).expect("image"))
    }
    /// Pixels 0xAARRGGBB.
    pub fn from_pixels(pixels: &[u32], width: i32) -> Bitmap {
        let bytes: Vec<u8> = pixels.iter().flat_map(|p| p.to_le_bytes()).collect();
        Self::from_bytes(&bytes, width, pixels.len() as i32 / width, pixels.iter().all(|p| p >> 24 == 255))
    }
    /// Toute image de Skia, ramenée à ce format.
    pub fn from_skia(image: &Image) -> Option<Bitmap> {
        let opaque = image.alpha_type() == AlphaType::Opaque;
        if image.peek_pixels().is_some_and(|p| p.color_type() == ColorType::BGRA8888 && p.alpha_type() != AlphaType::Premul && p.row_bytes() == p.width() as usize * 4) { return Some(Bitmap(image.clone())); }
        let info = Self::info(image.width(), image.height(), opaque);
        let mut bytes = vec![0; info.compute_min_byte_size()];
        image.read_pixels(&info, &mut bytes, info.min_row_bytes(), (0, 0), skia_safe::image::CachingHint::Disallow).then(|| Self::from_bytes(&bytes, image.width(), image.height(), opaque))
    }
    pub fn info(width: i32, height: i32, opaque: bool) -> ImageInfo { ImageInfo::new((width, height), ColorType::BGRA8888, if opaque { AlphaType::Opaque } else { AlphaType::Unpremul }, None) }

    pub fn width(&self) -> i32 { self.0.width() }
    pub fn height(&self) -> i32 { self.0.height() }
    pub fn is_opaque(&self) -> bool { self.0.alpha_type() == AlphaType::Opaque }
    pub fn skia(&self) -> &Image { &self.0 }
    /// Octets BGRA, sans copie.
    pub fn with_bytes<T>(&self, read: impl FnOnce(&[u8]) -> T) -> T {
        let pixels = self.0.peek_pixels().expect("image en mémoire");
        read(pixels.bytes().expect("image en mémoire"))
    }
    /// Tous les pixels, en 0xAARRGGBB.
    pub fn pixels(&self) -> Vec<u32> { self.with_bytes(|b| b.as_chunks::<4>().0.iter().map(|p| u32::from_le_bytes([p[0], p[1], p[2], p[3]])).collect()) }
    pub fn pixel(&self, x: i32, y: i32) -> u32 { self.with_bytes(|b| { let i = (y as usize * self.width() as usize + x as usize) * 4; u32::from_le_bytes([b[i], b[i + 1], b[i + 2], b[i + 3]]) }) }

    /// Dimensions lues dans l'en-tête avant de décoder : quelques octets peuvent annoncer une image de plusieurs gigaoctets.
    pub fn decode_png(png: &[u8], max_side: u32, max_pixels: u64) -> Result<Bitmap> {
        let Some((width, height)) = png_size(png) else { return Err(Fault::Damaged("Image illisible.")) };
        if width == 0 || height == 0 || width > max_side || height > max_side || width as u64 * height as u64 > max_pixels { return Err(Fault::Damaged("Image trop grande.")); }
        let damaged = Fault::Damaged("Image illisible.");
        let Some(mut codec) = skia_safe::Codec::from_data(Data::new_copy(png)) else { return Err(damaged) };
        let opaque = codec.info().alpha_type() == AlphaType::Opaque;
        let info = Self::info(width as i32, height as i32, opaque); // sans profil de couleur : les valeurs du fichier, comme le C#
        let mut bytes = vec![0; info.compute_min_byte_size()];
        match codec.get_pixels_with_options(&info, &mut bytes, info.min_row_bytes(), None) {
            skia_safe::codec::Result::Success => Ok(Self::from_bytes(&bytes, width as i32, height as i32, opaque)),
            _ => Err(damaged), // tronquée comprise
        }
    }

    /// Sans perte, pixels seuls : ni date, ni texte, ni profil.
    pub fn to_png(&self) -> Vec<u8> { self.0.encode(None, skia_safe::EncodedImageFormat::PNG, 100).expect("PNG").as_bytes().to_vec() }
}

impl PartialEq for Bitmap {
    fn eq(&self, o: &Self) -> bool { self.0.unique_id() == o.0.unique_id() || (self.width(), self.height()) == (o.width(), o.height()) && self.with_bytes(|a| o.with_bytes(|b| a == b)) }
}
impl fmt::Debug for Bitmap { fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result { write!(f, "Bitmap({} × {})", self.width(), self.height()) } }

fn png_size(png: &[u8]) -> Option<(u32, u32)> {
    if png.len() < 33 || png[..8] != [0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A] || png[12..16] != *b"IHDR" { return None; }
    let side = |at: usize| u32::from_be_bytes([png[at], png[at + 1], png[at + 2], png[at + 3]]);
    Some((side(16), side(20)))
}

pub fn sha256(bytes: &[u8]) -> String { Sha256::digest(bytes).iter().map(|b| format!("{b:02x}")).collect() }

/// Côté du plus grand pointeur admis.
pub const POINTER_SIDE: u32 = 512;

/// Fichier PNG porté par une annotation : copié, il partage ses octets et ce qui en a été décodé.
#[derive(Clone)]
pub struct Png(Arc<Inner>);
struct Inner { bytes: Vec<u8>, image: OnceLock<Bitmap>, mask: OnceLock<Arc<crate::patch::Mask>> }

impl Png {
    pub fn new(bytes: Vec<u8>) -> Png { Png(Arc::new(Inner { bytes, image: OnceLock::new(), mask: OnceLock::new() })) }
    pub fn bytes(&self) -> &[u8] { &self.0.bytes }
    pub fn image(&self, max_side: u32, max_pixels: u64) -> Result<&Bitmap> {
        if let Some(image) = self.0.image.get() { return Ok(image); }
        let image = Bitmap::decode_png(self.bytes(), max_side, max_pixels)?;
        Ok(self.0.image.get_or_init(|| image))
    }
    pub(crate) fn mask(&self, read: impl FnOnce(&[u8]) -> Result<crate::patch::Mask>) -> Result<&Arc<crate::patch::Mask>> {
        if let Some(mask) = self.0.mask.get() { return Ok(mask); }
        let mask = Arc::new(read(self.bytes())?);
        Ok(self.0.mask.get_or_init(|| mask))
    }
}
impl Default for Png { fn default() -> Self { Png::new(vec![]) } }
impl PartialEq for Png { fn eq(&self, o: &Self) -> bool { Arc::ptr_eq(&self.0, &o.0) || self.bytes() == o.bytes() } }
impl fmt::Debug for Png { fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result { write!(f, "Png({} octets)", self.bytes().len()) } }
