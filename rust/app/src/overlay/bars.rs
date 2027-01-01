//! Petites barres posées sur l'écran : compte à rebours, défilement et guide en cours, et la question qui précède un défilement.
use crate::{app::app, ui::{self, CountdownWindow, Floating, LiveBar, LiveButton, ScrollChoice, Style}, windows::{foreground, hook, screens, surface, tray}};
use crow_core::{PixelRect, hotkey::HotkeyAction, log, scroll_capture::ScrollState, selection::RED, strings};
use slint::ComponentHandle;
use std::{cell::{Cell, RefCell}, rc::Rc, sync::Arc, time::Duration};

/// Secondes proposées ; 0 : pas d'attente.
pub const DELAYS: [u32; 4] = [0, 3, 5, 10];

/// Compte à rebours, en haut de l'écran du pointeur. Il ne prend jamais le clavier : un menu ouvert pendant l'attente le reste.
pub struct Countdown { bar: Rc<Floating<CountdownWindow>>, timer: slint::Timer, reply: Cell<Option<ui::Reply<bool>>> }

impl Countdown {
    /// La réponse : vrai s'il faut capturer, faux si l'utilisateur a renoncé. La fenêtre a alors déjà quitté l'écran.
    pub fn start(seconds: u32) -> (Rc<Countdown>, ui::Answer<bool>) {
        let (reply, wait) = ui::answer();
        let bar = Floating::new(false, CountdownWindow::new);
        ui::dress(&bar.ui);
        bar.ui.set_left(seconds as i32);
        let all = Rc::new(Countdown { bar, timer: slint::Timer::default(), reply: Cell::new(Some(reply)) });
        let me = Rc::downgrade(&all);
        all.bar.ui.on_cancel(move || if let Some(me) = me.upgrade() { me.end(false); });
        if let Some(d) = screens::under_pointer() { all.bar.place(ui::at_top(&d, (220.0, 108.0), 24.0), d.scale); }
        let me = Rc::downgrade(&all);
        all.timer.start(slint::TimerMode::Repeated, Duration::from_secs(1), move || if let Some(me) = me.upgrade() {
            let left = me.bar.ui.get_left() - 1;
            if left <= 0 { me.end(true); } else { me.bar.ui.set_left(left); }
        });
        (all, wait)
    }
    pub fn end(&self, capture: bool) {
        self.timer.stop();
        if self.bar.handle() != 0 { foreground::hide(&[self.bar.handle()], false); }
        self.bar.hide();
        if let Some(r) = self.reply.take() { r.send(capture); }
    }
}

/// Barre de la vidéo, du défilement ou du guide en cours. Absente des images ; elle se déplace à la souris.
pub struct Live { pub bar: Rc<Floating<LiveBar>>, place: RefCell<Option<(crate::frozen::Display, PixelRect)>> }

impl Live {
    /// `title` : lu par les lecteurs d'écran.
    pub fn new(title: &str, clicked: impl Fn(usize) + 'static) -> Rc<Live> {
        let bar = Floating::new(true, LiveBar::new);
        ui::dress(&bar.ui);
        bar.ui.set_heading(title.into());
        let all = Rc::new(Live { bar, place: RefCell::new(None) });
        all.bar.ui.on_clicked(move |i| clicked(i as usize));
        let me = Rc::downgrade(&all);
        all.bar.ui.on_resized(move || { let me = me.clone(); ui::later(move || if let Some(me) = me.upgrade() { me.settle(); }) });
        let me = Rc::downgrade(&all);
        all.bar.ui.on_grabbed(move || if let Some(me) = me.upgrade() && me.bar.handle() != 0 { surface::drag(me.bar.handle()); });
        all
    }
    /// `beside` : ce qu'elle ne doit pas couvrir, sous Linux.
    pub fn show(&self, on: crate::frozen::Display, beside: PixelRect) { self.place.replace(Some((on, beside))); self.settle(); }
    /// À sa largeur, là où elle est si l'utilisateur l'a déplacée.
    fn settle(&self) {
        let Some((d, zone)) = self.place.borrow().clone() else { return };
        let width = self.bar.ui.get_wanted_width() as f64 + 2.0;
        let mut r = ui::at_top(&d, (width, 48.0), 24.0);
        if cfg!(not(windows)) {
            if let Some(free) = place_beside(&d, zone, (r.width, r.height)) { r = free; }
            else if surface::is_filmed(r) && (app().settings.borrow().hotkey_of(HotkeyAction::Record).is_some() || tray::is_there()) { log::info("Barre de la vidéo cachée : elle serait filmée"); return; }
        }
        if let (Some(before), true) = (self.bar.area(), self.bar.handle() != 0) && let Some(now) = surface::frame(self.bar.handle()) && (now.x, now.y) != (before.x, before.y) { (r.x, r.y) = (now.x, now.y); }
        if self.bar.area().is_none_or(|a| a != r) { self.bar.place(r, d.scale); }
    }
    pub fn hide(&self) { self.place.replace(None); self.bar.hide(); }
    pub fn set_buttons(&self, all: &[(&str, String, i32)]) {
        let all: Vec<LiveButton> = all.iter().map(|(icon, name, kind)| LiveButton { icon: (*icon).into(), solid: icon.ends_with('Z'), text: Default::default(), name: name.as_str().into(), kind: *kind }).collect();
        self.bar.ui.set_buttons(Rc::new(slint::VecModel::from(all)).into());
    }
}

pub const DONE: &str = "M2 8.7L6.4 13.3L14 3.3";
pub const DROP: &str = "M2.7 2.7L13.3 13.3M13.3 2.7L2.7 13.3";
const UNDO: &str = "M6 1.3L1.3 6L6 10.7M1.3 6H10.7A4.3 4.3 0 0 1 10.7 14.7H6.7";

fn place_beside(d: &crate::frozen::Display, zone: PixelRect, size: (i32, i32)) -> Option<PixelRect> { place_for(zone, &screens::all().iter().map(|d| d.bounds).collect::<Vec<_>>(), size, (12.0 * d.scale) as i32) }
/// Faux si la barre d'une page qui défile serait dans l'image, faute de place à côté.
pub fn has_room(zone: PixelRect) -> bool { display_of(zone).is_some_and(|d| place_beside(&d, zone, ((232.0 * d.scale) as i32, (48.0 * d.scale) as i32)).is_some()) }

/// Où poser une barre sans qu'elle soit dans l'image : au-dessus de la zone, en dessous, à côté, sinon sur un autre écran.
fn place_for(zone: PixelRect, screens: &[PixelRect], (width, height): (i32, i32), gap: i32) -> Option<PixelRect> {
    if zone.is_empty() { return None; }
    let mut screens = screens.to_vec();
    screens.sort_by_key(|s| { let p = s.intersect(zone); -(p.width as i64 * p.height as i64) });
    screens.iter().find_map(|s| {
        let x = (zone.x + (zone.width - width) / 2).clamp(s.x, (s.right() - width).max(s.x));
        let y = (zone.y + (zone.height - height) / 2).clamp(s.y, (s.bottom() - height).max(s.y));
        [(x, zone.y - gap - height), (x, zone.bottom() + gap), (zone.right() + gap, y), (zone.x - gap - width, y), (s.x + (s.width - width) / 2, s.y + gap)]
            .map(|(x, y)| PixelRect::new(x, y, width, height)).into_iter().find(|r| r.intersect(*s) == *r && r.intersect(zone).is_empty())
    })
}

/// Écran qui montre l'essentiel de cette zone.
pub fn display_of(zone: PixelRect) -> Option<crate::frozen::Display> {
    screens::all().into_iter().max_by_key(|d| { let p = d.bounds.intersect(zone); p.width as i64 * p.height as i64 })
}

/// Défilement en cours : hauteur assemblée, terminer, abandonner.
pub struct Scrolling { live: Rc<Live>, timer: slint::Timer, released: Cell<bool>, enter: Cell<bool>, state: Arc<ScrollState> }

impl Scrolling {
    pub fn show(state: Arc<ScrollState>, zone: PixelRect, cancel: impl Fn() + 'static) -> Rc<Scrolling> {
        let s = state.clone();
        let live = Live::new(strings::SCROLL_TITLE, move |i| if i == 0 { s.stop(); } else { cancel(); });
        live.set_buttons(&[(DONE, strings::SCROLL_DONE.into(), 1), (DROP, strings::SCROLL_CANCEL.into(), 0)]);
        let all = Rc::new(Scrolling { live, timer: slint::Timer::default(), released: Cell::new(false), enter: Cell::new(false), state });
        all.refresh();
        if let Some(d) = display_of(zone) { all.live.show(d, zone); }
        let me = Rc::downgrade(&all);
        all.timer.start(slint::TimerMode::Repeated, Duration::from_millis(50), move || if let Some(me) = me.upgrade() { me.refresh(); });
        all
    }
    fn refresh(&self) {
        let (b, s, p) = (&self.live.bar.ui, &self.state, ui::palette());
        b.set_text(strings::format(strings::SCROLL_HEIGHT, &[&s.height()]).into());
        let lost = s.astray() && !s.auto();
        b.set_symbol(if lost { "M8 14V2M3.5 6.5L8 2L12.5 6.5" } else { "M8 2V14M3.5 9.5L8 14L12.5 9.5" }.into()); // il faut remonter
        b.set_icon_ink(ui::slint_color(if s.auto() { p.mark() } else if lost { RED } else { p.text }));
        b.set_icon_tip(if s.auto() { strings::SCROLL_AUTO } else if lost { strings::SCROLL_ASTRAY } else { strings::SCROLL_MANUAL }.into());
        // Le clavier reste à la page : les touches sont lues au vol. L'Entrée qui a validé la zone ou la question ne compte pas.
        if hook::is_down(0x1B) || self.released.get() && hook::is_down(0x0D) { s.stop(); }
        if self.released.get() || hook::is_down(0x0D) { return; }
        self.released.set(true);
        let state = s.clone();
        self.enter.set(app().hotkeys().borrow_enter(Some(Rc::new(move || state.stop())))); // réservée à CROW le temps du défilement : la page suivrait un lien
        if !self.enter.get() { log::info("Défilement : Entrée reste aussi à la page"); }
    }
    pub fn hide(&self) { self.timer.stop(); self.live.hide(); if self.enter.take() { app().hotkeys().borrow_enter(None); } }
}

/// Guide en cours : nombre d'étapes, retirer la dernière, terminer. Ses clics ne sont pas des étapes.
pub struct Steps { live: Rc<Live> }

impl Steps {
    pub fn show(undo: impl Fn() + 'static, done: impl Fn() + 'static) -> Steps {
        let all = Steps { live: Live::new(strings::GUIDE_BAR, move |i| if i == 0 { undo(); } else { done(); }) };
        let b = &all.live.bar.ui;
        b.set_light(true);
        b.set_icon_ink(ui::slint_color(RED));
        b.set_icon_tip(strings::GUIDE_BAR_HINT.into());
        all.count(0);
        if let Some(d) = screens::under_pointer() { all.live.show(d, PixelRect::default()); }
        all
    }
    pub async fn ready(&self) -> bool { self.live.bar.ready().await }
    pub fn count(&self, steps: usize) {
        self.live.bar.ui.set_text(steps.to_string().into());
        self.live.set_buttons(&[(UNDO, strings::GUIDE_UNDO.into(), if steps == 0 { 3 } else { 0 }), (DONE, strings::GUIDE_DONE.into(), 1)]);
    }
    pub fn hide(&self) { self.live.hide(); }
}

/// Avant une page qui défile. Vrai : à la main. Faux : par CROW. `None` : l'utilisateur renonce.
pub struct Asking { ui: ScrollChoice, reply: RefCell<Option<ui::Reply<bool>>> }

impl Asking {
    pub fn show(by_hand: bool) -> (Rc<Asking>, ui::Answer<bool>) {
        let (reply, wait) = ui::answer();
        // Windows la fait disparaître en fondu : elle serait dans la première image si elle n'en était pas exclue.
        let ui = ui::make(Style { on_top: true, hidden_from_captures: true, floating: false }, ScrollChoice::new);
        ui::dress(&ui);
        ui.set_by_hand(by_hand);
        let all = Rc::new(Asking { ui, reply: RefCell::new(Some(reply)) });
        let me = Rc::downgrade(&all);
        all.ui.on_chosen(move |hand| if let Some(me) = me.upgrade() {
            if let Some(h) = ui::handle_of(me.ui.window()) { foreground::leave(h); } // la page retrouve le clavier : à la main, elle défile aussi par ses touches
            me.end(Some(hand));
        });
        let me = Rc::downgrade(&all);
        all.ui.on_escaped(move || if let Some(me) = me.upgrade() { me.end(None); });
        let me = Rc::downgrade(&all);
        all.ui.window().on_close_requested(move || { if let Some(me) = me.upgrade() { me.reply.take(); } slint::CloseRequestResponse::HideWindow });
        ui::open(&all.ui);
        all.ui.invoke_take_keys();
        (all, wait)
    }
    fn end(&self, by_hand: Option<bool>) {
        let reply = self.reply.take();
        let _ = self.ui.hide();
        if let (Some(r), Some(v)) = (reply, by_hand) { r.send(v); } // oubliée sans réponse : il renonce
    }
    pub fn raise(&self) { ui::raise(self.ui.window()); }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_bar_never_stands_in_what_is_filmed() {
        let one = [PixelRect::new(0, 0, 1400, 900)];
        let two = [one[0], PixelRect::new(1400, 0, 1000, 800)];
        for (zone, screens, expected) in [
            ((300, 200, 400, 300), &one[..], Some((389, 140))), // au-dessus
            ((300, 10, 400, 300), &one, Some((389, 322))),      // en dessous
            ((300, 0, 400, 900), &one, Some((712, 426))),       // à droite
            ((1000, 0, 400, 900), &one, Some((766, 426))),      // à gauche
            ((0, 0, 1400, 900), &one, None),                    // tout l'écran, et il n'y en a qu'un
            ((0, 0, 1400, 900), &two, Some((1412, 426))),       // l'autre écran
            ((-20, 100, 60, 60), &one, Some((0, 40))),          // jamais hors de l'écran
        ] {
            let (x, y, w, h) = zone;
            assert_eq!(place_for(PixelRect::new(x, y, w, h), screens, (222, 48), 12).map(|r| (r.x, r.y)), expected, "{zone:?}");
        }
    }
}
