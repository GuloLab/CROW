//! Dessin en direct sur un écran (OVL-03 à OVL-05). Les gestes et le rendu sont ceux de l'éditeur ; rien n'est enregistré. Les traits restent dans les captures et les vidéos de l'écran, pas la barre.
use super::paint;
use crate::{app::app, film, frozen::Display, ui::{self, DrawBar, DrawItem, Floating, Pane, PaneStyle}, windows::{capture, film::DRAWINGS as FILMED, foreground, pointer, screens, surface::{self, Dib}}};
use crow_core::{Annotation, Bitmap, Color, Document, Kind, PixelRect, Point, Rect, Style, geom::pt, render, session::{Looks, Session, Tool}, strings};
use slint::{ModelRc, VecModel, winit_030::winit::{event::{ElementState, MouseButton, WindowEvent}, keyboard::{Key, ModifiersState, NamedKey}, platform::modifier_supplement::KeyEventExtModifierSupplement}};
use std::{cell::{Cell, RefCell}, rc::{Rc, Weak}, sync::{Arc, PoisonError}};

/// Mêmes touches et mêmes icônes que dans l'éditeur.
const TOOLS: [(Tool, &str, &str, &str); 8] = [
    (Tool::Pen, "D", strings::TOOL_PEN, "M1.5 12 C3 4 6 2.5 7 5 S4 12.5 7 12.5 S10 6 12 6.5 S12 11 14.5 10"),
    (Tool::Highlighter, "H", strings::TOOL_HIGHLIGHTER, "M5 8.5 L11 2 L14 5 L7.5 11 Z M5 8.5 L3.5 11.5 L4.5 12.5 L7.5 11 M1.5 15 H14.5"),
    (Tool::Arrow, "F", strings::TOOL_ARROW, "M2 14 L14 2 M7 2 L14 2 L14 9"),
    (Tool::Line, "L", strings::TOOL_LINE, "M2 14 L14 2"),
    (Tool::Rectangle, "R", strings::TOOL_RECTANGLE, "M1.5 3.5 H14.5 V12.5 H1.5 Z"),
    (Tool::Ellipse, "E", strings::TOOL_ELLIPSE, "M1 8 A7 5 0 1 0 15 8 A7 5 0 1 0 1 8 Z"),
    (Tool::Step, "N", strings::TOOL_STEP, "M1 8 A7 7 0 1 0 15 8 A7 7 0 1 0 1 8 Z M6.3 6 L8.5 4.5 V11.5"),
    (Tool::Eraser, "G", strings::TOOL_ERASER, "M6 13.5 L2 9.5 L9.5 2 L14 6.5 L7 13.5 Z M5.2 6.3 L9.8 10.8 M6 13.5 H14"),
];
const RED: Color = Color::rgb(0xE5, 0x39, 0x35);
const AMBER: Color = Color::rgb(0xFF, 0xB0, 0);
const COLOURS: [(&str, Color); 6] = [(strings::COLOR_RED, RED), (strings::COLOR_AMBER, AMBER), (strings::COLOR_GREEN, Color::rgb(0x2E, 0x9E, 0x44)), (strings::COLOR_BLUE, Color::rgb(0x1E, 0x73, 0xE8)), (strings::COLOR_INK, Color::rgb(0x15, 0x18, 0x1E)), (strings::COLOR_WHITE, Color::rgb(255, 255, 255))];
/// Épaisseur du stylo, celle du surligneur, et celle de l'icône.
const WIDTHS: [(&str, f64, f64, f32); 3] = [(strings::DRAW_THIN, 3.0, 16.0, 1.5), (strings::DRAW_MEDIUM, 6.0, 28.0, 3.5), (strings::DRAW_THICK, 12.0, 44.0, 6.5)];
/// Rayon de la gomme.
const REACH: f64 = 10.0;
/// Invisible, mais reçoit la souris : Windows la laisse traverser ce qui est tout à fait transparent.
const CATCHER: skia_safe::Color = skia_safe::Color::from_argb(1, 0, 0, 0);

struct Drawing {
    pane: Pane, display: Display, bar: Rc<Floating<DrawBar>>,
    session: RefCell<Session>,
    dib: RefCell<Dib>,
    /// Image de l'écran, si le bureau ne sait pas montrer une fenêtre transparente : on dessine dessus.
    behind: Option<Bitmap>,
    /// Ce que la fenêtre montre.
    shown: RefCell<Vec<Arc<Annotation>>>,
    through: Cell<bool>, pressed: Cell<bool>, mouse: Cell<Point>, held: Cell<ModifiersState>,
}
thread_local! {
    static DRAWINGS: RefCell<Vec<Rc<Drawing>>> = const { RefCell::new(vec![]) };
    /// Un dessin s'ouvre : un deuxième appui sur la touche en ferait un autre, sur le même écran.
    static OPENING: Cell<bool> = const { Cell::new(false) };
    /// Outil, stylo et surligneur, repris au dessin suivant jusqu'à la fermeture de CROW.
    static LAST: RefCell<(Tool, Style, Style)> = const { RefCell::new((Tool::Pen, Style::new(RED, 6.0), Style::new(AMBER, 28.0))) };
}
fn all() -> Vec<Rc<Drawing>> { DRAWINGS.with_borrow(Clone::clone) }

/// Dessine sur l'écran du pointeur ; sinon rend la souris aux applications en gardant les traits.
pub fn toggle() {
    let all = all();
    if all.iter().any(|d| !d.through.get()) {
        for d in all { if d.is_blank() || d.behind.is_some() { d.close(); } else { d.let_through(true); } }
        return;
    }
    let Some(here) = screens::under_pointer() else { return };
    if let Some(d) = all.iter().find(|d| d.display.name == here.name) { d.resume(); return; }
    if OPENING.replace(true) { return; }
    ui::spawn(async move { if let Some(d) = Drawing::new(here).await { d.resume(); } OPENING.set(false); });
}

/// Avant une capture : le clavier n'est pas rendu, le sélecteur va le prendre.
pub fn let_through() { for d in all() { d.let_through(false); } }

/// Un écran a changé : son dessin ne tombe plus au bon endroit.
pub fn forget_screens() { for d in all() { if !screens::is_current(&d.display) { d.close(); } } }

impl Drawing {
    async fn new(on: Display) -> Option<Rc<Drawing>> {
        let behind = if surface::sees_through() { None } else {
            let (capturer, d) = (app().selector.capturer(), on.clone());
            match ui::job(move || capturer.freeze(&[d])).await {
                Ok(all) => Some(all.crop(on.bounds)?),
                Err(_) => { app().tell(strings::DRAW_NAME, capture::FAILED); return None; }
            }
        };
        let me = Rc::new(RefCell::new(Weak::<Drawing>::new()));
        let heard = me.clone();
        let pane = Pane::new(PaneStyle { title: strings::DRAW_NAME, layered: true, active: true, ..Default::default() }, move |event| { let d = heard.borrow().upgrade(); if let Some(d) = d { d.heard(event); } }).await?;
        let (b, dib) = (on.bounds, Dib::new(on.bounds.width, on.bounds.height)?);
        let bar = Floating::new(true, DrawBar::new);
        ui::dress(&bar.ui);
        let d = Rc::new(Drawing { pane, bar, session: RefCell::new(blank(&on)), dib: RefCell::new(dib), behind, shown: RefCell::default(), through: Cell::new(false), pressed: Cell::new(false), mouse: Cell::default(), held: Cell::default(), display: on });
        me.replace(Rc::downgrade(&d));
        d.listen();
        d.repaint();
        surface::place(d.pane.handle, b, true);
        d.show_tool();
        d.place_bar();
        DRAWINGS.with_borrow_mut(|all| all.push(d.clone()));
        FILMED.lock().unwrap_or_else(PoisonError::into_inner).push((d.pane.handle, b));
        Some(d)
    }

    fn listen(self: &Rc<Self>) {
        let (ui, me) = (&self.bar.ui, Rc::downgrade(self));
        let item = |icon: &str, name: &str, keys: &str| DrawItem { icon: icon.into(), name: name.into(), tip: if keys.is_empty() { name.into() } else { format!("{name} ({keys})").into() }, ..Default::default() };
        fn list(all: impl IntoIterator<Item = DrawItem>) -> ModelRc<DrawItem> { Rc::new(VecModel::from_iter(all)).into() }
        ui.set_tools(list(TOOLS.iter().map(|t| item(t.3, t.2, t.1))));
        ui.set_colours(list(COLOURS.iter().map(|c| DrawItem { color: ui::slint_color(c.1), ..item("", c.0, "") })));
        ui.set_passes(self.behind.is_none());
        ui.set_widths(list(WIDTHS.iter().map(|w| DrawItem { thickness: w.3, ..item("M3 8 H13", w.0, "") })));
        let on = |act: fn(&Rc<Drawing>, usize)| { let me = me.clone(); move |i: i32| if let Some(d) = me.upgrade() { act(&d, i as usize); } };
        ui.on_picked_tool(on(|d, i| d.pick(TOOLS[i].0)));
        ui.on_picked_color(on(|d, i| d.style(|s| s.color = COLOURS[i].1)));
        ui.on_picked_width(on(|d, i| { let marker = d.session.borrow().tool() == Tool::Highlighter; d.style(|s| s.thickness = if marker { WIDTHS[i].2 } else { WIDTHS[i].1 }); }));
        ui.on_act(on(|d, i| match i { 0 => d.undo(), 1 => d.clear(), 2 => if d.through.get() { d.resume(); } else { d.let_through(true); }, _ => d.close() }));
        let of = me.clone();
        ui.on_resized(move || { let of = of.clone(); ui::later(move || if let Some(d) = of.upgrade() { d.place_bar(); }); });
        let bar = Rc::downgrade(&self.bar);
        ui.on_grabbed(move || if let Some(b) = bar.upgrade() && b.handle() != 0 { surface::drag(b.handle()); });
    }

    fn place_bar(&self) {
        let size = (self.bar.ui.get_wanted_width() as f64, self.bar.ui.get_wanted_height() as f64);
        self.bar.place(ui::at_top(&self.display, size, if film::is_filming() { 92.0 } else { 24.0 }), self.display.scale); // sous la barre de la vidéo
    }
    fn is_blank(&self) -> bool { self.session.borrow().document().items.is_empty() }

    /// Les traits restent, la souris et le clavier vont aux applications du dessous.
    fn let_through(&self, leave: bool) {
        if self.through.get() || self.behind.is_some() { return; }
        self.end();
        self.through.set(true);
        surface::pass(self.pane.handle, true);
        if leave { foreground::leave(self.pane.handle); }
        self.repaint();
        self.show_tool();
    }
    fn resume(&self) {
        if self.through.replace(false) { surface::pass(self.pane.handle, false); self.repaint(); }
        foreground::take(self.pane.handle);
        ui::raise_bars(); // activée, cette fenêtre passe devant elles
        self.show_tool();
    }
    fn close(&self) {
        self.bar.hide();
        foreground::leave(self.pane.handle);
        surface::hide(self.pane.handle);
        DRAWINGS.with_borrow_mut(|all| all.retain(|d| d.pane.handle != self.pane.handle));
        FILMED.lock().unwrap_or_else(PoisonError::into_inner).retain(|(h, _)| *h != self.pane.handle);
    }

    fn pick(&self, tool: Tool) {
        self.session.borrow_mut().set_tool(tool);
        LAST.with_borrow_mut(|l| l.0 = tool);
        if self.through.get() { self.resume(); }
        self.show_tool();
    }
    fn style(&self, change: impl Fn(&mut Style)) {
        {
            let mut s = self.session.borrow_mut();
            s.set_style(false, change);
            LAST.with_borrow_mut(|l| *if s.tool() == Tool::Highlighter { &mut l.2 } else { &mut l.1 } = s.style().clone());
        }
        if self.through.get() { self.resume(); }
        self.show_tool();
    }
    fn undo(&self) { self.session.borrow_mut().undo(); self.refresh(); }
    fn clear(&self) {
        { let mut s = self.session.borrow_mut(); s.select_all(); s.delete(); s.set_tool(LAST.with_borrow(|l| l.0)); }
        self.refresh();
    }

    /// Outil, couleur et épaisseur en cours, dans la barre et sous la souris.
    fn show_tool(&self) {
        let (s, ui) = (self.session.borrow(), &self.bar.ui);
        let (tool, style) = (s.tool(), s.style());
        let at = |found: Option<usize>| found.map_or(-1, |i| i as i32);
        ui.set_tool(at(TOOLS.iter().position(|t| t.0 == tool).filter(|_| !self.through.get())));
        ui.set_colour(at(COLOURS.iter().position(|c| c.1 == style.color)));
        ui.set_thickness(at(WIDTHS.iter().position(|w| style.thickness == if tool == Tool::Highlighter { w.2 } else { w.1 })));
        ui.set_through(self.through.get());
        ui.set_can_undo(s.can_undo());
        ui.set_can_clear(!s.document().items.is_empty());
        pointer::shape(self.pane.handle, if matches!(tool, Tool::Pen | Tool::Highlighter) { pointer::PEN } else { pointer::CROSS });
    }

    // --- Gestes ---

    fn heard(self: &Rc<Self>, event: &WindowEvent) {
        match event {
            WindowEvent::RedrawRequested => self.refresh(),
            WindowEvent::CursorMoved { position, .. } => {
                let (k, at) = (self.display.scale, *position);
                let here = |x: f64, y: f64| pt(x / k, y / k);
                self.mouse.set(here(at.x, at.y));
                if !self.pressed.get() { return; }
                let passed: Vec<Point> = pointer::passed().into_iter().map(|(x, y)| here(at.x + x as f64, at.y + y as f64)).collect();
                self.session.borrow_mut().move_to(self.mouse.get(), self.held.get().shift_key(), &passed);
                self.pane.redraw(); // Windows regroupe les demandes : une souris rapide ne fait pas dessiner deux fois la même image
            }
            WindowEvent::MouseInput { state: ElementState::Pressed, button: MouseButton::Left, .. } if !self.through.get() => {
                pointer::passed(); // ce qui précède l'appui n'est pas du trait
                self.pressed.set(true);
                self.session.borrow_mut().press(self.mouse.get(), REACH, false);
                self.pane.redraw();
            }
            WindowEvent::MouseInput { state: ElementState::Released, button: MouseButton::Left, .. } | WindowEvent::Focused(false) => self.end(),
            WindowEvent::Focused(true) => ui::raise_bars(),
            WindowEvent::ScaleFactorChanged { .. } => { let me = self.clone(); ui::later(move || surface::place(me.pane.handle, me.display.bounds, false)); }
            WindowEvent::CloseRequested => self.close(),
            WindowEvent::ModifiersChanged(m) => self.held.set(m.state()),
            WindowEvent::KeyboardInput { event, .. } if event.state == ElementState::Pressed => self.press(&event.key_without_modifiers()),
            _ => {}
        }
    }

    /// Rien ne reste choisi : le geste suivant dessine, même sur un trait.
    fn end(&self) {
        if !self.pressed.take() { return; }
        { let mut s = self.session.borrow_mut(); s.release(); s.cancel(); }
        self.refresh();
    }

    fn press(&self, key: &Key) {
        let held = self.held.get();
        let (alone, control) = (held.is_empty(), held == ModifiersState::CONTROL);
        match key {
            Key::Named(NamedKey::Escape) => for d in all() { d.close(); },
            Key::Named(NamedKey::Delete) if alone => self.clear(),
            Key::Named(NamedKey::Space) if alone => self.let_through(true),
            Key::Character(c) => {
                let c = c.to_uppercase();
                if alone && let Some(t) = TOOLS.iter().find(|t| t.1 == c) { self.pick(t.0); }
                else if control && c == "Z" { self.undo(); }
                else if control && c == "Y" || held == ModifiersState::CONTROL | ModifiersState::SHIFT && c == "Z" { self.session.borrow_mut().redo(); self.refresh(); }
            }
            _ => {}
        }
    }

    // --- Dessin ---

    /// Ne redessine que ce qui a changé.
    fn refresh(&self) {
        let now = self.session.borrow().document().items.clone();
        let part = changed(&self.shown.borrow(), &now);
        if !part.is_empty() {
            self.shown.replace(now);
            let k = self.display.scale;
            let edge = |v: f64| (v * k).clamp(-1e6, 1e6);
            let part = PixelRect::from_edges(edge(part.left()).floor() as i32, edge(part.top()).floor() as i32, edge(part.right()).ceil() as i32, edge(part.bottom()).ceil() as i32).intersect(PixelRect::new(0, 0, self.display.bounds.width, self.display.bounds.height));
            if !part.is_empty() { self.paint(part); self.dib.borrow().show_part(self.pane.handle, part); }
        }
        if !self.pressed.get() { self.show_tool(); }
    }
    fn repaint(&self) {
        let b = self.display.bounds;
        self.paint(PixelRect::new(0, 0, b.width, b.height));
        self.dib.borrow().show_layered(self.pane.handle, (b.x, b.y), 255);
    }
    fn paint(&self, part: PixelRect) {
        let (document, k) = (self.session.borrow().document().clone(), self.display.scale);
        let seen = Rect::new(part.x as f64 / k, part.y as f64 / k, part.width as f64 / k, part.height as f64 / k);
        paint::on(&mut self.dib.borrow_mut(), false, |c| {
            c.clip_rect(paint::sk(part.to_rect()), None, false);
            c.clear(if self.through.get() { skia_safe::Color::TRANSPARENT } else { CATCHER });
            if let Some(b) = &self.behind { c.draw_image(b.skia(), (0, 0), None); }
            c.scale((k as f32, k as f32));
            for a in document.items.iter().filter(|a| reach(a).touches(seen)) { render::draw_one(c, &document, a, render::smooth()); }
        });
    }
}

/// Une page vide de la taille de cet écran, en unités d'affichage.
fn blank(on: &Display) -> Session {
    let (tool, pen, marker) = LAST.with_borrow(Clone::clone);
    let side = |v: i32| (v as f64 / on.scale).ceil() as i32;
    let mut s = Session::new(Document::sized(side(on.bounds.width), side(on.bounds.height), vec![]), Bitmap::from_pixels(&[0], 1), Looks { highlighter: marker, ..Looks::new(pen) });
    s.set_tool(tool);
    s
}

/// Tout ce que couvre une annotation, épaisseur comprise.
fn reach(a: &Annotation) -> Rect { let by = a.style.thickness + 2.0; render::outline_bounds(a).inflated(by, by) }

/// Ce qu'il faut redessiner pour passer de l'un à l'autre. D'un trait qui s'allonge, seulement le bout.
fn changed(before: &[Arc<Annotation>], now: &[Arc<Annotation>]) -> Rect {
    let absent = |from: &[Arc<Annotation>], all: &[Arc<Annotation>]| -> Vec<Arc<Annotation>> { from.iter().filter(|a| !all.iter().any(|b| Arc::ptr_eq(a, b))).cloned().collect() };
    let (gone, new) = (absent(before, now), absent(now, before));
    if let ([old], [a]) = (&gone[..], &new[..]) && let (Kind::Stroke { points: p, .. }, Kind::Stroke { points: q, .. }) = (&old.kind, &a.kind) && old.style == a.style && q.starts_with(p) {
        let by = a.style.thickness + 2.0;
        return q[p.len() - 1..].iter().fold(Rect::EMPTY, |r, p| r.with(*p)).inflated(by, by);
    }
    let steps = gone.iter().chain(&new).any(|a| a.is_step()); // les suivantes changent de numéro
    gone.iter().chain(&new).chain(now.iter().filter(|a| steps && a.is_step())).fold(Rect::EMPTY, |r, a| r.union(reach(a)))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    fn screen() -> Display { Display { handle: 0, name: String::new(), bounds: PixelRect::new(0, 0, 3840, 2160), scale: 1.5, white: None } }
    fn sheet(tool: Tool) -> Session { let mut s = blank(&screen()); s.set_tool(tool); s }
    fn drag(s: &mut Session, from: Point, to: Point) { s.press(from, REACH, false); s.move_to(to, false, &[]); s.release(); s.cancel(); }

    /// Dans l'éditeur, le deuxième geste déplacerait la forme : à l'écran, on dessine toujours.
    #[test]
    fn a_gesture_on_a_drawing_draws_again() {
        let mut s = sheet(Tool::Rectangle);
        drag(&mut s, pt(100.0, 100.0), pt(300.0, 200.0));
        let first = s.document().items[0].clone();
        drag(&mut s, pt(300.0, 200.0), pt(500.0, 400.0));
        assert_eq!(s.document().items.len(), 2);
        assert!(Arc::ptr_eq(&s.document().items[0], &first));
    }

    #[test]
    fn every_tool_of_the_bar_has_its_key_and_draws() {
        for (i, t) in TOOLS.iter().enumerate() {
            assert!(!TOOLS[..i].iter().any(|o| o.1 == t.1));
            if t.0 == Tool::Eraser { continue; }
            let mut s = sheet(t.0);
            drag(&mut s, pt(100.0, 100.0), pt(300.0, 200.0));
            assert_eq!(s.document().items.len(), 1);
        }
    }

    /// La partie redessinée suffit : l'image est la même qu'en redessinant tout.
    #[test]
    fn redrawing_only_what_changed_gives_the_same_picture() {
        let draw = |dib: &mut Dib, d: &Document, part: PixelRect| {
            let seen = part.to_rect();
            paint::on(dib, false, |c| { c.clip_rect(paint::sk(seen), None, false); c.clear(CATCHER); for a in d.items.iter().filter(|a| reach(a).touches(seen)) { render::draw_one(c, d, a, render::smooth()); } });
        };
        let whole = PixelRect::new(0, 0, 600, 400);
        let (mut by_parts, mut shown) = (Dib::new(600, 400).unwrap(), vec![]);
        draw(&mut by_parts, &Document::sized(600, 400, vec![]), whole);
        let mut s = Session::new(Document::sized(600, 400, vec![]), Bitmap::from_pixels(&[0], 1), Looks::new(Style::new(RED, 12.0)));
        let mut follow = |s: &Session| {
            let r = changed(&shown, &s.document().items);
            shown = s.document().items.clone();
            if r.is_empty() { return; }
            let part = PixelRect::from_edges(r.left().floor() as i32, r.top().floor() as i32, r.right().ceil() as i32, r.bottom().ceil() as i32).intersect(whole);
            draw(&mut by_parts, s.document(), part);
            let mut all = Dib::new(600, 400).unwrap();
            draw(&mut all, s.document(), whole);
            let far = by_parts.pixels().iter().zip(all.pixels()).any(|(a, b)| a.to_le_bytes().iter().zip(b.to_le_bytes()).any(|(a, b)| a.abs_diff(b) > 60));
            assert!(!far, "{:?}", s.tool()); // le lissage des bords change un peu avec la partie ; un bout manquant changerait tout
        };
        for (i, t) in TOOLS.iter().enumerate() {
            s.set_tool(t.0);
            let x = 40.0 + 60.0 * i as f64;
            s.press(pt(x, 60.0), REACH, false);
            follow(&s);
            for step in 1..12 { s.move_to(pt(x + (step * 37 % 50) as f64, 60.0 + 25.0 * step as f64), false, &[]); follow(&s); }
            s.release(); s.cancel(); follow(&s);
        }
        s.undo(); follow(&s);
        s.select_all(); s.delete(); follow(&s);
        assert!(s.document().items.is_empty());
    }

    /// Mesure, à lire avec `--nocapture` : un long gribouillis sur un écran 4K déjà chargé.
    #[test]
    #[ignore = "mesure"]
    fn time_of_a_stroke_in_4k() {
        let d = screen();
        let (mut dib, mut s, mut shown) = (Dib::new(d.bounds.width, d.bounds.height).unwrap(), sheet(Tool::Pen), vec![]);
        for tool in [Tool::Pen, Tool::Highlighter] {
            s.set_tool(tool);
            for turn in 0..8 {
                s.press(pt(1200.0, 700.0), REACH, false);
                let mut times = vec![];
                for i in 0..2000 {
                    let a = i as f64 / 30.0;
                    s.move_to(pt(1200.0 + a.cos() * (200.0 + i as f64 / 3.0), 700.0 + a.sin() * (100.0 + i as f64 / 4.0 + turn as f64 * 10.0)), false, &[]);
                    let watch = Instant::now();
                    let r = changed(&shown, &s.document().items);
                    shown = s.document().items.clone();
                    let k = d.scale;
                    let part = PixelRect::from_edges((r.left() * k).floor() as i32, (r.top() * k).floor() as i32, (r.right() * k).ceil() as i32, (r.bottom() * k).ceil() as i32);
                    let (document, seen) = (s.document().clone(), r);
                    paint::on(&mut dib, false, |c| { c.clip_rect(paint::sk(part.to_rect()), None, false); c.clear(CATCHER); c.scale((k as f32, k as f32)); for a in document.items.iter().filter(|a| reach(a).touches(seen)) { render::draw_one(c, &document, a, render::smooth()); } });
                    times.push(watch.elapsed().as_micros());
                }
                s.release(); s.cancel();
                times.sort_unstable();
                println!("{tool:?} {turn} : moitié {} µs, 99 % {} µs, pire {} µs", times[1000], times[1980], times[1999]);
            }
        }
    }
}
