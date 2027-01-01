//! Document et dessin de l'essai : image de 3440 × 1440, flèches, formes et textes.
use skia_safe::{
    Canvas, Color, Data, FontMgr, Image, ImageInfo, Matrix, Paint, PaintStyle, PathBuilder, Picture, PictureRecorder, Point, Rect, SamplingOptions, images, surfaces,
    textlayout::{FontCollection, ParagraphBuilder, ParagraphStyle, TextStyle},
};
use slint::{Rgba8Pixel, SharedPixelBuffer};

#[derive(Clone, PartialEq)]
pub enum Kind { Arrow, Box, Ellipse, Line, Text(String), Stroke(Vec<Point>) }

#[derive(Clone)]
pub struct Item { pub kind: Kind, pub a: Point, pub b: Point, pub color: Color, pub fill: Option<Color>, pub width: f32 }

impl Item {
    pub fn name(&self) -> &'static str {
        match self.kind { Kind::Arrow => "Flèche", Kind::Box => "Rectangle", Kind::Ellipse => "Ellipse", Kind::Line => "Ligne", Kind::Text(_) => "Texte", Kind::Stroke(_) => "Dessin" }
    }
    pub fn bounds(&self) -> Rect { Rect::new(self.a.x.min(self.b.x), self.a.y.min(self.b.y), self.a.x.max(self.b.x), self.a.y.max(self.b.y)) }
}

/// Même image que l'essai de vitesse du C# : damier d'un pixel et dégradé.
pub fn page(width: i32, height: i32) -> Image {
    let mut px = vec![0u8; (width * height * 4) as usize];
    for (i, p) in px.chunks_exact_mut(4).enumerate() {
        let (x, y) = (i as i32 % width, i as i32 / width);
        p.copy_from_slice(&[((x + y) % 2 * 24 + 200) as u8, (200 + x * 40 / width) as u8, (200 + y * 40 / height) as u8, 255]);
    }
    images::raster_from_data(&info(width, height), Data::new_copy(&px), width as usize * 4).unwrap()
}

fn info(w: i32, h: i32) -> ImageInfo { ImageInfo::new((w, h), skia_safe::ColorType::RGBA8888, skia_safe::AlphaType::Premul, None) }

thread_local!(static FONTS: FontCollection = { let mut f = FontCollection::new(); f.set_default_font_manager(FontMgr::new(), None); f });

fn draw(c: &Canvas, item: &Item) {
    let mut pen = Paint::default();
    pen.set_anti_alias(true).set_color(item.color).set_stroke_width(item.width).set_style(PaintStyle::Stroke);
    let r = item.bounds();
    let mut fill = Paint::default();
    fill.set_anti_alias(true).set_color(item.fill.unwrap_or(Color::TRANSPARENT));
    match &item.kind {
        Kind::Box => { if item.fill.is_some() { c.draw_rect(r, &fill); } c.draw_rect(r, &pen); }
        Kind::Ellipse => { if item.fill.is_some() { c.draw_oval(r, &fill); } c.draw_oval(r, &pen); }
        Kind::Line => { c.draw_line(item.a, item.b, &pen); }
        Kind::Arrow => {
            let (d, long) = (item.b - item.a, (item.b - item.a).length().max(1.0));
            let (u, head) = (Point::new(d.x / long, d.y / long), (item.width * 4.0).min(long));
            let (neck, n) = (item.b - u * head, Point::new(-u.y, u.x) * (head * 0.5));
            c.draw_line(item.a, neck, &pen);
            let mut tip = PathBuilder::new();
            tip.move_to(item.b).line_to(neck + n).line_to(neck - n).close();
            pen.set_style(PaintStyle::Fill);
            c.draw_path(&tip.detach(), &pen);
        }
        Kind::Stroke(points) => {
            let mut p = PathBuilder::new();
            if let Some(first) = points.first() { p.move_to(*first); }
            for q in points.iter().skip(1) { p.line_to(*q); }
            pen.set_stroke_join(skia_safe::PaintJoin::Round).set_stroke_cap(skia_safe::PaintCap::Round);
            c.draw_path(&p.detach(), &pen);
        }
        Kind::Text(text) => FONTS.with(|fonts| {
            let mut style = TextStyle::new();
            style.set_color(item.color).set_font_size(32.0).set_font_families(&["Segoe UI"]);
            let mut b = ParagraphBuilder::new(&ParagraphStyle::new(), fonts.clone());
            b.push_style(&style).add_text(text);
            let mut p = b.build();
            p.layout(10_000.0);
            p.paint(c, item.a);
        }),
    }
}

struct Shared(Picture);
unsafe impl Sync for Shared {} // Skia permet de rejouer un même SkPicture depuis plusieurs fils

/// Image et annotations telles que l'éditeur les montre, par bandes dessinées en parallèle.
pub fn render(to: &mut SharedPixelBuffer<Rgba8Pixel>, page: &Image, items: &[Item], chosen: Option<usize>, zoom: f32, pan: Point, back: Color) {
    let (w, h) = (to.width() as i32, to.height() as i32);
    let mut recorder = PictureRecorder::new();
    let c = recorder.begin_recording(Rect::from_wh(w as f32, h as f32), false);
    c.clear(back);
    c.concat(&Matrix::scale_translate((zoom, zoom), (pan.x, pan.y)));
    let sampling = if zoom < 1.0 { SamplingOptions::from(skia_safe::FilterMode::Linear) } else { SamplingOptions::default() };
    c.draw_image_with_sampling_options(page, (0, 0), sampling, None);
    for item in items { draw(c, item); }
    if let Some(i) = chosen.and_then(|i| items.get(i)) {
        let mut p = Paint::default();
        p.set_anti_alias(true).set_color(Color::from_rgb(0xFF, 0xB0, 0)).set_style(PaintStyle::Stroke).set_stroke_width(2.0 / zoom);
        c.draw_rect(i.bounds().with_outset((6.0 / zoom, 6.0 / zoom)), &p);
    }
    let picture = Shared(recorder.finish_recording_as_picture(None).unwrap());
    let strips = std::thread::available_parallelism().map_or(4, |n| n.get()).min(12) as i32;
    let tall = (h + strips - 1) / strips;
    std::thread::scope(|s| {
        for (i, strip) in to.make_mut_bytes().chunks_mut((tall * w * 4) as usize).enumerate() {
            let picture = &picture;
            s.spawn(move || {
                let rows = strip.len() as i32 / (w * 4);
                let mut surface = surfaces::wrap_pixels(&info(w, rows), strip, w as usize * 4, None).unwrap();
                surface.canvas().translate((0, -(i as i32) * tall)).draw_picture(&picture.0, None, None);
            });
        }
    });
}
