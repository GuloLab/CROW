//! Captures épinglées au premier plan (OVL-01, OVL-02). Molette : zoom ; Ctrl+molette : opacité ; double-clic : éditer ; clic du milieu : fermer.
use super::paint;
use crate::{app::app, settings::label, ui::{self, Entry, Pane, PaneStyle}, windows::{foreground, pointer, screens, surface::{self, Dib}, tray}};
use crow_core::{Bitmap, PixelRect, geom::round, hotkey::HotkeyAction, pin::{faded, notched, start, zoomed}, render, selection::{AMBER, PLUME}, strings};
use slint::winit_030::winit::{event::{ElementState, MouseButton, MouseScrollDelta, WindowEvent}, keyboard::{Key, ModifiersState, NamedKey}, platform::modifier_supplement::KeyEventExtModifierSupplement};
use std::{cell::{Cell, RefCell}, path::{Path, PathBuf}, rc::Rc, time::Instant};

/// Pixels autour de l'image : elle se confondrait sinon avec ce qu'elle montre.
const EDGE: i32 = 2;

struct Pin { pane: Pane, image: Bitmap, path: PathBuf, size: Cell<(i32, i32)>, opacity: Cell<f64>, through: Cell<bool>, mouse: Cell<(i32, i32)>, grabbed: Cell<Option<(i32, i32)>>, pressed: Cell<Option<(Instant, (i32, i32))>>, held: Cell<ModifiersState> }
thread_local!(static PINS: RefCell<Vec<Rc<Pin>>> = const { RefCell::new(vec![]) });
fn all() -> Vec<Rc<Pin>> { PINS.with_borrow(Clone::clone) }

/// `path` : projet à ouvrir pour l'éditer. `place` : où l'image a été prise ; sinon, au centre de l'écran du pointeur.
pub fn pin(image: Bitmap, path: &Path, place: Option<PixelRect>) {
    let (path, me) = (path.to_owned(), Rc::new(RefCell::new(std::rc::Weak::<Pin>::new())));
    let heard = me.clone();
    ui::spawn(async move {
        let style = PaneStyle { title: strings::PIN_NAME, layered: true, active: true, ..Default::default() };
        let Some(pane) = Pane::new(style, move |event| { let pin = heard.borrow().upgrade(); if let Some(p) = pin { p.heard(event); } }).await else { return };
        pointer::shape(pane.handle, pointer::MOVE);
        surface::describe(pane.handle, strings::PIN_HELP);
        let pin = Rc::new(Pin { pane, image, path, size: Cell::default(), opacity: Cell::new(1.0), through: Cell::new(false), mouse: Cell::default(), grabbed: Cell::new(None), pressed: Cell::new(None), held: Cell::default() });
        me.replace(Rc::downgrade(&pin));
        let Some(screen) = screens::under_pointer() else { return };
        let bounds: Vec<PixelRect> = screens::all().iter().map(|d| d.bounds).collect();
        let mut at = start(pin.image.width(), pin.image.height(), place, screen.bounds, &bounds);
        let others = all();
        while place.is_none() && others.iter().any(|p| { let s = p.shown(); (s.x, s.y) == (at.x, at.y) }) { (at.x, at.y) = (at.x + 24, at.y + 24); } // pas exactement sur une autre
        pin.place(at);
        PINS.with_borrow_mut(|p| p.push(pin));
    });
}

pub fn any() -> bool { PINS.with_borrow(|p| !p.is_empty()) }
pub fn any_through() -> bool { PINS.with_borrow(|p| p.iter().any(|p| p.through.get())) }
pub fn close_all() { for p in all() { p.close(); } }

/// Toutes deviennent traversantes ; si l'une l'est déjà, toutes reprennent les clics.
pub fn toggle_through() { let on = !any_through(); for p in all() { p.let_through(on); } }

/// Son écran a été débranché : elle revient sur un autre.
pub fn bring_back() {
    let (screens, here) = (screens::all(), screens::under_pointer());
    for p in all() {
        let now = p.shown();
        if let Some(d) = here.as_ref().filter(|_| screens.iter().all(|d| d.bounds.intersect(now).is_empty())) { p.place(start(now.width, now.height, None, d.bounds, &[])); }
    }
}

impl Pin {
    /// Image à l'écran, sans son bord. Relue : la fenêtre a pu être déplacée par Windows.
    fn shown(&self) -> PixelRect { let (w, h) = self.size.get(); surface::frame(self.pane.handle).map_or_else(PixelRect::default, |r| PixelRect::new(r.x + EDGE, r.y + EDGE, w, h)) }
    fn zoom(&self) -> f64 { self.size.get().0 as f64 / self.image.width() as f64 }

    fn place(&self, r: PixelRect) {
        let first = self.size.replace((r.width, r.height)) == (0, 0);
        let Some(mut dib) = Dib::new(r.width + 2 * EDGE, r.height + 2 * EDGE) else { return };
        paint::on(&mut dib, false, |c| {
            c.clear(skia_safe::Color::from(if self.through.get() { PLUME } else { AMBER }));
            let inside = crow_core::Rect::new(EDGE as f64, EDGE as f64, r.width as f64, r.height as f64);
            c.clip_rect(paint::sk(inside), None, false);
            c.clear(skia_safe::Color::TRANSPARENT);
            let exact = r.width % self.image.width() == 0; // pixels exacts à 100 %, 200 %…
            c.draw_image_rect_with_sampling_options(self.image.skia(), None, paint::sk(inside), if exact { render::sharp() } else { render::smooth() }, &skia_safe::Paint::default());
        });
        dib.show_layered(self.pane.handle, (r.x - EDGE, r.y - EDGE), alpha(self.opacity.get())); // Windows en garde sa copie : celle-ci est rendue
        if first { surface::place(self.pane.handle, PixelRect::new(r.x - EDGE, r.y - EDGE, r.width + 2 * EDGE, r.height + 2 * EDGE), true); }
    }
    fn zoom_to(&self, zoom: f64, at: Option<(i32, i32)>) { let now = self.shown(); self.place(zoomed(now, at.unwrap_or((now.x + now.width / 2, now.y + now.height / 2)), zoom, self.image.width(), self.image.height())); }
    fn move_by(&self, x: i32, y: i32) { let r = self.shown(); surface::move_to(self.pane.handle, (r.x + x - EDGE, r.y + y - EDGE)); }
    fn fade(&self, to: f64) { if surface::sees_through() { self.opacity.set(to); self.place(self.shown()); } }

    /// Les clics atteignent l'application du dessous. Seuls le raccourci et le menu de CROW y mettent fin.
    fn let_through(&self, on: bool) {
        self.through.set(on);
        surface::pass(self.pane.handle, on);
        self.place(self.shown());
        if on { foreground::leave(self.pane.handle); } // le clavier suit les clics
    }

    /// Retirée de la liste, elle se ferme quand son dernier geste est fini.
    fn close(&self) {
        foreground::leave(self.pane.handle);
        surface::hide(self.pane.handle);
        PINS.with_borrow_mut(|p| p.retain(|p| p.pane.handle != self.pane.handle));
    }
    fn edit(&self) { app().open_project(&self.path, None); }
    fn copy(&self) { app().copy(self.image.clone()); }

    fn menu(self: &Rc<Self>, at: (i32, i32)) {
        let act = |act: fn(&Rc<Pin>)| { let me = self.clone(); move || act(&me) };
        let keys = app().hotkeys().of(HotkeyAction::Pins).map(label).unwrap_or_default();
        let told = if keys.is_empty() { strings::PIN_THROUGH_MENU.into() } else { strings::format(strings::PIN_THROUGH_TEXT, &[&keys]) };
        let me = self.clone();
        let through = move || { me.let_through(true); app().tell(strings::PIN_THROUGH_TITLE, &told); };
        let opacity = [100, 80, 60, 40, 20].map(|o| { let (me, to) = (self.clone(), o as f64 / 100.0); Entry::new(format!("{o} %"), move || me.fade(to)).checked((self.opacity.get() - to).abs() < 0.01) });
        let mut rows = vec![
            Entry::new(strings::PIN_EDIT, act(|p| p.edit())).hint(strings::KEY_ENTER), Entry::new(strings::PIN_COPY, act(|p| p.copy())).hint("Ctrl+C"), Entry::line(),
            Entry::new(strings::PIN_THROUGH, through).disabled(keys.is_empty() && !tray::is_there()).hint(keys), Entry::group(strings::PIN_OPACITY, opacity.into()).disabled(!surface::sees_through()), Entry::new(strings::PIN_ACTUAL_SIZE, act(|p| p.zoom_to(1.0, None))).hint("Ctrl+1"), Entry::line(),
            Entry::new(strings::PIN_CLOSE, act(|p| p.close())).hint(strings::KEY_ESCAPE),
        ];
        if PINS.with_borrow(|p| p.len() > 1) { rows.push(Entry::new(strings::PIN_CLOSE_ALL, close_all)); }
        ui::menu(rows, at);
    }

    fn heard(self: &Rc<Self>, event: &WindowEvent) {
        match event {
            WindowEvent::CursorMoved { position, .. } => {
                let r = self.shown();
                let at = (r.x - EDGE + position.x.floor() as i32, r.y - EDGE + position.y.floor() as i32);
                self.mouse.set(at);
                if let Some((x, y)) = self.grabbed.get() { surface::move_to(self.pane.handle, (at.0 - x, at.1 - y)); }
            }
            WindowEvent::MouseInput { state: ElementState::Pressed, button: MouseButton::Left, .. } => {
                let (at, r, now) = (self.mouse.get(), self.shown(), Instant::now());
                let near = |p: (i32, i32)| (p.0 - at.0).abs() < 5 && (p.1 - at.1).abs() < 5;
                if self.pressed.replace(Some((now, at))).is_some_and(|(before, p)| now - before < pointer::double_click() && near(p)) { self.pressed.take(); self.grabbed.take(); self.edit(); return; }
                if cfg!(windows) { self.grabbed.set(Some((at.0 - r.x + EDGE, at.1 - r.y + EDGE))); } else { surface::drag(self.pane.handle); } // X11 : winit tait un déplacement qui ne change pas la place de la souris dans la fenêtre
            }
            WindowEvent::MouseInput { state: ElementState::Released, button: MouseButton::Left, .. } | WindowEvent::Focused(false) => { self.grabbed.take(); }
            WindowEvent::MouseInput { state: ElementState::Pressed, button: MouseButton::Middle, .. } | WindowEvent::CloseRequested => self.close(),
            WindowEvent::MouseInput { state: ElementState::Released, button: MouseButton::Right, .. } => self.menu(self.mouse.get()),
            WindowEvent::MouseWheel { delta, .. } => {
                let notches = match delta { MouseScrollDelta::LineDelta(_, y) => *y as f64, MouseScrollDelta::PixelDelta(p) => p.y };
                if notches == 0.0 { return; }
                let notch = if notches > 0.0 { 1 } else { -1 };
                if self.held.get() == ModifiersState::CONTROL { self.fade(faded(self.opacity.get(), 0.1 * notch as f64)); } else { self.zoom_to(notched(self.zoom(), notch), Some(self.mouse.get())); }
            }
            // Ce sont ses pixels qui ne doivent pas changer d'un écran à l'autre : winit vient de la redimensionner.
            WindowEvent::ScaleFactorChanged { .. } => { let me = self.clone(); ui::later(move || me.place(me.shown())); }
            WindowEvent::ModifiersChanged(m) => self.held.set(m.state()),
            WindowEvent::KeyboardInput { event, .. } if event.state == ElementState::Pressed => self.press(&event.key_without_modifiers(), event.logical_key.as_ref()),
            _ => {}
        }
    }

    /// `key` : la touche seule ; `typed` : ce qu'elle écrit avec Maj.
    fn press(self: &Rc<Self>, key: &Key, typed: Key<&str>) {
        let held = self.held.get();
        let (alone, control) = (held.is_empty(), held == ModifiersState::CONTROL);
        let step = if held == ModifiersState::SHIFT { 10 } else { 1 };
        match key {
            Key::Named(NamedKey::Escape) if alone => self.close(),
            Key::Named(NamedKey::Enter) if alone => self.edit(),
            Key::Named(NamedKey::ContextMenu) => { let r = self.shown(); self.menu((r.x, r.y)); }
            Key::Named(NamedKey::ArrowUp) if control => self.fade(faded(self.opacity.get(), 0.1)),
            Key::Named(NamedKey::ArrowDown) if control => self.fade(faded(self.opacity.get(), -0.1)),
            Key::Named(NamedKey::F10) if step == 10 => { let r = self.shown(); self.menu((r.x, r.y)); }
            Key::Named(arrow) if alone || step == 10 => match arrow { NamedKey::ArrowLeft => self.move_by(-step, 0), NamedKey::ArrowRight => self.move_by(step, 0), NamedKey::ArrowUp => self.move_by(0, -step), NamedKey::ArrowDown => self.move_by(0, step), _ => {} },
            Key::Character(c) => match (c.as_str(), typed) {
                ("c" | "C", _) if control => self.copy(),
                ("1" | "&", _) if control => self.zoom_to(1.0, None),
                ("+" | "=", _) | (_, Key::Character("+")) => self.zoom_to(self.zoom() * 1.1, None),
                ("-" | "6", _) => self.zoom_to(self.zoom() / 1.1, None), // 6 : « - » d'un clavier français
                _ => {}
            },
            _ => {}
        }
    }
}

fn alpha(opacity: f64) -> u8 { round(opacity * 255.0) as u8 }
