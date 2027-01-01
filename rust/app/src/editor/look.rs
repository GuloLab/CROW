//! Réglages de l'éditeur : style, texte, effets, couleurs, thèmes, cadre de l'image et calques.
use super::*;
use crate::ui::{LayerRow, StylePart, Swatch, ThemeRow};
use crow_core::{Color, Dash, EffectKind, Finish, StampKind, TextAlign, editor::{Offers, STAMP_NAMES, offered, percent_of, usable_scale}, pen::{self, Pen}, session::{StyleUse, color_of}, settings::{EffectLook, Settings, TextLook}, strings::*, text::INSTALLED, theme::{self, StyleTheme}};
use slint::{ModelRc, VecModel};

const THICKNESSES: [f64; 7] = [2.0, 4.0, 6.0, 8.0, 12.0, 16.0, 24.0]; // paires : un bord posé sur un pixel entier reste net
const STRENGTHS: [f64; 7] = [4.0, 8.0, 12.0, 16.0, 24.0, 32.0, 48.0];
const DARKNESS: [f64; 5] = [30.0, 45.0, 60.0, 75.0, 90.0];
const TEXT_SIZES: [f64; 10] = [12.0, 16.0, 20.0, 24.0, 32.0, 40.0, 48.0, 64.0, 96.0, 128.0];
const ZOOMS: [f64; 5] = [1.5, 2.0, 3.0, 4.0, 6.0];
const BORDERS: [f64; 7] = [0.0, 1.0, 2.0, 4.0, 8.0, 16.0, 32.0];
const SCALES: [f64; 6] = [25.0, 50.0, 75.0, 100.0, 150.0, 200.0];
/// Une rangée vive, une rangée claire.
const COLORS: [(&str, u32); 16] = [
    (COLOR_INK, 0x15181E), (COLOR_GRAY, 0x808894), (COLOR_RED, 0xE53935), (COLOR_ORANGE, 0xF2711C), (COLOR_AMBER, 0xFFB000), (COLOR_GREEN, 0x2E9E44), (COLOR_BLUE, 0x1E73E8), (COLOR_PURPLE, 0x8E44C9),
    (COLOR_WHITE, 0xFFFFFF), (COLOR_LIGHT_GRAY, 0xC9CED6), (COLOR_LIGHT_RED, 0xF7B4B4), (COLOR_LIGHT_ORANGE, 0xFFD3A6), (COLOR_LIGHT_AMBER, 0xFFE9A8), (COLOR_LIGHT_GREEN, 0xB5E3C1), (COLOR_LIGHT_BLUE, 0xB7D4FB), (COLOR_LIGHT_PURPLE, 0xDCC3F3),
];
/// Au bout de la première rangée.
const FREE: usize = 8;
const NONE: usize = COLORS.len() + 1;
/// Couleurs du cadre de l'image, dans `COLORS`.
const BORDER_COLORS: [usize; 6] = [0, 1, 8, 4, 2, 6];
fn color(i: usize) -> Color { Color::from_u32(0xFF00_0000 | COLORS[i].1) }

pub fn rows<T: Clone + 'static>(all: Vec<T>) -> ModelRc<T> { Rc::new(VecModel::from(all)).into() }
fn plain(v: f64) -> String { (round(v * 10.0) / 10.0).to_string().replace('.', ",") }

/// Ce que montrent les listes, pour ne les refaire que si elles changent.
#[derive(Default)]
pub struct Lists {
    values: [Vec<f64>; 10],
    fonts: Vec<String>,
    themes: Vec<StyleTheme>,
    layers: Vec<(Guid, LayerRow)>,
    /// Départ d'un choix avec Maj.
    anchor: Option<Guid>,
}

/// Petite image d'une liste, au double de sa taille pour rester nette.
fn sketch(width: i32, height: i32, draw: impl FnOnce(&skia_safe::Canvas)) -> Image {
    let mut surface = skia_safe::surfaces::raster_n32_premul((width, height)).expect("surface");
    draw(surface.canvas());
    Bitmap::from_skia(&surface.image_snapshot()).map(|b| ui::picture(&b)).unwrap_or_default()
}

// --- Style et texte

impl Editor {
    /// Ce qui ne change jamais.
    pub(super) fn prepare_look(&self) {
        let w = self.work();
        let dot = |name: &str, color: Color, kind| Swatch { name: name.into(), color: ui::slint_color(color), kind };
        let mut all: Vec<Swatch> = (0..COLORS.len()).map(|i| dot(COLORS[i].0, color(i), 0)).collect();
        all.insert(FREE, dot(COLOR_FREE, Color::WHITE, 1));
        all.push(dot(FILL_NONE, Color::WHITE, 2));
        w.set_swatches(rows(all));
        w.set_border_swatches(rows(BORDER_COLORS.iter().map(|i| dot(COLORS[*i].0, color(*i), 0)).collect()));
        w.set_dashes(rows(Dash::ALL.iter().map(|d| sketch(64, 8, |c| pen::draw(c, None, Some(&Pen::new(Color::BLACK, 6.0).dashed(*d)), &pen::line(pt(4.0, 4.0), pt(60.0, 4.0))))).collect()));
        let sheet = Document::sized(36, 36, vec![]);
        let stamp = |kind| Annotation::new(Kind::Stamp { stamp: kind, from: pt(1.0, 1.0), to: pt(35.0, 35.0) }, Style::new(color_of(kind), 0.0));
        w.set_stamp_pictures(rows(StampKind::ALL.iter().map(|k| sketch(36, 36, |c| render::draw_one(c, &sheet, &stamp(*k), render::smooth()))).collect()));
        w.set_stamps(rows(STAMP_NAMES.iter().map(|n| (*n).into()).collect()));
        let (width, height) = (264, 132);
        let hues: Vec<u32> = (0..width * height).map(|i| color_code::at((i % width) as f64 / width as f64, (i / width) as f64 / height as f64).to_u32()).collect();
        w.set_spectrum(ui::picture(&Bitmap::from_pixels(&hues, width)));
    }

    /// Une valeur obtenue par une poignée s'ajoute à la liste, sinon rien n'y serait choisi. Rend son rang, et la liste si elle a changé.
    fn offer(&self, part: StylePart, usual: &[f64], value: f64, told: impl Fn(String) -> String) -> (i32, Option<ModelRc<SharedString>>) {
        let (all, at) = offered(usual, value);
        let old = &mut self.lists.borrow_mut().values[part as usize];
        let changed = (*old != all).then(|| rows(all.iter().map(|v| told(plain(*v)).into()).collect()));
        *old = all;
        (at as i32, changed)
    }

    pub(super) fn show_look(&self) {
        let (s, w) = (self.session.borrow(), self.work());
        let (offers, looks, style) = (Offers::of(&s), s.looks(), s.style());
        w.set_tool(s.tool() as i32);
        w.set_header(offers.header().into());
        w.set_has_crop(offers.crop);
        w.set_can_uncrop(s.frame().is_some_and(|f| f != s.document().whole()));
        w.set_has_text(offers.text);
        w.set_has_effect(offers.effect);
        w.set_has_thickness(offers.thickness());
        w.set_has_dash(offers.dash());
        w.set_has_stamp(offers.stamp);
        w.set_has_lens(offers.lens);
        w.set_has_shadow(offers.shadow());
        w.set_has_opacity(offers.opacity());
        macro_rules! offer { ($part:ident, $list:ident, $at:ident, $usual:expr, $value:expr, $told:expr) => {{ let (at, all) = self.offer(StylePart::$part, $usual, $value, $told); if let Some(all) = all { w.$list(all); } w.$at(at); }}; }
        let pixels = |v: String| v + " px";
        let percents = |v: String| v + " %";
        offer!(Thickness, set_thicknesses, set_thickness, &THICKNESSES, style.thickness, pixels);
        offer!(TextSize, set_text_sizes, set_text_size, &TEXT_SIZES, looks.text.size, pixels);
        if offers.spot { offer!(Strength, set_strengths, set_strength, &DARKNESS, looks.effect.strength, percents); } else { offer!(Strength, set_strengths, set_strength, &STRENGTHS, looks.effect.strength, pixels); }
        offer!(Lens, set_lenses, set_lens, &ZOOMS, looks.zoom, |v: String| format!("× {v}"));
        w.set_dash(style.dash as i32);
        w.set_shadow(style.shadow);
        w.set_effect(looks.effect.kind as i32);
        w.set_stamp(looks.stamp_kind as i32);
        if offers.text {
            let fonts = &mut self.lists.borrow_mut().fonts;
            if fonts.is_empty() { *fonts = INSTALLED.values().cloned().collect(); w.set_fonts(rows(fonts.iter().map(|f| f.as_str().into()).collect())); } // liste longue à établir : seulement si elle sert
            w.set_font(fonts.iter().position(|f| *f == looks.text.font).map_or(-1, |i| i as i32));
            w.set_bold(looks.text.bold);
            w.set_italic(looks.text.italic);
            w.set_alignment(looks.text.align as i32);
        }
        // Couleurs
        if !offers.fill { w.set_filling(false); }
        let chosen = if w.get_filling() { style.fill } else { Some(style.color) };
        w.set_has_colors(offers.colors);
        w.set_can_pick(offers.colors);
        w.set_has_fill(offers.fill);
        w.set_color_name(offers.color_name().into());
        w.set_color(ui::slint_color(style.color));
        w.set_no_fill(style.fill.is_none());
        w.set_fill(ui::slint_color(style.fill.unwrap_or(Color::WHITE)));
        w.set_swatch(if !offers.colors { -1 } else { match chosen { None => NONE as i32, Some(c) => swatch_of(c).map_or(FREE, |i| if i < FREE { i } else { i + 1 }) as i32 } });
        w.set_can_fade(chosen.is_some());
        let percent = percent_of(chosen.unwrap_or(Color::WHITE));
        w.set_opacity(percent as f32);
        w.set_opacity_text(format(OPACITY_VALUE, &[&percent]).into());
    }

    /// Une valeur choisie dans une liste.
    pub(super) fn set(&self, part: StylePart, i: usize) {
        let look = || self.session.borrow().looks().text.clone();
        let value = self.lists.borrow().values[part as usize].get(i).copied();
        match (part, value) {
            (StylePart::Thickness, Some(v)) => self.restyle(|s| s.thickness = v),
            (StylePart::Dash, _) => self.restyle(|s| s.dash = Dash::ALL[i]),
            (StylePart::Font, _) => { let font = self.lists.borrow().fonts.get(i).cloned(); if let Some(font) = font { self.set_look(TextLook { font, ..look() }); } }
            (StylePart::TextSize, Some(size)) => self.set_look(TextLook { size, ..look() }),
            (StylePart::Effect, _) => self.set_effect(EffectKind::ALL[i], None),
            (StylePart::Strength, Some(v)) => { let kind = self.session.borrow().looks().effect.kind; self.set_effect(kind, Some(v)); }
            (StylePart::Stamp, _) => {
                self.session.borrow_mut().set_stamp(StampKind::ALL[i]);
                remember(|s| s.stamp = StampKind::ALL[i]);
                self.refresh();
            }
            (StylePart::Lens, Some(v)) => { self.session.borrow_mut().set_zoom(v); self.refresh(); }
            (StylePart::Scale, Some(v)) => { let crop = self.session.borrow().document().crop; self.finish(|f| f.scale = usable_scale(crop, v / 100.0)); }
            (StylePart::Border, Some(v)) => self.finish(|f| f.border = v as i32),
            _ => {}
        }
    }

    pub(super) fn toggle(&self, act: Act) {
        let mut look = self.session.borrow().looks().text.clone();
        match act {
            Act::Shadow => { let on = !self.session.borrow().style().shadow; self.restyle(|s| s.shadow = on); return; }
            Act::Bold => look.bold = !look.bold,
            Act::Italic => look.italic = !look.italic,
            Act::Left => look.align = TextAlign::Left,
            Act::Center => look.align = TextAlign::Center,
            _ => look.align = TextAlign::Right,
        }
        self.set_look(look);
    }

    fn set_look(&self, look: TextLook) {
        self.session.borrow_mut().set_look(look.clone());
        remember(|s| s.text_look = look);
        self.refresh();
    }
    fn set_effect(&self, kind: EffectKind, strength: Option<f64>) {
        let now = self.session.borrow().looks().effect;
        let spot = kind == EffectKind::Spotlight;
        let other = spot != (now.kind == EffectKind::Spotlight); // l'un en pour cent, l'autre en pixels
        let look = EffectLook { kind, strength: if other { if spot { 60.0 } else { 12.0 } } else { strength.unwrap_or(now.strength) } };
        self.session.borrow_mut().set_effect(look);
        remember(|s| s.effect_look = look);
        self.refresh();
    }

    /// Seul le réglage changé s'applique : plusieurs annotations choisies gardent chacune le reste.
    fn restyle(&self, change: impl Fn(&mut Style)) {
        self.session.borrow_mut().set_style(false, change);
        self.remember_style();
        self.refresh();
    }
    /// Le style servira aussi aux prochaines captures.
    fn remember_style(&self) {
        let (usage, style) = { let s = self.session.borrow(); (s.style_use(), s.style().clone()) };
        remember(|s| match usage {
            StyleUse::Common => s.style = style,
            StyleUse::Highlighter => s.highlighter = style,
            StyleUse::Mask => s.mask = style,
            StyleUse::Bubble => s.bubble = style,
            StyleUse::Fill => s.fill = style,
            StyleUse::Stamp => {} // sa couleur vient de son signe
        });
    }
}

// --- Couleurs

impl Editor {
    fn chosen(&self) -> Option<Color> { let s = self.session.borrow(); if self.work().get_filling() { s.style().fill } else { Some(s.style().color) } }

    /// Change la couleur du contour ou du fond, sans toucher à son opacité. `None` : sans fond.
    fn paint(&self, color: Option<Color>) {
        let filling = self.work().get_filling();
        let tinted = move |old: Option<Color>| color.map(|c| c.with_alpha(old.map_or(255, |o| o.a)));
        self.restyle(move |s| if filling { s.fill = tinted(s.fill); } else { s.color = tinted(Some(s.color)).unwrap_or(s.color); });
    }
    pub(super) fn pick_swatch(&self, i: usize) {
        match i { FREE => self.open_free_color(), NONE => self.run(|e| e.paint(None)), i => self.run(|e| e.paint(Some(color(if i < FREE { i } else { i - 1 })))) }
    }

    /// L'image suit la jauge : le geste entier fera une seule étape d'annulation.
    pub(super) fn fade(&self, percent: f64) {
        let (alpha, filling) = (round(percent * 2.55) as u8, self.work().get_filling());
        self.session.borrow_mut().set_style(true, |s| if filling { s.fill = s.fill.map(|f| f.with_alpha(alpha)); } else { s.color = s.color.with_alpha(alpha); });
        self.refresh();
    }
    pub(super) fn keep_opacity(&self) {
        { let mut s = self.session.borrow_mut(); if s.typing().is_none() { s.commit(); } } // sans terminer la saisie d'un texte
        self.remember_style();
        self.refresh();
    }

    pub(super) fn open_free_color(&self) {
        let code = self.chosen().map_or("#".into(), color_code::of);
        self.show_code(&code);
        self.work().set_menu(Act::FreeColor);
    }
    /// Dans le nuancier, la couleur n'est prise qu'au relâchement : une seule étape d'annulation.
    pub(super) fn show_code(&self, code: &str) {
        self.work().set_code(code.into());
        self.work().set_code_color(ui::slint_color(color_code::parse(code).unwrap_or(Color::TRANSPARENT)));
    }
    pub(super) fn type_code(&self, code: &str) { self.show_code(code); if let Some(c) = color_code::parse(code) { self.paint(Some(c)); } }

    pub(super) fn pick(&self, on: bool) {
        self.picking.set(on);
        self.work().set_picking(on);
        self.say(if on { PICK_NOW } else { "" });
    }
    fn color_at(&self, at: Point) -> Option<Color> { let s = self.session.borrow(); render::color_at(s.document(), s.image(), at) }
    pub(super) fn preview(&self, at: Point) {
        let Some(c) = self.color_at(at) else { return };
        let w = self.work();
        w.set_message(format(PICK_DONE, &[&color_code::of(c)]).into());
        if w.get_filling() { w.set_fill(ui::slint_color(c)); w.set_no_fill(false); } else { w.set_color(ui::slint_color(c)); }
    }
    pub(super) fn take_color(&self, at: Point) {
        let Some(c) = self.color_at(at) else { return }; // à côté de l'image
        self.pick(false);
        self.paint(Some(c));
        self.say(&format(PICK_DONE, &[&color_code::of(c)]));
        self.focus();
    }
}

// --- Thèmes

impl Editor {
    pub(super) fn fill_themes(&self) {
        let mine = app().settings.borrow().themes.clone();
        let (c, own) = (ui::slint_color, theme::built_in().len());
        let all: Vec<StyleTheme> = theme::built_in().into_iter().chain(mine.iter().cloned()).collect();
        let row = |(i, t): (usize, &StyleTheme)| ThemeRow { name: t.name.as_str().into(), letter: t.name.chars().take(1).collect::<String>().into(), remove: format(THEME_REMOVE, &[&t.name]).into(), line: c(t.line), fill: c(t.fill), ink: c(t.ink), accent: c(t.accent), mine: i >= own };
        self.work().set_themes(rows(all.iter().enumerate().map(row).collect()));
        self.work().set_can_keep(mine.len() < theme::MAX);
        self.lists.borrow_mut().themes = all;
    }
    pub(super) fn apply_theme(&self, i: usize) {
        let Some(theme) = self.lists.borrow().themes.get(i).cloned() else { return };
        self.session.borrow_mut().apply(&theme);
        remember(|s| { // aussi pour les prochaines captures
            (s.style, s.bubble) = (theme.on_shapes(&s.style), theme.on_bubbles(&s.bubble));
            (s.text_look.font, s.highlighter.color) = (theme.font.clone(), theme.accent);
        });
        self.say(&format(THEME_DONE, &[&theme.name]));
    }
    pub(super) fn remove_theme(&self, i: usize) {
        let Some(theme) = self.lists.borrow().themes.get(i).cloned() else { return };
        remember(|s| s.themes.retain(|t| *t != theme));
        self.fill_themes();
    }
    pub(super) fn keep_theme(&self) {
        remember(|s| {
            let name = (1..).map(|n| format(THEME_MINE, &[&n])).find(|n| !s.themes.iter().any(|t| t.name == *n)).unwrap_or_default();
            let solid = render::opaque;
            s.themes.push(StyleTheme { name, line: solid(s.style.color), fill: solid(s.style.fill.or(s.bubble.fill).unwrap_or(Color::WHITE)), ink: solid(s.bubble.color), accent: solid(s.highlighter.color), thickness: s.style.thickness, shadow: s.style.shadow, font: s.text_look.font.clone() });
        });
        self.fill_themes();
    }
}

// --- Cadre, ombre et taille en sortie

impl Editor {
    pub(super) fn show_finish(&self) {
        let (s, w) = (self.session.borrow(), self.work());
        let (finish, (width, height)) = (s.document().finish.unwrap_or(Finish::NONE), s.document().size());
        w.set_width_text(width.to_string().into());
        w.set_height_text(format(FINISH_HEIGHT, &[&height]).into());
        let (at, all) = self.offer(StylePart::Scale, &SCALES, round(finish.scale * 100.0), |v| v + " %");
        if let Some(all) = all { w.set_scales(all); }
        w.set_scale(at);
        let (at, all) = self.offer(StylePart::Border, &BORDERS, finish.border as f64, |v| v + " px");
        if let Some(all) = all { w.set_borders(all); }
        w.set_border(at);
        w.set_border_swatch(if finish.border == 0 { -1 } else { BORDER_COLORS.iter().position(|i| color(*i) == finish.color).map_or(-1, |i| i as i32) });
        w.set_frame_shadow(finish.shadow);
    }
    pub(super) fn finish(&self, change: impl FnOnce(&mut Finish)) {
        let mut finish = self.session.borrow().document().finish.unwrap_or(Finish::NONE);
        change(&mut finish);
        self.session.borrow_mut().set_finish(finish);
        self.refresh();
    }
    pub(super) fn pick_border(&self, i: usize) { self.finish(|f| f.color = color(BORDER_COLORS[i])); }
    pub(super) fn type_width(&self, text: &str) {
        let (now, crop) = { let s = self.session.borrow(); (s.document().size().0, s.document().crop) };
        match text.trim().parse::<i32>() {
            Ok(width) if width > 0 && width != now => self.finish(|f| f.scale = usable_scale(crop, width as f64 / (crop.width + 2 * f.margin()) as f64)),
            _ => self.show_finish(), // l'ancienne valeur revient
        }
    }
}

// --- Calques

impl Editor {
    /// Le plus haut en premier, comme sur l'image.
    pub(super) fn show_layers(&self) {
        if !self.work().get_layers_shown() { return; }
        let (s, mut lists) = (self.session.borrow(), self.lists.borrow_mut());
        let (d, chosen): (_, Vec<Guid>) = (s.document(), s.selection().iter().map(|a| a.id).collect());
        let all: Vec<_> = render::stacked(d).into_iter().rev().map(|a| (a.id, LayerRow { name: name_of(d, a).into(), hidden: a.hidden, locked: a.locked, chosen: chosen.contains(&a.id) })).collect();
        if all != lists.layers { self.work().set_layers(rows(all.iter().map(|l| l.1.clone()).collect())); lists.layers = all; }
    }
    /// `add` : avec Ctrl, ajoute ou retire ; `span` : avec Maj, tout depuis le dernier choisi.
    pub(super) fn choose(&self, i: usize, add: bool, span: bool) {
        let ids = {
            let mut lists = self.lists.borrow_mut();
            let Some(id) = lists.layers.get(i).map(|l| l.0) else { return };
            let from = lists.anchor.and_then(|a| lists.layers.iter().position(|l| l.0 == a)).unwrap_or(i);
            if !span { lists.anchor = Some(id); }
            let mut ids: Vec<Guid> = if span { lists.layers[from.min(i)..=from.max(i)].iter().map(|l| l.0).collect() } else if add { lists.layers.iter().filter(|l| l.1.chosen).map(|l| l.0).collect() } else { vec![id] };
            if add && !span { if let Some(k) = ids.iter().position(|x| *x == id) { ids.remove(k); } else { ids.push(id); } }
            ids
        };
        self.session.borrow_mut().choose(&ids);
        self.refresh();
    }
    /// Masque ou verrouille cette annotation, ou l'inverse.
    pub(super) fn flip_layer(&self, i: usize, hide: bool) {
        let Some((id, l)) = self.lists.borrow().layers.get(i).cloned() else { return };
        self.session.borrow_mut().set_layer(id, l.hidden ^ hide, l.locked ^ !hide);
        self.refresh();
    }
}

fn swatch_of(c: Color) -> Option<usize> { (0..COLORS.len()).find(|i| color(*i) == render::opaque(c)) }

/// Change les réglages de CROW, et ne les écrit que s'ils ont vraiment changé.
fn remember(change: impl FnOnce(&mut Settings)) {
    let mut next = app().settings.borrow().clone();
    change(&mut next);
    if next != *app().settings.borrow() { app().update(next); }
}
