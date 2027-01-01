//! Points, rectangles et couleurs. Mêmes règles que les types de WPF, que le C# suivait : bords compris, rectangle vide à part.
use std::ops::{Add, AddAssign, Div, Mul, Neg, Sub, SubAssign};

#[derive(Clone, Copy, Debug, Default, PartialEq, serde::Serialize, serde::Deserialize)]
#[serde(default, deny_unknown_fields)] // une coordonnée absente vaut 0, comme pour le C#
pub struct Point {
    #[serde(serialize_with = "crate::json::number")]
    pub x: f64,
    #[serde(serialize_with = "crate::json::number")]
    pub y: f64,
}
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Vector { pub x: f64, pub y: f64 }

pub const fn pt(x: f64, y: f64) -> Point { Point { x, y } }
pub const fn vec2(x: f64, y: f64) -> Vector { Vector { x, y } }

impl Point {
    pub const fn to_vector(self) -> Vector { vec2(self.x, self.y) }
    /// Autour de ce centre, en degrés, dans le sens des aiguilles d'une montre.
    pub fn turned(self, center: Point, degrees: f64) -> Point {
        let (sin, cos) = (degrees % 360.0).to_radians().sin_cos();
        let v = self - center;
        center + vec2(v.x * cos - v.y * sin, v.x * sin + v.y * cos)
    }
}
impl Vector {
    pub fn length(self) -> f64 { self.length_squared().sqrt() }
    pub fn length_squared(self) -> f64 { self.x * self.x + self.y * self.y }
    pub fn normalized(self) -> Vector { self / self.length() }
    pub fn dot(self, o: Vector) -> f64 { self.x * o.x + self.y * o.y }
    pub fn cross(self, o: Vector) -> f64 { self.x * o.y - self.y * o.x }
    pub const fn to_point(self) -> Point { pt(self.x, self.y) }
}
impl Sub for Point { type Output = Vector; fn sub(self, o: Point) -> Vector { vec2(self.x - o.x, self.y - o.y) } }
impl Add<Vector> for Point { type Output = Point; fn add(self, v: Vector) -> Point { pt(self.x + v.x, self.y + v.y) } }
impl Sub<Vector> for Point { type Output = Point; fn sub(self, v: Vector) -> Point { pt(self.x - v.x, self.y - v.y) } }
impl AddAssign<Vector> for Point { fn add_assign(&mut self, v: Vector) { *self = *self + v; } }
impl SubAssign<Vector> for Point { fn sub_assign(&mut self, v: Vector) { *self = *self - v; } }
impl Add for Vector { type Output = Vector; fn add(self, o: Vector) -> Vector { vec2(self.x + o.x, self.y + o.y) } }
impl Sub for Vector { type Output = Vector; fn sub(self, o: Vector) -> Vector { vec2(self.x - o.x, self.y - o.y) } }
impl Neg for Vector { type Output = Vector; fn neg(self) -> Vector { vec2(-self.x, -self.y) } }
impl Mul<f64> for Vector { type Output = Vector; fn mul(self, k: f64) -> Vector { vec2(self.x * k, self.y * k) } }
impl Div<f64> for Vector { type Output = Vector; fn div(self, k: f64) -> Vector { self * (1.0 / k) } }

/// Un rectangle sans largeur ni hauteur existe encore : il a une place. Seul [`Rect::EMPTY`] n'en a pas.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rect { pub x: f64, pub y: f64, pub width: f64, pub height: f64 }

impl Default for Rect { fn default() -> Self { Rect::new(0.0, 0.0, 0.0, 0.0) } }

impl Rect {
    pub const EMPTY: Rect = Rect { x: f64::INFINITY, y: f64::INFINITY, width: f64::NEG_INFINITY, height: f64::NEG_INFINITY };
    pub const fn new(x: f64, y: f64, width: f64, height: f64) -> Rect {
        assert!(!(width < 0.0 || height < 0.0), "Taille négative.");
        Rect { x, y, width, height }
    }
    /// Coins opposés, dans n'importe quel ordre.
    pub fn between(a: Point, b: Point) -> Rect { Rect::new(a.x.min(b.x), a.y.min(b.y), (a.x - b.x).abs(), (a.y - b.y).abs()) }
    pub fn is_empty(&self) -> bool { self.width < 0.0 }
    pub fn left(&self) -> f64 { self.x }
    pub fn top(&self) -> f64 { self.y }
    pub fn right(&self) -> f64 { if self.is_empty() { f64::NEG_INFINITY } else { self.x + self.width } }
    pub fn bottom(&self) -> f64 { if self.is_empty() { f64::NEG_INFINITY } else { self.y + self.height } }
    pub fn top_left(&self) -> Point { pt(self.left(), self.top()) }
    pub fn top_right(&self) -> Point { pt(self.right(), self.top()) }
    pub fn bottom_left(&self) -> Point { pt(self.left(), self.bottom()) }
    pub fn bottom_right(&self) -> Point { pt(self.right(), self.bottom()) }
    pub fn center(&self) -> Point { pt(self.x + self.width / 2.0, self.y + self.height / 2.0) }
    pub fn contains(&self, p: Point) -> bool { !self.is_empty() && p.x >= self.x && p.x - self.width <= self.x && p.y >= self.y && p.y - self.height <= self.y }
    pub fn contains_rect(&self, r: Rect) -> bool { !self.is_empty() && !r.is_empty() && self.x <= r.x && self.y <= r.y && self.x + self.width >= r.x + r.width && self.y + self.height >= r.y + r.height }
    pub fn touches(&self, r: Rect) -> bool { !self.is_empty() && !r.is_empty() && r.left() <= self.right() && r.right() >= self.left() && r.top() <= self.bottom() && r.bottom() >= self.top() }
    pub fn intersect(&self, r: Rect) -> Rect {
        if !self.touches(r) { return Rect::EMPTY; }
        let (x, y) = (self.x.max(r.x), self.y.max(r.y));
        Rect::new(x, y, (self.right().min(r.right()) - x).max(0.0), (self.bottom().min(r.bottom()) - y).max(0.0))
    }
    pub fn union(&self, r: Rect) -> Rect {
        if self.is_empty() { return r; }
        if r.is_empty() { return *self; }
        Rect::between(pt(self.x.min(r.x), self.y.min(r.y)), pt(self.right().max(r.right()), self.bottom().max(r.bottom())))
    }
    pub fn with(&self, p: Point) -> Rect { self.union(Rect::between(p, p)) }
    pub fn offset(&self, v: Vector) -> Rect { Rect { x: self.x + v.x, y: self.y + v.y, ..*self } }
    /// Agrandi de chaque côté ; vide s'il est réduit à moins que rien.
    pub fn inflated(&self, width: f64, height: f64) -> Rect {
        let (w, h) = (self.width + 2.0 * width, self.height + 2.0 * height);
        if w >= 0.0 && h >= 0.0 { Rect::new(self.x - width, self.y - height, w, h) } else { Rect::EMPTY }
    }
}

/// Rectangle en pixels ; coordonnées négatives admises.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash, serde::Serialize, serde::Deserialize)]
#[serde(default, deny_unknown_fields)]
pub struct PixelRect { pub x: i32, pub y: i32, pub width: i32, pub height: i32 }

impl PixelRect {
    pub const fn new(x: i32, y: i32, width: i32, height: i32) -> Self { Self { x, y, width, height } }
    pub const fn from_edges(left: i32, top: i32, right: i32, bottom: i32) -> Self { Self::new(left, top, right.saturating_sub(left), bottom.saturating_sub(top)) }
    pub const fn right(&self) -> i32 { self.x.saturating_add(self.width) } // sans retour à un nombre négatif : un cadre venu d'un fichier passerait pour contenu dans l'image
    pub const fn bottom(&self) -> i32 { self.y.saturating_add(self.height) }
    pub const fn is_empty(&self) -> bool { self.width <= 0 || self.height <= 0 }
    pub const fn contains(&self, x: i32, y: i32) -> bool { x >= self.x && x < self.right() && y >= self.y && y < self.bottom() }
    /// Partie commune, ou un rectangle vide.
    pub fn intersect(&self, o: PixelRect) -> PixelRect {
        let r = Self::from_edges(self.x.max(o.x), self.y.max(o.y), self.right().min(o.right()), self.bottom().min(o.bottom()));
        if r.is_empty() { Self::default() } else { r }
    }
    /// Plus petit rectangle contenant les deux ; un rectangle vide ne compte pas.
    pub fn union(&self, o: PixelRect) -> PixelRect {
        if self.is_empty() { o } else if o.is_empty() { *self } else { Self::from_edges(self.x.min(o.x), self.y.min(o.y), self.right().max(o.right()), self.bottom().max(o.bottom())) }
    }
    pub fn to_rect(&self) -> Rect { Rect::new(self.x as f64, self.y as f64, self.width as f64, self.height as f64) }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub struct Color { pub a: u8, pub r: u8, pub g: u8, pub b: u8 }

impl Color {
    pub const BLACK: Color = Color::rgb(0, 0, 0);
    pub const WHITE: Color = Color::rgb(255, 255, 255);
    pub const TRANSPARENT: Color = Color::argb(0, 255, 255, 255);
    pub const RED: Color = Color::rgb(255, 0, 0);
    pub const LIME: Color = Color::rgb(0, 255, 0);
    pub const BLUE: Color = Color::rgb(0, 0, 255);
    pub const NAVY: Color = Color::rgb(0, 0, 128);
    pub const YELLOW: Color = Color::rgb(255, 255, 0);
    pub const fn rgb(r: u8, g: u8, b: u8) -> Color { Color { a: 255, r, g, b } }
    pub const fn argb(a: u8, r: u8, g: u8, b: u8) -> Color { Color { a, r, g, b } }
    pub const fn with_alpha(self, a: u8) -> Color { Color { a, ..self } }
    /// 0xAARRGGBB.
    pub const fn from_u32(c: u32) -> Color { Color::argb((c >> 24) as u8, (c >> 16) as u8, (c >> 8) as u8, c as u8) }
    pub const fn to_u32(self) -> u32 { (self.a as u32) << 24 | (self.r as u32) << 16 | (self.g as u32) << 8 | self.b as u32 }
    /// `#AARRGGBB`, la seule écriture des projets et des réglages.
    pub fn parse(text: &str) -> Option<Color> {
        let hex = text.strip_prefix('#').filter(|h| h.len() == 8 && h.bytes().all(|b| b.is_ascii_hexdigit()))?;
        u32::from_str_radix(hex, 16).ok().map(Color::from_u32)
    }
}
impl std::fmt::Display for Color { fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result { write!(f, "#{:08X}", self.to_u32()) } }
impl serde::Serialize for Color { fn serialize<S: serde::Serializer>(&self, s: S) -> std::result::Result<S::Ok, S::Error> { s.collect_str(self) } }
impl<'de> serde::Deserialize<'de> for Color {
    fn deserialize<D: serde::Deserializer<'de>>(d: D) -> std::result::Result<Self, D::Error> {
        Color::parse(&<std::borrow::Cow<'de, str>>::deserialize(d)?).ok_or_else(|| serde::de::Error::custom("couleur"))
    }
}
impl From<Color> for skia_safe::Color { fn from(c: Color) -> Self { skia_safe::Color::from_argb(c.a, c.r, c.g, c.b) } }

/// Arrondi du C# (`Math.Round`) : au pair le plus proche. `f64::round` s'éloigne de zéro et décalerait d'un pixel d'anciens projets.
pub fn round(v: f64) -> f64 { v.round_ties_even() }
