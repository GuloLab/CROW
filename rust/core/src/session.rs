//! Gestes de l'éditeur, en pixels de l'image. Un geste, de l'appui au relâchement, n'est qu'une étape d'annulation.
//!
//! La fenêtre appelle une méthode, puis redessine si [`Session::revision`] a changé. Aucun événement.
mod arrange;
mod gesture;

pub use arrange::Edge;

use crate::{Annotation, Balloon, Bitmap, Color, Document, EffectKind, Finish, Guid, Kind, PixelRect, Point, Rect, Result, ShapeKind, StampKind, Style, Vector,
    connectors::{relinked, rounded}, document::MAX_PIXELS, editing::{self, handles}, export, geom::{pt, round, vec2}, history::{History, same}, patch, pen::sk_point, render::{self, outline, touches}, settings::{EffectLook, TextLook}, text::DEFAULT_FONT, theme::StyleTheme};
use gesture::Gesture;
use std::sync::Arc;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum Tool { #[default] Select, Arrow, Line, Rectangle, Ellipse, Text, Step, Pen, Highlighter, Redact, Effect, Crop, DoubleArrow, RoundedRectangle, Triangle, Diamond, Hexagon, Star, Bubble, OvalBubble, Eraser, Fill, Piece, Stamp, Lens, Strip }

impl Tool {
    pub fn shape(self) -> Option<ShapeKind> {
        Some(match self {
            Tool::Line => ShapeKind::Line, Tool::Rectangle => ShapeKind::Rectangle, Tool::RoundedRectangle => ShapeKind::RoundedRectangle, Tool::Ellipse => ShapeKind::Ellipse,
            Tool::Triangle => ShapeKind::Triangle, Tool::Diamond => ShapeKind::Diamond, Tool::Hexagon => ShapeKind::Hexagon, Tool::Star => ShapeKind::Star, _ => return None,
        })
    }
    fn is_bubble(self) -> bool { matches!(self, Tool::Bubble | Tool::OvalBubble) }
}

/// Outils au style distinct : un surligneur est large et clair, un masque est sombre, une bulle a un fond.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum StyleUse { Common, Highlighter, Mask, Bubble, Fill, Stamp }

impl TextLook {
    /// Celui de cette annotation, si c'est un texte.
    pub fn of(a: &Annotation) -> Option<TextLook> {
        let Kind::Text { font, size, bold, italic, align, .. } = &a.kind else { return None };
        Some(TextLook { font: font.clone(), size: *size, bold: *bold, italic: *italic, align: *align })
    }
    fn on(&self, a: &Annotation) -> Annotation {
        let mut a = a.clone();
        if let Kind::Text { font, size, bold, italic, align, .. } = &mut a.kind { (*font, *size, *bold, *italic, *align) = (self.font.clone(), self.size, self.bold, self.italic, self.align); }
        a
    }
}

/// Réglages de la prochaine annotation ; une annotation choisie y met les siens.
#[derive(Clone, Debug, PartialEq)]
pub struct Looks {
    pub common: Style, pub highlighter: Style, pub mask: Style, pub bubble: Style, pub fill: Style, pub stamp: Style,
    pub text: TextLook,
    pub effect: EffectLook,
    pub stamp_kind: StampKind,
    /// Grossissement d'une loupe.
    pub zoom: f64,
    pub step_size: f64,
    pub stamp_size: f64,
}

impl Looks {
    /// Ce style partout ; les autres réglages à leur valeur de départ.
    pub fn new(style: Style) -> Looks {
        Looks {
            highlighter: style.clone(), mask: style.clone(), bubble: style.clone(), fill: style.clone(), common: style, stamp: Style::new(color_of(StampKind::Check), 0.0),
            text: TextLook { font: DEFAULT_FONT.into(), size: 24.0, ..Default::default() }, effect: EffectLook { kind: EffectKind::Blur, strength: 12.0 }, stamp_kind: StampKind::Check, zoom: 2.0, step_size: 36.0, stamp_size: 48.0,
        }
    }
    pub fn of(&self, usage: StyleUse) -> &Style {
        match usage { StyleUse::Common => &self.common, StyleUse::Highlighter => &self.highlighter, StyleUse::Mask => &self.mask, StyleUse::Bubble => &self.bubble, StyleUse::Fill => &self.fill, StyleUse::Stamp => &self.stamp }
    }
    fn of_mut(&mut self, usage: StyleUse) -> &mut Style {
        match usage { StyleUse::Common => &mut self.common, StyleUse::Highlighter => &mut self.highlighter, StyleUse::Mask => &mut self.mask, StyleUse::Bubble => &mut self.bubble, StyleUse::Fill => &mut self.fill, StyleUse::Stamp => &mut self.stamp }
    }
}

/// Couleur attendue pour ce signe.
pub fn color_of(kind: StampKind) -> Color {
    Color::from_u32(match kind {
        StampKind::Check => 0xFF2E_9E44, StampKind::Question => 0xFF8E_44C9, StampKind::Info => 0xFF1E_73E8,
        StampKind::Warning | StampKind::Star => 0xFFFF_B000, StampKind::Bolt => 0xFFF2_711C, StampKind::Cross | StampKind::Heart => 0xFFE5_3935,
    })
}

/// Annotation qui cache l'image sous elle.
pub fn hides(a: &Annotation) -> bool { matches!(a.kind, Kind::Patch { .. } | Kind::Redaction { .. } | Kind::Picture { .. }) || matches!(a.kind, Kind::Effect { .. }) && !a.is_spotlight() }

/// Distance de la poignée de rotation, en rayons de poignée.
pub const KNOB_REACH: f64 = 3.0;

pub struct Session {
    history: History,
    image: Bitmap,
    /// Geste en cours.
    draft: Option<Arc<Document>>,
    tool: Tool,
    looks: Looks,
    /// En tête, l'annotation désignée ; les autres sont de son groupe ou ajoutées.
    // ponytail: liste parcourue pour chaque annotation ; un ensemble si l'on en choisit des milliers.
    selected: Vec<Guid>,
    /// Texte en cours de saisie. Il n'entre dans le document qu'à `commit` : la saisie entière est une seule étape.
    typing: Option<Arc<Annotation>>,
    /// Cadre en cours de réglage.
    frame: Option<PixelRect>,
    gesture: Option<Gesture>,
    marquee: Option<Rect>,
    guides: Vec<(Point, Point)>,
    revision: u64,
    /// Ce qui bouge s'aligne sur ses voisins, et un bout de flèche se relie à la forme qu'il touche.
    pub magnetic: bool,
}

// ---- Ce que montre la fenêtre
impl Session {
    /// `image` : celle d'origine, pour les outils qui en prennent les pixels.
    pub fn new(start: impl Into<Arc<Document>>, image: Bitmap, looks: Looks) -> Session {
        Session { history: History::new(start.into()), image, draft: None, tool: Tool::Select, looks, selected: vec![], typing: None, frame: None, gesture: None, marquee: None, guides: vec![], revision: 0, magnetic: false }
    }

    /// Change dès que l'affichage peut avoir changé : document, choix, cadre, repères ou réglages. Un mouvement de souris sans effet n'y touche pas.
    pub fn revision(&self) -> u64 { self.revision }
    pub fn document(&self) -> &Arc<Document> { self.draft.as_ref().unwrap_or(self.history.current()) }
    pub fn image(&self) -> &Bitmap { &self.image }
    pub fn tool(&self) -> Tool { self.tool }
    pub fn looks(&self) -> &Looks { &self.looks }
    pub fn typing(&self) -> Option<&Arc<Annotation>> { self.typing.as_ref() }
    /// Cadre tracé à la souris pour choisir, prendre un morceau d'image ou en retirer une bande.
    pub fn marquee(&self) -> Option<Rect> { self.marquee }
    /// Alignements trouvés pendant le geste, à montrer.
    pub fn guides(&self) -> &[(Point, Point)] { &self.guides }
    pub fn can_undo(&self) -> bool { self.history.can_undo() || self.draft.is_some() || self.typing.is_some() || self.frame.is_some_and(|f| f != self.document().crop) }
    pub fn can_redo(&self) -> bool { self.history.can_redo() }

    /// Document à sauvegarder : comme si la saisie d'un texte s'arrêtait maintenant.
    pub fn latest(&self) -> Arc<Document> {
        let Some(note) = &self.typing else { return self.document().clone() };
        self.with_note(note, !matches!(&note.kind, Kind::Text { text, .. } if text.trim().is_empty()))
    }

    /// Document à l'écran : l'image entière pendant le recadrage ; le texte en cours de saisie est montré par la zone de saisie, sauf dans une bulle, qui suit la frappe.
    pub fn shown(&self) -> Arc<Document> {
        let d = self.document();
        if self.frame().is_some() { return Arc::new(Document { crop: d.whole(), finish: None, ..Document::clone(d) }); }
        let Some(note) = &self.typing else { return d.clone() };
        self.with_note(note, matches!(note.kind, Kind::Text { balloon: Some(_), .. }))
    }

    /// Le document où ce texte est à jour, ou absent.
    fn with_note(&self, note: &Arc<Annotation>, kept: bool) -> Arc<Document> {
        let mut d = Document::clone(self.document());
        match (d.index_of(note.id), kept) {
            (Some(i), true) => d.items[i] = note.clone(),
            (Some(i), false) => { d.items.remove(i); }
            (None, true) => d.items.push(note.clone()),
            (None, false) => {}
        }
        Arc::new(d)
    }

    /// Cadre à régler, avec l'outil de recadrage. Il n'entre dans le document qu'à `commit`.
    pub fn frame(&self) -> Option<PixelRect> { (self.tool == Tool::Crop).then(|| self.frame.unwrap_or(self.document().crop)) }

    /// Annotations choisies, de la plus basse à la plus haute.
    pub fn selection(&self) -> Vec<&Arc<Annotation>> {
        if let Some(note) = &self.typing { return vec![note]; }
        if self.selected.is_empty() { return vec![]; }
        self.document().items.iter().filter(|a| self.is_chosen(a)).collect()
    }
    /// L'annotation choisie, si elle est seule.
    pub fn selected(&self) -> Option<&Arc<Annotation>> { if let [only] = self.selection()[..] { Some(only) } else { None } }
    fn is_chosen(&self, a: &Annotation) -> bool { a.is_free() && self.selected.contains(&a.id) }

    /// Formes auxquelles la flèche choisie est reliée.
    pub fn linked(&self) -> Vec<&Arc<Annotation>> {
        let (start, end) = self.selected().map_or((None, None), |a| a.links());
        [start, end].into_iter().flatten().filter_map(|id| self.document().find(id)).collect()
    }

    /// Poignées à l'écran : celles du cadre à régler, ou de l'annotation choisie.
    pub fn handles(&self) -> Vec<Point> {
        if let Some(f) = self.frame() { return handles(&box_of(f)); }
        if self.typing.is_some() { return vec![]; }
        self.selected().map_or(vec![], |a| handles(a))
    }
    /// Poignée sous ce point. À égalité, la dernière : une forme toute petite se redimensionne alors du côté où elle a été tracée.
    pub fn handle_at(&self, at: Point, tolerance: f64) -> Option<usize> {
        let near = self.handles().into_iter().map(|h| (h - at).length()).enumerate().filter(|(_, d)| *d <= tolerance);
        near.reduce(|best, h| if h.1 <= best.1 { h } else { best }).map(|(i, _)| i)
    }
    pub fn on_knob(&self, at: Point, tolerance: f64) -> bool {
        self.typing.is_none() && self.frame().is_none() && self.selected().and_then(|a| editing::knob(a, KNOB_REACH * tolerance, self.document().crop)).is_some_and(|knob| (at - knob).length() <= tolerance)
    }

    /// Réglages concernés : ceux de l'annotation choisie, sinon ceux de l'outil.
    pub fn style_use(&self) -> StyleUse {
        match self.selected().map(|a| &a.kind) {
            None => match self.tool { Tool::Highlighter => StyleUse::Highlighter, Tool::Redact => StyleUse::Mask, Tool::Bubble | Tool::OvalBubble => StyleUse::Bubble, Tool::Fill => StyleUse::Fill, Tool::Stamp => StyleUse::Stamp, _ => StyleUse::Common },
            Some(Kind::Stroke { highlighter: true, .. }) => StyleUse::Highlighter,
            Some(Kind::Redaction { .. }) => StyleUse::Mask,
            Some(Kind::Text { balloon: Some(_), .. }) => StyleUse::Bubble,
            Some(Kind::Patch { .. }) => StyleUse::Fill,
            Some(Kind::Stamp { .. }) => StyleUse::Stamp,
            _ => StyleUse::Common,
        }
    }
    /// Style de la prochaine annotation ; aussi celui de l'annotation choisie.
    pub fn style(&self) -> &Style { self.looks.of(self.style_use()) }
}

// ---- Étapes
impl Session {
    /// Avant toute opération : termine ce qui était en cours. Faux pendant un geste, que rien d'autre ne doit troubler.
    fn ready(&mut self) -> bool {
        if self.gesture.is_some() { return false; }
        self.commit();
        self.revision += 1;
        true
    }

    /// Fin d'un geste au clavier, d'une saisie ou d'un recadrage. Un texte vide disparaît ; ce qui est revenu à son point de départ ne fait pas d'étape.
    pub fn commit(&mut self) {
        if self.gesture.is_some() { return; }
        if let Some(crop) = self.frame.take() { self.add(Document { crop, ..Document::clone(self.history.current()) }); }
        if self.typing.is_some() {
            let done = self.latest();
            self.typing = None;
            self.add(Arc::unwrap_or_clone(done));
        }
        if let Some(draft) = self.draft.take() { self.add(Arc::unwrap_or_clone(draft)); }
    }

    fn add(&mut self, document: Document) { self.history.add(document); self.revision += 1; }
    fn set_draft(&mut self, document: Document) { self.draft = Some(Arc::new(relinked(document))); self.revision += 1; }

    /// Repart de ce document et de cette image, sans retour possible.
    pub fn restart(&mut self, document: Document, image: Bitmap) {
        if self.gesture.is_some() { self.cancel(); } // il portait sur l'ancienne image
        self.commit();
        self.selected.clear();
        self.add(document);
        self.history.clear();
        self.image = image;
    }

    pub fn undo(&mut self) { if self.ready() { self.history.undo(); self.take_style(); } }
    pub fn redo(&mut self) { if self.ready() { self.history.redo(); self.take_style(); } }

    /// Document changé d'un bloc, comme ses étiquettes ou son étape de guide.
    pub fn note(&mut self, change: impl FnOnce(&Document) -> Document) { if self.ready() { let next = change(self.document()); self.add(next); } }

    /// Cadre, ombre et taille de l'image en sortie.
    pub fn set_finish(&mut self, finish: Finish) {
        let now = Finish { color: if finish.border == 0 { Finish::NONE.color } else { finish.color }, ..finish };
        self.note(|d| Document { finish: (now != Finish::NONE).then_some(now), ..d.clone() });
    }

    /// Tourne l'image entière vers la droite, ou échange sa gauche et sa droite.
    pub fn turn_image(&mut self, flip: bool) { self.note(|d| d.turned(flip)); }

    /// Le document avec cette annotation en plus.
    fn plus(&self, item: Annotation) -> Document { let mut d = Document::clone(self.document()); d.items.push(Arc::new(item)); d }
    /// Le document où cette annotation remplace la sienne.
    fn with(&self, item: Annotation) -> Document {
        let mut d = Document::clone(self.document());
        if let Some(i) = d.index_of(item.id) { d.items[i] = Arc::new(item); }
        d
    }
    /// Le document où chaque annotation choisie est changée.
    fn each(&self, document: &Document, change: impl Fn(&Annotation) -> Annotation) -> Document {
        let mut d = document.clone();
        for a in d.items.iter_mut().filter(|a| self.is_chosen(a)) { *a = Arc::new(change(a)); }
        d
    }
    /// Une flèche déplacée sans aucune de ses formes s'en détache : elle y reviendrait aussitôt.
    fn moved(&self, a: &Annotation, by: Vector) -> Annotation {
        let mut now = a.moved(by);
        if let Some((start, end)) = now.links_mut() && ![*start, *end].iter().flatten().any(|id| self.selected.contains(id)) { (*start, *end) = (None, None); }
        now
    }
}

// ---- Outil, réglages et texte
impl Session {
    pub fn set_tool(&mut self, tool: Tool) {
        if tool == self.tool || !self.ready() { return; }
        self.tool = tool;
        if tool != Tool::Select { self.selected.clear(); } // la barre montre alors les réglages du nouvel outil
    }

    /// `change` : appliqué à chaque annotation choisie : changer une couleur garde les épaisseurs.
    /// `live` : réglage en cours, comme une jauge que l'on glisse : une seule étape d'annulation, à `commit`.
    pub fn set_style(&mut self, live: bool, change: impl Fn(&mut Style)) {
        if self.gesture.is_some() { return; }
        self.revision += 1;
        let usage = self.style_use();
        change(self.looks.of_mut(usage));
        if let Some(note) = &mut self.typing { Arc::make_mut(note).style = self.looks.of(usage).clone(); return; }
        if !live { self.commit(); }
        let done = self.each(self.document(), |a| {
            let mut a = a.clone();
            if !matches!(a.kind, Kind::Pointer { .. } | Kind::Picture { .. } | Kind::Effect { .. }) { change(&mut a.style); }
            a
        });
        if !live { self.add(done); } else if !same(&done, self.document()) { self.set_draft(done); }
    }

    pub fn set_look(&mut self, look: TextLook) {
        if self.gesture.is_some() { return; }
        self.revision += 1;
        if let Some(note) = &mut self.typing { *note = Arc::new(look.on(note)); } else { self.commit(); self.change_selected(|a| look.on(a)); }
        self.looks.text = look;
    }

    pub fn set_effect(&mut self, look: EffectLook) {
        if !self.ready() { return; }
        self.looks.effect = look;
        self.change_selected(|a| { let mut a = a.clone(); if let Kind::Effect { effect, strength, .. } = &mut a.kind { (*effect, *strength) = (look.kind, look.strength); } a });
    }

    /// Signe du tampon choisi, ou du prochain ; il prend sa couleur habituelle.
    pub fn set_stamp(&mut self, kind: StampKind) {
        if !self.ready() { return; }
        self.looks.stamp_kind = kind;
        self.looks.stamp.color = color_of(kind);
        self.change_selected(|a| { let mut a = a.clone(); if let Kind::Stamp { stamp, .. } = &mut a.kind && *stamp != kind { *stamp = kind; a.style.color = color_of(kind); } a });
    }

    /// Grossissement de la loupe choisie, ou de la prochaine.
    pub fn set_zoom(&mut self, by: f64) {
        if !self.ready() { return; }
        self.looks.zoom = by;
        self.change_selected(|a| { let mut a = a.clone(); if let Kind::Lens { zoom, .. } = &mut a.kind { *zoom = by; } a });
    }

    fn change_selected(&mut self, change: impl FnOnce(&Annotation) -> Annotation) { if let Some(a) = self.selected() { let now = self.with(change(a)); self.add(now); } }

    /// Applique un thème aux annotations choisies, ou à toutes, et aux prochaines.
    pub fn apply(&mut self, theme: &StyleTheme) {
        if !self.ready() { return; }
        let looks = &mut self.looks;
        (looks.common, looks.bubble) = (theme.on_shapes(&looks.common), theme.on_bubbles(&looks.bubble));
        (looks.highlighter.color, looks.text.font) = (theme.accent, theme.font.clone());
        let mut d = Document::clone(self.document());
        for a in d.items.iter_mut().filter(|a| !a.locked && (self.selected.is_empty() || self.selected.contains(&a.id))) { *a = Arc::new(theme.on(a)); }
        self.add(d);
    }

    /// Les réglages deviennent ceux de l'annotation choisie.
    fn take_style(&mut self) {
        let Some(a) = self.selected().cloned() else { return };
        match &a.kind {
            Kind::Pointer { .. } | Kind::Picture { .. } => return, // sans style
            Kind::Effect { effect, strength, .. } => { self.looks.effect = EffectLook { kind: *effect, strength: *strength }; return; } // sa couleur ne sert à rien
            Kind::Step { size, .. } => self.looks.step_size = *size,
            Kind::Stamp { stamp, from, to } => (self.looks.stamp_kind, self.looks.stamp_size) = (*stamp, (to.x - from.x).abs().max(16.0)),
            Kind::Lens { zoom, .. } => self.looks.zoom = *zoom,
            _ => if let Some(look) = TextLook::of(&a) { self.looks.text = look; },
        }
        *self.looks.of_mut(self.style_use()) = a.style.clone();
    }

    /// Ouvre la saisie d'un texte, nouveau ou déjà posé.
    pub fn start_typing(&mut self, note: Arc<Annotation>) {
        if !self.ready() { return; }
        self.selected = vec![note.id];
        self.typing = Some(note);
        self.take_style();
    }

    /// Texte tapé jusqu'ici.
    pub fn set_text(&mut self, typed: &str) {
        let Some(note) = &mut self.typing else { return };
        if let Kind::Text { text, .. } = &mut Arc::make_mut(note).kind { *text = typed.replace("\r\n", "\n").replace(['\r', '\u{c}', '\u{85}', '\u{2028}', '\u{2029}'], "\n"); }
        self.revision += 1;
    }

    fn new_text(&self, at: Point) -> Annotation { self.looks.text.on(&Annotation::text(at, "", "", 0.0, self.style().clone())) }
    /// `by` : de ce que désigne la bulle à son texte.
    fn new_bubble(&self, tail: Point, by: Vector) -> Annotation {
        let mut a = self.new_text(rounded(tail + by));
        if let Kind::Text { balloon, .. } = &mut a.kind { *balloon = Some(Balloon { tail, oval: self.tool == Tool::OvalBubble }); }
        a
    }
    /// Place d'une bulle posée d'un simple clic.
    fn bubble_step(&self) -> Vector { vec2(self.looks.text.size, -3.0 * self.looks.text.size) }
    fn new_mark(&self, at: Point) -> Annotation {
        let (style, half) = (self.style().clone(), vec2(self.looks.stamp_size, self.looks.stamp_size) / 2.0);
        if self.tool == Tool::Step { Annotation::step(at, self.looks.step_size, style) } else { Annotation::new(Kind::Stamp { stamp: self.looks.stamp_kind, from: at - half, to: at + half }, style) }
    }
    fn drawn(&self, from: Point, to: Point) -> Annotation {
        let style = self.style().clone();
        match self.tool {
            Tool::Arrow => Annotation::arrow(from, to, style),
            Tool::DoubleArrow => Annotation::new(Kind::Arrow { from, to, both: true, start: None, end: None }, style),
            Tool::Lens => Annotation::lens_over(from, to, self.looks.zoom, Style { fill: None, ..style }),
            Tool::Redact => Annotation::redaction(from, to, style),
            Tool::Effect => Annotation::effect(self.looks.effect.kind, from, to, self.looks.effect.strength, style),
            tool => Annotation::shape(tool.shape().expect("outil de forme"), from, to, style),
        }
    }
}

// ---- Poser sans geste
impl Session {
    /// Verse la couleur : sur l'annotation à cet endroit, même sans fond, sinon sur l'image.
    pub fn fill_at(&mut self, at: Point, tolerance: f64) {
        if self.tool != Tool::Fill || !self.ready() { return; }
        self.selected.clear();
        let (d, style) = (self.document().clone(), self.style().clone());
        let inside = |a: &Annotation| matches!(a.kind, Kind::Shape { .. } | Kind::Text { .. }) && outline(a).contains(sk_point(at));
        let Some(item) = render::stacked(&d).into_iter().rev().find(|a| a.is_free() && (touches(a, at, tolerance) || inside(a))) else {
            if let Some(patch) = patch::around(&render::oriented(&self.image, &d.source), at, style) { self.add(self.plus(patch)); }
            return;
        };
        let mut item = Annotation::clone(item);
        match &item.kind {
            Kind::Effect { .. } | Kind::Pointer { .. } | Kind::Picture { .. } => return,
            Kind::Shape { shape: ShapeKind::Line, .. } => item.style.color = style.color,
            Kind::Shape { .. } | Kind::Text { .. } => item.style.fill = Some(style.color),
            _ => item.style.color = style.color,
        }
        self.add(self.with(item));
    }

    /// Cache ces zones sous des masques, d'un seul geste à annuler, et les choisit.
    pub fn mask(&mut self, zones: impl IntoIterator<Item = Rect>) {
        if !self.ready() { return; }
        let masks: Vec<_> = zones.into_iter().map(|z| Arc::new(Annotation::redaction(z.top_left(), z.bottom_right(), self.looks.mask.clone()))).collect();
        if masks.is_empty() { return; }
        self.tool = Tool::Select;
        self.selected = masks.iter().map(|m| m.id).collect();
        let mut d = Document::clone(self.document());
        d.items.extend(masks);
        self.add(d);
    }

    /// Pose une annotation sans souris, au centre de ce qui est visible et prête à être déplacée. `length` : sa longueur, en pixels de l'image.
    pub fn place(&mut self, center: Point, length: f64) {
        if matches!(self.tool, Tool::Select | Tool::Crop | Tool::Eraser | Tool::Fill | Tool::Strip) || !self.ready() { return; }
        self.selected.clear(); // le style est celui de l'outil
        let crop = self.document().crop.to_rect();
        let at = rounded(pt(center.x.clamp(crop.x, crop.right()), center.y.clamp(crop.y, crop.bottom())));
        let half = vec2((length.min(crop.width / 2.0) / 2.0).ceil(), ((length * 0.6).min(crop.height / 2.0) / 2.0).ceil());
        let across = vec2(half.x, 0.0);
        let item = match self.tool {
            Tool::Piece => return self.take_piece(Rect::between(at - half, at + half)),
            Tool::Text => return self.start_typing(Arc::new(self.new_text(at))),
            Tool::Bubble | Tool::OvalBubble => return self.start_typing(Arc::new(self.new_bubble(at, self.bubble_step()))),
            Tool::Step | Tool::Stamp => self.new_mark(at),
            Tool::Pen | Tool::Highlighter => Annotation::stroke(self.tool == Tool::Highlighter, &[at - across, at + across], self.style().clone()),
            _ => self.drawn(at - half, at + half),
        };
        let id = item.id;
        self.add(self.plus(item));
        self.selected = vec![id];
    }

    /// Fait un objet de cette partie de l'image : sans les annotations, mais avec les masques. Le morceau ne doit pas livrer ce qu'ils cachent.
    fn take_piece(&mut self, area: Rect) {
        let d = self.document();
        let area = area.intersect(d.crop.to_rect());
        if area.is_empty() { return; }
        let r = PixelRect::from_edges(area.left().floor() as i32, area.top().floor() as i32, area.right().ceil() as i32, area.bottom().ceil() as i32);
        if r.is_empty() { return; }
        let seen = Document { crop: r, items: d.items.iter().filter(|a| hides(a)).cloned().collect(), ..Document::clone(d) };
        let (png, place) = (export::png(&render::flatten(&seen, &self.image)), r.to_rect());
        self.add_picture(Annotation::picture(png, place.top_left(), place.bottom_right())); // sur place : il ne reste qu'à le déplacer
    }

    /// Ajoute une image au centre de ce qui est visible, réduite si elle dépasse du cadre. `false` si le projet en contient déjà trop.
    pub fn insert(&mut self, png: Vec<u8>, center: Point) -> Result<bool> {
        if !self.ready() { return Ok(false); }
        let mut picture = Annotation::picture(png, Point::default(), Point::default());
        let Kind::Picture { from, to, png, .. } = &mut picture.kind else { unreachable!("image") };
        let (width, height) = render::check_picture(png)?;
        let (width, height, crop) = (width as f64, height as f64, self.document().crop.to_rect());
        let scale = (crop.width / width).min(crop.height / height).min(1.0);
        let size = vec2(round(width * scale).max(1.0), round(height * scale).max(1.0));
        let mut at = rounded(center - size / 2.0);
        at = pt(at.x.min(crop.right() - size.x).max(crop.x), at.y.min(crop.bottom() - size.y).max(crop.y));
        while self.document().items.iter().any(|a| matches!(a.kind, Kind::Picture { from, .. } if from == at)) { at += vec2(16.0, 16.0); } // collée deux fois : les deux se voient
        (*from, *to) = (at, at + size);
        Ok(self.add_picture(picture))
    }

    fn add_picture(&mut self, picture: Annotation) -> bool {
        let (id, d) = (picture.id, self.plus(picture));
        let pixels: i64 = d.pictures().iter().filter_map(|(_, png)| render::check_picture(png).ok()).map(|(w, h)| w as i64 * h as i64).sum();
        if pixels > MAX_PIXELS { return false; } // le projet ne se rouvrirait plus
        self.add(d);
        self.tool = Tool::Select;
        self.selected = vec![id];
        true
    }
}

fn box_of(r: PixelRect) -> Annotation { let r = r.to_rect(); Annotation::shape(ShapeKind::Rectangle, r.top_left(), r.bottom_right(), Style::new(Color::default(), 0.0)) }
