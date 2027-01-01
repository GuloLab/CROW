//! Assemble plusieurs captures sur un canevas (WRT-26). Chacune reste une image à part, à déplacer ou à agrandir dans l'éditeur.
use crate::{Annotation, Bitmap, Color, Document, Kind, Moment, Rect, Style, export, geom::{pt, round, vec2}, project::Project, strings, text::DEFAULT_FONT};
use skia_safe::{CubicResampler, SamplingOptions};
use std::sync::Arc;

pub const MAX_IMAGES: usize = 12;
const GAP: f64 = 40.0;
const CAPTION: f64 = 64.0;
const MAX_SIDE: f64 = 1200.0;

/// Même ordre que les choix de la fenêtre des modèles.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum TemplateKind { #[default] Row, Column, Grid, BeforeAfter, Steps }

/// Place de chaque image, sans jamais l'agrandir, et taille du canevas. Les tailles sont en (largeur, hauteur).
pub fn arrange(sizes: &[(f64, f64)], kind: TemplateKind) -> ((f64, f64), Vec<Rect>) {
    let top = if kind == TemplateKind::BeforeAfter { GAP + CAPTION } else { GAP };
    match kind {
        TemplateKind::Row | TemplateKind::BeforeAfter => { // toutes de la même hauteur
            let (height, mut x) = (sizes.iter().fold(MAX_SIDE, |m, s| m.min(s.1)), GAP);
            let row = sizes.iter().map(|s| {
                let r = Rect::new(round(x), top, round(s.0 * height / s.1).max(1.0), round(height));
                x = r.right() + GAP;
                r
            }).collect();
            ((x, top + round(height) + GAP), row)
        }
        TemplateKind::Column => { // toutes de la même largeur
            let (width, mut y) = (sizes.iter().fold(MAX_SIDE, |m, s| m.min(s.0)), GAP);
            let column = sizes.iter().map(|s| {
                let r = Rect::new(GAP, round(y), round(width), round(s.1 * width / s.0).max(1.0));
                y = r.bottom() + GAP;
                r
            }).collect();
            ((round(width) + 2.0 * GAP, y), column)
        }
        _ => { // Grille de cases égales, chaque image au milieu de la sienne.
            let columns = (sizes.len() as f64).sqrt().ceil() as usize;
            let rows = sizes.len().div_ceil(columns.max(1));
            let cell = MAX_SIDE * 2.0 / 3.0;
            let small: Vec<(f64, f64)> = sizes.iter().map(|s| {
                let k = (cell / s.0.max(s.1)).min(1.0);
                (round(s.0 * k).max(1.0), round(s.1 * k).max(1.0))
            }).collect();
            let (w, h) = small.iter().fold((0.0_f64, 0.0_f64), |(w, h), s| (w.max(s.0), h.max(s.1)));
            let places = small.iter().enumerate().map(|(i, s)| Rect::new(
                (GAP + (i % columns) as f64 * (w + GAP) + (w - s.0) / 2.0).floor(),
                (GAP + (i / columns) as f64 * (h + GAP) + (h - s.1) / 2.0).floor(), s.0, s.1)).collect();
            ((GAP + columns as f64 * (w + GAP), GAP + rows as f64 * (h + GAP)), places)
        }
    }
}

/// `images` : dans l'ordre, au moins une. Deux pour un avant et après.
pub fn compose(images: &[Bitmap], kind: TemplateKind, now: Moment) -> Project {
    let sizes: Vec<_> = images.iter().map(|i| (i.width() as f64, i.height() as f64)).collect();
    let ((width, height), places) = arrange(&sizes, kind);
    let canvas = blank(width as i32, height as i32);
    let mut items: Vec<Annotation> = images.iter().zip(&places).map(|(image, r)| Annotation::picture(export::png(&reduced(image, r)), r.top_left(), r.bottom_right())).collect();
    if kind == TemplateKind::BeforeAfter {
        for (r, text) in places.iter().zip([strings::TEMPLATE_BEFORE, strings::TEMPLATE_AFTER]) {
            let mut note = Annotation::text(pt(r.x, GAP), text, DEFAULT_FONT, 32.0, Style::new(Color::rgb(0x15, 0x18, 0x1E), 0.0));
            if let Kind::Text { bold, .. } = &mut note.kind { *bold = true; }
            items.push(note);
        }
    }
    if kind == TemplateKind::Steps {
        items.extend(places.iter().map(|r| Annotation::step(r.top_left() + vec2(8.0, 8.0), 48.0, Style::new(Color::rgb(0xFF, 0xB0, 0x00), 4.0))));
    }
    let mut document = Document::of(&canvas, now, None);
    document.items = items.into_iter().map(Arc::new).collect();
    let png = export::png(&canvas);
    Project { document, image: canvas, png }
}

/// Canevas blanc pour un schéma sans capture (WRT-25) ; le C# le fait en 1600 × 900.
pub fn blank(width: i32, height: i32) -> Bitmap { Bitmap::from_bytes(&vec![255; width as usize * height as usize * 4], width, height, true) }

/// Une image deux fois trop grande n'apporte rien de plus, et alourdit le projet.
fn reduced(image: &Bitmap, place: &Rect) -> Bitmap {
    let scale = 2.0 * (place.width / image.width() as f64).max(place.height / image.height() as f64);
    if scale >= 1.0 { return image.clone(); }
    let side = |v: i32| (round(v as f64 * scale) as i32).max(1);
    let info = Bitmap::info(side(image.width()), side(image.height()), image.is_opaque());
    let mut bytes = vec![0; info.compute_min_byte_size()];
    let target = skia_safe::Pixmap::new(&info, &mut bytes, info.min_row_bytes()).expect("image réduite");
    assert!(image.skia().scale_pixels(&target, SamplingOptions::from(CubicResampler::mitchell()), None));
    Bitmap::from_bytes(&bytes, info.width(), info.height(), image.is_opaque())
}
