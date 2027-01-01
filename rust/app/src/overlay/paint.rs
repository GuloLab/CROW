//! Ce que dessinent les fenêtres de CROW qui ne passent pas par Slint.
use crate::windows::surface::Dib;
use crow_core::{Bitmap, Color, Rect, TextAlign, selection::{AMBER, EDGE, INK, PLUME, core_width}, text::{self, Boldness, DEFAULT_FONT, Layout}};
use skia_safe::{Canvas, ColorType, AlphaType, ImageInfo, Paint, PathEffect, PaintStyle, RRect, SamplingOptions, surfaces};
use std::rc::Rc;

pub fn sk(r: Rect) -> skia_safe::Rect { skia_safe::Rect::from_xywh(r.x as f32, r.y as f32, r.width as f32, r.height as f32) }
pub fn ink(c: Color) -> Paint { let mut p = Paint::default(); p.set_color(skia_safe::Color::from_argb(c.a, c.r, c.g, c.b)); p }
pub fn smooth(c: Color) -> Paint { let mut p = ink(c); p.set_anti_alias(true); p }

/// Dessine directement dans l'image partagée avec Windows.
pub fn on(dib: &mut Dib, opaque: bool, draw: impl FnOnce(&Canvas)) {
    let (w, h) = (dib.width, dib.height);
    let info = ImageInfo::new((w, h), ColorType::BGRA8888, if opaque { AlphaType::Opaque } else { AlphaType::Premul }, None);
    if let Some(mut surface) = surfaces::wrap_pixels(&info, dib.bytes(), w as usize * 4, None) { draw(surface.canvas()); }
}

/// Sans lissage : pixels exacts à toute échelle.
pub fn sharp_image(c: &Canvas, image: &Bitmap, to: Rect) { c.draw_image_rect_with_sampling_options(image.skia(), None, sk(to), SamplingOptions::default(), &Paint::default()); }

pub fn words(text: &str, size: f64, bold: bool) -> Rc<Layout> { text::layout(text, DEFAULT_FONT, size, if bold { Boldness::SemiBold } else { Boldness::Normal }, false, TextAlign::Left) }
pub fn write(c: &Canvas, l: &Layout, x: f64, y: f64, color: Color) { c.save(); c.translate((x as f32, y as f32)); c.draw_path(&l.ink, &smooth(color)); c.restore(); }

/// Étiquette d'encre à contour gris. Rend sa taille si `at` est absent, sans rien dessiner.
pub fn label_size(l: &Layout) -> (f64, f64) { (l.width + 18.0, l.height + 7.0) }
pub fn label(c: &Canvas, l: &Layout, x: f64, y: f64) {
    let (w, h) = label_size(l);
    let shape = RRect::new_rect_xy(sk(Rect::new(x, y, w, h)), 4.0, 4.0);
    c.draw_rrect(shape, &smooth(EDGE));
    c.draw_rrect(shape.with_inset((1.0, 1.0)), &smooth(INK));
    write(c, l, x + 9.0, y + 3.0, PLUME);
}

/// Cadre de la zone : tirets blancs sur l'encre, crochets ambre. `active` : coin que déplacent les flèches (à droite, en bas).
pub fn frame(c: &Canvas, zone: Rect, pixel: f64, active: Option<(bool, bool)>) {
    for (color, r) in crow_core::selection::frame(zone, pixel) {
        if color != PLUME { c.draw_rect(sk(r), &ink(color)); continue; }
        let flat = r.width > r.height;
        let thick = if flat { r.height } else { r.width };
        let mut pen = ink(color);
        pen.set_style(PaintStyle::Stroke).set_stroke_width(thick as f32).set_path_effect(PathEffect::dash(&[4.0 * thick as f32, 4.0 * thick as f32], 0.0));
        let (a, b) = if flat { ((r.x, r.y + thick / 2.0), (r.right(), r.y + thick / 2.0)) } else { ((r.x + thick / 2.0, r.y), (r.x + thick / 2.0, r.bottom())) };
        c.draw_line((a.0 as f32, a.1 as f32), (b.0 as f32, b.1 as f32), &pen);
    }
    let Some((right, bottom)) = active else { return };
    let t = (1.0 / pixel).round().max(1.0) * pixel;
    let center = ((if right { zone.right() + 5.0 * t } else { zone.x - 5.0 * t }) as f32, (if bottom { zone.bottom() + 5.0 * t } else { zone.y - 5.0 * t }) as f32);
    c.draw_circle(center, 6.5 * t as f32, &smooth(INK));
    c.draw_circle(center, 5.5 * t as f32, &smooth(AMBER));
}

/// Lignes de repère, interrompues autour du point visé. `at` : coin haut gauche du pixel visé.
pub fn guides(c: &Canvas, at: (f64, f64), size: (f64, f64), scale: f64) {
    const GAP: f64 = 16.0; // laisse voir le pointeur
    let p = 1.0 / scale;
    let core = core_width(scale) as f64 * p;
    let from = (p - core) / 2.0;
    for (color, offset, thick) in [(INK, from - p, core + 2.0 * p), (AMBER, from, core)] {
        let pen = ink(color);
        for (start, end) in [(0.0, at.0 - GAP), (at.0 + GAP, size.0)] { if end > start { c.draw_rect(sk(Rect::new(start, at.1 + offset, end - start, thick)), &pen); } }
        for (start, end) in [(0.0, at.1 - GAP), (at.1 + GAP, size.1)] { if end > start { c.draw_rect(sk(Rect::new(at.0 + offset, start, thick, end - start)), &pen); } }
    }
}

