//! Flèches et lignes reliées à des formes : un bout relié vise le centre de sa forme et s'arrête à son contour. Et l'aimantation.
use crate::{Annotation, Color, Document, Guid, Kind, Point, Rect, ShapeKind, Vector, editing::center, geom::{pt, round, vec2}, pen::{Pen, sk_point}, render::{outline, stacked, touches}};
use skia_safe::{Path, PathVerb};
use std::sync::Arc;

impl Annotation {
    /// Une flèche peut s'y relier.
    pub fn can_link(&self) -> bool {
        match self.kind { Kind::Shape { shape, .. } => shape != ShapeKind::Line, Kind::Text { .. } | Kind::Step { .. } | Kind::Picture { .. } | Kind::Stamp { .. } => true, _ => false }
    }
}

/// Forme à laquelle un bout lâché ici se relie. Une forme sans fond ne l'attire que par son contour : une flèche peut désigner ce qu'elle entoure.
pub fn link_at(d: &Document, at: Point, tolerance: f64) -> Option<&Arc<Annotation>> {
    let near = |a: &Annotation| if matches!(a.kind, Kind::Picture { .. }) { Pen::new(Color::BLACK, 2.0 * tolerance).outline(&outline(a)).contains(sk_point(at)) } else { touches(a, at, tolerance) };
    let near: Vec<_> = stacked(d).into_iter().filter(|a| !a.hidden && a.can_link() && near(a)).collect();
    near.iter().rfind(|a| !matches!(a.kind, Kind::Text { balloon: None, .. })).or(near.last()).copied() // le texte posé dans une forme est à elle
}

/// Le document où chaque bout relié a rejoint sa forme ; celui d'une forme disparue reste où il est, libre.
pub fn relinked(mut d: Document) -> Document {
    let moved: Vec<_> = d.items.iter().enumerate().filter(|(_, a)| a.links() != (None, None)).map(|(i, a)| (i, follow(a, &d))).filter(|(i, now)| *now != *d.items[*i]).collect();
    for (i, now) in moved { d.items[i] = Arc::new(now); }
    d
}

fn follow(line: &Annotation, d: &Document) -> Annotation {
    let find = |id: Option<Guid>| id.and_then(|id| d.find(id));
    let (mut now, (start, end)) = (line.clone(), line.links());
    let (start, end) = (find(start), find(end));
    if let Some((s, e)) = now.links_mut() { (*s, *e) = (start.map(|a| a.id), end.map(|a| a.id)); }
    let (from, to) = now.span_mut().expect("trait");
    let (a, b) = (start.map_or(*from, |s| center(s)), end.map_or(*to, |e| center(e)));
    (*from, *to) = if a == b { (a, b) } else { (start.map_or(a, |s| edge(s, a, b)), end.map_or(b, |e| edge(e, b, a))) };
    now
}

/// Où le trait qui part du centre quitte la forme, bord compris. Le centre si l'autre bout est dedans.
fn edge(item: &Annotation, center: Point, toward: Point) -> Point {
    let along = toward - center;
    let (mut far, border) = (0.0f64, if matches!(item.kind, Kind::Shape { .. }) { item.style.thickness / 2.0 } else { 0.0 });
    for (p, q) in sides(&outline(item)) {
        let side = q - p;
        let cross = along.cross(side);
        if cross.abs() < 1e-9 { continue; }
        let (t, u) = ((p - center).cross(side) / cross, (p - center).cross(along) / cross);
        if !(0.0..=1.0).contains(&t) || !(-1e-9..=1.0 + 1e-9).contains(&u) { continue; }
        far = far.max(t + (border * side.length() / cross.abs()).min(3.0 * border / along.length())); // le bord a une épaisseur, plus longue à traverser de biais
    }
    if far == 0.0 { center } else { rounded(center + along * far.min(1.0)) }
}

/// Côtés du contour ; une courbe est découpée à moins d'un quart de pixel.
fn sides(path: &Path) -> Vec<(Point, Point)> {
    let (mut all, mut start, mut last) = (vec![], Point::default(), Point::default());
    for piece in path.iter() {
        let p: Vec<Vector> = piece.points().iter().map(|p| vec2(p.x as f64, p.y as f64)).collect();
        let w = match piece.verb() { PathVerb::Conic => piece.conic_weight() as f64, _ => 1.0 };
        let mut to = |next: Point| { all.push((last, next)); last = next; };
        match piece.verb() {
            PathVerb::Move => { start = p[0].to_point(); last = start; }
            PathVerb::Line => to(p[1].to_point()),
            PathVerb::Close => to(start),
            PathVerb::Quad | PathVerb::Conic | PathVerb::Cubic => {
                let bend = p.windows(3).map(|p| (p[0] - p[1] * 2.0 + p[2]).length()).fold(0.0, f64::max);
                let steps = (3.0 * bend).sqrt().ceil().clamp(1.0, 1000.0) as usize;
                for i in 1..=steps {
                    let t = i as f64 / steps as f64;
                    let s = 1.0 - t;
                    to(match p[..] {
                        [a, b, c] => (a * (s * s) + b * (2.0 * w * s * t) + c * (t * t)) / (s * s + 2.0 * w * s * t + t * t),
                        [a, b, c, d] => a * (s * s * s) + b * (3.0 * s * s * t) + c * (3.0 * s * t * t) + d * (t * t * t),
                        _ => unreachable!("courbe"),
                    }.to_point());
                }
            }
        }
    }
    all
}

/// Bords nets.
pub(crate) fn rounded(p: Point) -> Point { pt(round(p.x), round(p.y)) }

/// Aimantation : ce qui bouge s'aligne sur les bords et les milieux de ses voisins. Rend ce qu'il faut ajouter au déplacement, en pixels entiers, et les repères à montrer.
/// `reach` : distance d'attraction, en pixels de l'image. `across` : attire de gauche à droite ; `down` : de haut en bas.
pub fn pull(moving: Rect, others: &[Rect], reach: f64, across: bool, down: bool) -> (Vector, Vec<(Point, Point)>) {
    fn marks(from: f64, size: f64) -> Vec<f64> { if size == 0.0 { vec![from] } else { vec![from, from + size / 2.0, from + size] } }
    let (xs, ys) = (|r: &Rect| marks(r.x, r.width), |r: &Rect| marks(r.y, r.height));
    let nearest = |mine: Vec<f64>, theirs: Vec<f64>| theirs.iter().flat_map(|t| mine.iter().map(move |m| round(t - m))).filter(|d| d.abs() <= reach).min_by(|a, b| a.abs().total_cmp(&b.abs())).unwrap_or(0.0);
    let by = vec2(if across { nearest(xs(&moving), others.iter().flat_map(xs).collect()) } else { 0.0 }, if down { nearest(ys(&moving), others.iter().flat_map(ys).collect()) } else { 0.0 });
    let (now, mut guides) = (moving.offset(by), vec![]);
    let meets = |mine: Vec<f64>, mark: &f64| mine.iter().any(|m| (m - mark).abs() <= 0.5);
    for o in others {
        let all = o.union(now);
        if across { guides.extend(xs(o).into_iter().filter(|x| meets(xs(&now), x)).map(|x| (pt(x, all.top()), pt(x, all.bottom())))); }
        if down { guides.extend(ys(o).into_iter().filter(|y| meets(ys(&now), y)).map(|y| (pt(all.left(), y), pt(all.right(), y)))); }
    }
    (by, guides)
}
