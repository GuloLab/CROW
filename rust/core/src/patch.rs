//! Pixels d'une zone remplie, un bit chacun : une grande zone pèse moins d'un mégaoctet jusqu'au dessin.
use crate::{Annotation, Bitmap, Kind, Png, Point, Rect, Result, Style, geom::{pt, round}};
use skia_safe::{AlphaType, ColorType, Data, EncodedImageFormat, Image, ImageInfo, images};

// ponytail: écart fixe ; un réglage si des images très compressées laissent trop de trous.
const TOLERANCE: u8 = 32;

#[derive(Clone, Debug, PartialEq)]
pub struct Mask { pub width: i32, pub height: i32, bits: Vec<u8> }

impl Mask {
    fn blank(width: i32, height: i32) -> Mask { Mask { width, height, bits: vec![0; stride(width) * height as usize] } }
    pub fn get(&self, x: i32, y: i32) -> bool { self.bits[y as usize * stride(self.width) + x as usize / 8] & 0x80 >> (x % 8) != 0 }
    fn set(&mut self, x: i32, y: i32) { let s = stride(self.width); self.bits[y as usize * s + x as usize / 8] |= 0x80 >> (x % 8); }

    /// Illisible, ou plus grand que l'image qu'il recouvre : refusé.
    pub fn of(png: &Png, max_width: i32, max_height: i32) -> Result<&std::sync::Arc<Mask>> {
        png.mask(|bytes| {
            let image = Bitmap::decode_png(bytes, max_width.max(max_height) as u32, max_width as u64 * max_height as u64)?;
            let mut mask = Mask::blank(image.width(), image.height());
            image.with_bytes(|b| for (i, p) in b.as_chunks::<4>().0.iter().enumerate() {
                if p[0] as u32 + p[1] as u32 + p[2] as u32 >= 384 { mask.set(i as i32 % mask.width, i as i32 / mask.width); }
            });
            Ok(mask)
        })
    }

    /// Un octet par pixel : 255 là où c'est recouvert.
    fn bytes(&self) -> Vec<u8> { (0..self.height).flat_map(|y| (0..self.width).map(move |x| if self.get(x, y) { 255 } else { 0 })).collect() }
    fn skia(&self, color: ColorType) -> Image {
        let alpha = if color == ColorType::Gray8 { AlphaType::Opaque } else { AlphaType::Unpremul };
        images::raster_from_data(&ImageInfo::new((self.width, self.height), color, alpha, None), Data::new_copy(&self.bytes()), self.width as usize).expect("zone")
    }
    /// À dessiner avec la couleur de la zone.
    pub fn alpha(&self) -> Image { self.skia(ColorType::Alpha8) }
    pub fn png(&self) -> Png { Png::new(self.skia(ColorType::Gray8).encode(None, EncodedImageFormat::PNG, 100).expect("PNG").as_bytes().to_vec()) }

    /// Les mêmes pixels, retournés ou tournés d'un quart de tour vers la droite.
    pub fn turned(&self, flip: bool) -> Mask {
        let mut now = if flip { Mask::blank(self.width, self.height) } else { Mask::blank(self.height, self.width) };
        for y in 0..self.height { for x in 0..self.width { if self.get(x, y) {
            if flip { now.set(self.width - 1 - x, y) } else { now.set(self.height - 1 - y, x) }
        } } }
        now
    }

    /// Les mêmes pixels, sans ceux d'une bande retirée de l'image. `frame` : place de la zone. Aucune si la bande ne la touche pas.
    pub fn without(&self, frame: Rect, rows: bool, at: i32, size: i32) -> Option<Mask> {
        let scaled = |v: i32| { // elle a pu être redimensionnée
            let (start, long, pixels) = if rows { (frame.y, frame.height, self.height) } else { (frame.x, frame.width, self.width) };
            round(((v as f64 - start) / long).clamp(0.0, 1.0) * pixels as f64) as i32
        };
        let from = scaled(at);
        let gone = scaled(at + size) - from;
        if gone <= 0 { return None; }
        let mut now = Mask::blank((self.width - if rows { 0 } else { gone }).max(1), (self.height - if rows { gone } else { 0 }).max(1));
        for y in 0..now.height { for x in 0..now.width {
            let (i, j) = (if rows || x < from { x } else { x + gone }, if !rows || y < from { y } else { y + gone });
            if i < self.width && j < self.height && self.get(i, j) { now.set(x, y); }
        } }
        Some(now)
    }

    /// Ce point de l'image est recouvert par la zone placée là.
    pub fn covers(&self, frame: Rect, at: Point) -> bool {
        frame.width > 0.0 && frame.height > 0.0 && frame.contains(at)
            && self.get((((at.x - frame.x) / frame.width * self.width as f64) as i32).min(self.width - 1), (((at.y - frame.y) / frame.height * self.height as f64) as i32).min(self.height - 1))
    }
}
fn stride(width: i32) -> usize { (width as usize).div_ceil(8).max(1) }

/// Zone d'un seul tenant dont la couleur est proche de celle de ce point. Aucune hors de l'image.
pub fn around(source: &Bitmap, at: Point, style: Style) -> Option<Annotation> {
    let (width, height, x, y) = (source.width(), source.height(), at.x.floor() as i32, at.y.floor() as i32);
    if x < 0 || y < 0 || x >= width || y >= height { return None; }
    let pixels = source.pixels();
    let wanted = pixels[(y * width + x) as usize].to_le_bytes();
    let near: Vec<bool> = pixels.iter().map(|p| p.to_le_bytes().iter().zip(wanted).all(|(a, b)| a.abs_diff(b) <= TOLERANCE)).collect();
    let mut done = vec![false; pixels.len()];
    let (mut left, mut right, mut top, mut bottom) = (x, x, y, y);
    let mut rows = vec![(x, y)]; // ligne par ligne : un pixel à la fois serait dix fois plus long
    while let Some((px, py)) = rows.pop() {
        let row = (py * width) as usize;
        let (mut from, mut to) = (px, px);
        let free = |done: &[bool], i: usize| near[i] && !done[i];
        if !free(&done, row + from as usize) { continue; }
        while from > 0 && free(&done, row + from as usize - 1) { from -= 1; }
        while to < width - 1 && free(&done, row + to as usize + 1) { to += 1; }
        done[row + from as usize..=row + to as usize].fill(true);
        (left, right, top, bottom) = (left.min(from), right.max(to), top.min(py), bottom.max(py));
        for next in [py - 1, py + 1] {
            if next < 0 || next >= height { continue; }
            let row = (next * width) as usize;
            for i in from..=to {
                if free(&done, row + i as usize) && (i == from || !free(&done, row + i as usize - 1)) { rows.push((i, next)); } // une fois par suite de pixels
            }
        }
    }
    let mut mask = Mask::blank(right - left + 1, bottom - top + 1);
    for j in 0..mask.height { for i in 0..mask.width { if done[((top + j) * width + left + i) as usize] { mask.set(i, j); } } }
    Some(Annotation::new(Kind::Patch { from: pt(left as f64, top as f64), to: pt((right + 1) as f64, (bottom + 1) as f64), png: mask.png() }, style))
}
