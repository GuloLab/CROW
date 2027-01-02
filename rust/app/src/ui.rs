//! Fil d'interface : fenêtres Slint, tâches, et fenêtres que CROW dessine lui-même.
use crate::windows::{foreground, hwnd_of, screens, shell, surface};
use crow_core::{Color, PixelRect, settings::AppTheme};
use slint::{ComponentHandle, winit_030::{CustomApplicationHandler, EventResult, WinitWindowAccessor, winit::{self, event::{ElementState, MouseButton, Touch, TouchPhase, WindowEvent}, event_loop::ActiveEventLoop, window::{Window, WindowAttributes, WindowId, WindowLevel}}}};
use std::{cell::{Cell, RefCell}, collections::HashMap, future::Future, pin::Pin, rc::Rc, sync::{Arc, Mutex, PoisonError}, task::{Context, Poll, Waker}, time::Duration};

/// Fenêtres de `app/ui`, traduites par Slint.
mod made {
    #![allow(clippy::all, clippy::todo)]
    slint::include_modules!();
}
pub use made::*;

// --- Tâches ---

/// À faire sur le fil d'interface, depuis n'importe quel fil. Sans effet si CROW s'arrête.
pub fn post(act: impl FnOnce() + Send + 'static) { let _ = slint::invoke_from_event_loop(act); }
/// À faire une fois rendu à la boucle d'événements.
pub fn later(act: impl FnOnce() + 'static) { slint::Timer::single_shot(Duration::ZERO, act); }
pub fn after(wait: Duration, act: impl FnOnce() + 'static) { slint::Timer::single_shot(wait, act); }
pub fn spawn(task: impl Future<Output = ()> + 'static) { let _ = slint::spawn_local(task); }

type Shared<T> = Arc<Mutex<(Option<T>, Option<Waker>, bool)>>;
/// Une réponse, attendue sur le fil d'interface.
pub struct Answer<T>(Shared<T>);
/// Oublié sans réponse, il répond `None`.
pub struct Reply<T>(Shared<T>);
pub fn answer<T>() -> (Reply<T>, Answer<T>) { let s: Shared<T> = Arc::new(Mutex::new((None, None, false))); (Reply(s.clone()), Answer(s)) }
impl<T> Reply<T> { pub fn send(self, value: T) { self.0.lock().unwrap_or_else(PoisonError::into_inner).0 = Some(value); } }
impl<T> Drop for Reply<T> {
    fn drop(&mut self) {
        let waker = { let mut s = self.0.lock().unwrap_or_else(PoisonError::into_inner); s.2 = true; s.1.take() };
        if let Some(w) = waker { w.wake(); }
    }
}
impl<T> Future for Answer<T> {
    type Output = Option<T>;
    fn poll(self: Pin<&mut Self>, context: &mut Context) -> Poll<Option<T>> {
        let mut s = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        if s.2 { return Poll::Ready(s.0.take()); }
        s.1 = Some(context.waker().clone());
        Poll::Pending
    }
}

/// Travail hors du fil d'interface.
pub async fn job<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> T {
    let (reply, wait) = answer();
    std::thread::spawn(move || reply.send(work()));
    wait.await.expect("travail interrompu") // il a planté : son erreur est déjà au journal
}
pub async fn sleep(time: Duration) { let (reply, wait) = answer(); slint::Timer::single_shot(time, move || reply.send(())); wait.await; }

// --- Démarrage ---

type Heard = Rc<dyn Fn(&WindowEvent)>;
thread_local! {
    static PANES: RefCell<HashMap<WindowId, Heard>> = RefCell::default();
    static NEXT: Cell<Option<Style>> = const { Cell::new(None) };
    static PALETTE: Cell<Palette> = const { Cell::new(Palette::INK) };
    static WINDOWS: RefCell<Vec<Painted>> = const { RefCell::new(vec![]) };
}

struct Handler;
impl CustomApplicationHandler for Handler {
    // Abonné au clavier brut, comme winit le fait de lui-même, CROW ne reçoit plus Impr. écran dans son hook dès qu'une de ses fenêtres a le clavier, et la touche va à Windows (winit, ticket 4972).
    #[cfg(windows)]
    fn resumed(&mut self, events: &ActiveEventLoop) -> EventResult { events.listen_device_events(winit::event_loop::DeviceEvents::Never); EventResult::Propagate }

    fn window_event(&mut self, _: &ActiveEventLoop, id: WindowId, window: Option<&Window>, _: Option<&slint::Window>, event: &WindowEvent) -> EventResult {
        if window.is_some_and(|w| foreground::heard(hwnd_of(w), event)) { return EventResult::PreventDefault; }
        let Some(heard) = PANES.with_borrow(|p| p.get(&id).cloned()) else { return EventResult::Propagate };
        if let WindowEvent::Touch(t) = event { for e in as_mouse(t) { heard(&e); } } else { heard(event); }
        EventResult::PreventDefault
    }
}

/// Un doigt ou un stylet fait comme la souris : winit ne traduit pas ses messages. Un seul à la fois.
fn as_mouse(t: &Touch) -> Vec<WindowEvent> {
    thread_local!(static FINGER: Cell<Option<u64>> = const { Cell::new(None) });
    if t.phase == TouchPhase::Started && FINGER.get().is_none() { FINGER.set(Some(t.id)); }
    if FINGER.get() != Some(t.id) { return vec![]; }
    let button = |state| WindowEvent::MouseInput { device_id: t.device_id, state, button: MouseButton::Left };
    let mut all = vec![WindowEvent::CursorMoved { device_id: t.device_id, position: t.location }];
    match t.phase { TouchPhase::Started => all.push(button(ElementState::Pressed)), TouchPhase::Moved => {} TouchPhase::Ended | TouchPhase::Cancelled => { FINGER.set(None); all.push(button(ElementState::Released)); } }
    all
}

/// À appeler avant toute fenêtre. Moteur logiciel : au repos, celui de la carte graphique pèserait à lui seul plus que tout CROW (NFR-02).
pub fn start() -> Result<(), slint::PlatformError> {
    let windows = slint::BackendSelector::new();
    // Wayland ne laisse une application ni placer une fenêtre, ni la garder au-dessus des autres : celles de CROW passent par XWayland.
    #[cfg(not(windows))]
    let windows = windows.with_winit_event_loop_builder({ use winit::platform::x11::EventLoopBuilderExtX11; let mut builder = winit::event_loop::EventLoop::with_user_event(); builder.with_x11(); builder });
    windows
        .backend_name("winit".into())
        .renderer_name("software".into())
        .with_winit_custom_application_handler(Handler)
        .with_winit_window_attributes_hook(|a| NEXT.take().map_or(a.clone(), |s| s.on(a)))
        .select()
}

/// Ce qui distingue une fenêtre de CROW d'une fenêtre ordinaire.
#[derive(Clone, Copy, Default)]
pub struct Style {
    /// Barre ou message posé par-dessus tout : ni bordure, ni bouton dans la barre des tâches, ni clavier.
    pub floating: bool,
    /// Absente des captures et des vidéos.
    pub hidden_from_captures: bool,
    /// Au-dessus de tout, avec bordure et clavier.
    pub on_top: bool,
}
impl Style {
    fn on(self, a: WindowAttributes) -> WindowAttributes {
        let a = a.with_content_protected(self.hidden_from_captures && crate::names::TEST.is_none());
        if self.floating {
            surface::floating(a.with_decorations(false).with_resizable(false).with_active(false).with_window_level(WindowLevel::AlwaysOnTop))
                .with_position(winit::dpi::PhysicalPosition::new(-32000, -32000)) // montrée à sa place une fois sa taille connue
        } else if self.on_top { surface::on_top(a.with_window_level(WindowLevel::AlwaysOnTop)) } else { a }
    }
}

/// Crée une fenêtre Slint avec ces particularités.
pub fn make<T: ComponentHandle>(style: Style, new: impl FnOnce() -> Result<T, slint::PlatformError>) -> T {
    NEXT.set(Some(style));
    let made = new().expect("fenêtre");
    let _ = made.window().scale_factor(); // l'adaptateur, donc ses attributs, est créé au premier accès
    NEXT.set(None);
    made
}

// --- Barres posées sur l'écran ---

/// Petite fenêtre Slint qui ne prend jamais le clavier. Gardée cachée entre deux usages.
pub struct Floating<T: ComponentHandle + 'static> { pub ui: T, hidden: bool, handle: Cell<isize>, wanted: Cell<Option<(PixelRect, f64)>>, refused: Cell<bool> }

impl<T: ComponentHandle + 'static> Floating<T> {
    pub fn new(hidden_from_captures: bool, new: impl FnOnce() -> Result<T, slint::PlatformError>) -> Rc<Floating<T>> {
        Rc::new(Floating { ui: make(Style { floating: true, hidden_from_captures, on_top: false }, new), hidden: hidden_from_captures, handle: Cell::new(0), wanted: Cell::new(None), refused: Cell::new(false) })
    }
    /// 0 tant que la fenêtre n'a jamais été montrée.
    pub fn handle(&self) -> isize { self.handle.get() }
    /// Faux si Windows refuse de l'exclure des images : elle n'est alors jamais montrée.
    pub async fn ready(&self) -> bool {
        for _ in 0..50 { if self.handle.get() != 0 || self.refused.get() { break; } sleep(Duration::from_millis(20)).await; }
        !self.refused.get()
    }

    /// Montre la fenêtre, ou la déplace. `r` en pixels physiques ; `scale` : celle de son écran.
    pub fn place(self: &Rc<Self>, r: PixelRect, scale: f64) {
        let first = self.wanted.replace(Some((r, scale))).is_none();
        if self.handle.get() != 0 { self.put(r, first); return; }
        if !first { return; } // en cours de création
        let _ = self.ui.show();
        let me = self.clone();
        spawn(async move {
            let Ok(window) = me.ui.window().winit_window().await else { return };
            let handle = hwnd_of(&window);
            if me.hidden && crate::names::TEST.is_none() {
                surface::exclude(handle, true);
                if !surface::is_excluded(handle) { crow_core::log::info("Barre refusée : elle serait dans l'image"); me.refused.set(true); let _ = me.ui.hide(); return; }
            }
            me.handle.set(handle);
            surface::still(handle);
            surface::round_corners(handle);
            foreground::overlay(handle, true, false);
            match me.wanted.get() { Some((r, _)) => me.put(r, false), None => { let _ = me.ui.hide(); } }
        });
    }
    fn put(&self, r: PixelRect, show: bool) {
        let handle = self.handle.get();
        for _ in 0..2 { surface::place(handle, r, false); } // deux fois : changer d'écran peut changer l'échelle, et la fenêtre est alors redimensionnée
        if show { let _ = self.ui.show(); }
        surface::place(handle, r, true); // au-dessus des fenêtres montrées depuis
        BARS.with_borrow_mut(|b| if !b.contains(&handle) { b.push(handle); });
    }
    pub fn hide(&self) { if self.wanted.take().is_some() && self.handle.get() != 0 { BARS.with_borrow_mut(|b| b.retain(|h| *h != self.handle.get())); let _ = self.ui.hide(); } }
    pub fn area(&self) -> Option<PixelRect> { self.wanted.get().map(|w| w.0) }
}

thread_local!(static BARS: RefCell<Vec<isize>> = const { RefCell::new(vec![]) });
/// Remet les barres affichées devant une fenêtre qui vient de passer au premier plan : la pause et l'arrêt d'une vidéo restent sous la souris.
pub fn raise_bars() { for h in BARS.with_borrow(Clone::clone) { surface::raise(h); } }

/// En haut d'un écran, au centre. `size` en unités d'affichage.
pub fn at_top(d: &crate::frozen::Display, size: (f64, f64), top: f64) -> PixelRect {
    let (w, h) = ((size.0 * d.scale).round() as i32, (size.1 * d.scale).round() as i32);
    PixelRect::new(d.bounds.x + (d.bounds.width - w) / 2, d.bounds.y + (top * d.scale) as i32, w, h)
}

// --- Fenêtres que CROW dessine lui-même ---

/// Fenêtre de winit sans bordure, où CROW dessine avec Skia : sélecteur, dessin à l'écran, épingle, cadre.
pub struct Pane { window: Arc<Window>, pub handle: isize }
#[derive(Clone, Copy, Default)]
pub struct PaneStyle {
    pub title: &'static str,
    /// Transparente par endroits : affichée d'un bloc par `Dib::show_layered`.
    pub layered: bool,
    pub hidden_from_captures: bool,
    /// Un clic lui donne le clavier.
    pub active: bool,
    /// Curseur de CROW plutôt que la flèche.
    pub cross: bool,
}

impl Pane {
    /// Créée cachée, hors de l'écran.
    pub async fn new(style: PaneStyle, heard: impl Fn(&WindowEvent) + 'static) -> Option<Pane> {
        let (reply, wait) = answer();
        slint::winit_030::invoke_from_active_event_loop(move |events| {
            let a = Window::default_attributes().with_title(style.title).with_decorations(false).with_visible(false).with_active(false).with_resizable(false)
                .with_window_level(WindowLevel::AlwaysOnTop).with_content_protected(style.hidden_from_captures && crate::names::TEST.is_none()).with_inner_size(winit::dpi::PhysicalSize::new(1, 1)).with_position(winit::dpi::PhysicalPosition::new(-32000, -32000));
            if let Ok(w) = events.create_window(surface::bare(a, style.layered, style.active || style.cross)) { reply.send(Arc::new(w)); }
        }).ok()?;
        let window = wait.await?;
        let handle = hwnd_of(&window);
        surface::still(handle);
        surface::hide(handle);
        if style.layered { surface::layered(handle); }
        if style.hidden_from_captures && crate::names::TEST.is_none() { surface::exclude(handle, true); }
        foreground::overlay(handle, !style.active, style.cross);
        let heard = move |event: &WindowEvent| match event {
            _ if foreground::heard(handle, event) => {}
            WindowEvent::CursorMoved { device_id, position } if surface::ratio() != 1.0 => heard(&WindowEvent::CursorMoved { device_id: *device_id, position: winit::dpi::PhysicalPosition::new(position.x * surface::ratio(), position.y * surface::ratio()) }),
            _ => heard(event),
        };
        PANES.with_borrow_mut(|p| p.insert(window.id(), Rc::new(heard)));
        Some(Pane { window, handle })
    }
    pub fn redraw(&self) { self.window.request_redraw(); }
    pub fn scale(&self) -> f64 { self.window.scale_factor() * surface::ratio() }
}
impl Drop for Pane { fn drop(&mut self) { PANES.with_borrow_mut(|p| p.remove(&self.window.id())); } }

// --- Thème ---

#[derive(Clone, Copy, PartialEq, Debug)]
pub struct Palette { pub dark: bool, pub background: Color, pub surface: Color, pub text: Color, pub accent: Color, pub on_accent: Color, pub contrast: bool }

const INK: Color = Color::rgb(0x15, 0x18, 0x1E);
const AMBER: Color = Color::rgb(0xFF, 0xB0, 0);
const PLUME: Color = Color::rgb(0xF6, 0xF7, 0xF9);
const WHITE: Color = Color::rgb(255, 255, 255);
const NIGHT: Color = Color::rgb(0x23, 0x27, 0x2F);

impl Palette {
    pub const INK: Palette = Palette::new(true, INK, NIGHT, PLUME, AMBER, INK);
    const fn new(dark: bool, background: Color, surface: Color, text: Color, accent: Color, on_accent: Color) -> Palette { Palette { dark, background, surface, text, accent, on_accent, contrast: false } }

    /// `contrast` : couleurs d'un thème de contraste de Windows, qui passent avant la charte.
    pub fn of(theme: AppTheme, system_dark: bool, contrast: Option<[Color; 4]>) -> Palette {
        if let Some([back, text, accent, on]) = contrast { return Palette { contrast: true, ..Palette::new((back.r as u32 + back.g as u32 + back.b as u32) < 384, back, back, text, accent, on) }; }
        match theme {
            AppTheme::Auto => Palette::of(if system_dark { AppTheme::Ink } else { AppTheme::Plume }, false, None),
            AppTheme::Plume => Palette::new(false, PLUME, WHITE, INK, AMBER, INK),
            AppTheme::Ink => Palette::INK,
            AppTheme::Amber => Palette::new(false, AMBER, Color::rgb(0xFF, 0xC2, 0x3D), INK, INK, PLUME),
            AppTheme::MonoInk => Palette::new(false, WHITE, WHITE, INK, INK, WHITE),
            AppTheme::MonoWhite => Palette::new(true, INK, NIGHT, WHITE, WHITE, INK),
        }
    }
    /// Trait ou repère posé sur le fond : l'ambre ne se voit pas sur du blanc.
    pub fn mark(&self) -> Color { if self.accent == AMBER && !self.dark { Color::rgb(0xC7, 0x6B, 0) } else { self.accent } }
}

pub fn palette() -> Palette { PALETTE.get() }
pub fn slint_color(c: Color) -> slint::Color { slint::Color::from_argb_u8(c.a, c.r, c.g, c.b) }

type Painted = Box<dyn Fn(&Palette) -> bool>;

/// Donne à une fenêtre les couleurs de CROW, maintenant et à chaque changement de thème, et ses infobulles. À appeler une fois, juste après `make`.
pub fn dress<T: ComponentHandle + 'static>(ui: &T) where for<'a> Theme<'a>: slint::Global<'a, T>, for<'a> Tips<'a>: slint::Global<'a, T> { paint(ui); tips(ui); }

fn paint<T: ComponentHandle + 'static>(ui: &T) where for<'a> Theme<'a>: slint::Global<'a, T> {
    let weak = ui.as_weak();
    let act: Painted = Box::new(move |p| {
        let Some(ui) = weak.upgrade() else { return false };
        let t = ui.global::<Theme>();
        let c = slint_color;
        t.set_look(Look { background: c(p.background), surface: c(p.surface), text: c(p.text), accent: c(p.accent), on_accent: c(p.on_accent), mark: c(p.mark()), line: c(if p.contrast { p.text } else { p.text.with_alpha(77) }), dark: p.dark });
        t.set_still(shell::reduces_motion());
        if let Some(h) = handle_of(ui.window()) { shell::paint_title(h, Some(p.background), Some(p.text), p.dark); }
        true
    });
    act(&palette());
    WINDOWS.with_borrow_mut(|w| w.push(act));
}

/// Infobulles d'une fenêtre : une seule petite fenêtre les montre toutes, sans être coupée à leur bord.
pub fn tips<T: ComponentHandle + 'static>(ui: &T) where for<'a> Tips<'a>: slint::Global<'a, T> {
    let weak = ui.as_weak();
    ui.global::<Tips>().on_show(move |text, x, y, w, h| {
        let Some(ui) = weak.upgrade() else { return };
        let (at, scale) = (origin(ui.window()), scale(ui.window()));
        let px = |v: f32| (v as f64 * scale).round() as i32;
        show_tip(&text, PixelRect::new(at.x + px(x), at.y + px(y), px(w), px(h)), scale);
        let weak = weak.clone(); // fermée sans que la souris ait bougé, la fenêtre ne la retirerait pas
        TIP_WATCH.with(|t| t.start(slint::TimerMode::Repeated, Duration::from_millis(250), move || if weak.upgrade().is_none_or(|ui| !ui.window().is_visible()) { hide_tip(); }));
    });
    ui.global::<Tips>().on_find(|all, now, typed| {
        let (all, typed) = (slint::Model::iter(&all).map(|v| v.to_lowercase()).collect::<Vec<_>>(), typed.to_lowercase());
        let (now, count) = (now.max(0) as usize, all.len());
        (1..=count).map(|i| (now + i) % count).find(|i| all[*i].starts_with(&typed)).map_or(-1, |i| i as i32)
    });
    ui.global::<Tips>().on_hide(hide_tip);
}

thread_local! {
    static TIP: RefCell<Option<Rc<Floating<TipWindow>>>> = const { RefCell::new(None) };
    static TIP_WATCH: slint::Timer = slint::Timer::default();
}

/// `near` : ce que l'infobulle explique, en pixels physiques. En dessous, ou au-dessus près du bas de l'écran.
pub fn show_tip(text: &str, near: PixelRect, scale: f64) {
    let tip = TIP.with_borrow_mut(|t| t.get_or_insert_with(|| { let t = Floating::new(true, TipWindow::new); paint(&t.ui); t }).clone());
    tip.ui.set_text(text.into());
    let size = |v: f32| (v as f64 * scale).ceil() as i32;
    let (w, h, gap) = (size(tip.ui.get_wanted_width()), size(tip.ui.get_wanted_height()), (6.0 * scale) as i32);
    let b = screens::all().into_iter().find(|d| d.bounds.contains(near.x + near.width / 2, near.y)).map_or(near, |d| d.bounds);
    let y = if near.bottom() + gap + h <= b.bottom() { near.bottom() + gap } else { near.y - gap - h };
    let mut r = PixelRect::new((near.x + (near.width - w) / 2).clamp(b.x, (b.right() - w).max(b.x)), y, w, h);
    if surface::is_filmed(r) { r.y = near.y - gap - h; if surface::is_filmed(r) { return; } } // sous Linux, elle serait dans la vidéo
    tip.place(r, scale);
}
pub fn hide_tip() { TIP_WATCH.with(slint::Timer::stop); TIP.with_borrow(|t| if let Some(t) = t { t.hide(); }); }

// --- Menus ---

/// Ligne d'un menu. `within` : elle déroule ces lignes au lieu d'agir.
#[derive(Clone, Default)]
pub struct Entry { pub text: String, hint: String, tip: String, picture: slint::Image, pub disabled: bool, pub checked: Option<bool>, pub act: Option<Rc<dyn Fn()>>, pub within: Vec<Entry>, pub line: bool, open: bool }
impl Entry {
    pub fn new(text: impl Into<String>, act: impl Fn() + 'static) -> Entry { Entry { text: text.into(), act: Some(Rc::new(act)), ..Default::default() } }
    pub fn group(text: impl Into<String>, within: Vec<Entry>) -> Entry { Entry { text: text.into(), within, ..Default::default() } }
    pub fn line() -> Entry { Entry { line: true, ..Default::default() } }
    pub fn off(text: impl Into<String>) -> Entry { Entry { text: text.into(), disabled: true, ..Default::default() } }
    pub fn hint(self, hint: impl Into<String>) -> Entry { Entry { hint: hint.into(), ..self } }
    /// Explication au survol.
    pub fn tip(self, tip: impl Into<String>) -> Entry { Entry { tip: tip.into(), ..self } }
    pub fn picture(self, picture: slint::Image) -> Entry { Entry { picture, ..self } }
    pub fn checked(self, on: bool) -> Entry { Entry { checked: Some(on), ..self } }
    pub fn disabled(self, off: bool) -> Entry { Entry { disabled: off, ..self } }
}

struct Menu { ui: MenuWindow, entries: RefCell<Vec<Entry>>, at: (i32, i32), above: bool, shown: RefCell<Vec<(usize, Option<usize>)>> }
thread_local!(static MENU: RefCell<Option<Rc<Menu>>> = const { RefCell::new(None) });

/// Montre un menu à cet endroit de l'écran ; il agit après s'être fermé, pour ne figurer dans aucune image.
pub fn menu(entries: Vec<Entry>, at: (i32, i32)) { show_menu(entries, at, false); }
/// Au-dessus de cet endroit.
pub fn menu_above(entries: Vec<Entry>, at: (i32, i32)) { show_menu(entries, at, true); }
fn show_menu(entries: Vec<Entry>, at: (i32, i32), above: bool) {
    close_menu();
    let menu = Rc::new(Menu { ui: make(Style { floating: true, ..Default::default() }, MenuWindow::new), entries: RefCell::new(entries), at, above, shown: RefCell::default() });
    dress(&menu.ui);
    menu.fill();
    let weak = Rc::downgrade(&menu);
    menu.ui.on_picked(move |i| if let Some(m) = weak.upgrade() { m.pick(i as usize); });
    let weak = Rc::downgrade(&menu);
    menu.ui.on_step(move |by| if let Some(m) = weak.upgrade() { m.step(by); });
    menu.ui.on_escaped(close_menu);
    let weak = Rc::downgrade(&menu);
    menu.ui.on_resized(move || { let weak = weak.clone(); later(move || if let Some(m) = weak.upgrade() { m.place(); }); });
    let had = Cell::new(false); // X11 dit aussi « sans le clavier » d'une fenêtre qui vient de s'ouvrir
    menu.ui.window().on_winit_window_event(move |_, event| { if let WindowEvent::Focused(on) = event && had.replace(*on) && !on { later(close_menu); } EventResult::Propagate });
    let _ = menu.ui.show();
    let m = menu.clone();
    spawn(async move {
        let Ok(window) = m.ui.window().winit_window().await else { return };
        surface::still(hwnd_of(&window));
        surface::round_corners(hwnd_of(&window));
        m.place();
        foreground::take(hwnd_of(&window));
        m.ui.invoke_take_keys();
    });
    MENU.set(Some(menu));
}
pub fn close_menu() { if let Some(m) = MENU.take() { hide_tip(); let _ = m.ui.hide(); } }

impl Menu {
    fn fill(&self) {
        let (entries, mut rows, mut shown) = (self.entries.borrow(), vec![], vec![]);
        let row = |e: &Entry, deep| MenuRow { text: e.text.as_str().into(), hint: e.hint.as_str().into(), tip: e.tip.as_str().into(), picture: e.picture.clone(), enabled: !e.disabled, checkable: e.checked.is_some(), checked: e.checked == Some(true), opens: !e.within.is_empty(), open: e.open, deep, line: e.line };
        for (i, e) in entries.iter().enumerate() {
            rows.push(row(e, false));
            shown.push((i, None));
            if e.open { for (k, inner) in e.within.iter().enumerate() { rows.push(row(inner, true)); shown.push((i, Some(k))); } }
        }
        self.shown.replace(shown);
        self.ui.set_rows(Rc::new(slint::VecModel::from(rows)).into());
    }
    fn entry(&self, i: usize) -> Option<Entry> {
        let (row, within) = *self.shown.borrow().get(i)?;
        let all = self.entries.borrow();
        let e = all.get(row)?;
        Some(match within { Some(k) => e.within.get(k)?.clone(), None => e.clone() })
    }
    fn pick(&self, i: usize) {
        let Some(e) = self.entry(i).filter(|e| !e.disabled && !e.line) else { return };
        if !e.within.is_empty() {
            let row = self.shown.borrow()[i].0;
            for (k, e) in self.entries.borrow_mut().iter_mut().enumerate() { e.open = k == row && !e.open; }
            self.fill();
            let now = self.shown.borrow().iter().position(|s| *s == (row, None)).unwrap_or(0);
            self.ui.set_current(now as i32);
            return;
        }
        close_menu();
        if let Some(act) = e.act { later(move || act()); }
    }
    fn step(&self, by: i32) {
        let count = self.shown.borrow().len() as i32;
        let mut i = self.ui.get_current();
        for _ in 0..count { i = if i < 0 && by < 0 { count - 1 } else { (i + by).rem_euclid(count) }; if self.entry(i as usize).is_some_and(|e| !e.disabled && !e.line) { break; } }
        self.ui.set_current(i);
    }
    fn place(&self) {
        let Some(handle) = handle_of(self.ui.window()) else { return };
        let at = self.at;
        let Some(d) = screens::all().into_iter().min_by_key(|d| { let b = d.bounds; (b.x - at.0).max(at.0 - b.right()).max(0) + (b.y - at.1).max(at.1 - b.bottom()).max(0) }) else { return };
        let size = |v: f32| (v as f64 * d.scale).ceil() as i32;
        let (w, h, b) = (size(self.ui.get_wanted_width()), size(self.ui.get_wanted_height()), screens::work_area(&d).unwrap_or(d.bounds));
        let r = PixelRect::new(at.0.min(b.right() - w).max(b.x), if !self.above && at.1 + h <= b.bottom() { at.1 } else { (at.1 - h).max(b.y) }, w, h);
        for _ in 0..2 { surface::place(handle, r, false); }
    }
}

/// Applique le thème choisi, ou les couleurs que Windows vient de changer.
pub fn apply(theme: AppTheme) {
    let p = Palette::of(theme, shell::is_dark(), shell::contrast());
    PALETTE.set(p);
    WINDOWS.with_borrow_mut(|all| all.retain(|paint| paint(&p)));
}

/// `None` tant que la fenêtre n'a pas été montrée.
pub fn handle_of(window: &slint::Window) -> Option<isize> { window.with_winit_window(hwnd_of) }
/// La même, une fois la fenêtre créée. `None` si elle est fermée d'ici là.
pub async fn handle<T: ComponentHandle>(ui: &T) -> Option<isize> { ui.window().winit_window().await.ok().map(|w| hwnd_of(&w)) }
/// Coin de son contenu sur l'écran : `position` compterait aussi la bordure et le titre.
pub fn origin(window: &slint::Window) -> slint::PhysicalPosition {
    let at = window.with_winit_window(|w| w.inner_position().ok()).flatten().map_or_else(|| window.position(), |p| slint::PhysicalPosition::new(p.x, p.y));
    let image = |v: i32| (v as f64 * surface::ratio()).round() as i32;
    slint::PhysicalPosition::new(image(at.x), image(at.y))
}
/// Pixels de l'écran par unité d'affichage de cette fenêtre.
pub fn scale(window: &slint::Window) -> f64 { window.scale_factor() as f64 * surface::ratio() }

thread_local!(static OPENED: RefCell<Vec<isize>> = const { RefCell::new(vec![]) });
/// Fenêtres ordinaires de CROW actuellement affichées : ni barre, ni épingle, ni dessin.
pub fn opened() -> Vec<isize> { OPENED.with_borrow_mut(|o| { o.retain(|h| surface::is_shown(*h)); o.clone() }) }
/// La première, attendue un instant au lancement : une question posée avant elle resterait dessous. 0 s'il n'y en a pas.
pub async fn first() -> isize { for _ in 0..100 { if let Some(w) = opened().first() { return *w; } sleep(Duration::from_millis(20)).await; } 0 }

/// Montre une fenêtre ordinaire et lui donne le clavier. Trop grande pour son écran, elle est réduite : à 200 %, 1080 lignes n'en offrent que 540.
pub fn open<T: ComponentHandle + 'static>(ui: &T) {
    let _ = ui.show();
    let weak = ui.as_weak();
    spawn(async move {
        let Some(ui) = weak.upgrade() else { return };
        let Ok(window) = ui.window().winit_window().await else { return };
        let handle = hwnd_of(&window);
        let p = palette();
        shell::paint_title(handle, Some(p.background), Some(p.text), p.dark);
        if let Some(d) = screens::of(handle) {
            let (now, most) = (window.inner_size(), ((d.bounds.width as f64 * 0.95) as u32, (d.bounds.height as f64 * 0.88) as u32));
            if now.width > most.0 || now.height > most.1 { ui.window().set_size(slint::PhysicalSize::new(now.width.min(most.0), now.height.min(most.1))); surface::center(handle, screens::work_area(&d).unwrap_or(d.bounds)); }
        }
        OPENED.with_borrow_mut(|o| if !o.contains(&handle) { o.push(handle); });
        foreground::take(handle);
    });
}

/// À appeler avant `open` : elle viendra au milieu de cette place, à cette échelle. `size` : la sienne, en unités d'affichage.
pub fn center(window: &slint::Window, size: (f64, f64), r: PixelRect, scale: f64) { window.set_position(slint::PhysicalPosition::new(r.x + (r.width - (size.0 * scale) as i32) / 2, (r.y + (r.height - (size.1 * scale) as i32) / 2).max(r.y))); }

/// La fait revenir de la barre des tâches, puis au premier plan.
pub fn raise(window: &slint::Window) { if window.is_minimized() { window.set_minimized(false); }
    if let Some(h) = handle_of(window) { foreground::take(h); } }

// --- Messages et questions ---

/// Message ou question aux couleurs de CROW. Échap ou la croix valent toujours non. `yes` : la réponse proposée, celle d'Entrée.
async fn dialog(owner: isize, title: &str, text: &str, question: bool, yes: bool) -> bool {
    let ui = make(Style::default(), Dialog::new);
    dress(&ui);
    ui.set_heading(title.into());
    ui.set_words(text.into());
    ui.set_question(question);
    ui.set_proposed(yes || !question);
    let (reply, wait) = answer();
    let reply = Rc::new(Cell::new(Some(reply)));
    let (r, weak) = (reply.clone(), ui.as_weak());
    ui.on_answered(move |yes| { if let Some(r) = r.take() { r.send(yes); }
        if let Some(ui) = weak.upgrade() { let _ = ui.hide(); } });
    ui.window().on_close_requested(move || { if let Some(r) = reply.take() { r.send(false); } slint::CloseRequestResponse::HideWindow });
    open(&ui);
    ui.invoke_take_keys();
    let owned = async { if owner != 0 && let Ok(w) = ui.window().winit_window().await { foreground::own(hwnd_of(&w), owner); } };
    owned.await;
    let said = wait.await.unwrap_or(false);
    if owner != 0 { foreground::free(owner); }
    said
}
/// `owner` : fenêtre bloquée le temps de la réponse ; 0 : aucune.
pub async fn ask(owner: isize, title: &str, text: &str, yes: bool) -> bool { dialog(owner, title, text, true, yes).await }
pub async fn tell(owner: isize, title: &str, text: &str) { dialog(owner, title, text, false, true).await; }

/// Image de CROW pour une fenêtre Slint.
pub fn picture(image: &crow_core::Bitmap) -> slint::Image {
    let mut buffer = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::new(image.width() as u32, image.height() as u32);
    image.with_bytes(|from| for (to, p) in buffer.make_mut_bytes().as_chunks_mut::<4>().0.iter_mut().zip(from.as_chunks::<4>().0) { *to = [p[2], p[1], p[0], p[3]]; });
    slint::Image::from_rgba8(buffer)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn windows_contrast_comes_before_the_chosen_theme() {
        let yellow = Color::rgb(255, 255, 0);
        let p = Palette::of(AppTheme::Plume, false, Some([Color::rgb(0, 0, 0), yellow, Color::rgb(0, 255, 255), Color::rgb(0, 0, 0)]));
        assert!(p.dark && p.contrast);
        assert_eq!((p.text, p.mark()), (yellow, Color::rgb(0, 255, 255)));
        assert_eq!(Palette::of(AppTheme::Auto, true, None), Palette::INK);
        assert_eq!(Palette::of(AppTheme::Auto, false, None).mark(), Color::rgb(0xC7, 0x6B, 0), "l'ambre ne se voit pas sur du blanc");
    }
}
