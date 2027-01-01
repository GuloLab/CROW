//! Tracés et traits de Skia, avec les règles de WPF que le C# suivait : bouts ajoutés aux tirets, pointe trop longue raccourcie.
use crate::{Color, Dash, Point, Rect};
use skia_safe::{self as sk, Canvas, Paint, PaintCap, PaintJoin, PaintStyle, Path, PathBuilder, PathEffect, PathFillType, PathMeasure, path_utils};

pub fn sk_point(p: Point) -> sk::Point { sk::Point::new(p.x as f32, p.y as f32) }
pub fn sk_rect(r: Rect) -> sk::Rect { if r.is_empty() { sk::Rect::new_empty() } else { sk::Rect::new(r.left() as f32, r.top() as f32, r.right() as f32, r.bottom() as f32) } }

/// Trait ; à bouts ronds, sauf `flat`.
#[derive(Clone, Copy, Debug)]
pub struct Pen { pub color: Color, pub width: f64, pub round: bool, pub dash: Dash, pub flat: bool }

impl Pen {
    pub const fn new(color: Color, width: f64) -> Pen { Pen { color, width, round: false, dash: Dash::Solid, flat: false } }
    /// Angles arrondis.
    pub const fn rounded(self) -> Pen { Pen { round: true, ..self } }
    pub const fn dashed(self, dash: Dash) -> Pen { Pen { dash, ..self } }

    /// Trait puis vide, en épaisseurs de trait.
    pub const fn pattern(dash: Dash) -> [f64; 2] { match dash { Dash::Dashed => [3.0, 2.0], Dash::Dotted => [0.0, 2.0], Dash::Solid => [0.0, 0.0] } }

    fn stroke(&self, cap: PaintCap) -> Paint {
        let mut p = Paint::default();
        p.set_anti_alias(true).set_style(PaintStyle::Stroke).set_stroke_width(self.width as f32).set_stroke_miter(10.0).set_stroke_cap(cap)
            .set_stroke_join(if self.round { PaintJoin::Round } else { PaintJoin::Miter }).set_color(self.color);
        p
    }
    fn simple(&self) -> Option<Paint> { (self.dash == Dash::Solid).then(|| self.stroke(if self.flat { PaintCap::Butt } else { PaintCap::Round })) }

    /// Contour du trait. Skia n'a qu'une forme de bout, celle des tirets : les bouts de la ligne sont ajoutés.
    pub fn outline(&self, path: &Path) -> Path {
        if self.width <= 0.0 { return Path::new(); }
        if let Some(p) = self.simple() { return filled(path, &p).detach(); }
        let [on, off] = Self::pattern(self.dash).map(|v| (v * self.width) as f32);
        let mut paint = self.stroke(if self.dash == Dash::Dotted { PaintCap::Round } else { PaintCap::Butt });
        paint.set_path_effect(PathEffect::dash(&[on, off], 0.0));
        let mut all = filled(path, &paint);
        all.set_fill_type(PathFillType::Winding);
        if self.flat { return all.detach(); }
        let (mut measure, radius) = (PathMeasure::new(path, false, None), self.width as f32 / 2.0);
        loop {
            let length = measure.length();
            // ponytail: départ au début d'un tiret seulement, tout ce que CROW emploie.
            if !measure.is_closed() && length > 0.0 {
                if let Some((p, _)) = measure.pos_tan(0.0) { all.add_circle(p, radius, None); }
                if length % (on + off) < on && let Some((p, _)) = measure.pos_tan(length) { all.add_circle(p, radius, None); }
            }
            if !measure.next_contour() { return all.detach(); }
        }
    }
}
fn filled(path: &Path, paint: &Paint) -> PathBuilder { let mut b = PathBuilder::new(); path_utils::fill_path_with_paint(path, paint, &mut b, None, None); b }

pub fn solid(color: Color) -> Paint { let mut p = Paint::default(); p.set_anti_alias(true).set_color(color); p }

/// Intérieur, puis trait par-dessus.
pub fn draw(c: &Canvas, fill: Option<Color>, pen: Option<&Pen>, path: &Path) {
    if let Some(f) = fill { c.draw_path(path, &solid(f)); }
    let Some(pen) = pen.filter(|p| p.width > 0.0) else { return };
    let Some(mut stroke) = pen.simple() else { c.draw_path(&pen.outline(path), &solid(pen.color)); return }; // d'un seul tenant : une couleur transparente garde la même teinte
    c.save();
    if !pen.round && path.is_rect().is_none() && path.is_oval().is_none() && path.is_rrect().is_none() {
        // Pointe trop longue : raccourcie à la limite, comme Windows. Skia seul la supprimerait.
        let mut reach = Paint::default();
        reach.set_style(PaintStyle::Stroke).set_stroke_width(stroke.stroke_width() * stroke.stroke_miter()).set_stroke_join(PaintJoin::Round).set_stroke_cap(PaintCap::Round);
        c.clip_path(&filled(path, &reach).detach(), None, true);
        stroke.set_stroke_miter(10_000.0);
    }
    c.draw_path(path, &stroke);
    c.restore();
}

pub fn line(from: Point, to: Point) -> Path { let mut b = PathBuilder::new(); b.move_to(sk_point(from)).line_to(sk_point(to)); b.detach() }
pub fn rectangle(r: Rect) -> Path { if r.is_empty() { Path::new() } else { Path::rect(sk_rect(r), None) } }
pub fn ellipse(r: Rect) -> Path { Path::oval(sk_rect(r), None) }
pub fn rounded(r: Rect, corner: f64) -> Path {
    if corner <= 0.0 || r.is_empty() { return rectangle(r); }
    Path::rrect_with_start_index(sk::RRect::new_rect_xy(sk_rect(r), corner as f32, corner as f32), sk::PathDirection::CW, 7) // en haut du côté gauche, comme WPF : les tirets partent de là
}
pub fn polygon(points: &[Point]) -> Path { let mut b = PathBuilder::new_with_fill_type(PathFillType::EvenOdd); add_polygon(&mut b, points); b.detach() }
pub fn add_polygon(b: &mut PathBuilder, points: &[Point]) { b.add_polygon(&points.iter().map(|p| sk_point(*p)).collect::<Vec<_>>(), true); }

/// Cadre exact de la forme, sans son trait.
pub fn bounds(path: &Path) -> Rect {
    if path.count_points() == 0 { return Rect::EMPTY; }
    let b = path.compute_tight_bounds();
    Rect::new(b.left as f64, b.top as f64, b.width() as f64, b.height() as f64)
}
