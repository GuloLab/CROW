//! Ce qui se pose sur l'image. Coordonnées en pixels de l'image d'origine, quel que soit le cadre.
use crate::{Color, Guid, Png, Point, Vector, bitmap::sha256, geom::{round, vec2}};
use serde::{Deserialize, Serialize};
use std::sync::Arc;

macro_rules! names { ($($(#[$meta:meta])* $name:ident { $first:ident $(, $other:ident)* $(,)? })*) => { $(
    $(#[$meta])*
    #[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
    #[serde(rename_all = "camelCase")]
    pub enum $name { #[default] $first, $($other),* }
    impl $name { pub const ALL: &[$name] = &[$name::$first, $($name::$other),*]; }
)* } }
names! {
    Dash { Solid, Dashed, Dotted }
    ShapeKind { Line, Rectangle, Ellipse, RoundedRectangle, Triangle, Diamond, Hexagon, Star }
    EffectKind { Blur, Pixelate, Spotlight }
    StampKind { Check, Cross, Warning, Question, Info, Star, Heart, Bolt }
    TextAlign { Left, Center, Right }
}

pub(crate) fn is_default<T: Default + PartialEq>(v: &T) -> bool { *v == T::default() }

/// Ce qui vaut sa valeur par défaut est absent du projet : il reste lisible par une version plus ancienne.
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Style {
    /// Trait, texte, pastille ou masque. Son opacité ne concerne que lui.
    pub color: Color,
    #[serde(serialize_with = "crate::json::number")]
    pub thickness: f64,
    /// Intérieur d'une forme ou fond d'un texte, avec sa propre opacité.
    #[serde(deserialize_with = "present")] // écrit même sans couleur, et exigé à la lecture
    pub fill: Option<Color>,
    #[serde(default, skip_serializing_if = "is_default")]
    pub dash: Dash,
    #[serde(default, skip_serializing_if = "is_default")]
    pub shadow: bool,
}
fn present<'de, D: serde::Deserializer<'de>, T: Deserialize<'de>>(d: D) -> Result<Option<T>, D::Error> { Option::deserialize(d) }

impl Style {
    pub const fn new(color: Color, thickness: f64) -> Style { Style { color, thickness, fill: None, dash: Dash::Solid, shadow: false } }
    pub const fn filled(color: Color, thickness: f64, fill: Color) -> Style { Style { fill: Some(fill), ..Style::new(color, thickness) } }
}

/// Bulle autour d'un texte. Elle suit sa taille.
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Balloon {
    /// Ce que la bulle désigne.
    pub tail: Point,
    pub oval: bool,
}

/// Élément posé sur l'image.
#[derive(Clone, Debug, PartialEq)]
pub struct Annotation {
    pub id: Guid,
    pub style: Style,
    /// Degrés, dans le sens des aiguilles d'une montre, autour du centre. Toujours 0 si elle ne tourne pas, ou pour un dessin, dont les points tournent.
    pub angle: f64,
    /// Commun aux annotations qui se choisissent et se déplacent ensemble.
    pub group: Option<Guid>,
    /// Retirée de l'image sans être supprimée, copie et export compris.
    pub hidden: bool,
    /// Visible, mais aucun geste ne l'atteint.
    pub locked: bool,
    pub kind: Kind,
}

/// `from` et `to` : extrémités d'un trait, ou coins opposés d'un cadre, dans n'importe quel ordre.
#[derive(Clone, Debug, PartialEq)]
pub enum Kind {
    /// `to` : pointe ; `both` : une pointe à chaque bout. `start` et `end` : formes reliées.
    Arrow { from: Point, to: Point, both: bool, start: Option<Guid>, end: Option<Guid> },
    /// `start` et `end` : seulement pour une ligne.
    Shape { shape: ShapeKind, from: Point, to: Point, start: Option<Guid>, end: Option<Guid> },
    /// `at` : coin haut gauche ; `size` : hauteur de police, en pixels de l'image ; `align` : des lignes entre elles.
    Text { at: Point, text: String, font: String, size: f64, bold: bool, italic: bool, align: TextAlign, balloon: Option<Balloon> },
    /// Pastille numérotée. Son numéro vient de l'ordre du document, il n'est jamais stocké. `at` : centre ; `size` : diamètre.
    Step { at: Point, size: f64 },
    /// `highlighter` : laisse voir l'image dessous.
    Stroke { highlighter: bool, points: Arc<[Point]> },
    /// Masque opaque, au-dessus de tout : cache réellement, contrairement à un effet.
    Redaction { from: Point, to: Point },
    /// Effet visuel, sous les annotations : ne protège pas un secret. `strength` : rayon du flou ou côté d'un carreau ; pour un projecteur, part de noir en pour cent.
    Effect { effect: EffectKind, from: Point, to: Point, strength: f64 },
    /// Pointeur de la souris relevé à la capture, posé par-dessus l'image.
    Pointer { from: Point, to: Point, png: Png },
    /// Zone de l'image recouverte d'une couleur, sous les annotations. Les pixels blancs du PNG sont recouverts.
    Patch { from: Point, to: Point, png: Png },
    /// Image ajoutée. Ses pixels sont un fichier à part dans le projet, désigné par son empreinte.
    Picture { from: Point, to: Point, sha256: String, mirrored: bool, png: Png },
    /// Signe prêt à poser, dessiné par CROW.
    Stamp { stamp: StampKind, from: Point, to: Point },
    /// Montre agrandie une partie de l'image. `focus` : milieu de ce qu'elle montre, qui ne bouge pas avec elle.
    Lens { from: Point, to: Point, focus: Point, zoom: f64 },
}

impl Annotation {
    pub fn new(kind: Kind, style: Style) -> Annotation { Annotation { id: Guid::new(), style, angle: 0.0, group: None, hidden: false, locked: false, kind } }
    pub fn arrow(from: Point, to: Point, style: Style) -> Annotation { Self::new(Kind::Arrow { from, to, both: false, start: None, end: None }, style) }
    pub fn shape(shape: ShapeKind, from: Point, to: Point, style: Style) -> Annotation { Self::new(Kind::Shape { shape, from, to, start: None, end: None }, style) }
    pub fn text(at: Point, text: &str, font: &str, size: f64, style: Style) -> Annotation {
        Self::new(Kind::Text { at, text: text.into(), font: font.into(), size, bold: false, italic: false, align: TextAlign::Left, balloon: None }, style)
    }
    pub fn step(at: Point, size: f64, style: Style) -> Annotation { Self::new(Kind::Step { at, size }, style) }
    pub fn stroke(highlighter: bool, points: &[Point], style: Style) -> Annotation { Self::new(Kind::Stroke { highlighter, points: points.into() }, style) }
    pub fn redaction(from: Point, to: Point, style: Style) -> Annotation { Self::new(Kind::Redaction { from, to }, style) }
    pub fn effect(effect: EffectKind, from: Point, to: Point, strength: f64, style: Style) -> Annotation { Self::new(Kind::Effect { effect, from, to, strength }, style) }
    pub fn picture(png: Vec<u8>, from: Point, to: Point) -> Annotation {
        Self::new(Kind::Picture { from, to, sha256: sha256(&png), mirrored: false, png: Png::new(png) }, Style::new(Color::default(), 0.0))
    }
    /// Loupe posée juste sur le carré tracé, qu'elle recouvre en l'agrandissant.
    pub fn lens_over(from: Point, to: Point, zoom: f64, style: Style) -> Annotation {
        let half = round((to.x - from.x).abs().max((to.y - from.y).abs()) / 2.0);
        let focus = from + vec2(if to.x < from.x { -half } else { half }, if to.y < from.y { -half } else { half });
        let reach = vec2(half, half) * zoom;
        Self::new(Kind::Lens { from: focus - reach, to: focus + reach, focus, zoom }, style)
    }

    /// Peut être choisie et changée.
    pub fn is_free(&self) -> bool { !self.hidden && !self.locked }

    /// Ses deux points, si elle est définie ainsi.
    pub fn span(&self) -> Option<(Point, Point)> {
        use Kind::*;
        match &self.kind {
            Arrow { from, to, .. } | Shape { from, to, .. } | Redaction { from, to } | Effect { from, to, .. } | Pointer { from, to, .. } | Patch { from, to, .. } | Picture { from, to, .. } | Stamp { from, to, .. } | Lens { from, to, .. } => Some((*from, *to)),
            Text { .. } | Step { .. } | Stroke { .. } => None,
        }
    }
    pub fn span_mut(&mut self) -> Option<(&mut Point, &mut Point)> {
        use Kind::*;
        match &mut self.kind {
            Arrow { from, to, .. } | Shape { from, to, .. } | Redaction { from, to } | Effect { from, to, .. } | Pointer { from, to, .. } | Patch { from, to, .. } | Picture { from, to, .. } | Stamp { from, to, .. } | Lens { from, to, .. } => Some((from, to)),
            Text { .. } | Step { .. } | Stroke { .. } => None,
        }
    }
    /// Formes reliées au début et à la fin d'une flèche ou d'une ligne.
    pub fn links(&self) -> (Option<Guid>, Option<Guid>) { match self.kind { Kind::Arrow { start, end, .. } | Kind::Shape { start, end, .. } => (start, end), _ => (None, None) } }
    pub fn links_mut(&mut self) -> Option<(&mut Option<Guid>, &mut Option<Guid>)> { match &mut self.kind { Kind::Arrow { start, end, .. } | Kind::Shape { start, end, .. } => Some((start, end)), _ => None } }

    /// Flèche ou ligne.
    pub fn is_line(&self) -> bool { matches!(self.kind, Kind::Arrow { .. } | Kind::Shape { shape: ShapeKind::Line, .. }) }
    pub fn can_turn(&self) -> bool {
        match &self.kind {
            Kind::Shape { shape, .. } => *shape != ShapeKind::Line,
            Kind::Text { balloon, .. } => balloon.is_none(),
            Kind::Stroke { points, .. } => points.len() > 2,
            Kind::Picture { .. } | Kind::Stamp { .. } => true,
            _ => false,
        }
    }
    pub fn is_spotlight(&self) -> bool { matches!(self.kind, Kind::Effect { effect: EffectKind::Spotlight, .. }) }
    pub fn is_step(&self) -> bool { matches!(self.kind, Kind::Step { .. }) }
    pub fn is_text(&self) -> bool { matches!(self.kind, Kind::Text { .. }) }
    pub fn is_redaction(&self) -> bool { matches!(self.kind, Kind::Redaction { .. }) }
    pub fn is_lens(&self) -> bool { matches!(self.kind, Kind::Lens { .. }) }
    /// Loupe à côté de ce qu'elle montre, qu'elle désigne alors par un petit cercle.
    pub fn is_away_lens(&self) -> bool {
        matches!(self.kind, Kind::Lens { from, to, focus, .. } if (focus - (from + (to - from) / 2.0)).length() > ((to.x - from.x).abs() + (to.y - from.y).abs()) / 4.0)
    }

    /// Plus ancienne version de CROW qui sache la lire.
    pub(crate) fn version(&self) -> i32 {
        let linked = matches!(self.links(), (Some(_), _) | (_, Some(_)));
        if linked || self.hidden || self.locked || self.is_spotlight() || matches!(self.kind, Kind::Stamp { .. } | Kind::Lens { .. }) { return 7; }
        if self.angle != 0.0 || self.group.is_some() || matches!(self.kind, Kind::Picture { .. }) { return 6; }
        if matches!(self.kind, Kind::Patch { .. }) { return 5; }
        let recent = match &self.kind {
            Kind::Arrow { both, .. } => *both,
            Kind::Shape { shape, .. } => *shape > ShapeKind::Ellipse,
            Kind::Text { bold, italic, align, balloon, .. } => *bold || *italic || *align != TextAlign::Left || balloon.is_some(),
            _ => false,
        };
        if self.style.shadow || recent { 4 } else if self.style.dash != Dash::Solid { 3 } else if matches!(self.kind, Kind::Pointer { .. }) { 2 } else { 1 }
    }

    /// La même, ailleurs. Ce qu'une loupe montre ne bouge pas.
    pub fn moved(&self, by: Vector) -> Annotation {
        let mut a = self.clone();
        if let Some((from, to)) = a.span_mut() { *from += by; *to += by; }
        match &mut a.kind {
            Kind::Text { at, balloon, .. } => { *at += by; if let Some(b) = balloon { b.tail += by; } }
            Kind::Step { at, .. } => *at += by,
            Kind::Stroke { points, .. } => *points = points.iter().map(|p| *p + by).collect(),
            _ => {}
        }
        a
    }
}

