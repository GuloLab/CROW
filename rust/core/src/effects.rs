//! Flou et pixellisation de l'image d'origine. Effets visuels, parfois réversibles : seul un masque protège un secret.
use crate::{Annotation, Bitmap, Document, EffectKind, Kind, PixelRect, geom::round, render::{opaque, pixel_box}};
use skia_safe::{AlphaType, ColorType, Data, Image, ImageInfo, image::CachingHint, images};
use std::{cell::RefCell, thread};

#[derive(PartialEq, Clone)]
struct Key { source: u32, effect: EffectKind, strength: i32, area: PixelRect, masks: Vec<(PixelRect, Pixel)> }
/// Bleu, vert, rouge, opacité : l'ordre de Skia, qui lit et écrit ces tableaux sans copie.
type Pixel = [u8; 4];

// ponytail: gardées par ancienneté, 64 millions de pixels au plus (256 Mo) ; par document si plusieurs éditeurs se gênent.
const MOST: i64 = 64_000_000;
thread_local! { static KEPT: RefCell<Vec<(Key, Image)>> = const { RefCell::new(vec![]) }; }
/// Rend la mémoire, à la fermeture d'un éditeur.
pub fn forget() { KEPT.with_borrow_mut(Vec::clear); }

/// Partie de l'image que cadre cette annotation.
fn area(a: &Annotation, within: PixelRect) -> Option<PixelRect> {
    let r = pixel_box(a).intersect(within.to_rect());
    (!r.is_empty() && r.width >= 1.0 && r.height >= 1.0).then(|| PixelRect::new(r.x as i32, r.y as i32, r.width as i32, r.height as i32))
}

/// Image calculée, et sa place. Aucune hors de l'image.
pub fn image(a: &Annotation, document: &Document, source: &Bitmap) -> Option<(Image, PixelRect)> {
    let Kind::Effect { effect, strength, .. } = a.kind else { return None };
    let frame = area(a, document.whole())?;
    // Masques d'abord : sans quoi le flou étalerait autour d'un masque la couleur de ce qu'il cache.
    let masks = document.items.iter().filter(|m| m.is_redaction() && !m.hidden).filter_map(|m| Some((area(m, frame)?, opaque(m.style.color).to_u32().to_le_bytes()))).collect();
    let strength = round(strength).clamp(1.0, frame.width.max(frame.height) as f64) as i32;
    let key = Key { source: source.skia().unique_id(), effect, strength, area: frame, masks };
    if let Some(known) = KEPT.with_borrow(|k| k.iter().find(|(o, _)| *o == key).map(|(_, i)| i.clone())) { return Some((known, frame)); }
    let made = compute(&key, source);
    KEPT.with_borrow_mut(|k| {
        k.push((key, made.clone()));
        while k.len() > 1 && k.iter().map(|(k, _)| k.area.width as i64 * k.area.height as i64).sum::<i64>() > MOST { k.remove(0); }
    });
    Some((made, frame))
}

fn compute(k: &Key, source: &Bitmap) -> Image {
    let (width, height) = (k.area.width as usize, k.area.height as usize);
    let info = ImageInfo::new((k.area.width, k.area.height), ColorType::BGRA8888, if source.is_opaque() { AlphaType::Opaque } else { AlphaType::Premul }, None);
    let mut pixels: Vec<Pixel> = vec![[0; 4]; width * height];
    assert!(source.skia().read_pixels(&info, pixels.as_flattened_mut(), width * 4, (k.area.x, k.area.y), CachingHint::Disallow));
    for (m, color) in &k.masks {
        for y in 0..m.height { let at = (m.y - k.area.y + y) as usize * width + (m.x - k.area.x) as usize; pixels[at..at + m.width as usize].fill(*color); }
    }
    if k.effect == EffectKind::Pixelate { pixelate(&mut pixels, width, k.strength as usize); } else { pixels = blur(pixels, width, height, (k.strength as usize / 2).max(1)); }
    images::raster_from_data(&info, Data::new_copy(pixels.as_flattened()), width * 4).expect("effet")
}

/// Partage un tableau en bandes de lignes entières, une par fil. `work` reçoit le numéro de la première ligne de sa bande.
pub(crate) fn in_bands<T: Send>(all: &mut [T], row: usize, step: usize, work: impl Fn(usize, &mut [T]) + Sync) {
    let rows = all.len() / row;
    let threads = if all.len() < 40_000 { 1 } else { thread::available_parallelism().map_or(1, |n| n.get()) };
    let band = rows.div_ceil(threads).next_multiple_of(step).max(step);
    thread::scope(|s| {
        let mut bands = all.chunks_mut(band * row).enumerate();
        let first = bands.next();
        for (i, part) in bands { let work = &work; s.spawn(move || work(i * band, part)); }
        if let Some((_, part)) = first { work(0, part); }
    });
}

fn sums(c: Pixel) -> [u32; 4] { c.map(u32::from) }

/// Chaque carreau prend sa couleur moyenne.
fn pixelate(pixels: &mut [Pixel], width: usize, side: usize) {
    in_bands(pixels, width, side, |_, band| for tiles in band.chunks_mut(side * width) {
        for left in (0..width).step_by(side) {
            let right = width.min(left + side);
            let n = (tiles.len() / width * (right - left)) as u64;
            let mut total = [0u64; 4];
            for row in tiles.chunks(width) { for c in &row[left..right] { for (t, v) in total.iter_mut().zip(sums(*c)) { *t += v as u64; } } }
            let mean = total.map(|t| ((t + n / 2) / n) as u8);
            for row in tiles.chunks_mut(width) { row[left..right].fill(mean); }
        }
    });
}

/// Trois moyennes glissantes dans chaque sens, très proches d'un flou gaussien. Durée indépendante du rayon.
fn blur(mut p: Vec<Pixel>, mut width: usize, mut height: usize, radius: usize) -> Vec<Pixel> {
    let mut other = vec![[0; 4]; p.len()];
    for _ in 0..2 {
        rows(&p, &mut other, width, radius);
        std::mem::swap(&mut p, &mut other);
        turn(&p, &mut other, width, height);
        std::mem::swap(&mut p, &mut other);
        std::mem::swap(&mut width, &mut height);
    }
    p
}
/// Les trois moyennes d'une ligne se suivent dans le même fil : en lancer pour chacune coûterait plus que le calcul.
fn rows(from: &[Pixel], to: &mut [Pixel], width: usize, radius: usize) {
    in_bands(to, width, 1, |first, band| {
        let mut between = vec![[0; 4]; width];
        for (y, out) in band.chunks_mut(width).enumerate() {
            mean(&from[(first + y) * width..][..width], out, radius);
            mean(out, &mut between, radius);
            mean(&between, out, radius);
        }
    });
}
fn mean(line: &[Pixel], out: &mut [Pixel], radius: usize) {
    let (width, n, mut total) = (line.len(), (2 * radius + 1) as u32, [0u32; 4]);
    for i in -(radius as isize)..=radius as isize { for (t, v) in total.iter_mut().zip(sums(line[i.clamp(0, width as isize - 1) as usize])) { *t += v; } } // au bord, le dernier pixel est répété
    for x in 0..width {
        out[x] = total.map(|t| ((t + n / 2) / n) as u8);
        let (old, new) = (sums(line[x.saturating_sub(radius)]), sums(line[(x + radius + 1).min(width - 1)]));
        for i in 0..4 { total[i] = total[i] - old[i] + new[i]; }
    }
}
/// Lignes et colonnes échangées, par blocs pour rester dans le cache du processeur.
fn turn(from: &[Pixel], to: &mut [Pixel], width: usize, height: usize) {
    in_bands(to, height, 32, |first, band| {
        let columns = band.len() / height;
        for top in (0..height).step_by(32) { for x in 0..columns { for y in top..height.min(top + 32) { band[x * height + y] = from[y * width + first + x]; } } }
    });
}
