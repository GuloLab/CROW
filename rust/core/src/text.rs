//! Texte mis en lignes et rendu comme des formes : même dessin à tous les zooms et à l'export.
use crate::TextAlign;
use skia_safe::{self as sk, Font, FontHinting, FontMgr, FontStyle, Path, PathBuilder, PathFillType, Typeface, font_style::{Slant, Weight, Width}, shaper::{Feature, Shaper, run_handler::{Buffer, RunHandler, RunInfo}}};
use std::{cell::RefCell, collections::{BTreeMap, HashMap}, rc::Rc, sync::LazyLock};

pub const DEFAULT_FONT: &str = "Segoe UI";

/// Polices installées, rangées par nom sans majuscules. Un projet venu d'ailleurs n'en désigne pas d'autre.
pub static INSTALLED: LazyLock<BTreeMap<String, String>> = LazyLock::new(|| FontMgr::new().family_names().filter(|f| !f.contains('\0')).map(|f| (f.to_lowercase(), f)).collect());

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Boldness { Normal, SemiBold, Bold }

/// Texte mis en forme, dont le coin haut gauche est en (0, 0).
pub struct Layout {
    pub ink: Path,
    /// Espaces de fin compris.
    pub width: f64,
    pub height: f64,
}

#[derive(Clone, PartialEq, Eq, Hash)]
struct Key { text: String, font: String, size: u64, bold: Boldness, italic: bool, align: TextAlign }

thread_local! {
    static KEPT: RefCell<HashMap<Key, Rc<Layout>>> = RefCell::default();
    static FONTS: FontMgr = FontMgr::new();
    static SHAPER: Shaper = { sk::icu::init(); Shaper::new_shape_then_wrap(None).unwrap_or_else(|| Shaper::new(None)) };
}

pub fn layout(text: &str, font: &str, size: f64, bold: Boldness, italic: bool, align: TextAlign) -> Rc<Layout> {
    let key = Key { text: text.into(), font: font.into(), size: size.to_bits(), bold, italic, align };
    if let Some(known) = KEPT.with_borrow(|k| k.get(&key).cloned()) { return known; }
    let made = Rc::new(build(&key, size));
    KEPT.with_borrow_mut(|k| {
        if k.len() >= 2000 { k.clear(); } // ponytail: tout est refait d'un coup ; par ancienneté si cela se voit un jour
        k.insert(key, made.clone());
    });
    made
}

fn build(k: &Key, size: f64) -> Layout {
    let style = FontStyle::new(match k.bold { Boldness::Normal => Weight::NORMAL, Boldness::SemiBold => Weight::SEMI_BOLD, Boldness::Bold => Weight::BOLD }, Width::NORMAL, if k.italic { Slant::Italic } else { Slant::Upright });
    let family = INSTALLED.get(&k.font.to_lowercase()).map_or(DEFAULT_FONT, String::as_str);
    let (face, own) = face(family, style, k.bold);
    let main = sized(face, size, k.italic);
    let (_, m) = main.metrics();
    let (ascent, step) = if own { (size * 1.0791, size * 1.3301) } else { (-m.ascent as f64, (m.descent - m.ascent + m.leading) as f64) }; // celles de Segoe UI
    let text = k.text.replace("\r\n", "\n").replace(['\r', '\u{85}', '\u{2028}', '\u{2029}', '\u{c}'], "\n");
    let lines: Vec<(Path, f64, f64)> = if text.is_empty() { vec![] } else { text.split('\n').map(|l| line(l, &main, style)).collect() };
    let width = lines.iter().map(|l| l.1).fold(0.0, f64::max);
    let share = match k.align { TextAlign::Left => 0.0, TextAlign::Center => 0.5, TextAlign::Right => 1.0 };
    let mut ink = PathBuilder::new_with_fill_type(PathFillType::Winding);
    for (i, (path, long, trailing)) in lines.iter().enumerate() {
        ink.add_path_with_offset(path, ((share * (width - (long - trailing))) as f32, (ascent + i as f64 * step) as f32), None);
    }
    Layout { ink: ink.detach(), width, height: step * lines.len() as f64 }
}

/// Police, et si c'est celle que CROW apporte.
fn face(family: &str, style: FontStyle, bold: Boldness) -> (Typeface, bool) {
    FONTS.with(|fonts| {
        if let Some(f) = fonts.match_family_style(family, style) { return (f, false); }
        if family == DEFAULT_FONT && let Some(f) = brought(fonts, bold) { return (f, true); }
        (fonts.legacy_make_typeface(None, style).or_else(|| fonts.new_style_set(0).match_style(style)).expect("aucune police"), false)
    })
}
// Selawik a les largeurs de Segoe UI, absente de Linux : les textes d'un projet venu de Windows gardent leur place.
#[cfg(not(windows))]
fn brought(fonts: &FontMgr, bold: Boldness) -> Option<Typeface> {
    thread_local! { static FACES: RefCell<HashMap<Boldness, Typeface>> = RefCell::default(); }
    if let Some(f) = FACES.with_borrow(|f| f.get(&bold).cloned()) { return Some(f); }
    let bytes: &[u8] = match bold { Boldness::Normal => include_bytes!("../fonts/Selawik.ttf"), Boldness::SemiBold => include_bytes!("../fonts/Selawik-Semibold.ttf"), Boldness::Bold => include_bytes!("../fonts/Selawik-Bold.ttf") };
    let face = fonts.new_from_data(sk::Data::new_copy(bytes), None)?;
    FACES.with_borrow_mut(|f| f.insert(bold, face.clone()));
    Some(face)
}
#[cfg(windows)]
fn brought(_: &FontMgr, _: Boldness) -> Option<Typeface> { None }

fn sized(face: Typeface, size: f64, italic: bool) -> Font {
    let skew = if italic && !face.is_italic() { -0.2 } else { 0.0 }; // penchée à la main si la police n'a pas d'italique
    let mut f = Font::new(face, size as f32);
    f.set_hinting(FontHinting::None).set_subpixel(true).set_linear_metrics(true).set_skew_x(skew);
    f
}

/// Une ligne, découpée en morceaux quand un caractère manque à la police : tracé, longueur, et celle de ses espaces de fin.
fn line(text: &str, main: &Font, style: FontStyle) -> (Path, f64, f64) {
    let mut pen = Glyphs::default();
    for (part, font) in parts(text, main, style) { shape(part, &font, &mut pen); }
    let trailing = &text[text.trim_end().len()..];
    (pen.ink.detach(), pen.x as f64, if trailing.is_empty() { 0.0 } else { main.measure_str(trailing, None).0 as f64 })
}

/// Crénage et liaisons.
fn shape(text: &str, font: &Font, pen: &mut Glyphs) {
    let bytes = text.len();
    let no_kerning = [Feature { tag: u32::from_be_bytes(*b"kern"), value: 0, start: 0, end: bytes }];
    SHAPER.with(|s| s.shape_with_iterators_and_features(text, &mut Shaper::new_trivial_font_run_iterator(font, bytes), &mut Shaper::new_bidi_run_iterator(text, 0).expect("sens"),
        &mut Shaper::new_hb_icu_script_run_iterator(text), &mut Shaper::new_trivial_language_run_iterator("fr", bytes), if kerns(&font.typeface()) { &[] } else { &no_kerning }, 1e9, pen));
}

/// WPF ne connaît que le crénage OpenType ; HarfBuzz lit aussi l'ancienne table. L'italique de Segoe UI n'a que celle-ci : sans cette règle, les textes d'anciens projets rétréciraient.
fn kerns(face: &Typeface) -> bool {
    let Some(table) = face.copy_table_data(u32::from_be_bytes(*b"GPOS")) else { return false };
    let t = table.as_bytes();
    let short = |at: usize| t.get(at..at + 2).map_or(0, |b| u16::from_be_bytes([b[0], b[1]]) as usize);
    let list = short(6);
    (0..short(list)).any(|i| t.get(list + 2 + 6 * i..list + 6 + 6 * i) == Some(b"kern"))
}

#[derive(Default)]
struct Glyphs { ink: PathBuilder, x: f32, glyphs: Vec<sk::GlyphId>, positions: Vec<sk::Point> }
impl RunHandler for Glyphs {
    fn begin_line(&mut self) {}
    fn run_info(&mut self, _: &RunInfo) {}
    fn commit_run_info(&mut self) {}
    fn run_buffer(&mut self, info: &RunInfo) -> Buffer<'_> {
        self.glyphs.resize(info.glyph_count, 0);
        self.positions.resize(info.glyph_count, sk::Point::default());
        Buffer::new(&mut self.glyphs, &mut self.positions, sk::Point::new(self.x, 0.0))
    }
    fn commit_run_buffer(&mut self, info: &RunInfo) {
        for (g, p) in self.glyphs.iter().zip(&self.positions) {
            if let Some(path) = info.font.get_path(*g) { self.ink.add_path_with_offset(&path, *p, None); } // sans tracé : une espace
        }
        self.x += info.advance.x;
    }
    fn commit_line(&mut self) {}
}

fn parts<'a>(text: &'a str, main: &Font, style: FontStyle) -> Vec<(&'a str, Font)> {
    let mut all = vec![];
    let (mut start, mut current) = (0, None::<Font>);
    for (i, c) in text.char_indices() {
        if current.is_some() && joined(c) { continue; } // accents et marques invisibles restent avec la lettre qu'ils suivent
        let font = if main.unichar_to_glyph(c as i32) != 0 { main.clone() } else {
            FONTS.with(|f| f.match_family_style_character("", style, &[], c as i32)).map_or_else(|| main.clone(), |f| sized(f, main.size() as f64, style.slant() != Slant::Upright))
        };
        if let Some(now) = &current && now.typeface().family_name() != font.typeface().family_name() { all.push((&text[start..i], current.take().unwrap())); start = i; }
        current.get_or_insert(font);
    }
    if let Some(font) = current { all.push((&text[start..], font)); }
    all
}
fn joined(c: char) -> bool {
    matches!(c as u32, 0xAD | 0x300..=0x36F | 0x483..=0x489 | 0x591..=0x5C7 | 0x610..=0x61A | 0x64B..=0x65F | 0x670 | 0x6D6..=0x6ED | 0x900..=0x902 | 0x93A | 0x93C | 0x941..=0x948 | 0x94D | 0xE31 | 0xE34..=0xE3A | 0xE47..=0xE4E
        | 0x1AB0..=0x1AFF | 0x1DC0..=0x1DFF | 0x200B..=0x200F | 0x202A..=0x202E | 0x2060..=0x206F | 0x20D0..=0x20F0 | 0xFE00..=0xFE0F | 0xFE20..=0xFE2F | 0xFEFF | 0xE0001..=0xE01EF)
}
