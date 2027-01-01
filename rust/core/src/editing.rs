//! Géométrie de l'édition : viser, déplacer, redimensionner. Sans interface, donc testable.
use crate::{Annotation, Cut, Document, Guid, Kind, PixelRect, Point, Rect, ShapeKind, Vector, document::{ImageRef, MAX_SIDE}, geom::{pt, round, vec2}, patch::Mask, render::{box_of, outline_bounds, stacked, touches}};
use std::sync::Arc;

const SMALLEST_STEP: f64 = 16.0;
const SMALLEST_TEXT: f64 = 8.0;
// Position de chaque poignée d'un cadre : -1 du côté de `from`, 1 du côté de `to`, 0 au milieu.
const BOX: [(i32, i32); 8] = [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];

/// Annotation la plus haute sous ce point. `tolerance` : marge autour du trait, en pixels de l'image : une ligne fine reste facile à saisir.
pub fn hit(d: &Document, at: Point, tolerance: f64) -> Option<&Arc<Annotation>> { stacked(d).into_iter().rev().find(|a| a.is_free() && touches(a, at, tolerance)) }

/// Reste d'une division, le plus proche de zéro.
fn remainder(a: f64, b: f64) -> f64 { a - b * (a / b).round_ties_even() }
fn middle(a: Point, b: Point) -> Point { a + (b - a) / 2.0 }
fn side(s: i32, from: f64, to: f64) -> f64 { if s < 0 { from } else if s > 0 { to } else { (from + to) / 2.0 } }
fn around(from: Point, to: Point) -> Vec<Point> { BOX.iter().map(|(x, y)| pt(side(*x, from.x, to.x), side(*y, from.y, to.y))).collect() }
/// Coins du cadre d'un dessin.
fn extent(points: &[Point]) -> (Point, Point) { points.iter().fold((points[0], points[0]), |(a, b), p| (pt(a.x.min(p.x), a.y.min(p.y)), pt(b.x.max(p.x), b.y.max(p.y)))) }
fn extent_of(a: &Annotation) -> Rect { if let Kind::Stroke { points, .. } = &a.kind { let (from, to) = extent(points); Rect::between(from, to) } else { outline_bounds(a) } }

/// Point autour duquel elle tourne.
pub fn center(a: &Annotation) -> Point {
    match &a.kind {
        Kind::Text { .. } => box_of(a).center(),
        Kind::Step { at, .. } => *at,
        Kind::Stroke { points, .. } => { let (from, to) = extent(points); middle(from, to) }
        _ => { let (from, to) = a.span().expect("cadre"); middle(from, to) }
    }
}

/// Côtés que cette poignée d'un cadre déplace.
pub fn sides(handle: usize) -> (bool, bool) { BOX.get(handle).map_or((false, false), |(x, y)| (*x != 0, *y != 0)) }

fn upright_handles(a: &Annotation) -> Vec<Point> {
    match &a.kind {
        Kind::Pointer { to, .. } => vec![*to], // si petit que huit poignées le cacheraient
        Kind::Lens { from, to, focus, .. } if a.is_away_lens() => { let mut all = around(*from, *to); all.push(*focus); all }
        Kind::Text { balloon, .. } => { let mut all = vec![box_of(a).bottom_right()]; all.extend(balloon.map(|b| b.tail)); all }
        Kind::Step { at, size } => vec![*at + vec2(0.5f64.sqrt(), 0.5f64.sqrt()) * *size / 2.0],
        Kind::Stroke { points, .. } if points.len() <= 2 => points.to_vec(), // trait droit : ses extrémités
        Kind::Stroke { points, .. } => { let (from, to) = extent(points); around(from, to) }
        _ => { let (from, to) = a.span().expect("cadre"); if a.is_line() { vec![from, to] } else { around(from, to) } }
    }
}

/// Poignées : les deux extrémités d'un trait, ou les coins et milieux d'un cadre. Pour les deux, la dernière est `to`.
pub fn handles(a: &Annotation) -> Vec<Point> {
    let all = upright_handles(a);
    if a.angle == 0.0 { return all; }
    let about = center(a);
    all.into_iter().map(|h| h.turned(about, a.angle)).collect()
}

/// Poignée de rotation : au-dessus de l'annotation, ou dessous si le cadre la cacherait.
pub fn knob(a: &Annotation, distance: f64, crop: PixelRect) -> Option<Point> {
    if !a.can_turn() { return None; }
    let center = center(a);
    let reach = vec2(0.0, distance + if a.is_text() { box_of(a).height / 2.0 } else { (upright_handles(a)[1].y - center.y).abs() });
    let (above, below) = ((center - reach).turned(center, a.angle), (center + reach).turned(center, a.angle));
    let crop = crop.to_rect();
    Some(if !crop.contains(above) && crop.contains(below) { below } else { above })
}

/// Trait tous les 45°.
pub fn snap(from: Point, to: Point) -> Point {
    let v = to - from;
    let eighth = std::f64::consts::FRAC_PI_4;
    let angle = round(v.y.atan2(v.x) / eighth) * eighth;
    let direction = vec2(angle.cos(), angle.sin());
    let p = from + direction * v.dot(direction);
    pt(round(p.x * 1e6) / 1e6, round(p.y * 1e6) / 1e6) // sans le bruit du cosinus
}

impl Annotation {
    /// `degrees` : depuis la position droite ; un dessin n'en garde pas trace, il repart toujours de 0.
    pub fn turned_to(&self, degrees: f64) -> Annotation {
        let degrees = remainder(degrees, 360.0);
        let mut a = self.clone();
        let about = center(self);
        if let Kind::Stroke { points, .. } = &mut a.kind { *points = points.iter().map(|p| p.turned(about, degrees)).collect(); } else { a.angle = degrees; }
        a
    }

    /// `constrain` : trait tous les 45° ; carré ou cercle pour un cadre tenu par un coin ; proportions gardées pour un dessin. Une image les garde toujours par un coin.
    pub fn resized(&self, handle: usize, mut target: Point, constrain: bool) -> Annotation {
        if self.angle != 0.0 {
            // Redressée, agrandie, puis remise : le côté opposé ne bouge pas à l'écran, alors que le centre change.
            let about = center(self);
            let upright = Annotation { angle: 0.0, ..self.clone() }.resized(handle, target.turned(about, -self.angle), constrain);
            let now = center(&upright);
            return Annotation { angle: self.angle, ..upright.moved(now.turned(about, self.angle) - now) };
        }
        let mut a = self.clone();
        let (is_line, scales) = (a.is_line(), matches!(a.kind, Kind::Picture { .. } | Kind::Stamp { .. } | Kind::Lens { .. }));
        match &mut a.kind {
            Kind::Step { at, size } => { *size = round((target - *at).length() * 2.0).max(SMALLEST_STEP); return a; }
            Kind::Text { balloon: Some(b), .. } if handle == 1 => { b.tail = target; return a; }
            Kind::Text { at, size, .. } => {
                let v = handles(self)[0] - *at; // la taille de police suit la diagonale ; le coin haut gauche ne bouge pas
                *size = round(*size * ((target - *at).dot(v) / v.length_squared())).max(SMALLEST_TEXT);
                return a;
            }
            Kind::Pointer { from, to, .. } => {
                let d = *to - *from; // comme un texte : il garde ses proportions
                if d.length() > 0.0 { *to = *from + d * (SMALLEST_TEXT / d.length()).max((target - *from).dot(d) / d.length_squared()); }
                return a;
            }
            Kind::Stroke { points, .. } => { *points = stretched(points, handle, target, constrain).into(); return a; }
            Kind::Lens { focus, .. } if handle == BOX.len() => { *focus = target; return a; }
            _ => {}
        }
        let (from, to) = a.span_mut().expect("cadre");
        if is_line {
            let (held, other) = if handle == 0 { (from, *to) } else { (to, *from) };
            *held = if constrain { snap(other, target) } else { target };
            return a;
        }
        let (x, y) = BOX[handle];
        if x != 0 && y != 0 && (scales || constrain) {
            let other = pt(side(-x, from.x, to.x), side(-y, from.y, to.y));
            if scales {
                let d = pt(side(x, from.x, to.x), side(y, from.y, to.y)) - other;
                if d.length() > 0.0 { target = other + d * (SMALLEST_TEXT / d.length()).max((target - other).dot(d) / d.length_squared()); }
                target = pt(round(target.x), round(target.y));
            } else {
                let long = (target.x - other.x).abs().max((target.y - other.y).abs());
                target = other + vec2(if target.x < other.x { -long } else { long }, if target.y < other.y { -long } else { long });
            }
        }
        if x < 0 { from.x = target.x } else if x > 0 { to.x = target.x }
        if y < 0 { from.y = target.y } else if y > 0 { to.y = target.y }
        a
    }

    /// Redimensionnement au clavier : la dernière poignée se déplace ; un texte ou une étape grandit vers la droite et le bas.
    pub fn grown(&self, by: Vector) -> Annotation {
        let mut a = self.clone();
        match &mut a.kind {
            Kind::Text { size, .. } => { *size = (*size + by.x + by.y).clamp(SMALLEST_TEXT, 1000.0); a }
            Kind::Step { size, .. } => { *size = (*size + by.x + by.y).clamp(SMALLEST_STEP, 1000.0); a }
            _ => { let all = handles(self); let last = if self.is_lens() { BOX.len() - 1 } else { all.len() - 1 }; self.resized(last, all[last] + by, false) }
        }
    }

    /// Ce qu'il reste d'un dessin après le passage d'une gomme ronde : des morceaux, ou rien. Aucun résultat s'il n'est pas touché.
    /// `radius` : de la gomme ; l'épaisseur du trait s'y ajoute, pour que ses bouts ronds s'arrêtent au bord.
    pub fn erased(&self, at: Point, radius: f64) -> Option<Vec<Annotation>> {
        let Kind::Stroke { points, highlighter } = &self.kind else { return None };
        let r = radius + self.style.thickness / 2.0;
        if points.len() == 1 { return ((points[0] - at).length() < r).then(Vec::new); }
        // Frôler un trait large n'y laisserait pas de trou : ses deux bouts ronds se recouvriraient.
        let reach = radius * (radius + self.style.thickness);
        if !points.windows(2).any(|p| squared_distance(at, p[0], p[1]) < reach) { return None; }
        let (mut parts, mut open) = (Vec::<Vec<Point>>::new(), false);
        for p in points.windows(2) {
            let (a, b) = (p[0], p[1]);
            let mut add = |open: &mut bool, a: Point, b: Point| { if !*open { parts.push(vec![a]); *open = true; } parts.last_mut().unwrap().push(b); };
            let (d, f) = (b - a, a - at);
            // Entrée et sortie du cercle, en fraction du segment.
            let (qa, qb) = (d.length_squared(), f.dot(d));
            let disc = qb * qb - qa * (f.length_squared() - r * r);
            let (enter, leave) = if qa == 0.0 { if f.length() < r { (0.0, 1.0) } else { (2.0, 2.0) } } else if disc > 0.0 { ((-qb - disc.sqrt()) / qa, (-qb + disc.sqrt()) / qa) } else { (2.0, 2.0) };
            if enter >= 1.0 || leave <= 0.0 { add(&mut open, a, b); continue; } // hors du cercle
            if enter > 0.0 { add(&mut open, a, a + d * enter); }
            open = false;
            if leave < 1.0 { add(&mut open, a + d * leave, b); }
        }
        let long = |p: &Vec<Point>| p.windows(2).map(|s| (s[1] - s[0]).length()).sum::<f64>() >= 1.0; // sans miettes
        Some(parts.into_iter().filter(long).enumerate().map(|(i, p)| Annotation { id: if i == 0 { self.id } else { Guid::new() }, kind: Kind::Stroke { highlighter: *highlighter, points: p.into() }, ..self.clone() }).collect())
    }
}

fn stretched(points: &[Point], handle: usize, to: Point, constrain: bool) -> Vec<Point> {
    if points.len() <= 2 {
        let mut all = points.to_vec();
        all[handle] = if constrain && points.len() == 2 { snap(points[1 - handle], to) } else { to };
        return all;
    }
    let (from, end) = extent(points);
    let (x, y) = BOX[handle];
    let still = pt(side(-x, from.x, end.x), side(-y, from.y, end.y)); // côté opposé
    let factor = |s: i32, length: f64, size: f64| if s == 0 || size == 0.0 { 1.0 } else { s as f64 * length / size };
    let (mut fx, mut fy) = (factor(x, to.x - still.x, end.x - from.x), factor(y, to.y - still.y, end.y - from.y));
    if constrain && x != 0 && y != 0 { fx = fx.max(fy); fy = fx; }
    points.iter().map(|p| still + vec2((p.x - still.x) * fx, (p.y - still.y) * fy)).collect()
}

/// Au segment, pas à la droite : un aller-retour garde sa pointe.
fn squared_distance(p: Point, a: Point, b: Point) -> f64 {
    let ab = b - a;
    let along = if ab.length_squared() == 0.0 { 0.0 } else { ((p - a).dot(ab) / ab.length_squared()).clamp(0.0, 1.0) };
    (p - (a + ab * along)).length_squared()
}

/// Retire les points qui n'apportent rien : le tracé ne s'écarte jamais de plus de `gap` (Ramer, Douglas et Peucker).
pub fn simplify(points: &[Point], gap: f64) -> Vec<Point> {
    if points.len() < 2 { return points.to_vec(); }
    let mut keep = vec![false; points.len()];
    (keep[0], keep[points.len() - 1]) = (true, true);
    let mut parts = vec![(0, points.len() - 1)]; // pile plutôt que récursion : un tracé peut être très long
    while let Some((first, last)) = parts.pop() {
        let (mut worst, mut at) = (gap * gap, None);
        for i in first + 1..last {
            let d = squared_distance(points[i], points[first], points[last]);
            if d > worst { (worst, at) = (d, Some(i)); }
        }
        if let Some(at) = at { keep[at] = true; parts.extend([(first, at), (at, last)]); }
    }
    points.iter().zip(keep).filter(|(_, k)| *k).map(|(p, _)| *p).collect()
}

impl Document {
    fn mapped(&self, change: impl Fn(&Annotation) -> Annotation) -> Vec<Arc<Annotation>> { self.items.iter().map(|a| Arc::new(change(a))).collect() }

    /// L'image entière et ce qu'elle porte, retournées ou tournées d'un quart de tour vers la droite. Les textes, les étapes et le pointeur suivent en restant droits, donc lisibles.
    pub fn turned(&self, flip: bool) -> Document {
        let (width, height, c) = (self.source.width, self.source.height, self.crop);
        let (w, h) = (width as f64, height as f64);
        let map = |p: Point| if flip { pt(w - p.x, p.y) } else { pt(h - p.y, p.x) };
        let angle = |a: &Annotation| remainder(if flip { -a.angle } else { a.angle + 90.0 }, 360.0);
        let follow = |a: &Annotation| { let c = center(a); a.moved(map(c) - c) };
        // Resté droit, un texte large près d'un bord en sortirait.
        let kept = |a: Annotation| {
            let (r, w, h) = (outline_bounds(&a), if flip { w } else { h }, if flip { h } else { w });
            a.moved(vec2(r.x.min(w - r.width).max(0.0) - r.x, r.y.min(h - r.height).max(0.0) - r.y))
        };
        let turn = |a: &Annotation| -> Annotation {
            let mut now = match &a.kind {
                Kind::Picture { .. } => Annotation { angle: angle(a), ..follow(a) },
                Kind::Text { balloon: Some(_), .. } => kept(follow(a)),
                Kind::Text { .. } => kept(follow(&Annotation { angle: if flip { -a.angle } else { a.angle }, ..a.clone() })),
                Kind::Lens { .. } | Kind::Pointer { .. } | Kind::Step { .. } | Kind::Stamp { .. } => follow(a),
                // Toutes les formes sont les mêmes vues de droite à gauche ; celles-ci le sont aussi couchées.
                Kind::Shape { shape: ShapeKind::Triangle | ShapeKind::Hexagon | ShapeKind::Star, .. } if a.angle == 0.0 && !flip => Annotation { angle: 90.0, ..follow(a) },
                Kind::Shape { .. } if a.angle != 0.0 => Annotation { angle: angle(a), ..follow(a) },
                Kind::Stroke { highlighter, points } => Annotation { kind: Kind::Stroke { highlighter: *highlighter, points: points.iter().map(|p| map(*p)).collect() }, ..a.clone() },
                _ => { let mut a = a.clone(); let (from, to) = a.span_mut().expect("cadre"); (*from, *to) = (map(*from), map(*to)); a }
            };
            match (&mut now.kind, &a.kind) {
                (Kind::Picture { mirrored, .. }, _) => *mirrored ^= flip,
                (Kind::Patch { png, .. }, _) => if let Ok(mask) = Mask::of(png, MAX_SIDE, MAX_SIDE) { *png = mask.turned(flip).png(); },
                (Kind::Text { balloon: Some(b), .. }, Kind::Text { balloon: Some(old), .. }) => b.tail = map(old.tail),
                (Kind::Lens { focus, .. }, Kind::Lens { focus: old, .. }) => *focus = map(*old),
                _ => {}
            }
            now
        };
        let mut source = ImageRef { cuts: turned_cuts(&self.source, flip), ..self.source.clone() };
        if flip { source.turns = (4 - source.turns) % 4; source.mirrored = !source.mirrored; } else { (source.width, source.height) = (height, width); source.turns = (source.turns + 1) % 4; }
        Document { source, crop: if flip { PixelRect { x: width - c.right(), ..c } } else { PixelRect::new(height - c.bottom(), c.x, c.height, c.width) }, items: self.mapped(turn), ..self.clone() }
    }

    /// Les mêmes annotations sur une nouvelle image (CAP-21). De la même taille, elle garde aussi le cadre et les bandes retirées ; sinon, ce qui tomberait dehors est ramené au bord.
    /// `pointer` : celui de la nouvelle capture ; l'ancien part avec son image.
    pub fn on(&self, width: i32, height: i32, pointer: Option<Annotation>) -> Document {
        let whole = (width, height) == self.source.uncut();
        let same = whole || (width, height) == (self.source.width, self.source.height);
        let image = Rect::new(0.0, 0.0, width as f64, height as f64);
        let back = |from: f64, to: f64, size: f64| if from >= size { (size - (to - from).min(size) - from).floor() } else if to <= 0.0 { (-from).ceil() } else { 0.0 };
        let mut items: Vec<Arc<Annotation>> = pointer.into_iter().map(Arc::new).collect();
        for a in &self.items {
            match &a.kind {
                Kind::Pointer { .. } => {}
                Kind::Patch { from, to, .. } if !same && !image.contains_rect(Rect::between(*from, *to)) => {}
                _ => {
                    let r = extent_of(a);
                    items.push(if same || r.is_empty() || r.touches(image) { a.clone() } else { Arc::new(a.moved(vec2(back(r.left(), r.right(), width as f64), back(r.top(), r.bottom(), height as f64)))) });
                }
            }
        }
        let source = if same { ImageRef { cuts: if whole { self.source.cuts.clone() } else { None }, ..ImageRef::new(self.source.width, self.source.height) } } else { ImageRef::new(width, height) };
        Document { source, crop: if same { self.crop } else { PixelRect::new(0, 0, width, height) }, items, ..self.clone() }.bounded()
    }

    /// Retire une bande de l'image et rapproche ce qui l'entoure. Ce qui tient tout entier dans la bande part avec elle.
    pub fn without(&self, rows: bool, at: i32, size: i32) -> Document {
        let length = if rows { self.source.height } else { self.source.width };
        let (at, end) = (at.clamp(0, length), at.saturating_add(size).clamp(0, length));
        let size = end - at;
        let c = self.crop;
        let (from, to) = if rows { (c.y, c.bottom()) } else { (c.x, c.right()) };
        if size <= 0 || size >= length || from >= at && to <= end { return self.clone(); } // il ne resterait rien à voir
        let (low, high, gone) = (at as f64, end as f64, size as f64);
        let map = |v: f64| if v < low { v } else if v < high { low } else { v - gone };
        let near = |p: Point| if rows { pt(p.x, map(p.y)) } else { pt(map(p.x), p.y) };
        let inside = |a: &Annotation| { let r = extent_of(a); !r.is_empty() && if rows { r.top() >= low && r.bottom() <= high } else { r.left() >= low && r.right() <= high } };
        let follow = |a: &Annotation| { let c = center(a); a.moved(near(c) - c) };
        let close = |a: &Annotation| -> Annotation {
            let mut now = match &a.kind {
                Kind::Stroke { highlighter, points } => Annotation { kind: Kind::Stroke { highlighter: *highlighter, points: points.iter().map(|p| near(*p)).collect() }, ..a.clone() },
                Kind::Text { .. } | Kind::Lens { .. } | Kind::Picture { .. } | Kind::Pointer { .. } | Kind::Stamp { .. } | Kind::Step { .. } => follow(a), // ni coupé, ni écrasé
                _ if a.angle != 0.0 => follow(a),
                _ => { let mut a = a.clone(); let (from, to) = a.span_mut().expect("cadre"); (*from, *to) = (near(*from), near(*to)); a }
            };
            match (&mut now.kind, &a.kind) {
                (Kind::Patch { png, .. }, Kind::Patch { from, to, png: old }) => if let Ok(mask) = Mask::of(old, MAX_SIDE, MAX_SIDE) && let Some(rest) = mask.without(Rect::between(*from, *to), rows, at, size) { *png = rest.png(); },
                (Kind::Text { balloon: Some(b), .. }, Kind::Text { balloon: Some(old), .. }) => b.tail = near(old.tail),
                (Kind::Lens { focus, .. }, Kind::Lens { focus: old, .. }) => *focus = near(*old),
                _ => {}
            }
            now
        };
        let (from, to) = (map(from as f64) as i32, map(to as f64) as i32);
        let mut source = self.source.clone();
        if rows { source.height -= size } else { source.width -= size }
        source.cuts.get_or_insert_default().push(Cut { rows, at, size });
        Document { source, crop: if rows { PixelRect { y: from, height: to - from, ..c } } else { PixelRect { x: from, width: to - from, ..c } }, items: self.items.iter().filter(|a| !inside(a)).map(|a| Arc::new(close(a))).collect(), ..self.clone() }
    }
}

/// Les bandes, dans le sens de l'image retournée ou tournée.
fn turned_cuts(image: &ImageRef, flip: bool) -> Option<Vec<Cut>> {
    let (mut width, mut height) = image.uncut();
    Some(image.cuts.as_ref()?.iter().map(|c| {
        let now = match (c.rows, flip) {
            (true, true) => *c,
            (true, false) => Cut { rows: false, at: height - c.at - c.size, size: c.size },
            (false, true) => Cut { at: width - c.at - c.size, ..*c },
            (false, false) => Cut { rows: true, ..*c },
        };
        if c.rows { height -= c.size } else { width -= c.size }
        now
    }).collect())
}
