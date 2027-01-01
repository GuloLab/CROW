//! Clics et raccourcis à montrer dans la vidéo (OVL-06, OVL-07), et leurs images. La souris et le clavier sont lus à chaque image : ni hook, ni suite de frappes.
//! Le texte tapé n'est jamais retenu : sans Ctrl, Alt ou Win, seules les touches de fonction sont lues.
//! Les touches sont désignées par leur code de Windows (`VK_*`) ; la version de Linux traduit les siennes.
use crate::{recording::Place, TICKS_PER_SECOND};
use crow_core::{Color, geom::Rect, pen::{self, Pen}, text::{self, Boldness}};
use skia_safe::{AlphaType, ColorType, ImageInfo, surfaces};
use std::collections::HashSet;

pub mod key {
    pub const LBUTTON: u16 = 0x01;
    pub const RBUTTON: u16 = 0x02;
    pub const MBUTTON: u16 = 0x04;
    pub const BACK: u16 = 0x08;
    pub const TAB: u16 = 0x09;
    pub const RETURN: u16 = 0x0D;
    pub const SHIFT: u16 = 0x10;
    pub const CONTROL: u16 = 0x11;
    pub const MENU: u16 = 0x12;
    pub const ESCAPE: u16 = 0x1B;
    pub const SPACE: u16 = 0x20;
    pub const LEFT: u16 = 0x25;
    pub const DOWN: u16 = 0x28;
    pub const INSERT: u16 = 0x2D;
    pub const DELETE: u16 = 0x2E;
    pub const N0: u16 = 0x30;
    pub const N9: u16 = 0x39;
    pub const A: u16 = 0x41;
    pub const Z: u16 = 0x5A;
    pub const LWIN: u16 = 0x5B;
    pub const RWIN: u16 = 0x5C;
    pub const NUMPAD0: u16 = 0x60;
    pub const DIVIDE: u16 = 0x6F;
    pub const F1: u16 = 0x70;
    pub const F24: u16 = 0x87;
    pub const LMENU: u16 = 0xA4;
    pub const RMENU: u16 = 0xA5;
    pub const OEM_1: u16 = 0xBA;
    pub const OEM_3: u16 = 0xC0;
    pub const OEM_4: u16 = 0xDB;
    pub const OEM_8: u16 = 0xDF;
    pub const OEM_102: u16 = 0xE2;
}

/// Bits des modificateurs, ceux de `ModifierKeys` de WPF.
pub const MOD_ALT: u8 = 1;
pub const MOD_CONTROL: u8 = 2;
pub const MOD_SHIFT: u8 = 4;
pub const MOD_WIN: u8 = 8;

/// Raccourci montré : à nommer par l'appelant (`Hotkey.Display()` du C#, textes `Key*`).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Shortcut { pub modifiers: u8, pub key: u16 }

const CLICK_END: i64 = TICKS_PER_SECOND * 350 / 1000;
const KEYS_STAY: i64 = TICKS_PER_SECOND * 1300 / 1000;
const KEYS_END: i64 = TICKS_PER_SECOND * 200 / 1000;

/// `main` : bouton principal, un disque ; les autres, un anneau. `size` : 1 tant que le bouton est enfoncé, puis davantage.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ClickMark { pub main: bool, pub x: f64, pub y: f64, pub size: f64, pub opacity: f64 }

/// Dernier raccourci ; `count` : fois de suite.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct KeysMark { pub shortcut: Shortcut, pub count: u32, pub opacity: f64 }

/// Le nom du raccourci, suivi du nombre de fois.
pub fn keys_text(name: &str, count: u32) -> String { if count > 1 { format!("{name}  ×{count}") } else { name.into() } }

#[derive(Clone, Copy)]
struct Click { main: bool, x: f64, y: f64, up: Option<i64> }

#[derive(Default)]
pub struct InputMarks {
    clicks: bool,
    keys: bool,
    swapped: bool,
    own: Option<Shortcut>,
    path: Vec<(i64, i32, i32)>, // où était le pointeur, depuis une seconde
    held: [Option<usize>; 3],   // rang dans `all`
    ignored: [bool; 3],
    all: Vec<Click>,
    down: HashSet<u16>,
    read: bool,     // à l'image précédente : clavier lu
    combined: bool, // avec Ctrl, Alt ou Win
    last: u16,
    shown: Option<Shortcut>,
    count: u32,
    until: i64,
}

impl InputMarks {
    /// `swapped` : souris de gaucher (faux sous Linux, X11 donnant les boutons déjà échangés). `own` : raccourci de CROW qui suspend la vidéo, il resterait affiché à la reprise.
    pub fn new(clicks: bool, keys: bool, swapped: bool, own: Option<Shortcut>) -> InputMarks { InputMarks { clicks, keys, swapped, own, ..Default::default() } }

    pub fn shows_clicks(&self) -> bool { self.clicks }

    /// Retient où est le pointeur, en pixels du bureau.
    pub fn follow(&mut self, now: i64, (x, y): (i32, i32)) {
        self.path.retain(|p| p.0 >= now.saturating_sub(TICKS_PER_SECOND));
        self.path.push((now, x, y));
    }

    /// Où était le pointeur à cet instant : l'image d'un écran a toujours un peu de retard, et la marque s'écarterait du pointeur filmé.
    pub fn pointer_at(&self, time: i64) -> (f64, f64) {
        let of = |p: &(i64, i32, i32)| (p.1 as f64, p.2 as f64);
        match self.path.iter().position(|p| p.0 >= time) {
            Some(0) => of(&self.path[0]),
            None => self.path.last().map_or((0.0, 0.0), of),
            Some(i) => {
                let (a, b) = (self.path[i - 1], self.path[i]);
                let t = (time - a.0) as f64 / (b.0 - a.0) as f64;
                (a.1 as f64 + (b.1 - a.1) as f64 * t, a.2 as f64 + (b.2 - a.2) as f64 * t)
            }
        }
    }

    /// `at` : place de l'image dans la vidéo. `pointer` : `None` s'il est hors de ce qui est filmé. `typing` : le clavier va à ce qui est filmé.
    /// `resumed` : première image, ou première après une pause, ce qui a été pressé avant ne compte pas.
    /// `state(touche)` : enfoncée maintenant ; enfoncée depuis la lecture précédente, même relâchée entre-temps.
    pub fn read(&mut self, at: i64, pointer: Option<(f64, f64)>, typing: bool, resumed: bool, mut state: impl FnMut(u16) -> (bool, bool)) {
        if self.clicks { self.read_clicks(at, pointer, resumed, &mut state); }
        if self.keys { self.read_keys(at, typing, resumed, &mut |k| state(k).0); }
    }

    fn read_clicks(&mut self, at: i64, pointer: Option<(f64, f64)>, resumed: bool, state: &mut impl FnMut(u16) -> (bool, bool)) {
        // Les rangs des boutons tenus suivent le ménage.
        let gone = |c: &Click| c.up.is_some_and(|up| up + CLICK_END <= at);
        for held in self.held.iter_mut().flatten() { *held -= self.all[..*held].iter().filter(|c| gone(c)).count(); }
        self.all.retain(|c| !gone(c));
        for (i, button) in [key::LBUTTON, key::RBUTTON, key::MBUTTON].into_iter().enumerate() {
            let (down, pressed) = state(button);
            if self.held[i].is_none() && (down || pressed) && !resumed && !self.ignored[i] && pointer.is_some() {
                self.held[i] = Some(self.all.len());
                self.all.push(Click { main: i == usize::from(self.swapped), x: 0.0, y: 0.0, up: None });
            }
            self.ignored[i] = down && self.held[i].is_none(); // enfoncé ailleurs, ou avant : entrer dans la zone n'est pas un clic
            let Some(held) = self.held[i] else { continue };
            let click = &mut self.all[held];
            if let Some((x, y)) = pointer { (click.x, click.y) = (x, y); }
            if down && pointer.is_some() { continue; }
            click.up = Some(at);
            self.held[i] = None;
            self.ignored[i] = down;
        }
    }

    fn read_keys(&mut self, at: i64, typing: bool, resumed: bool, down: &mut impl FnMut(u16) -> bool) {
        let known = self.read && !resumed;
        let before = known && self.combined;
        (self.read, self.combined) = (typing, false);
        if !typing || down(key::RMENU) { return; } // AltGr écrit un caractère : @, #, €
        let mut modifiers = 0;
        if down(key::CONTROL) { modifiers |= MOD_CONTROL; }
        if down(key::SHIFT) { modifiers |= MOD_SHIFT; }
        if down(key::LMENU) { modifiers |= MOD_ALT; }
        if down(key::LWIN) || down(key::RWIN) { modifiers |= MOD_WIN; }
        self.combined = modifiers & !MOD_SHIFT != 0;
        let functions = key::F1..=key::F24;
        let others = [key::BACK, key::TAB, key::RETURN, key::ESCAPE].into_iter()
            .chain(key::SPACE..=key::DOWN).chain([key::INSERT, key::DELETE]).chain(key::N0..=key::N9).chain(key::A..=key::Z)
            .chain(key::NUMPAD0..=key::DIVIDE).chain(key::OEM_1..=key::OEM_3).chain(key::OEM_4..=key::OEM_8).chain([key::OEM_102]);
        let combined = self.combined;
        for k in functions.clone().chain(others.filter(|_| combined)) {
            if !down(k) {
                self.down.remove(&k);
                continue;
            }
            // Une lettre déjà enfoncée quand Ctrl arrive faisait partie du texte.
            let shortcut = Shortcut { modifiers, key: k };
            if self.down.insert(k) && (if functions.contains(&k) { known } else { before }) && !is_character(k, modifiers) && Some(shortcut) != self.own {
                self.count = if self.shown == Some(shortcut) && at < self.until { self.count + 1 } else { 1 };
                (self.last, self.shown, self.until) = (k, Some(shortcut), at + KEYS_STAY);
            }
            if k == self.last { self.until = at + KEYS_STAY; }
        }
    }

    pub fn clicks(&self, at: i64) -> Vec<ClickMark> {
        self.all.iter().map(|c| {
            let gone = c.up.map_or(0.0, |up| ((at - up) as f64 / CLICK_END as f64).clamp(0.0, 1.0));
            ClickMark { main: c.main, x: c.x, y: c.y, size: 1.0 + 0.6 * gone, opacity: 1.0 - gone }
        }).collect()
    }

    /// `None` s'il n'y a plus rien à montrer.
    pub fn keys(&self, at: i64) -> Option<KeysMark> {
        let shortcut = self.shown.filter(|_| at < self.until)?;
        Some(KeysMark { shortcut, count: self.count, opacity: ((self.until - at) as f64 / KEYS_END as f64).min(1.0) })
    }
}

/// Alt et le pavé numérique écrivent un caractère par son code ; Ctrl+Alt vaut AltGr sur les chiffres et la ponctuation.
fn is_character(k: u16, modifiers: u8) -> bool {
    match modifiers & !MOD_SHIFT {
        MOD_ALT => (key::NUMPAD0..=key::DIVIDE).contains(&k),
        m if m == MOD_ALT | MOD_CONTROL => (key::N0..=key::N9).contains(&k) || k >= key::OEM_1,
        _ => false,
    }
}

const RADIUS: f64 = 28.0; // rayon du disque
const WIDEST: f64 = 1.6; // et sa taille en disparaissant
const INK: Color = Color::rgb(0x15, 0x18, 0x1E); // charte
const PLUME: Color = Color::rgb(0xF6, 0xF7, 0xF9);
const AMBER: Color = Color::rgb(0xFF, 0xB0, 0x00);

fn faded(c: Color, opacity: f64) -> Color { c.with_alpha((255.0 * opacity).round() as u8) }

/// Images des clics, du halo et des raccourcis, à poser sur celle de la vidéo.
/// `keep(pixels, largeur, hauteur)` les garde là où la vidéo se dessine : BGRA aux couleurs prémultipliées.
pub struct MarkPainter<P, K: FnMut(Vec<u32>, i32, i32) -> P> {
    keep: K,
    width: i32,
    height: i32,
    radius: f64,
    font: f64,
    halo: P,
    disc: P,
    ring: P,
    label: Option<(String, P, i32, i32)>,
}

fn picture<P>(keep: &mut impl FnMut(Vec<u32>, i32, i32) -> P, w: i32, h: i32, draw: impl FnOnce(&skia_safe::Canvas)) -> P {
    let info = ImageInfo::new((w, h), ColorType::BGRA8888, AlphaType::Premul, None);
    let mut surface = surfaces::raster(&info, None, None).expect("image");
    draw(surface.canvas());
    let mut bytes = vec![0; info.compute_min_byte_size()];
    surface.read_pixels(&info, &mut bytes, info.min_row_bytes(), (0, 0));
    keep(bytes.as_chunks::<4>().0.iter().map(|p| u32::from_le_bytes([p[0], p[1], p[2], p[3]])).collect(), w, h)
}

impl<P, K: FnMut(Vec<u32>, i32, i32) -> P> MarkPainter<P, K> {
    /// `scale` : échelle de l'écran filmé, multipliée par la réduction de la vidéo, les marques suivent la taille du pointeur.
    pub fn new(mut keep: K, width: i32, height: i32, scale: f64) -> Self {
        let radius = RADIUS * scale;
        let font = (18.0 * scale).max(height as f64 * 0.026);
        let side = (2.0 * radius * WIDEST).ceil(); // dessinés à leur plus grande taille
        let (half, r) = (side / 2.0, side / 2.0 - 2.0);
        let circle = |radius: f64| pen::ellipse(Rect::new(half - radius, half - radius, 2.0 * radius, 2.0 * radius));
        let side = side as i32;
        let halo = picture(&mut keep, side, side, |c| pen::draw(c, Some(faded(AMBER, 0.35)), None, &circle(r)));
        // Bords sombre et clair : la marque se voit sur toute couleur.
        let disc = picture(&mut keep, side, side, |c| pen::draw(c, Some(faded(AMBER, 0.6)), Some(&Pen::new(faded(INK, 0.9), r * 0.14)), &circle(r * 0.95)));
        let ring = picture(&mut keep, side, side, |c| {
            pen::draw(c, None, Some(&Pen::new(faded(INK, 0.9), r * 0.34)), &circle(r * 0.83));
            pen::draw(c, None, Some(&Pen::new(AMBER, r * 0.2)), &circle(r * 0.83));
        });
        let mut all = MarkPainter { keep, width, height, radius, font, halo, disc, ring, label: None };
        all.label("Ctrl"); // prépare la police : le premier texte prend quelques dizaines de millisecondes
        all
    }

    fn label(&mut self, words: &str) {
        if self.label.as_ref().is_some_and(|l| l.0 == words) { return; }
        let family = if text::INSTALLED.contains_key("segoe ui variable text") { "Segoe UI Variable Text" } else { text::DEFAULT_FONT };
        let written = text::layout(words, family, self.font, Boldness::SemiBold, false, crow_core::TextAlign::Left);
        let font = self.font;
        let (w, h) = ((written.width + font * 1.4).ceil() as i32, (written.height + font * 0.7).ceil() as i32);
        let image = picture(&mut self.keep, w, h, |c| {
            let back = pen::rounded(Rect::new(0.5, 0.5, w as f64 - 1.0, h as f64 - 1.0), font * 0.35);
            pen::draw(c, Some(faded(INK, 0.9)), Some(&Pen::new(faded(PLUME, 0.35), 1.0)), &back);
            c.translate((((w as f64 - written.width) / 2.0) as f32, ((h as f64 - written.height) / 2.0) as f32));
            c.draw_path(&written.ink, &pen::solid(PLUME));
        });
        self.label = Some((words.into(), image, w, h));
    }

    /// Images de cette image, avec leur place et leur opacité. `pointer` : pour le halo, dans l'image filmée ; `None` sans pointeur.
    /// `whole` : place dans la vidéo de ce qui est filmé, à l'échelle `scale`. `name` : le nom d'un raccourci.
    pub fn draw(&mut self, marks: &InputMarks, at: i64, pointer: Option<(f64, f64)>, whole: Place, scale: f64, name: impl FnOnce(Shortcut) -> String) -> Vec<(&P, Place, f32)> {
        let keys = marks.keys(at);
        if let Some(k) = keys { self.label(&keys_text(&name(k.shortcut), k.count)); }
        let radius = self.radius;
        let around = |x: f64, y: f64, size: f64| {
            let r = (radius * size) as f32;
            Place { x: (whole.x as f64 + x * scale) as f32 - r, y: (whole.y as f64 + y * scale) as f32 - r, width: 2.0 * r, height: 2.0 * r }
        };
        let clicks = marks.clicks(at);
        let mut all = vec![];
        if let Some((x, y)) = pointer && marks.shows_clicks() && !clicks.iter().any(|c| c.main && c.size == 1.0) {
            all.push((&self.halo, around(x, y, 1.0), 1.0));
        }
        for c in clicks { all.push((if c.main { &self.disc } else { &self.ring }, around(c.x, c.y, c.size), c.opacity as f32)); }
        if let (Some(k), Some((_, image, w, h))) = (keys, &self.label) {
            let (w, h) = (*w as f32, *h as f32);
            let fit = ((self.width as f32 - 16.0) / w).min(1.0);
            let bottom = (self.font * 1.4) as f32;
            let place = Place { x: ((self.width as f32 - w * fit) / 2.0).round_ties_even(), y: (self.height as f32 - bottom - h * fit).max(0.0).round_ties_even(), width: w * fit, height: h * fit };
            all.push((image, place, k.opacity as f32));
        }
        all
    }
}
