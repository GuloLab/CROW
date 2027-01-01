//! La vidéo à plat : gardé en plein, retiré en hachures. Glisser sélectionne ; les deux poignées déplacent le début et la fin.
use crate::ui::Palette;
use crow_core::Color;
use crow_media::{cut::FrameRange, session::VideoSession};
use skia_safe::{AlphaType, Canvas, ColorType, ImageInfo, Paint, PaintStyle, Path, Point, RRect, Rect, surfaces};

const SIDE: f64 = 14.0;
const TOP: f64 = 14.0;
const THICK: f64 = 34.0;
const GRIP: f64 = 10.0;
pub const HEIGHT: f64 = TOP + THICK + 12.0;

/// Places en unités d'affichage, pour une ligne de cette largeur.
#[derive(Clone, Copy)]
pub struct Timeline { pub width: f64, pub frames: i32 }

impl Timeline {
    fn wide(&self) -> f64 { (self.width - 2.0 * SIDE).max(1.0) }
    fn x(&self, frame: i32) -> f64 { SIDE + self.wide() * frame as f64 / self.frames as f64 }
    pub fn frame_at(&self, x: f64) -> i32 { ((x - SIDE) / self.wide() * self.frames as f64).round_ties_even() as i32 }
    /// Gauche de la poignée du début, ou de celle de la fin.
    fn handle(&self, span: FrameRange, start: bool) -> f64 { if start { self.x(span.from) - GRIP } else { self.x(span.to) } }

    /// Saisie un peu plus large que la poignée. Vrai : celle du début.
    pub fn handle_at(&self, span: FrameRange, x: f64, y: f64) -> Option<bool> {
        [true, false].into_iter().find(|start| { let left = self.handle(span, *start); x >= left - 3.0 && x <= left + GRIP + 3.0 && (TOP - 10.0..=TOP + THICK + 10.0).contains(&y) })
    }
    /// Bord de la découpe, pour une poignée tenue par son milieu.
    pub fn edge_at(&self, x: f64, start: bool) -> i32 { self.frame_at(x + if start { GRIP } else { -GRIP } / 2.0) }

    /// `scale` : pixels par unité d'affichage.
    pub fn draw(&self, session: &VideoSession, scale: f64, p: &Palette) -> slint::Image {
        let (w, h) = (((self.width * scale).round() as i32).max(1), (HEIGHT * scale).round() as i32);
        let mut buffer = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::new(w as u32, h as u32);
        let info = ImageInfo::new((w, h), ColorType::RGBA8888, AlphaType::Premul, None);
        if let Some(mut s) = surfaces::wrap_pixels(&info, buffer.make_mut_bytes(), w as usize * 4, None) {
            s.canvas().scale((scale as f32, scale as f32));
            self.paint(s.canvas(), session, p);
        }
        slint::Image::from_rgba8_premultiplied(buffer)
    }

    fn paint(&self, c: &Canvas, session: &VideoSession, p: &Palette) {
        let fill = |color: Color, alpha: f32| { let mut paint = Paint::default(); paint.set_color(color).set_alpha_f(alpha).set_anti_alias(true); paint };
        let line = |color: Color, width: f32, alpha: f32| { let mut paint = fill(color, alpha); paint.set_style(PaintStyle::Stroke).set_stroke_width(width); paint };
        let part = |r: FrameRange| Rect::new(self.x(r.from) as f32, TOP as f32, self.x(r.to) as f32, (TOP + THICK) as f32);

        let all = Rect::new(SIDE as f32, TOP as f32, (SIDE + self.wide()) as f32, (TOP + THICK) as f32);
        c.save();
        c.clip_rect(all, None, true);
        let hatch = line(p.text, 1.5, 0.4);
        for i in 0..((self.wide() + THICK) / 8.0) as i32 + 2 { let x = (i * 8) as f32; c.draw_line((x, all.bottom), (x + THICK as f32, all.top), &hatch); }
        c.restore();
        c.draw_rect(all, &line(p.text, 1.0, 0.4));
        for r in session.cut().kept() { c.draw_rect(part(r), &fill(p.background, 1.0)); c.draw_rect(part(r), &fill(p.accent, 1.0)); }
        if let Some(s) = session.selection() {
            c.draw_rect(part(s), &fill(p.text, 0.35));
            c.draw_rect(part(s).with_outset((0.0, 3.0)), &line(p.text, 2.0, 1.0));
        }
        for start in [true, false] {
            let r = Rect::from_xywh(self.handle(session.cut().span(), start) as f32, TOP as f32 - 4.0, GRIP as f32, THICK as f32 + 8.0);
            let shape = RRect::new_rect_xy(r, 3.0, 3.0);
            c.draw_rrect(shape, &fill(p.text, 1.0)).draw_rrect(shape, &line(p.background, 1.0, 1.0));
            c.draw_line((r.center_x(), r.center_y() - 7.0), (r.center_x(), r.center_y() + 7.0), &line(p.background, 2.0, 1.0));
        }
        let at = self.x(session.position()) as f32;
        let (head, foot) = (Point::new(at, 6.0), Point::new(at, (TOP + THICK) as f32 + 9.0));
        c.draw_line(head, foot, &line(p.background, 5.0, 1.0)).draw_line(head, foot, &line(p.text, 2.0, 1.0));
        let disk = Path::circle(head, 5.5, None);
        c.draw_path(&disk, &fill(p.text, 1.0)).draw_path(&disk, &line(p.background, 1.5, 1.0));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_place_on_the_line_gives_its_image_and_handles_are_easy_to_grab() {
        let t = Timeline { width: 528.0, frames: 100 }; // cinq unités par image
        assert_eq!([14.0, 19.0, 264.0, 514.0, -30.0].map(|x| t.frame_at(x)), [0, 1, 50, 100, -9]); // la session ramène dans la vidéo
        let span = FrameRange { from: 20, to: 80 };
        assert_eq!([(114.0, 30.0), (101.0, 30.0), (117.0, 5.0), (118.0, 30.0), (414.0, 30.0), (427.0, 57.0), (427.0, 59.0)].map(|(x, y)| t.handle_at(span, x, y)), [Some(true), Some(true), Some(true), None, Some(false), Some(false), None]);
        assert_eq!((t.edge_at(109.0, true), t.edge_at(419.0, false)), (20, 80)); // tenue par son milieu, elle ne saute pas
    }

    #[test]
    fn what_is_removed_does_not_look_like_what_is_kept() {
        let mut s = VideoSession::new(100);
        s.move_to(40, false);
        s.move_to(60, true);
        s.remove();
        s.move_to(5, false);
        let image = Timeline { width: 528.0, frames: 100 }.draw(&s, 1.5, &Palette::INK).to_rgba8_premultiplied().expect("pixels");
        assert_eq!((image.width(), image.height()), (792, 90));
        let at = |x: f64, y: f64| { let p = image.as_slice()[(y * 1.5) as usize * 792 + (x * 1.5) as usize]; (p.r, p.g, p.b, p.a) };
        let amber = (0xFF, 0xB0, 0, 255);
        assert_eq!([at(150.0, 30.0), at(400.0, 30.0)], [amber; 2]);
        assert!((230..300).all(|x| at(x as f64, 30.0) != amber));
        assert_eq!(at(39.0, 30.0), (0xF6, 0xF7, 0xF9, 255)); // repère
        assert_eq!(at(150.0, 5.0).3, 0); // le fond de la fenêtre se voit autour
    }
}
