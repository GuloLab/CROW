//! Un geste de la souris, de l'appui au relâchement : tracer, déplacer, agrandir, tourner, effacer, recadrer.
use super::{Session, Tool, box_of};
use crate::{Annotation, Document, Guid, Kind, PixelRect, Point, Rect, ShapeKind, Vector, connectors::{self, link_at, rounded}, editing::{center, handles, hit, sides, simplify, snap}, geom::{pt, round, vec2}, render::{outline_bounds, pixel_box, touches}};
use std::sync::Arc;

pub(super) struct Gesture {
    from: Point,
    /// Rayon d'une poignée, en pixels de l'image.
    tolerance: f64,
    act: Act,
    /// Cadre de ce qui bouge, et ceux de ses voisins : calculés au premier besoin, ils ne changent pas pendant le geste.
    around: Option<(Rect, Vec<Rect>)>,
}

/// Les annotations y sont dans leur état du début du geste.
enum Act {
    /// Cadre pour choisir, prendre un morceau ou retirer une bande.
    Box { before: Vec<Guid> },
    /// Dessin en cours, et tous ses points.
    Draw { stroke: Annotation, points: Vec<Point> },
    /// Annotation neuve. Sans poignée, elle suit la souris.
    Create { item: Arc<Annotation>, handle: Option<usize> },
    /// Tout ce qui est choisi.
    Move { item: Arc<Annotation> },
    Resize { item: Arc<Annotation>, handle: usize },
    /// `by` : de la direction de la souris à l'angle de l'annotation.
    Turn { item: Arc<Annotation>, by: f64 },
    /// Gomme : n'emporte que des dessins.
    Erase,
    /// Rien ne suit la souris : un objet effacé d'un clic, ou un texte à écrire au relâchement.
    Click,
    /// Cadre de l'image. Sans poignée, il se déplace.
    Frame { before: Option<PixelRect>, start: Annotation, handle: Option<usize> },
}

/// Direction de la souris vue du centre, en degrés ; 0 vers le haut.
fn bearing(center: Point, at: Point) -> f64 { (at.x - center.x).atan2(center.y - at.y).to_degrees() }
/// Au degré près ; tous les 15° avec Maj, et bien droite si elle l'est presque.
fn steady(angle: f64, constrain: bool) -> f64 {
    let right = round(angle / 90.0) * 90.0;
    if constrain { round(angle / 15.0) * 15.0 } else if (angle - right).abs() < 3.0 { right } else { round(angle) }
}
/// Ce qui a des bords à aligner ; un dessin ou une zone remplie n'en a pas de voulus.
fn has_sides(a: &Annotation) -> bool { !a.hidden && !a.is_line() && !matches!(a.kind, Kind::Stroke { .. } | Kind::Patch { .. } | Kind::Pointer { .. }) }

impl Session {
    /// `tolerance` : rayon d'une poignée, en pixels de l'image. `add` : avec la sélection, ajoute à ce qui est déjà choisi, ou en retire.
    pub fn press(&mut self, at: Point, tolerance: f64, add: bool) {
        if self.gesture.is_some() || self.tool == Tool::Fill { return; }
        self.revision += 1;
        let act = if self.tool == Tool::Crop { self.press_frame(at, tolerance) } else { self.commit(); self.pressed(at, tolerance, add) };
        self.gesture = act.map(|act| Gesture { from: at, tolerance, act, around: None });
    }

    fn pressed(&mut self, at: Point, tolerance: f64, add: bool) -> Option<Act> {
        match self.tool {
            Tool::Eraser => {
                self.selected.clear();
                let top = hit(self.document(), at, tolerance).filter(|a| !matches!(a.kind, Kind::Stroke { .. })).map(|a| a.id);
                let Some(top) = top else { self.erase(at, &[at], tolerance); return Some(Act::Erase) };
                let mut d = Document::clone(self.document()); // un objet s'efface d'un clic, seul : glisser n'emporte que des dessins
                d.items.retain(|a| a.id != top);
                self.set_draft(d);
                return Some(Act::Click);
            }
            Tool::Pen | Tool::Highlighter => { // dessine toujours, même sur une annotation : en écrivant, les traits se croisent
                self.selected.clear();
                let stroke = Annotation::stroke(self.tool == Tool::Highlighter, &[at], self.style().clone());
                self.set_draft(self.plus(stroke.clone()));
                return Some(Act::Draw { stroke, points: vec![at] });
            }
            Tool::Piece | Tool::Strip => return Some(self.boxed()),
            _ => {}
        }
        if self.on_knob(at, tolerance) && let Some(item) = self.selected().cloned() {
            let by = item.angle - bearing(center(&item), at);
            return Some(Act::Turn { item, by });
        }
        if let Some(handle) = self.handle_at(at, tolerance) && let Some(item) = self.selected().cloned() { return Some(Act::Resize { item, handle }); }
        if add && self.tool == Tool::Select {
            let Some(other) = hit(self.document(), at, tolerance).cloned() else { return Some(self.boxed()) };
            if self.selected.contains(&other.id) { let unit = self.unit(&other); self.selected.retain(|id| !unit.contains(id)); } else { self.selected = self.with_units(self.selected.clone(), [&other]); }
            self.take_style();
            return None;
        }
        let tool = self.tool;
        let same_kind = |a: &Annotation| match tool { Tool::Text | Tool::Bubble | Tool::OvalBubble => a.is_text(), Tool::Step => a.is_step(), Tool::Stamp => matches!(a.kind, Kind::Stamp { .. }), _ => true };
        // Quel que soit l'outil : on ajuste souvent ce qu'on vient de poser. Mais un texte ou une étape se pose aussi sur une forme choisie.
        if let Some(item) = self.selection().into_iter().rfind(|a| touches(a, at, tolerance)).filter(|a| same_kind(a)).cloned() { return Some(Act::Move { item }); }
        match tool {
            Tool::Text | Tool::Step | Tool::Stamp | Tool::Bubble | Tool::OvalBubble => {
                let same = self.document().items.iter().rfind(|a| same_kind(a) && a.is_free() && touches(a, at, tolerance)).cloned();
                self.select(same.as_deref());
                if let Some(item) = same { return Some(Act::Move { item }); }
                if tool == Tool::Text { return Some(Act::Click); }
                if tool.is_bubble() { return Some(Act::Create { item: Arc::new(self.new_bubble(rounded(at), self.bubble_step())), handle: None }); }
                let item = self.new_mark(rounded(at));
                self.selected = vec![item.id];
                self.set_draft(self.plus(item.clone())); // posée dès l'appui, ajustable jusqu'au relâchement
                Some(Act::Create { item: Arc::new(item), handle: None })
            }
            Tool::Select => {
                let item = hit(self.document(), at, tolerance).cloned();
                self.select(item.as_deref());
                Some(item.map_or_else(|| self.boxed(), |item| Act::Move { item }))
            }
            _ => {
                self.selected.clear(); // le style est celui de l'outil
                let mut item = self.drawn(rounded(at), rounded(at));
                if item.is_line() && let Some((start, _)) = item.links_mut() { *start = self.link(at, tolerance, None); }
                let handle = Some(handles(&item).len() - 1);
                Some(Act::Create { item: Arc::new(item), handle })
            }
        }
    }

    fn boxed(&self) -> Act { Act::Box { before: self.selected.clone() } }

    /// `constrain` : touche Maj. `passed` : points parcourus depuis le dernier appel, `at` compris : un geste rapide reste rond. Vide, `at` seul.
    pub fn move_to(&mut self, at: Point, constrain: bool, passed: &[Point]) {
        let Some(mut g) = self.gesture.take() else { return };
        self.follow(&mut g, at, constrain, if passed.is_empty() { std::slice::from_ref(&at) } else { passed });
        self.gesture = Some(g);
    }

    fn follow(&mut self, g: &mut Gesture, mut at: Point, constrain: bool, passed: &[Point]) {
        let (from, tolerance, still) = (g.from, g.tolerance, (at - g.from).length() < g.tolerance / 2.0); // une main tremble en cliquant
        match &mut g.act {
            Act::Click => return,
            Act::Erase => { g.from = self.erase(from, passed, tolerance); return; }
            Act::Frame { before, .. } if self.frame == *before && still => return,
            Act::Frame { start, handle, .. } => { self.move_frame(start, *handle, from, at, constrain); return; }
            Act::Box { .. } if self.marquee.is_none() && still => return,
            Act::Box { before } => {
                let area = if self.tool == Tool::Strip { self.band(from, at) } else { Rect::between(from, at) };
                self.marquee = Some(area);
                if self.tool == Tool::Select { self.selected = self.with_units(before.clone(), self.document().items.iter().filter(|a| a.is_free() && area.contains_rect(outline_bounds(a)))); }
                self.revision += 1;
                return;
            }
            Act::Draw { stroke, points } => {
                if constrain { *points = vec![points[0], snap(points[0], at)]; } else { points.extend(passed); }
                self.draft = None;
                self.set_draft(self.plus(traced(stroke, points.as_slice().into())));
                return;
            }
            Act::Create { .. } | Act::Move { .. } | Act::Resize { .. } | Act::Turn { .. } => if self.draft.is_none() && still { return; },
        }
        self.guides.clear();
        if self.magnetic && g.around.is_none() { g.around = Some(self.around()); }
        let (moving, others) = g.around.as_ref().map_or((Rect::EMPTY, &[][..]), |(moving, others)| (*moving, others));
        let (by, current) = (rounded((at - from).to_point()).to_vector(), self.history.current().clone());
        let now = match &g.act {
            Act::Move { .. } => {
                let by = if moving.is_empty() { by } else { by + self.pull(moving.offset(by), others, tolerance, (true, true)) };
                self.set_draft(self.each(&current, |a| self.moved(a, by))); // avec tout ce qui est choisi
                return;
            }
            Act::Turn { item, by } => item.turned_to(steady(by + bearing(center(item), at), constrain)),
            Act::Create { item, handle: None } => {
                let mut now = if item.is_text() { Annotation::clone(item) } else { item.moved(by) };
                if let Kind::Text { at: place, size, .. } = &mut now.kind { *place = rounded(at - vec2(0.0, *size * 0.66)); } // la pointe reste sur ce qu'elle désigne
                now
            }
            Act::Create { item, handle: Some(handle) } | Act::Resize { item, handle } => {
                // Un trait vise où il veut ; une image et un pointeur gardent leurs proportions.
                if !constrain && item.span().is_some() && item.angle == 0.0 && !item.is_line() && !matches!(item.kind, Kind::Pointer { .. } | Kind::Picture { .. }) { at += self.pull(Rect::between(rounded(at), rounded(at)), others, tolerance, sides(*handle)); }
                let fresh_lens = item.is_lens() && matches!(g.act, Act::Create { .. });
                let mut now = if fresh_lens { Annotation { id: item.id, ..Annotation::lens_over(rounded(from), rounded(at), self.looks.zoom, item.style.clone()) } } else { item.resized(*handle, rounded(at), constrain) };
                if now.is_line() && let Some((start, end)) = now.links_mut() { if *handle == 0 { *start = self.link(at, tolerance, *end); } else { *end = self.link(at, tolerance, *start); } }
                now
            }
            _ => return,
        };
        let (id, mut d) = (now.id, Document::clone(&current));
        match d.index_of(id) { Some(i) => d.items[i] = Arc::new(now), None => d.items.push(Arc::new(now)) }
        self.set_draft(d);
        self.selected = vec![id];
    }

    /// `other` : forme de l'autre bout : un trait ne relie pas une forme à elle-même.
    fn link(&self, at: Point, tolerance: f64, other: Option<Guid>) -> Option<Guid> {
        if !self.magnetic { return None; }
        link_at(self.history.current(), at, tolerance).map(|a| a.id).filter(|id| Some(*id) != other)
    }

    /// Cadre de ce qui est choisi, et ceux de tout le reste, image comprise.
    fn around(&self) -> (Rect, Vec<Rect>) {
        let d = self.history.current();
        let (chosen, others): (Vec<_>, Vec<_>) = d.items.iter().filter(|a| has_sides(a)).partition(|a| self.is_chosen(a));
        (chosen.into_iter().fold(Rect::EMPTY, |all, a| all.union(outline_bounds(a))), others.into_iter().map(|a| outline_bounds(a)).chain([d.crop.to_rect()]).collect())
    }
    fn pull(&mut self, moving: Rect, others: &[Rect], tolerance: f64, sides: (bool, bool)) -> Vector {
        if !self.magnetic { return Vector::default(); }
        let (by, guides) = connectors::pull(moving, others, tolerance * 0.75, sides.0, sides.1);
        self.guides = guides;
        by
    }
    pub fn release(&mut self) {
        let Some(g) = self.gesture.take() else { return };
        self.revision += 1;
        self.guides.clear();
        let writes = self.tool == Tool::Text || self.tool.is_bubble();
        match g.act {
            Act::Frame { .. } => {} // reste à valider
            Act::Box { .. } => match (self.tool, self.marquee.take()) {
                (Tool::Strip, Some(band)) => self.take_strip(band),
                (Tool::Piece, Some(area)) => self.take_piece(area),
                _ => self.take_style(),
            },
            Act::Draw { stroke, points } => { // pas choisi : le trait suivant ne doit pas le déplacer
                self.draft = None;
                self.add(self.plus(traced(&stroke, simplify(&points, 0.5).into())));
            }
            Act::Create { item, .. } if item.is_text() => { // posée : au texte, qui fera avec elle une seule étape d'annulation
                let placed = self.draft.take().and_then(|d| d.find(item.id).cloned());
                self.start_typing(placed.unwrap_or(item));
            }
            Act::Click if self.tool == Tool::Text => { let note = self.new_text(rounded(g.from - vec2(0.0, self.looks.text.size * 0.66))); self.start_typing(Arc::new(note)); } // première ligne à hauteur du clic
            Act::Move { item } if writes && self.draft.is_none() => self.start_typing(item),
            Act::Create { .. } | Act::Move { .. } if self.draft.is_none() && (self.tool == Tool::Select || matches!(g.act, Act::Create { .. })) => { // simple clic avec un outil de forme, ou dans une sélection : choisir
                let item = hit(self.document(), g.from, g.tolerance).cloned();
                self.select(item.as_deref());
            }
            _ => { self.commit(); self.take_style(); }
        }
    }

    /// Échap : abandonne le geste, sinon la sélection.
    pub fn cancel(&mut self) {
        self.revision += 1;
        if let Some(g) = self.gesture.take() {
            match g.act { Act::Box { before } => self.selected = before, Act::Frame { before, .. } => self.frame = before, _ => {} }
            (self.marquee, self.draft) = (None, None);
            self.guides.clear();
        } else if self.tool == Tool::Crop { self.frame = None; self.set_tool(Tool::Select); } else { self.commit(); self.selected.clear(); }
    }

    /// `path` : positions de la gomme depuis la dernière fois. Rend la dernière.
    fn erase(&mut self, mut from: Point, path: &[Point], tolerance: f64) -> Point {
        let mut d: Option<Document> = None;
        for &at in path {
            let steps = ((at - from).length() / (tolerance / 2.0).max(0.5)).ceil().max(1.0) as usize; // assez serré pour qu'un geste rapide ne saute rien
            for step in 1..=steps {
                let here = from + (at - from) * (step as f64 / steps as f64);
                let mut i = 0;
                while let Some(a) = d.as_ref().unwrap_or(self.document()).items.get(i).cloned() {
                    let rest = if a.is_free() { a.erased(here, tolerance) } else { None };
                    i += rest.as_ref().map_or(1, |rest| rest.len());
                    if let Some(rest) = rest { let at = i - rest.len(); d.get_or_insert_with(|| Document::clone(self.document())).items.splice(at..=at, rest.into_iter().map(Arc::new)); }
                }
            }
            from = at;
        }
        if let Some(d) = d { self.set_draft(d); }
        from
    }

    /// Bande d'un bord à l'autre de l'image visible, en travers du geste.
    fn band(&self, from: Point, at: Point) -> Rect {
        let (c, a, b) = (self.document().crop.to_rect(), rounded(from), rounded(at));
        if (b.y - a.y).abs() >= (b.x - a.x).abs() { Rect::between(pt(c.x, a.y), pt(c.right(), b.y)) } else { Rect::between(pt(a.x, c.y), pt(b.x, c.bottom())) }.intersect(c)
    }
    /// Retire cette bande de l'image.
    fn take_strip(&mut self, band: Rect) {
        if band.is_empty() { return; }
        let d = self.document();
        let next = if band.width == d.crop.width as f64 { d.without(true, band.y as i32, band.height as i32) } else { d.without(false, band.x as i32, band.width as i32) };
        self.add(next);
    }
}

fn traced(stroke: &Annotation, points: Arc<[Point]>) -> Annotation {
    let Kind::Stroke { highlighter, .. } = stroke.kind else { unreachable!("dessin") };
    Annotation { id: stroke.id, style: stroke.style.clone(), kind: Kind::Stroke { highlighter, points }, ..*stroke }
}

// ---- Cadre de l'image
impl Session {
    fn press_frame(&self, at: Point, tolerance: f64) -> Option<Act> {
        let (handle, frame) = (self.handle_at(at, tolerance), self.frame()?);
        if handle.is_some() || self.frame_moves(at) { return Some(Act::Frame { before: self.frame, start: box_of(frame), handle }); }
        let p = self.within(at);
        Some(Act::Frame { before: self.frame, start: Annotation::shape(ShapeKind::Rectangle, p, p, self.style().clone()), handle: Some(7) })
    }

    /// Ce point saisit le cadre entier. Un cadre qui prend toute l'image n'a nulle part où aller : on en trace un autre.
    pub fn frame_moves(&self, at: Point) -> bool { self.frame().is_some_and(|f| f != self.document().whole() && f.contains(at.x.floor() as i32, at.y.floor() as i32)) }

    fn move_frame(&mut self, start: &Annotation, handle: Option<usize>, from: Point, at: Point, constrain: bool) {
        self.revision += 1;
        let pixels = |r: Rect| PixelRect::new(r.x as i32, r.y as i32, r.width as i32, r.height as i32);
        let Some(handle) = handle else { self.shift_frame(pixels(pixel_box(start)), at - from); return };
        let now = pixels(pixel_box(&start.resized(handle, self.within(at), constrain))).intersect(self.document().whole());
        if !now.is_empty() { self.frame = Some(now); } // jamais moins d'un pixel
    }

    pub(super) fn shift_frame(&mut self, r: PixelRect, by: Vector) {
        let source = &self.document().source;
        let along = |at: i32, by: f64, room: i32| round(at as f64 + by).clamp(0.0, room.max(0) as f64) as i32;
        self.frame = Some(PixelRect { x: along(r.x, by.x, source.width - r.width), y: along(r.y, by.y, source.height - r.height), ..r });
    }

    pub(super) fn within(&self, p: Point) -> Point { let s = &self.document().source; pt(round(p.x).clamp(0.0, s.width as f64), round(p.y).clamp(0.0, s.height as f64)) }

    /// Reprend l'image entière.
    pub fn reset_frame(&mut self) {
        if self.gesture.is_some() || self.tool != Tool::Crop { return; }
        self.frame = Some(self.document().whole());
        self.commit();
    }
}
