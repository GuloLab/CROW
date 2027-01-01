//! Choisir, ranger, aligner, grouper et relier.
use super::{Session, Tool};
use crate::{Annotation, Document, Guid, Kind, PixelRect, Point, Rect, Style, Vector, connectors::rounded, geom::{pt, vec2}, render::outline_bounds};
use std::{collections::HashMap, sync::Arc};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Edge { Left, Center, Right, Top, Middle, Bottom }

/// Ce qui se choisit et s'aligne d'un bloc.
fn key(a: &Annotation) -> Guid { a.group.unwrap_or(a.id) }

impl Session {
    pub(super) fn select(&mut self, item: Option<&Annotation>) { self.selected = item.map_or(vec![], |a| self.unit(a)); self.take_style(); }
    /// L'annotation, puis le reste de son groupe.
    pub(super) fn unit(&self, item: &Annotation) -> Vec<Guid> {
        let rest = self.document().items.iter().filter(|a| item.group.is_some() && a.group == item.group && a.id != item.id && a.is_free()).map(|a| a.id);
        std::iter::once(item.id).chain(rest).collect()
    }
    /// Ajoute ces annotations et leurs groupes à `all`, sans double.
    pub(super) fn with_units<'a>(&self, mut all: Vec<Guid>, items: impl IntoIterator<Item = &'a Arc<Annotation>>) -> Vec<Guid> {
        for id in items.into_iter().flat_map(|a| self.unit(a)) { if !all.contains(&id) { all.push(id); } }
        all
    }

    pub fn select_all(&mut self) {
        if !self.ready() { return; }
        self.tool = Tool::Select;
        self.selected = self.document().items.iter().filter(|a| a.is_free()).map(|a| a.id).collect();
        self.take_style();
    }

    /// Choisit ces annotations, depuis la liste des calques.
    pub fn choose(&mut self, ids: &[Guid]) {
        if !self.ready() { return; }
        self.tool = Tool::Select;
        self.selected = self.with_units(vec![], ids.iter().filter_map(|id| self.document().find(*id)).filter(|a| a.is_free()));
        self.take_style();
    }

    /// Choisit l'annotation suivante, ou la précédente, dans l'ordre où elles ont été posées.
    pub fn select_next(&mut self, by: isize) {
        if self.tool == Tool::Crop || !self.ready() { return; }
        self.tool = Tool::Select;
        let d = self.document().clone();
        let free: Vec<_> = d.items.iter().filter(|a| a.is_free()).collect();
        if free.is_empty() { return; }
        let next = match self.selected.first().and_then(|id| free.iter().position(|a| a.id == *id)) {
            Some(i) => (i as isize + by).rem_euclid(free.len() as isize) as usize,
            None if by > 0 => 0,
            None => free.len() - 1,
        };
        self.select(Some(free[next]));
    }

    /// Masque ou verrouille une annotation ; elle cesse alors d'être choisie.
    pub fn set_layer(&mut self, id: Guid, hidden: bool, locked: bool) {
        if !self.ready() { return; }
        if let Some(a) = self.document().find(id) { let now = self.with(Annotation { hidden, locked, ..Annotation::clone(a) }); self.add(now); }
    }

    /// Au-dessus ou au-dessous de tout le reste. Les masques restent devant, les effets et les zones remplies derrière (`render::stacked`).
    pub fn reorder(&mut self, front: bool) {
        if !self.ready() { return; }
        let mut d = Document::clone(self.document());
        d.items.sort_by_key(|a| self.is_chosen(a) == front); // tri stable
        self.add(d);
    }

    pub fn delete(&mut self) {
        if !self.ready() { return; }
        let mut d = Document::clone(self.document());
        d.items.retain(|a| !self.is_chosen(a));
        self.add(d);
    }

    pub fn duplicate(&mut self) {
        if !self.ready() { return; }
        // Les copies d'un groupe forment le leur, et leurs flèches les relient entre elles.
        let mut news = HashMap::new();
        let mut renew = |id: Guid| *news.entry(id).or_insert_with(Guid::new);
        let copies: Vec<_> = self.selection().into_iter().map(|a| {
            let mut copy = a.moved(vec2(16.0, 16.0));
            (copy.id, copy.group) = (renew(a.id), a.group.map(&mut renew));
            if let Some((start, end)) = copy.links_mut() { for link in [start, end] { *link = link.filter(|id| self.selected.contains(id)).map(&mut renew); } }
            Arc::new(copy)
        }).collect();
        if copies.is_empty() { return; }
        self.selected = copies.iter().map(|a| a.id).collect();
        let mut d = Document::clone(self.document());
        d.items.extend(copies);
        self.add(d);
    }

    /// Tourne l'annotation choisie, au clavier.
    pub fn turn(&mut self, by: f64) { if self.ready() { self.change_selected(|a| if a.can_turn() { a.turned_to(a.angle + by) } else { a.clone() }); } }

    /// Redimensionnement au clavier, comme [`Session::nudge`].
    pub fn grow(&mut self, by: Vector) {
        if self.gesture.is_some() { return; }
        self.revision += 1;
        if let Some(f) = self.frame() {
            let corner = self.within(pt(f.right() as f64, f.bottom() as f64) + by);
            self.frame = Some(PixelRect { width: (corner.x as i32 - f.x).max(1), height: (corner.y as i32 - f.y).max(1), ..f });
        } else if self.typing.is_none() && let Some(a) = self.selected() { let now = self.with(a.grown(by)); self.set_draft(now); }
    }

    /// Déplacement au clavier. Une touche maintenue reste un seul geste, jusqu'à `commit`.
    pub fn nudge(&mut self, by: Vector) {
        if self.gesture.is_some() { return; }
        self.revision += 1;
        if let Some(f) = self.frame() { self.shift_frame(f, by); } else if self.typing.is_none() && !self.selected.is_empty() { self.set_draft(self.each(self.document(), |a| self.moved(a, by))); }
    }

    /// Chaque groupe choisi, et chaque annotation seule, avec son cadre.
    fn units(&self) -> Vec<(Guid, Rect)> {
        let mut all: Vec<(Guid, Rect)> = vec![];
        for a in self.selection() {
            let bounds = outline_bounds(a);
            match all.iter_mut().find(|u| u.0 == key(a)) { Some(u) => u.1 = u.1.union(bounds), None => all.push((key(a), bounds)) }
        }
        all.retain(|u| !u.1.is_empty());
        all
    }
    pub fn can_spread(&self) -> bool { self.units().len() > 2 }

    /// Aligne les annotations choisies entre elles ; une seule, sur l'image visible.
    pub fn align(&mut self, edge: Edge) {
        if !self.ready() { return; }
        let units = self.units();
        let all = if units.len() > 1 { units.iter().fold(Rect::EMPTY, |all, u| all.union(u.1)) } else { self.document().crop.to_rect() };
        self.shift(units.iter().map(|(id, r)| (*id, match edge {
            Edge::Left => vec2(all.left() - r.left(), 0.0),
            Edge::Center => vec2(all.center().x - r.center().x, 0.0),
            Edge::Right => vec2(all.right() - r.right(), 0.0),
            Edge::Top => vec2(0.0, all.top() - r.top()),
            Edge::Middle => vec2(0.0, all.center().y - r.center().y),
            Edge::Bottom => vec2(0.0, all.bottom() - r.bottom()),
        })));
    }

    /// Espaces égaux entre les annotations choisies ; les deux extrêmes ne bougent pas. `across` : de gauche à droite, sinon de haut en bas.
    pub fn spread(&mut self, across: bool) {
        if !self.ready() { return; }
        let mut units: Vec<(Guid, f64, f64)> = self.units().into_iter().map(|(id, r)| if across { (id, r.left(), r.width) } else { (id, r.top(), r.height) }).collect();
        units.sort_by(|a, b| (a.1 + a.2 / 2.0).total_cmp(&(b.1 + b.2 / 2.0)));
        let [first, .., last] = &units[..] else { return };
        if units.len() < 3 { return; }
        let mut at = first.1;
        let gap = (last.1 + last.2 - at - units.iter().map(|u| u.2).sum::<f64>()) / (units.len() - 1) as f64; // négatif : elles se recouvrent également
        self.shift(units.iter().map(|(id, from, size)| { let by = at - from; at += size + gap; (*id, if across { vec2(by, 0.0) } else { vec2(0.0, by) }) }));
    }

    /// Par pixels entiers : un bord net le reste.
    fn shift(&mut self, by: impl Iterator<Item = (Guid, Vector)>) {
        let by: HashMap<Guid, Vector> = by.map(|(id, v)| (id, rounded(v.to_point()).to_vector())).filter(|(_, v)| v.length() > 0.0).collect();
        if !by.is_empty() { self.add(self.each(self.document(), |a| by.get(&key(a)).map_or_else(|| a.clone(), |v| self.moved(a, *v)))); }
    }

    /// Un groupe est choisi, et lui seul.
    pub fn is_group(&self) -> bool { let all = self.selection(); all.len() > 1 && all[0].group.is_some() && all.iter().all(|a| a.group == all[0].group) }
    pub fn can_group(&self) -> bool { self.selection().len() > 1 }

    /// Réunit les annotations choisies, ou sépare celles du groupe choisi. Pas de groupe dans un groupe.
    pub fn toggle_group(&mut self) {
        if !self.ready() || !self.can_group() { return; }
        let group = (!self.is_group()).then(Guid::new);
        self.add(self.each(self.document(), |a| Annotation { group, ..a.clone() }));
    }

    /// Formes à relier, dans l'ordre où elles ont été choisies : la plus grande de chaque groupe.
    fn linkable(&self) -> Vec<Guid> {
        let mut units: Vec<(Guid, Option<(f64, Guid)>)> = vec![];
        for a in self.selected.iter().filter_map(|id| self.document().find(*id)) {
            let i = units.iter().position(|u| u.0 == key(a)).unwrap_or_else(|| { units.push((key(a), None)); units.len() - 1 });
            if !a.can_link() { continue; }
            let r = outline_bounds(a);
            let area = if r.is_empty() { 0.0 } else { r.width * r.height };
            if units[i].1.is_none_or(|(best, _)| area > best) { units[i].1 = Some((area, a.id)); }
        }
        units.into_iter().filter_map(|u| u.1).map(|(_, id)| id).collect()
    }
    pub fn can_connect(&self) -> bool { self.typing.is_none() && self.linkable().len() > 1 }

    /// Relie les formes choisies par des flèches, de l'une à la suivante.
    pub fn connect(&mut self) {
        if !self.ready() { return; }
        let forms = self.linkable();
        if forms.len() < 2 { return; }
        let style = Style { fill: None, ..self.looks.common.clone() };
        let arrows: Vec<_> = forms.windows(2).map(|f| Arc::new(Annotation::new(Kind::Arrow { from: Point::default(), to: Point::default(), both: false, start: Some(f[0]), end: Some(f[1]) }, style.clone()))).collect();
        self.selected = arrows.iter().map(|a| a.id).collect();
        let mut d = Document::clone(self.document());
        d.items.extend(arrows);
        self.add(d);
        self.take_style();
    }
}
