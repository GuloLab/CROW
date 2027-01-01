//! NFR-09 : 100 annotations sur une image 4K se redessinent en moins de 16 ms. À lancer en mode release : `cargo test --release -- --ignored --nocapture`.
mod common;
use common::*;
use crow_core::{geom::pt, render::*, *};
use skia_safe::{AlphaType, ColorType, ImageInfo, PictureRecorder, Rect as SkRect, surfaces};
use std::time::Instant;

fn hundred() -> Document {
    let s = |i: usize| Style { shadow: i % 3 == 0, ..Style::filled(Color::from_u32([0xFFE5_3935, 0xFF1E_73E8, 0xFFFF_B000][i % 3]), 5.0, Color::argb(90, 255, 224, 160)) };
    doc(3840, 2160, (0..100).map(|i| {
        let (x, y) = ((i % 10) as f64 * 370.0 + 60.0, (i / 10) as f64 * 205.0 + 40.0);
        let (a, b) = (pt(x, y), pt(x + 240.0, y + 130.0));
        match i % 8 {
            0 => Annotation::arrow(a, b, s(i)), 1 => Annotation::shape(ShapeKind::ALL[i % 8], a, b, s(i)), 2 => Annotation::text(a, "Vérifier l'accès\nAVEC Type", "Segoe UI", 34.0, s(i)), 3 => Annotation::step(b, 60.0, s(i)),
            4 => Annotation::stroke(i % 16 == 4, &(0..80).map(|k| pt(x + k as f64 * 3.0, y + 60.0 + 50.0 * (k as f64 / 6.0).sin())).collect::<Vec<_>>(), s(i)), 5 => Annotation::redaction(a, b, s(i)),
            6 => Annotation::effect(if i % 16 == 6 { EffectKind::Blur } else { EffectKind::Pixelate }, a, b, 16.0, s(i)), _ => Annotation { angle: 20.0, ..Annotation::shape(ShapeKind::RoundedRectangle, a, b, s(i)) },
        }
    }).collect::<Vec<_>>())
}

#[test]
#[ignore = "mesure, en mode release"]
fn a_hundred_annotations_redraw_fast_enough() {
    let (d, source) = (hundred(), photo(3840, 2160));
    let (w, h) = (2560, 1440);
    let view = |offset: f32| {
        let mut r = PictureRecorder::new();
        let c = r.begin_recording(SkRect::from_wh(w as f32, h as f32), false);
        c.translate((offset, 0.0));
        c.scale((w as f32 / 3840.0, h as f32 / 2160.0));
        draw(c, &d, &source, viewed(0.67));
        r.finish_recording_as_picture(None).unwrap()
    };
    let mut pixels = vec![0u8; w * h * 4];
    let info = ImageInfo::new((w as i32, h as i32), ColorType::BGRA8888, AlphaType::Opaque, None);
    let mut times: Vec<f64> = (0..120).map(|i| {
        let start = Instant::now();
        let picture = view(i as f32 % 7.0);
        std::thread::scope(|s| for (n, band) in pixels.chunks_mut(w * 4 * 120).enumerate() {
            let (picture, info) = (&picture, info.with_dimensions((w as i32, (band.len() / w / 4) as i32)));
            s.spawn(move || { let mut surface = surfaces::wrap_pixels(&info, band, None, None).unwrap(); surface.canvas().translate((0.0, -(n as f32) * 120.0)).draw_picture(picture, None, None); });
        });
        start.elapsed().as_secs_f64() * 1000.0
    }).skip(5).collect();
    times.sort_by(f64::total_cmp);
    println!("vue {w} × {h} : médiane {:.1} ms, 95e centile {:.1} ms, pire {:.1} ms", times[times.len() / 2], times[times.len() * 95 / 100], times[times.len() - 1]);
    let start = Instant::now();
    let flat = finished(&d, &source);
    println!("image finale 3840 × 2160 : {:.0} ms", start.elapsed().as_secs_f64() * 1000.0);
    let start = Instant::now();
    let png = export::png(&flat);
    println!("PNG : {:.0} ms, {} Ko", start.elapsed().as_secs_f64() * 1000.0, png.len() / 1024);
    assert!(times[times.len() * 95 / 100] < 16.0);
}
