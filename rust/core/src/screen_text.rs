//! Mise en lignes du texte lu dans une image (CAP-19). La lecture elle-même (Windows ou Tesseract) est fournie par l'appelant : rien n'est envoyé.
use crate::{Bitmap, PixelRect, Rect, export, geom::round, render, shots::TextWord};
use skia_safe::surfaces;

pub type Lines = Vec<Vec<TextWord>>;

const MAX_BAND: i32 = 2400; // une longue page est lue par bandes
const OVERLAP: i32 = 60; // une ligne coupée par le bas d'une bande est entière dans la suivante

/// Mots, ligne par ligne, de haut en bas. `largest` : plus grand côté que `read` accepte.
pub fn lines<E>(image: &Bitmap, largest: f64, mut read: impl FnMut(&Bitmap) -> Result<Lines, E>) -> Result<Lines, E> {
    let mut all = vec![];
    // Le texte d'écran est petit pour ces moteurs, faits pour des photos ou du papier : agrandi deux fois, il est bien mieux lu.
    let scale = 2f64.min((largest / image.width() as f64).min(largest / MAX_BAND as f64));
    for top in (0..).step_by((MAX_BAND - OVERLAP) as usize) {
        let height = MAX_BAND.min(image.height() - top);
        let last = top + height == image.height();
        for mut words in read(&large(image, top, height, scale))? {
            if words.is_empty() { continue; }
            for w in &mut words { w.place = Rect::new(w.place.x / scale, w.place.y / scale + top as f64, w.place.width / scale, w.place.height / scale); }
            let middle = words.iter().map(|w| w.place.center().y).sum::<f64>() / words.len() as f64 - top as f64; // dans le recouvrement, chaque ligne est rendue par une seule bande
            if (top == 0 || middle >= (OVERLAP / 2) as f64) && (last || middle < (MAX_BAND - OVERLAP / 2) as f64) { all.push(words); }
        }
        if last { break; }
    }
    Ok(all)
}

/// La bande, sur fond blanc et à l'échelle demandée.
fn large(image: &Bitmap, top: i32, height: i32, scale: f64) -> Bitmap {
    let band = PixelRect::new(0, top, image.width(), height);
    let from = band.y as usize * image.width() as usize * 4;
    let band = image.with_bytes(|b| Bitmap::from_bytes(&b[from..from + band.height as usize * image.width() as usize * 4], band.width, band.height, image.is_opaque()));
    let band = export::on_white(&band);
    let side = |v: i32| (round(v as f64 * scale) as i32).max(1);
    let (w, h) = (side(band.width()), side(band.height()));
    if (w, h) == (band.width(), band.height()) { return band; }
    let mut surface = surfaces::raster_n32_premul((w, h)).expect("surface");
    surface.canvas().draw_image_rect_with_sampling_options(band.skia(), None, skia_safe::Rect::from_wh(w as f32, h as f32), render::smooth(), &Default::default());
    Bitmap::from_skia(&surface.image_snapshot()).expect("image")
}

/// Une ligne par ligne lue, vide s'il n'y a pas de texte ; les fins de ligne sont celles du système.
pub fn text(lines: &[Vec<TextWord>]) -> String {
    lines.iter().map(|l| l.iter().map(|w| w.text.as_str()).collect::<Vec<_>>().join(" ")).collect::<Vec<_>>().join(if cfg!(windows) { "\r\n" } else { "\n" })
}

/// Langues à demander à Tesseract, parmi celles de `--list-langs` : celle de l'utilisateur (code à trois lettres), le français et l'anglais.
pub fn pick(listed: &str, mine: &str) -> Option<String> {
    let installed: Vec<&str> = listed.split('\n').map(str::trim).filter(|l| !l.is_empty()).skip(1).filter(|l| !["osd", "equ"].contains(l)).collect(); // ceux-là ne lisent pas ; la première ligne est un titre
    let mut wanted = vec![];
    for language in [mine, "fra", "eng"] {
        if installed.contains(&language) && !wanted.contains(&language) { wanted.push(language); }
    }
    if wanted.is_empty() { installed.first().map(|l| l.to_string()) } else { Some(wanted.join("+")) }
}

/// Les mots d'une sortie `tsv` de Tesseract, regroupés par ligne. Colonnes : niveau, page, bloc, paragraphe, ligne, mot, gauche, haut, largeur, hauteur, confiance, texte.
pub fn words(table: &str) -> Lines {
    let mut lines: Lines = vec![];
    let mut line = None;
    for row in table.split('\n') {
        let columns: Vec<&str> = row.trim_end_matches('\r').split('\t').collect();
        let ["5", page, block, paragraph, number, _, left, top, width, height, sure, text] = columns[..] else { continue };
        if text.trim().is_empty() || sure.parse::<f64>().map_or(true, |s| s < 20.0) { continue; } // une icône prise pour des lettres
        let (Ok(x), Ok(y), Ok(w), Ok(h)) = (left.parse::<u32>(), top.parse::<u32>(), width.parse::<u32>(), height.parse::<u32>()) else { continue };
        let at = (page, block, paragraph, number);
        if line != Some(at) { lines.push(vec![]); line = Some(at); }
        lines.last_mut().expect("ligne").push(TextWord { text: text.trim().into(), place: Rect::new(x as f64, y as f64, w as f64, h as f64) });
    }
    lines
}

/// L'image en gris, au format PGM, pour Tesseract : sans rien à compresser ni à décoder.
pub fn pgm(image: &Bitmap) -> Vec<u8> {
    let mut all = format!("P5\n{} {}\n255\n", image.width(), image.height()).into_bytes();
    image.with_bytes(|b| all.extend(b.as_chunks::<4>().0.iter().map(|p| ((p[2] as u32 * 77 + p[1] as u32 * 150 + p[0] as u32 * 29) >> 8) as u8)));
    all
}
