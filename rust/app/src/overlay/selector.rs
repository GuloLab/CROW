//! Fige les écrans, montre le sélecteur sur chacun et rend la zone choisie.
use super::paint;
use crate::{app::{self, app}, frozen::{Desktop, Display, Issue, Screen, WindowInfo, issue, window_at}, ui::{self, Floating, Pane, PaneStyle, SelectorBar, SelectorMenu}, windows::{capture::{self, Capturer}, elements, foreground, is_wayland, pointer, screens, snapshot, surface::{self, Dib}}};
use crow_core::{Annotation, Bitmap, Kind, PixelRect, Png, Rect, Style, Color, geom::pt, log, selection::{AMBER, CaptureKind, CaptureRequest, CaptureTarget, CaptureUse, EDGE, INK, PLUME, SelectionCursor, ZoneShape}, strings};
use slint::{ComponentHandle, winit_030::winit::{event::{ElementState, MouseButton, WindowEvent}, keyboard::{Key, ModifiersState, NamedKey}, platform::modifier_supplement::KeyEventExtModifierSupplement}};
use std::{cell::{Cell, RefCell}, collections::HashSet, rc::Rc, sync::Arc, time::Instant};

type At = (i32, i32);

/// Ce que propose un clic : la zone à tracer, une fenêtre, un élément d'interface ou une zone de taille fixe.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub enum Aim { #[default] Zone, Window, Element, Fixed }

/// Une capture prise. `zone` : où ; `at` : point visé à la validation.
pub struct Shot { pub image: Bitmap, pub pointer: Option<Annotation>, pub issue: Option<Issue>, pub zone: PixelRect, pub at: At, pub request: CaptureRequest }

/// Ce qu'il faut filmer. `window` : une vidéo la suit ; 0 : une zone.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RecordTarget { pub zone: PixelRect, pub window: isize }

/// Une fenêtre que le bureau fera choisir, sous Wayland.
pub const ASKED: isize = -1;

/// Pourquoi la fermeture : l'utilisateur renonce, la zone est choisie, ou il faut rouvrir après ces secondes.
#[derive(Clone, Copy, PartialEq)]
enum Why { GivenUp, Chosen, Later(u32) }

/// Ce dont dépend la fenêtre proposée sous un point.
#[derive(Default)]
struct Aimed { aim: Aim, shape: Option<ZoneShape>, windows: Vec<WindowInfo>, screens: Vec<PixelRect>, element: Option<(PixelRect, At, isize)> }

struct Open {
    desktop: Desktop,
    cursor: SelectionCursor,
    pointer: Option<(PixelRect, Bitmap)>, // celui de la souris, au moment de la demande
    hint: &'static str,
    keyed: HashSet<At>, // positions données au pointeur par le clavier, depuis le dernier vrai mouvement
}

/// Fenêtre d'un écran, gardée cachée et vidée d'une capture à l'autre.
struct Sheet { name: String, pane: Pane, display: RefCell<Option<Display>>, dib: RefCell<Option<Dib>>, veiled: RefCell<Vec<u32>>, shown: Cell<bool>, seen: Cell<Option<Look>> }
impl Sheet { fn show(&self) { if let Some(dib) = &*self.dib.borrow() { dib.show(self.pane.handle, PixelRect::new(0, 0, dib.width, dib.height)); } } }

/// Tout ce qui change d'un dessin à l'autre sur un écran. Le même : il n'y a rien à refaire.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
struct Look { at: Option<At>, zone: PixelRect, corner: Option<(bool, bool)>, guides: bool, magnifier: bool, measure: bool, pointer: bool }

impl Look {
    /// `aiming` : la souris n'est pas sur la barre.
    fn of(b: PixelRect, cursor: &SelectionCursor, aiming: bool) -> Look {
        const EDGE: i32 = 64; // au-delà, ni le cadre ni son coin ne se voient plus d'ici
        let (at, zone) = (cursor.at(), cursor.selection());
        let here = b.contains(at.0, at.1);
        // Ailleurs que sous la souris, seule la partie visible compte.
        let part = if zone.intersect(b).is_empty() { PixelRect::default() } else if here { zone } else { zone.intersect(PixelRect::new(b.x - EDGE, b.y - EDGE, b.width + 2 * EDGE, b.height + 2 * EDGE)) };
        Look {
            at: here.then_some(at), zone: part, guides: here && aiming && !cursor.drawing() && !cursor.windows_only(), magnifier: here && aiming,
            corner: (!part.is_empty() && cursor.drawing() && !cursor.dragging()).then_some((at.0 > zone.x, at.1 > zone.y)), ..Default::default()
        }
    }
}

/// La barre, et la liste qu'elle déroule.
type Bar = (Rc<Floating<SelectorBar>>, Rc<Floating<SelectorMenu>>);

#[derive(Default)]
pub struct Selector {
    capturer: Arc<Capturer>,
    sheets: RefCell<Vec<Rc<Sheet>>>,
    busy: Cell<bool>,
    deaf: Cell<bool>, // ouvert sans le clavier
    previous: Cell<isize>, // rend le clavier à l'application d'avant, à la fermeture
    open: RefCell<Option<Open>>,
    aimed: Rc<RefCell<Aimed>>,
    request: RefCell<CaptureRequest>,
    usage: Cell<CaptureUse>,
    show_pointer: Cell<bool>,
    searching: Cell<bool>,
    over_bar: Cell<bool>,
    mouse: Cell<At>,
    held: Cell<ModifiersState>,
    bar: RefCell<Option<Bar>>,
    unfolded: Cell<Option<bool>>, // attente, ou proportions
}

impl Selector {
    pub fn is_open(&self) -> bool { self.busy.get() }
    pub fn usage(&self) -> CaptureUse { self.usage.get() }
    pub fn capturer(&self) -> Arc<Capturer> { self.capturer.clone() }
    fn filming(&self) -> bool { self.usage.get() == CaptureUse::Video }

    /// Fenêtres créées et périphérique préparé, sans aucune capture : le premier appui en est raccourci.
    pub fn prepare(self: &Rc<Self>) {
        let me = self.clone();
        ui::spawn(async move {
            for d in screens::all() { me.sheet(&d.name).await; }
            me.make_bar();
            let capturer = me.capturer.clone();
            ui::job(move || if let Err(e) = capturer.prepare() { log::error("Préparation de la capture", &e); }).await;
        });
    }

    async fn sheet(self: &Rc<Self>, name: &str) -> Option<Rc<Sheet>> {
        let known = self.sheets.borrow().iter().find(|s| s.name == name).cloned();
        if known.is_some() { return known; }
        let (me, of) = (Rc::downgrade(self), name.to_owned());
        let pane = Pane::new(PaneStyle { title: strings::SELECTOR_TITLE, cross: true, ..Default::default() }, move |event| if let Some(me) = me.upgrade() { me.heard(&of, event); }).await?;
        let sheet = Rc::new(Sheet { name: name.into(), pane, display: RefCell::default(), dib: RefCell::default(), veiled: RefCell::default(), shown: Cell::new(false), seen: Cell::new(None) });
        self.sheets.borrow_mut().push(sheet.clone());
        Some(sheet)
    }

    /// Sans effet si le sélecteur est déjà ouvert. Zone et fenêtre se choisissent dans le sélecteur ; le reste se capture sans rien afficher, sauf si la dernière zone n'est plus visible.
    pub async fn open(self: &Rc<Self>, wanted: CaptureRequest) -> capture::Result<()> {
        if self.busy.get() { if wanted.usage != CaptureUse::Photo { self.use_for(wanted.usage); } return Ok(()); }
        self.busy.set(true);
        let result = self.freeze_and_show(wanted).await;
        if result.is_err() { self.close(Why::GivenUp); }
        result
    }

    async fn freeze_and_show(self: &Rc<Self>, wanted: CaptureRequest) -> capture::Result<()> {
        let kind = wanted.kind;
        self.usage.set(wanted.usage);
        self.show_pointer.set(wanted.pointer.unwrap_or(app().settings.borrow().show_pointer));
        let shape = wanted.shape;
        let aim = if kind == CaptureKind::Window { Aim::Window } else if shape.is_some_and(|s| s.fixed) { Aim::Fixed } else { Aim::Zone };
        self.request.replace(wanted);

        let watch = Instant::now();
        let shot = pointer::Shot::take(); // avant tout : le sélecteur le remplacerait par sa croix
        self.previous.set(foreground::current());
        let capturer = self.capturer.clone();
        let choose = matches!(kind, CaptureKind::Zone | CaptureKind::Window);
        let (desktop, windows, veils) = ui::job(move || std::thread::scope(|s| {
            let windows = s.spawn(snapshot::take);
            let desktop = capturer.freeze(&screens::all())?;
            let veils = if choose { desktop.0.iter().map(veil).collect() } else { vec![] };
            capture::Result::Ok((desktop, windows.join().unwrap_or_default(), veils))
        })).await?;
        if desktop.0.is_empty() { self.close(Why::GivenUp); return Ok(()); } // refusée au bureau par l'utilisateur
        let frozen = watch.elapsed().as_millis() as i64;
        let pointer = shot.map(|s| (s.place, s.over(&desktop)));
        self.aimed.replace(Aimed { aim, shape, windows, screens: desktop.0.iter().map(|s| s.display.bounds).collect(), element: None });
        let (mouse, bounds) = (screens::mouse(), desktop.bounds());
        self.mouse.set(mouse);
        self.over_bar.set(false);
        let screens: Vec<PixelRect> = self.aimed.borrow().screens.clone();
        let aimed = self.aimed.clone();
        let cursor = SelectionCursor::new(screens, mouse, move |at| under(&aimed.borrow(), at));
        let here = screen_at(&self.aimed.borrow(), cursor.at());
        let last = last_zone(&desktop);
        self.open.replace(Some(Open { desktop, cursor, pointer, hint: "", keyed: HashSet::new() }));
        let direct = match kind { CaptureKind::Screen => Some(here), CaptureKind::AllScreens => Some(bounds), CaptureKind::LastZone => last, _ => None };
        if let Some(zone) = direct { self.finish(zone, None); return Ok(()); }

        let displays: Vec<Display> = self.with(|o| o.desktop.0.iter().map(|s| s.display.clone()).collect()).unwrap_or_default();
        let mut veils = if veils.is_empty() { self.with(|o| o.desktop.0.iter().map(veil).collect()).unwrap_or_default() } else { veils }.into_iter();
        if kind == CaptureKind::LastZone { self.with(|o| o.hint = no_last_zone()); }
        let mut first = 0;
        for d in displays {
            let Some(sheet) = self.sheet(&d.name).await else { continue };
            let Some(veiled) = veils.next() else { break };
            if !self.busy.get() { return Ok(()); }
            sheet.dib.replace(Dib::new(d.bounds.width, d.bounds.height));
            sheet.veiled.replace(veiled);
            sheet.seen.set(None);
            if d.bounds == here { first = sheet.pane.handle; }
            sheet.display.replace(Some(d));
        }
        self.follow();
        self.update_bar(); // d'abord : sa place décide de la loupe
        let sheets = self.sheets.borrow().clone();
        for s in &sheets { self.draw(s); }
        for s in &sheets {
            let Some(b) = s.display.borrow().as_ref().map(|d| d.bounds) else { continue };
            s.shown.set(true);
            surface::cloak(s.pane.handle, true); // sans quoi une image vide paraît un instant
            for _ in 0..2 { surface::place(s.pane.handle, b, false); } // deux fois : changer d'écran peut changer l'échelle
            surface::place(s.pane.handle, b, true);
            s.show();
            surface::cloak(s.pane.handle, false);
        }
        self.deaf.set(!self.take_keys(first));
        if self.deaf.get() { log::info("Sélecteur : clavier refusé par Windows"); }
        self.update_bar();
        self.look_for_element();
        log::info_numbers("Sélecteur : écrans figés, puis affichés, en ms", &[frozen, watch.elapsed().as_millis() as i64]);
        Ok(())
    }

    fn take_keys(&self, window: isize) -> bool {
        let taken = foreground::take(window);
        if let Some((bar, _)) = &*self.bar.borrow() && bar.handle() != 0 { surface::raise(bar.handle()); } // dès la deuxième capture, elle existait avant ces fenêtres et serait dessous
        taken
    }

    fn with<T>(&self, act: impl FnOnce(&mut Open) -> T) -> Option<T> { self.open.borrow_mut().as_mut().map(act) }

    // --- Souris et clavier ---

    fn heard(self: &Rc<Self>, of: &str, event: &WindowEvent) {
        let Some(sheet) = self.sheets.borrow().iter().find(|s| s.name == of).cloned() else { return };
        let Some(b) = sheet.display.borrow().as_ref().map(|d| d.bounds) else { return };
        match event {
            // Un seul message dessine tous les écrans changés : Windows sert d'abord la fenêtre du dessus, et une souris rapide n'en laisserait aucun aux autres.
            WindowEvent::RedrawRequested => for s in self.sheets.borrow().iter().filter(|s| s.shown.get()) { if self.draw(s) || Rc::ptr_eq(s, &sheet) { s.show(); } },
            WindowEvent::CursorMoved { position, .. } => {
                let at = (b.x + position.x.floor() as i32, b.y + position.y.floor() as i32);
                self.over_bar.set(false);
                self.mouse.set(at);
                // Le clavier avait été refusé : la souris étant maintenant chez CROW, il y a droit.
                if self.deaf.get() && self.take_keys(sheet.pane.handle) { self.deaf.set(false); log::info("Sélecteur : clavier obtenu ensuite"); }
                self.move_to(at);
            }
            WindowEvent::CursorLeft { .. } => { self.over_bar.set(self.bar_holds(screens::mouse())); self.refresh(); }
            WindowEvent::MouseInput { state, button: MouseButton::Left, .. } => {
                let at = self.mouse.get(); // un appui suit toujours le mouvement qui y mène
                if *state == ElementState::Pressed { self.fold(); self.with(|o| o.cursor.press(at)); self.refresh(); }
                else {
                    let adjust = self.held.get().alt_key() || self.usage.get() == CaptureUse::Measure;
                    if self.with(|o| o.cursor.release(at, adjust)) == Some(true) { self.finish_selection(); } else { self.refresh(); }
                }
            }
            // Au relâchement : fermer dès l'appui laisserait la fin du clic à l'application du dessous, qui ouvrirait son menu.
            WindowEvent::MouseInput { state: ElementState::Released, button: MouseButton::Right, .. } => self.close(Why::GivenUp),
            WindowEvent::ModifiersChanged(m) => self.held.set(m.state()),
            WindowEvent::CloseRequested => self.close(Why::GivenUp), // Alt+F4
            WindowEvent::KeyboardInput { event, .. } if event.state == ElementState::Pressed => { self.press(&event.key_without_modifiers(), if self.held.get().shift_key() { 10 } else { 1 }); }
            _ => {}
        }
    }

    fn move_to(self: &Rc<Self>, at: At) {
        // Écho en retard d'un déplacement au clavier : il annulerait les flèches pressées depuis.
        let moved = self.with(|o| { if o.keyed.contains(&at) { return false; } o.keyed.clear(); o.cursor.move_to(at); true });
        if moved == Some(true) { self.look_for_element(); self.refresh(); }
    }

    /// Touches du sélecteur, quel que soit l'écran qui a le clavier, et boutons de sa barre.
    fn press(self: &Rc<Self>, key: &Key, step: i32) {
        let Some((from, dragging)) = self.with(|o| (o.cursor.at(), o.cursor.dragging())) else { return };
        let letter = match key { Key::Character(c) => c.chars().next().map(|c| c.to_ascii_lowercase()), _ => None };
        match (key, letter) {
            (Key::Named(NamedKey::Escape), _) => { if self.unfolded.get().is_some() { self.fold(); } else { self.close(Why::GivenUp); } return }
            (Key::Named(NamedKey::Enter), _) => { if self.with(|o| o.cursor.confirm()) == Some(true) { self.finish_selection(); } else { self.refresh(); } return }
            (Key::Named(NamedKey::ArrowLeft), _) => { self.with(|o| o.cursor.nudge(-step, 0)); }
            (Key::Named(NamedKey::ArrowRight), _) => { self.with(|o| o.cursor.nudge(step, 0)); }
            (Key::Named(NamedKey::ArrowUp), _) => { self.with(|o| o.cursor.nudge(0, -step)); }
            (Key::Named(NamedKey::ArrowDown), _) => { self.with(|o| o.cursor.nudge(0, step)); }
            (Key::Named(NamedKey::Tab), _) => { self.with(|o| o.cursor.swap_corners()); }
            (_, Some(c)) => return self.letter(c, dragging),
            _ => return,
        }
        let at = self.with(|o| { o.keyed.extend([from, o.cursor.at()]); o.cursor.at() }).unwrap_or(from);
        self.mouse.set(at);
        foreground::set_mouse(at.0, at.1); // le pointeur suit : la souris peut reprendre de là
        self.look_for_element();
        self.refresh();
    }

    fn letter(self: &Rc<Self>, c: char, dragging: bool) {
        if dragging && "etdzfi".contains(c) { return; }
        let set = |change: &dyn Fn(&mut crow_core::settings::Settings)| { let mut s = app().settings.borrow().clone(); change(&mut s); app().update(s); };
        let hint = |text: &'static str| { self.with(|o| o.hint = text); self.refresh(); };
        let filming = self.filming();
        match c {
            'e' => { let zone = self.with(|o| o.cursor.at()).map(|at| screen_at(&self.aimed.borrow(), at)); if let Some(z) = zone { self.finish(z, None); } }
            't' => { let zone = self.with(|o| o.desktop.bounds()); if let Some(z) = zone { self.finish(z, None); } }
            'd' => match self.with(|o| last_zone(&o.desktop)).flatten() { Some(z) => self.finish(z, None), None => hint(no_last_zone()) },
            'f' if filming && is_wayland() => if let Some(bounds) = self.with(|o| o.cursor.at()).map(|at| screen_at(&self.aimed.borrow(), at)) { self.finish(bounds, Some(WindowInfo { handle: ASKED, bounds, protected: false })); },
            'z' | 'f' | 'i' => {
                { let mut a = self.aimed.borrow_mut(); a.aim = match c { 'f' => Aim::Window, 'i' => Aim::Element, _ => Aim::Zone }; if a.shape.is_some_and(|s| s.fixed) { a.shape = None; } }
                self.follow();
                hint(match c { 'f' if is_wayland() => strings::WINDOWS_UNKNOWN, 'i' if is_wayland() => strings::DESK_NO_ELEMENT, _ => "" });
            }
            'v' => self.toggle(CaptureUse::Video),
            'a' => self.toggle(CaptureUse::Pin),
            'r' => self.toggle(CaptureUse::Scroll),
            'x' => self.toggle(CaptureUse::Text),
            'g' => self.toggle(CaptureUse::Measure),
            'w' if filming => { set(&|s| s.show_webcam = !s.show_webcam); hint(""); self.look_for_webcam(); }
            'l' | 'k' if filming && is_wayland() => hint(strings::DESK_NO_MARKS),
            'l' if filming => { set(&|s| s.show_clicks = !s.show_clicks); hint(""); }
            'k' if filming => { set(&|s| s.show_keys = !s.show_keys); hint(""); }
            's' if filming => { set(&|s| s.record_sound = !s.record_sound); hint(""); }
            'c' if filming => {
                set(&|s| s.record_microphone = !s.record_microphone);
                let none = app().settings.borrow().record_microphone && !crate::film::has_microphone();
                hint(if none { strings::MICROPHONE_NONE } else { "" });
            }
            'p' if filming && app().settings.borrow().show_clicks => hint(strings::POINTER_WITH_CLICKS), // le pointeur va avec ses clics
            'p' => {
                let on = !self.show_pointer.get();
                self.show_pointer.set(on);
                if self.request.borrow().pointer.is_none() { set(&|s| s.show_pointer = on); } // un préréglage garde son choix
                let none = on && self.with(|o| o.pointer.is_none()) == Some(true);
                hint(if none { strings::POINTER_NONE } else { "" });
            }
            'm' => { set(&|s| s.show_magnifier = !s.show_magnifier); self.refresh(); }
            _ => {}
        }
    }

    /// Prévient s'il n'y en a pas. Windows peut mettre un moment à répondre : le sélecteur a pu être fermé, ou l'utilisateur changer d'avis.
    fn look_for_webcam(self: &Rc<Self>) {
        if !app().settings.borrow().show_webcam { return; }
        let me = self.clone();
        ui::spawn(async move {
            if ui::job(crate::film::has_webcam).await || !me.filming() || !app().settings.borrow().show_webcam { return; }
            me.with(|o| o.hint = strings::WEBCAM_NONE);
            me.refresh();
        });
    }

    /// `None` : zone libre.
    fn constrain(self: &Rc<Self>, shape: Option<ZoneShape>) {
        if self.with(|o| o.cursor.dragging()) != Some(false) { return; }
        { let mut a = self.aimed.borrow_mut(); (a.shape, a.aim) = (shape, if shape.is_some_and(|s| s.fixed) { Aim::Fixed } else { Aim::Zone }); }
        self.with(|o| o.hint = "");
        self.follow();
        self.refresh();
    }

    fn toggle(self: &Rc<Self>, usage: CaptureUse) { self.use_for(if self.usage.get() == usage { CaptureUse::Photo } else { usage }); }

    /// Change ce que deviendra la zone. Une seule vidéo à la fois.
    fn use_for(self: &Rc<Self>, usage: CaptureUse) {
        if self.with(|o| o.cursor.dragging()) != Some(false) || usage == CaptureUse::Video && crate::film::is_filming() { return; }
        self.usage.set(usage);
        self.with(|o| o.hint = "");
        self.refresh();
    }

    /// Après un changement de visée ou de proportions.
    fn follow(self: &Rc<Self>) {
        let (aim, shape) = { let a = self.aimed.borrow(); (a.aim, a.shape) };
        self.with(|o| {
            o.cursor.set_windows_only(aim != Aim::Zone);
            o.cursor.ratio = shape.filter(|_| aim == Aim::Zone).map(|s| s.width as f64 / s.height as f64);
        });
        self.look_for_element();
    }

    /// Cherche l'élément sous le point visé, une recherche à la fois ; d'ici là, la fenêtre est proposée.
    fn look_for_element(self: &Rc<Self>) {
        if self.searching.get() || self.aimed.borrow().aim != Aim::Element { return; }
        self.searching.set(true);
        let me = self.clone();
        ui::spawn(async move {
            while let Some(at) = me.with(|o| o.cursor.at()) {
                let window = { let a = me.aimed.borrow(); if a.aim != Aim::Element || a.element.is_some_and(|e| e.1 == at) { None } else { window_at(&a.windows, at.0, at.1).cloned() } };
                let Some(window) = window else { break };
                let handle = window.handle;
                let place = ui::job(move || elements::find(&window, at)).await;
                me.aimed.borrow_mut().element = Some((place, at, handle));
                me.refresh();
            }
            me.searching.set(false);
        });
    }

    // --- Fin ---

    fn finish_selection(self: &Rc<Self>) {
        let Some((zone, picked)) = self.with(|o| (o.cursor.selection(), o.cursor.picked())) else { return };
        let window = { let a = self.aimed.borrow(); picked.filter(|_| matches!(a.aim, Aim::Zone | Aim::Window)).and_then(|p| window_at(&a.windows, p.0, p.1).cloned()) };
        let measured = self.usage.get() == CaptureUse::Measure;
        self.finish(zone, window);
        let mut s = app().settings.borrow().clone();
        if !measured && s.last_region != Some(zone) { s.last_region = Some(zone); app().update(s); }
    }

    /// `window` : fenêtre choisie d'un clic ; une vidéo la suit.
    fn finish(self: &Rc<Self>, mut zone: PixelRect, window: Option<WindowInfo>) {
        let usage = self.usage.get();
        if usage == CaptureUse::Measure { self.close(Why::GivenUp); return; }
        log::info_numbers("Zone", &[zone.width as i64, zone.height as i64]);
        if self.filming() { self.close(Why::Chosen); app::film(RecordTarget { zone, window: window.map_or(0, |w| w.handle) }); return; }
        let Some(Some((mut image, pointer, at))) = self.with(|o| Some((o.desktop.crop(zone)?, o.pointer.clone(), o.cursor.picked().unwrap_or((zone.x + zone.width / 2, zone.y + zone.height / 2))))) else { self.close(Why::GivenUp); return };
        if let Some(w) = window.filter(|_| self.aimed.borrow().aim == Aim::Window && matches!(usage, CaptureUse::Photo | CaptureUse::Pin)) {
            match self.capturer.window(w.handle) { // en entier, même recouverte ; ses coins arrondis sont transparents
                Ok(whole) => (image, zone) = (whole, w.bounds),
                Err(e) => log::error("Fenêtre seule, partie visible gardée", &e),
            }
        }
        let pointer = pointer.filter(|(p, _)| self.show_pointer.get() && !p.intersect(zone).is_empty()).map(|(p, look)| Annotation::new(
            Kind::Pointer { from: pt((p.x - zone.x) as f64, (p.y - zone.y) as f64), to: pt((p.right() - zone.x) as f64, (p.bottom() - zone.y) as f64), png: Png::new(look.to_png()) }, Style::new(Color::default(), 0.0)));
        let request = CaptureRequest { usage, ..self.request.borrow().clone() };
        let issue = issue(&image, zone, &self.aimed.borrow().windows);
        // L'éditeur prend la suite ; sinon, l'application d'avant retrouve le clavier.
        let stays = usage == CaptureUse::Scroll || usage == CaptureUse::Photo && request.target == CaptureTarget::Editor;
        self.close_with(if stays { Why::Chosen } else { Why::GivenUp }, stays);
        app::take(Shot { image, pointer, issue, zone, at, request });
    }

    fn close(self: &Rc<Self>, why: Why) { self.close_with(why, why == Why::Chosen); }

    /// `quiet` : l'application d'avant ne reprend pas le clavier, et rien n'est rendu à l'écran.
    fn close_with(self: &Rc<Self>, why: Why, quiet: bool) {
        let open = self.open.take();
        self.fold();
        self.aimed.borrow_mut().windows.clear();
        if !quiet { // avant de cacher le sélecteur : sinon, Windows choisirait lui-même la fenêtre suivante et la ferait passer devant les autres
            if open.is_some() { foreground::give(self.previous.get()); }
            if !matches!(why, Why::Later(_)) { app::cancelled(); }
        }
        if let Some((bar, _)) = &*self.bar.borrow() { bar.hide(); }
        for s in self.sheets.borrow().iter() {
            s.shown.set(false);
            surface::hide(s.pane.handle);
            // Vidée : sans cela, CROW garderait ces images au repos (NFR-02).
            (*s.dib.borrow_mut(), *s.veiled.borrow_mut()) = (None, vec![]);
        }
        drop(open);
        self.busy.set(false);
        app().follow_busy(false);
        if let Why::Later(seconds) = why { app::later(seconds); }
        let me = self.clone();
        ui::after(std::time::Duration::from_millis(300), move || if !me.busy.get() { me.capturer.release(); });
    }

    // --- Barre ---

    fn make_bar(self: &Rc<Self>) -> Bar {
        if let Some(b) = &*self.bar.borrow() { return b.clone(); }
        let (bar, menu) = (Floating::new(false, SelectorBar::new), Floating::new(false, SelectorMenu::new));
        ui::tips(&bar.ui);
        ui::tips(&menu.ui);
        let on = |act: fn(&Rc<Selector>, i32)| { let me = Rc::downgrade(self); move |i: i32| if let Some(me) = me.upgrade() { act(&me, i); } };
        bar.ui.on_picked_use(on(|me, i| me.use_for([CaptureUse::Photo, CaptureUse::Video, CaptureUse::Pin, CaptureUse::Scroll, CaptureUse::Text, CaptureUse::Measure][i as usize])));
        let me = Rc::downgrade(self);
        bar.ui.on_press(move |key| if let Some(me) = me.upgrade() { me.fold(); me.press(&Key::Character(key.as_str().into()), 1); });
        let me = Rc::downgrade(self);
        bar.ui.on_unfold(move |delay| if let Some(me) = me.upgrade() { me.unfold(delay); });
        let f = on(|me, _| { me.close(Why::GivenUp); app().show_settings(false); });
        bar.ui.on_settings(move || f(0));
        let f = on(|me, _| me.close(Why::GivenUp));
        bar.ui.on_closed(move || f(0));
        let f = on(|me, _| ui::later({ let me = me.clone(); move || me.update_bar() }));
        bar.ui.on_resized(move || f(0));
        menu.ui.on_picked(on(|me, i| {
            let delay = me.unfolded.get() == Some(true);
            me.fold();
            if delay { if i > 0 { me.close(Why::Later(crate::overlay::bars::DELAYS[i as usize])); } } else { me.constrain((i > 0).then(|| ZoneShape::CHOICES[i as usize - 1])); }
        }));
        self.bar.replace(Some((bar.clone(), menu.clone())));
        (bar, menu)
    }

    fn fold(&self) { self.unfolded.set(None); if let Some((_, menu)) = &*self.bar.borrow() { menu.hide(); } }

    fn unfold(self: &Rc<Self>, delay: bool) {
        if self.unfolded.get() == Some(delay) { self.fold(); return; }
        let (bar, menu) = self.make_bar();
        let Some(area) = bar.area() else { return };
        let scale = ui::scale(bar.ui.window());
        let names: Vec<slint::SharedString> = if delay { crate::overlay::bars::DELAYS.iter().map(|s| strings::format(strings::DELAY_SECONDS, &[s]).into()).collect() } else { std::iter::once(strings::SHAPE_FREE.into()).chain(ZoneShape::CHOICES.iter().map(|s| s.display().into())).collect() };
        menu.ui.set_names(Rc::new(slint::VecModel::from(names)).into());
        let shape = self.aimed.borrow().shape;
        menu.ui.set_current(if delay { 0 } else { shape.and_then(|s| ZoneShape::CHOICES.iter().position(|c| *c == s)).map_or(0, |i| i as i32 + 1) });
        let x = if delay { bar.ui.get_delay_x() } else { bar.ui.get_shape_x() } as f64;
        let size = |v: f32| (v as f64 * scale).ceil() as i32;
        self.unfolded.set(Some(delay));
        menu.place(PixelRect::new(area.x + (x * scale) as i32, area.bottom() + (4.0 * scale) as i32, size(menu.ui.get_wanted_width()), size(menu.ui.get_wanted_height())), scale);
    }

    fn bar_holds(&self, at: At) -> bool { self.bar.borrow().as_ref().is_some_and(|(b, m)| [b.area(), m.area()].into_iter().flatten().any(|r| r.contains(at.0, at.1))) }

    /// Sur l'écran du point visé, tant que rien n'est tracé.
    fn update_bar(self: &Rc<Self>) {
        let Some((at, drawing, hint, has_last)) = self.with(|o| (o.cursor.at(), o.cursor.drawing(), o.hint, last_zone(&o.desktop).is_some())) else { return };
        let Some(d) = self.sheets.borrow().iter().find_map(|s| s.display.borrow().clone().filter(|d| d.bounds.contains(at.0, at.1))) else { return };
        let (bar, _) = self.make_bar();
        if drawing { bar.hide(); self.fold(); return; }
        let (b, s, a) = (&bar.ui, app().settings.borrow().clone(), self.aimed.borrow());
        let filming = self.filming();
        b.set_use(self.usage.get() as i32);
        b.set_aim(a.aim as i32);
        b.set_hint(hint.into());
        b.set_has_last(has_last);
        b.set_filming(filming);
        b.set_can_film(!crate::film::is_filming());
        b.set_shape_text(a.shape.map(|s| s.display()).unwrap_or_default().into());
        b.set_sound(s.record_sound);
        b.set_microphone(s.record_microphone);
        b.set_webcam(s.show_webcam);
        b.set_clicks(s.show_clicks);
        b.set_keys(s.show_keys);
        b.set_pointer(self.show_pointer.get() || filming && s.show_clicks);
        b.set_most_width((d.bounds.width as f64 / d.scale - 32.0) as f32);
        drop(a);
        let r = ui::at_top(&d, (b.get_wanted_width() as f64, b.get_wanted_height() as f64), 24.0);
        if bar.area() != Some(r) { bar.place(r, d.scale); }
    }

    // --- Dessin ---

    fn refresh(self: &Rc<Self>) {
        if self.open.borrow().is_none() { return; }
        self.update_bar();
        let open = self.open.borrow();
        for s in self.sheets.borrow().iter().filter(|s| s.shown.get()) {
            let now = open.as_ref().zip(s.display.borrow().as_ref()).map(|(o, d)| self.look(o, d.bounds));
            if now != s.seen.get() { s.pane.redraw(); } // Windows regroupe les demandes : une souris rapide ne fait pas dessiner deux fois
        }
    }

    fn look(&self, open: &Open, b: PixelRect) -> Look {
        let l = Look::of(b, &open.cursor, !self.over_bar.get()); // la loupe et les lignes gêneraient le choix d'un bouton
        Look { magnifier: l.magnifier && app().settings.borrow().show_magnifier, measure: l.at.is_some() && self.usage.get() == CaptureUse::Measure, pointer: self.show_pointer.get(), ..l }
    }

    /// Faux si cet écran montre déjà ce qu'il faut.
    // ponytail: tout l'écran est redessiné, 6 à 8 ms en 4K ; ne refaire que la partie changée si un écran plus grand ne suit pas.
    fn draw(&self, sheet: &Sheet) -> bool {
        let (open, mut dib, veiled, display) = (self.open.borrow(), sheet.dib.borrow_mut(), sheet.veiled.borrow(), sheet.display.borrow());
        let (Some(open), Some(dib), Some(d)) = (&*open, &mut *dib, &*display) else { return false };
        let Some(screen) = open.desktop.0.iter().find(|s| s.display.name == d.name) else { return false };
        let (b, scale) = (d.bounds, d.scale);
        let look = self.look(open, b);
        if sheet.seen.replace(Some(look)) == Some(look) { return false; }
        let selection = open.cursor.selection();
        let part = selection.intersect(b);
        let (x, y) = (part.x - b.x, part.y - b.y);
        let width = b.width as usize;
        let (rows, veiled) = ((b.height as usize).div_ceil(8), veiled.as_slice());
        std::thread::scope(|t| for (n, to) in dib.pixels().chunks_mut(rows * width).enumerate() {
            t.spawn(move || {
                to.copy_from_slice(&veiled[n * rows * width..][..to.len()]);
                for (k, row) in to.chunks_mut(width).enumerate() {
                    let line = (n * rows + k) as i32;
                    if line >= y && line < y + part.height { let r = x as usize..(x + part.width) as usize; row[r.clone()].copy_from_slice(&screen.row(line)[r]); }
                }
            });
        });
        let local = |r: PixelRect| Rect::new((r.x - b.x) as f64 / scale, (r.y - b.y) as f64 / scale, r.width as f64 / scale, r.height as f64 / scale);
        let size = (b.width as f64 / scale, b.height as f64 / scale);
        paint::on(dib, true, |c| {
            c.scale((scale as f32, scale as f32));
            if let Some((place, look)) = open.pointer.as_ref().filter(|_| look.pointer) { paint::sharp_image(c, look, local(*place)); }
            if let Some(at) = look.at.filter(|_| look.guides) { paint::guides(c, ((at.0 - b.x) as f64 / scale, (at.1 - b.y) as f64 / scale), size, scale); }
            if !part.is_empty() {
                // Cadre en entier autour de la zone : c'est sur l'écran qui l'affiche que ses côtés se voient.
                paint::frame(c, local(selection), 1.0 / scale, look.corner);
                if look.at.is_some() {
                    let diagonal = crow_core::geom::round((selection.width as f64).hypot(selection.height as f64)) as i64;
                    let text = strings::format(if look.measure { strings::SELECTOR_MEASURE } else { strings::SELECTOR_SIZE }, &[&selection.width, &selection.height, &diagonal]);
                    let l = paint::words(&text, 13.0, true);
                    let at = place_size(local(part), paint::label_size(&l), size);
                    paint::label(c, &l, at.0, at.1);
                }
            }
            if let Some(at) = look.at.filter(|_| look.magnifier) { magnifier(c, &open.desktop, d, at); }
        });
        true
    }
}

/// Moyenne de chaque couleur avec l'encre.
fn veil(s: &Screen) -> Vec<u32> {
    const HALF_INK: u32 = (0x15181E >> 1) & 0x7F7F7F;
    let mut out = vec![0; s.pixels.len()];
    let part = s.pixels.len().div_ceil(8);
    std::thread::scope(|t| for (to, from) in out.chunks_mut(part).zip(s.pixels.chunks(part)) { t.spawn(move || for (o, c) in to.iter_mut().zip(from) { *o = 0xFF000000 | ((c >> 1 & 0x7F7F7F) + HALF_INK); }); });
    out
}

/// Au-dessus de la zone ; sinon en dessous ; sinon, plein écran, dans son coin.
fn place_size(zone: Rect, size: (f64, f64), screen: (f64, f64)) -> (f64, f64) {
    const GAP: f64 = 8.0;
    let mut y = zone.y - GAP - size.1;
    if y < 0.0 { y = zone.bottom() + GAP; }
    if y + size.1 > screen.1 { y = zone.y + GAP; }
    (zone.x.clamp(0.0, (screen.0 - size.0).max(0.0)), y)
}

/// Pixels agrandis sans lissage autour du point visé, et ses coordonnées.
fn magnifier(c: &skia_safe::Canvas, desktop: &Desktop, d: &Display, at: At) {
    const SIDE: i32 = 21; // nombre impair, pour avoir un centre
    const GAP: f64 = 24.0;
    let mut pixels = vec![0xFF15181E; (SIDE * SIDE) as usize]; // hors des écrans
    let area = PixelRect::new(at.0 - SIDE / 2, at.1 - SIDE / 2, SIDE, SIDE);
    for s in &desktop.0 {
        let from = s.display.bounds;
        let part = area.intersect(from);
        for y in part.y..part.bottom() { pixels[((y - area.y) * SIDE + part.x - area.x) as usize..][..part.width as usize].copy_from_slice(&s.row(y - from.y)[(part.x - from.x) as usize..][..part.width as usize]); }
    }
    let (s, p) = (d.scale, 1.0 / d.scale);
    let zoom = crow_core::geom::round(8.0 * s) / s; // multiple entier de pixels physiques
    let (all, middle) = (SIDE as f64 * zoom, (SIDE / 2) as f64 * zoom);
    let text = paint::words(&strings::format(strings::SELECTOR_POSITION, &[&at.0, &at.1]), 13.0, false);
    let (w, h) = (all + 2.0 * p, all + 2.0 * p + text.height + 9.0);
    // À droite ou en dessous du pointeur ; de l'autre côté près du bord.
    let place = |at: f64, length: f64, limit: f64| crow_core::geom::round((if at + GAP + length <= limit { at + GAP } else { at - GAP - length }) * s) / s;
    let (x, y) = (place((at.0 - d.bounds.x) as f64 / s, w, d.bounds.width as f64 / s), place((at.1 - d.bounds.y) as f64 / s, h, d.bounds.height as f64 / s));
    c.save();
    c.translate((x as f32, y as f32));
    c.draw_rect(paint::sk(Rect::new(0.0, 0.0, w, h)), &paint::ink(EDGE));
    c.draw_rect(paint::sk(Rect::new(p, p, w - 2.0 * p, h - 2.0 * p)), &paint::ink(INK));
    paint::write(c, &text, (w - text.width) / 2.0, all + p + 4.0, PLUME);
    c.translate((p as f32, p as f32));
    paint::sharp_image(c, &Bitmap::from_pixels(&pixels, SIDE), Rect::new(0.0, 0.0, all, all));
    let fill = |color: Color, x: f64, y: f64, w: f64, h: f64| { c.draw_rect(paint::sk(Rect::new(x, y, w, h)), &paint::ink(color)); };
    // Grille, axes et contour du pixel visé, sans le masquer.
    for i in 1..SIDE { let v = i as f64 * zoom; fill(INK.with_alpha(0x2E), v, 0.0, p, all); fill(INK.with_alpha(0x2E), 0.0, v, all, p); }
    for start in [0.0, middle + zoom] { fill(AMBER.with_alpha(0x66), start, middle, middle, zoom); fill(AMBER.with_alpha(0x66), middle, start, zoom, middle); }
    for (color, o) in [(INK, 2.0 * p), (AMBER, p)] {
        let side = zoom + 2.0 * o;
        fill(color, middle - o, middle - o, side, p);
        fill(color, middle - o, middle + zoom + o - p, side, p);
        fill(color, middle - o, middle - o, p, side);
        fill(color, middle + zoom + o - p, middle - o, p, side);
    }
    c.restore();
}

fn screen_at(a: &Aimed, at: At) -> PixelRect { a.screens.iter().copied().find(|s| s.contains(at.0, at.1)).or_else(|| a.screens.first().copied()).unwrap_or_default() }

/// Fenêtre sous ce point, réduite à sa partie à l'écran ; sur le bureau, l'écran entier.
fn under(a: &Aimed, at: At) -> PixelRect {
    if let Some(s) = a.shape.filter(|_| a.aim == Aim::Fixed) {
        let b = screen_at(a, at);
        return PixelRect::new((at.0 - s.width / 2).clamp(b.x, b.x.max(b.right() - s.width)), (at.1 - s.height / 2).clamp(b.y, b.y.max(b.bottom() - s.height)), s.width, s.height).intersect(b);
    }
    let Some(w) = window_at(&a.windows, at.0, at.1) else { return screen_at(a, at) };
    let all = a.screens.iter().fold(PixelRect::default(), |all, s| all.union(*s));
    a.element.filter(|e| a.aim == Aim::Element && e.2 == w.handle && e.0.contains(at.0, at.1)).map_or(w.bounds, |e| e.0).intersect(all)
}

/// `None` si aucune zone n'a été prise, ou si elle dépasse des écrans actuels.
fn last_zone(desktop: &Desktop) -> Option<PixelRect> {
    app().settings.borrow().last_region.filter(|z| !z.is_empty() && desktop.bounds().intersect(*z) == *z && desktop.0.iter().any(|s| !s.display.bounds.intersect(*z).is_empty()))
}
fn no_last_zone() -> &'static str { if app().settings.borrow().last_region.is_none() { strings::NO_LAST_REGION } else { strings::LAST_REGION_HIDDEN } }

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_size_is_always_on_the_screen() {
        let screen = (1000.0, 800.0);
        assert_eq!(place_size(Rect::new(100.0, 100.0, 50.0, 50.0), (80.0, 24.0), screen), (100.0, 68.0));
        assert_eq!(place_size(Rect::new(980.0, 10.0, 20.0, 50.0), (80.0, 24.0), screen), (920.0, 68.0), "en dessous, ramenée dans l'écran");
        assert_eq!(place_size(Rect::new(0.0, 0.0, 1000.0, 800.0), (80.0, 24.0), screen), (0.0, 8.0), "plein écran");
    }

    #[test]
    fn a_fixed_size_stays_on_its_screen_and_an_element_in_its_window() {
        let mut a = Aimed { aim: Aim::Fixed, shape: Some(ZoneShape { width: 800, height: 600, fixed: true }), screens: vec![PixelRect::new(0, 0, 1000, 700), PixelRect::new(1000, 0, 500, 500)], ..Default::default() };
        assert_eq!(under(&a, (10, 10)), PixelRect::new(0, 0, 800, 600));
        assert_eq!(under(&a, (1490, 250)), PixelRect::new(1000, 0, 500, 500), "écran plus petit que la zone");
        a = Aimed { aim: Aim::Element, windows: vec![WindowInfo { handle: 7, bounds: PixelRect::new(100, 100, 300, 300), protected: false }], element: Some((PixelRect::new(150, 150, 20, 20), (155, 155), 7)), screens: a.screens, shape: None };
        assert_eq!(under(&a, (160, 160)), PixelRect::new(150, 150, 20, 20));
        assert_eq!(under(&a, (120, 120)), PixelRect::new(100, 100, 300, 300));
        assert_eq!(under(&a, (900, 600)), PixelRect::new(0, 0, 1000, 700), "sur le bureau, l'écran entier");
    }

    #[test]
    fn a_screen_is_redrawn_only_when_something_changes_on_it() {
        let screens = [PixelRect::new(-2560, 0, 2560, 1440), PixelRect::new(0, 0, 3440, 1440), PixelRect::new(3440, 0, 2560, 1440)];
        let mut cursor = SelectionCursor::new(screens.to_vec(), (100, 100), move |at| *screens.iter().find(|s| s.contains(at.0, at.1)).unwrap());
        let mut changed = |act: &dyn Fn(&mut SelectionCursor)| { let all = |c: &SelectionCursor| screens.map(|s| Look::of(s, c, true)); let before = all(&cursor); act(&mut cursor); let after = all(&cursor); [0, 1, 2].map(|i| before[i] != after[i]) };
        assert_eq!(changed(&|c| c.move_to((200, 100))), [false, true, false], "la souris bouge sur l'écran de départ");
        assert_eq!(changed(&|c| c.move_to((4000, 100))), [false, true, true], "elle change d'écran : celui qu'elle quitte s'efface");
        assert_eq!(changed(&|c| c.move_to((4100, 100))), [false, false, true], "elle bouge sur l'autre");
        assert_eq!(changed(&|c| { c.move_to((-500, 300)); c.press((-500, 300)); c.move_to((3000, 800)); }), [true, true, true], "zone tracée d'un écran à l'autre");
        assert_eq!(changed(&|c| c.move_to((3100, 800))), [false, true, false], "seul son bord droit avance");
        assert_eq!(changed(&|c| c.move_to((3100, 900))), [true, true, false], "son bord bas se voit sur les deux");
    }

    #[test]
    fn the_veil_is_the_average_with_ink() {
        let d = Display { handle: 0, name: String::new(), bounds: PixelRect::new(0, 0, 3, 1), scale: 1.0, white: None };
        assert_eq!(veil(&Screen { display: d, pixels: vec![0xFFFFFFFF, 0xFF000000, 0xFF15181E] }), [0xFF898B8E, 0xFF0A0C0F, 0xFF14181E]);
    }
}
