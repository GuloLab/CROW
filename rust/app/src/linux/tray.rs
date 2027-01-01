//! Icône de la zone de notification (StatusNotifierItem), son menu (dbusmenu) et les messages du bureau. Tout passe par D-Bus : c'est le bureau qui les dessine.
use super::{bus, clipboard, shell, surface::lock, x11::{X, x}};
use crate::{app, names::TEST, ui};
use crow_core::{Bitmap, log, strings};
use std::{cell::{Cell, RefCell}, collections::HashMap, os::unix::process::CommandExt, process::Command, rc::Rc, sync::{Arc, LazyLock, Mutex, atomic::{AtomicU32, Ordering::Relaxed}, mpsc}, time::Duration};
use x11rb::{connection::Connection as _, protocol::randr::{self, ConnectionExt as _}};
use zbus::{MatchRule, blocking::{Connection, connection::Builder}, fdo, message::Type as Kind, zvariant::{ObjectPath, OwnedValue, StructureBuilder, Value}};

#[derive(Clone, Copy, PartialEq)]
pub enum TrayEvent {
    Clicked, Menu, Told, Colors, Displays,
    /// Le système arrête CROW : il ne reste que le temps de cet appel.
    Ending,
}

#[derive(Clone, Copy, Default, PartialEq)]
pub enum Look { #[default] Rest, Recording, Paused }

const WATCHER: &str = "org.kde.StatusNotifierWatcher";
const ITEM: &str = "org.kde.StatusNotifierItem";
const ITEM_AT: &str = "/StatusNotifierItem";
const MENU: &str = "com.canonical.dbusmenu";
const MENU_AT: &str = "/MenuBar";
const NOTICES: &str = "org.freedesktop.Notifications";

type Shown = Arc<Mutex<(Look, String)>>;
pub struct Tray { shown: Shown, bus: Arc<Mutex<Option<Connection>>>, heard: Box<dyn Fn(TrayEvent)>, _leave: slint::Timer }
thread_local!(static HERE: RefCell<Option<Rc<Tray>>> = const { RefCell::new(None) });

/// Depuis n'importe quel fil.
pub(super) fn tell(event: TrayEvent) { ui::post(move || if let Some(t) = HERE.with_borrow(Clone::clone) { (t.heard)(event); }); }

/// Vrai si le bureau montre les icônes de notification. GNOME ne le fait pas sans extension. Bloque le temps de la réponse.
pub fn is_there() -> bool {
    bus::session().and_then(|b| b.call_method(Some(WATCHER), "/StatusNotifierWatcher", Some("org.freedesktop.DBus.Properties"), "Get", &(WATCHER, "IsStatusNotifierHostRegistered"))).and_then(|m| m.body().deserialize::<OwnedValue>()).is_ok_and(|v| bool::try_from(v).unwrap_or(false))
}

impl Tray {
    pub fn start(tip: &str, heard: impl Fn(TrayEvent) + 'static) -> Rc<Tray> {
        let (shown, kept): (Shown, _) = (Arc::new(Mutex::new((Look::Rest, tip.into()))), Arc::new(Mutex::new(None)));
        let leave = slint::Timer::default();
        if TEST.is_none() {
            let (shown, kept) = (shown.clone(), kept.clone());
            std::thread::spawn(move || match serve(shown) { Ok(bus) => *lock(&kept) = Some(bus), Err(e) => log::error("Icône de notification", &e) });
            shell::follow_look();
            follow_clicks();
            follow_displays();
            follow_end();
            leave.start(slint::TimerMode::Repeated, Duration::from_secs(2), leave_if_alone);
        }
        let tray = Rc::new(Tray { shown, bus: kept, heard: Box::new(heard), _leave: leave });
        HERE.set(Some(tray.clone()));
        tray
    }

    pub fn set(&self, look: Look, tip: &str) {
        *lock(&self.shown) = (look, tip.into());
        let bus = self.bus.clone();
        std::thread::spawn(move || if let Some(bus) = &*lock(&bus) {
            for changed in ["NewIcon", "NewToolTip"] { let _ = bus.emit_signal(None::<&str>, ITEM_AT, ITEM, changed, &()); }
            renew(bus);
        });
    }

    /// `folder` : avec un bouton qui montre le fichier.
    pub fn notify(&self, title: &str, text: &str, folder: bool) {
        if TEST.is_some() { return; }
        let (title, text) = (title.to_owned(), text.to_owned());
        std::thread::spawn(move || if let Err(e) = message(&title, &text, folder) { log::error("Notification", &e); });
    }

    /// Le bureau ferme lui-même le menu qu'il montre.
    pub fn lead(&self) {}
    pub fn remove(&self) { if let Some(bus) = lock(&self.bus).take() { let _ = bus.close(); } }
}

/// Sans icône de notification, CROW ne reste pas allumé sans que rien ne le montre ; sauf s'il tient encore ce qu'il a copié, qui s'arrêterait avec lui.
fn leave_if_alone() {
    thread_local!(static ALONE: Cell<u32> = const { Cell::new(0) });
    fn shows() -> bool { x().is_some_and(|x| x.tops().into_iter().any(|w| x.process_of(w) == std::process::id() && x.is_viewable(w))) } // épingle, dessin ou menu
    let alone = || ui::opened().is_empty() && !shows() && app::app().is_idle() && !clipboard::holds();
    ALONE.set(if alone() { ALONE.get() + 1 } else { 0 });
    let after = if std::env::args().any(|a| a == shell::AT_STARTUP) { 7 } else { 2 }; // à l'ouverture de la session, CROW attend 10 s la barre du bureau, puis se montre
    if ALONE.get() != after { return; }
    ui::spawn(async move {
        if ui::job(is_there).await { ALONE.set(after + 1); return; } // ne redemande qu'après la prochaine fenêtre
        ALONE.set(0);
        if alone() { app::app().quit(); }
    });
}

// --- Messages ---

static LAST: AtomicU32 = AtomicU32::new(0);

/// Message du bureau. Bloque jusqu'à sa réponse.
pub(super) fn message(title: &str, text: &str, folder: bool) -> zbus::Result<()> {
    let text = text.replace('&', "&amp;").replace('<', "&lt;"); // certains bureaux y lisent des balises
    let given = (strings::APP_NAME, 0u32, "", title, text, if folder { &["default", strings::DESK_NOTICE_OPEN][..] } else { &[] }, HashMap::<&str, Value>::new(), -1i32);
    LAST.store(bus::call(NOTICES, "/org/freedesktop/Notifications", "Notify", &given)?.body().deserialize()?, Relaxed);
    Ok(())
}
fn follow_clicks() {
    let Ok(rule) = MatchRule::builder().msg_type(Kind::Signal).sender(NOTICES).and_then(|r| r.interface(NOTICES)).and_then(|r| r.member("ActionInvoked")) else { return };
    bus::watch(rule.build(), || {}, |m| if m.body().deserialize::<(u32, String)>().is_ok_and(|(id, _)| id == LAST.load(Relaxed)) { tell(TrayEvent::Told); });
}

// --- Écrans et arrêt ---

fn follow_displays() {
    std::thread::spawn(|| {
        let Some(x) = X::open() else { return };
        super::x11::done(x.c.randr_select_input(x.root, randr::NotifyMask::SCREEN_CHANGE));
        while x.c.wait_for_event().is_ok() { tell(TrayEvent::Displays); }
    });
}

unsafe extern "C" {
    fn sigemptyset(set: *mut [u64; 16]) -> i32;
    fn sigaddset(set: *mut [u64; 16], signal: i32) -> i32;
    fn pthread_sigmask(how: i32, set: *const [u64; 16], old: *mut [u64; 16]) -> i32;
    fn sigwait(set: *const [u64; 16], signal: *mut i32) -> i32;
}
/// Fin de session, Ctrl+C dans le terminal.
fn ends() -> [u64; 16] { let mut all = [0; 16]; unsafe { sigemptyset(&mut all); for signal in [1, 2, 15] { sigaddset(&mut all, signal); } } all }
/// Retenus pour tous les fils nés ensuite : à faire avant le premier, sinon le système arrêterait CROW par un autre que `follow_end`.
pub(super) fn hold_end() { unsafe { pthread_sigmask(0, &ends(), std::ptr::null_mut()); } }
/// Un programme lancé par CROW ne les retient pas : il hériterait de ce blocage, et ne s'arrêterait plus à la fin de session.
pub(super) fn freed(command: &mut Command) -> &mut Command { unsafe { command.pre_exec(|| { pthread_sigmask(1, &ends(), std::ptr::null_mut()); Ok(()) }) } }
fn follow_end() {
    std::thread::spawn(|| {
        let mut signal = 0;
        unsafe { sigwait(&ends(), &mut signal); }
        tell(TrayEvent::Ending);
        ui::post(|| { let _ = slint::quit_event_loop(); });
        std::thread::sleep(Duration::from_secs(5));
        std::process::exit(0); // l'interface ne répond plus
    });
}

// --- Icône ---

/// Publie l'icône, et la redonne à chaque nouvelle barre du bureau.
fn serve(shown: Shown) -> zbus::Result<Connection> {
    let name = format!("{ITEM}-{}-1", std::process::id());
    let bus = Builder::session()?.method_timeout(Duration::from_secs(3)).name(name.as_str())?.serve_at(ITEM_AT, Item(shown))?.serve_at(MENU_AT, Menu)?.build()?;
    let (again, mine) = (bus.clone(), name.clone());
    let register = move || again.call_method(Some(WATCHER), "/StatusNotifierWatcher", Some(WATCHER), "RegisterStatusNotifierItem", &mine.as_str()).is_ok();
    if !register() { log::info("Icône refusée, en attente de la barre du bureau"); }
    let rule = MatchRule::builder().msg_type(Kind::Signal).sender("org.freedesktop.DBus")?.member("NameOwnerChanged")?.add_arg(WATCHER)?.build();
    bus::watch(rule, || {}, move |m| if m.body().deserialize::<(String, String, String)>().is_ok_and(|(_, _, new)| !new.is_empty()) { register(); });
    Ok(bus)
}

/// Largeur, hauteur, couleurs de gauche à droite, opacité d'abord.
type Picture = (i32, i32, Vec<u8>);
struct Item(Shown);

#[zbus::interface(name = "org.kde.StatusNotifierItem")]
impl Item {
    fn activate(&self, _x: i32, _y: i32) { tell(TrayEvent::Clicked); }
    fn secondary_activate(&self, _x: i32, _y: i32) { tell(TrayEvent::Clicked); }
    /// Un bureau qui ne sait pas dessiner le menu laisse CROW le faire.
    fn context_menu(&self, _x: i32, _y: i32) { tell(TrayEvent::Menu); }
    fn scroll(&self, _delta: i32, _way: &str) {}
    #[zbus(property)] fn category(&self) -> &str { "ApplicationStatus" }
    #[zbus(property)] fn id(&self) -> &str { "crow" }
    #[zbus(property)] fn title(&self) -> &str { strings::APP_NAME }
    #[zbus(property)] fn status(&self) -> &str { "Active" }
    #[zbus(property)] fn window_id(&self) -> i32 { 0 }
    #[zbus(property)] fn icon_name(&self) -> &str { "" }
    #[zbus(property)] fn icon_pixmap(&self) -> Vec<Picture> { vec![picture(lock(&self.0).0)] }
    #[zbus(property)] fn overlay_icon_name(&self) -> &str { "" }
    #[zbus(property)] fn attention_icon_name(&self) -> &str { "" }
    #[zbus(property)] fn tool_tip(&self) -> (String, Vec<Picture>, String, String) { (String::new(), vec![], lock(&self.0).1.clone(), String::new()) }
    #[zbus(property)] fn item_is_menu(&self) -> bool { false }
    #[zbus(property)] fn menu(&self) -> ObjectPath<'static> { ObjectPath::from_static_str_unchecked(MENU_AT) }
}

/// Le logo, avec une pastille rouge pendant une vidéo, ambre en pause.
fn picture(look: Look) -> Picture {
    use crow_core::selection::{AMBER, PLUME, RED};
    static LOGO: LazyLock<Option<Bitmap>> = LazyLock::new(|| Bitmap::decode_png(include_bytes!("../../../../branding/png/crow-64.png"), 64, 64 * 64).ok());
    let Some(logo) = &*LOGO else { return (0, 0, vec![]) };
    let Some(mut surface) = skia_safe::surfaces::raster(&Bitmap::info(64, 64, false).with_alpha_type(skia_safe::AlphaType::Premul), None, None) else { return (0, 0, vec![]) };
    let c = surface.canvas();
    c.draw_image(logo.skia(), (0, 0), None);
    if look != Look::Rest { for (color, radius) in [(PLUME, 17.0), (if look == Look::Paused { AMBER } else { RED }, 13.0)] { c.draw_circle((46.0, 46.0), radius, &crate::overlay::paint::ink(color)); } }
    let image = Bitmap::from_skia(&surface.image_snapshot());
    (64, 64, image.map(|i| i.pixels().iter().flat_map(|p| p.to_be_bytes()).collect()).unwrap_or_default())
}

// --- Menu ---

/// Ligne du menu, telle que le fil du bus peut la donner.
#[derive(Clone, Default, PartialEq)]
struct Line { id: i32, text: String, enabled: bool, checked: Option<bool>, line: bool, within: Vec<Line> }
/// Ce que le bureau montre, et le numéro de cette version.
static MENU_NOW: Mutex<(u32, Vec<Line>)> = Mutex::new((0, vec![]));
thread_local!(static ACTS: RefCell<HashMap<i32, Rc<dyn Fn()>>> = RefCell::default());

/// Relit les lignes sur le fil d'interface. Vrai si elles ont changé.
fn refresh() -> bool {
    let (say, heard) = mpsc::channel();
    ui::post(move || {
        fn take(all: Vec<ui::Entry>, last: &mut i32, acts: &mut HashMap<i32, Rc<dyn Fn()>>) -> Vec<Line> {
            all.into_iter().map(|e| {
                *last += 1;
                let id = *last;
                if let Some(act) = e.act { acts.insert(id, act); }
                Line { id, text: e.text, enabled: !e.disabled, checked: e.checked, line: e.line, within: take(e.within, last, acts) }
            }).collect()
        }
        thread_local!(static LAST: Cell<i32> = const { Cell::new(0) }); // un numéro ne sert qu'une fois : un clic tardif sur un ancien menu ne fait rien d'autre
        let before = LAST.get();
        let (mut last, mut acts) = (before, HashMap::new());
        let lines = take(app::app().entries(), &mut last, &mut acts);
        let mut now = lock(&MENU_NOW);
        let same = now.1.first().map(|f| f.id - 1).filter(|from| plain(&now.1, *from) == plain(&lines, before));
        if say.send(same.is_none()).is_err() { return; } // trop tard : le bureau ne saurait pas que le menu a changé
        match same {
            Some(from) => ACTS.with_borrow_mut(|a| a.extend(acts.into_iter().map(|(id, act)| (id - before + from, act)))), // le bureau garde les anciens numéros
            None => {
                LAST.set(last);
                ACTS.with_borrow_mut(|a| { a.retain(|id, _| *id > last - 300); a.extend(acts); });
                *now = (now.0 + 1, lines);
            }
        }
    });
    heard.recv_timeout(Duration::from_secs(1)).unwrap_or(false)
}
/// Sans leur numéro, qui change à chaque lecture.
fn plain(all: &[Line], from: i32) -> Vec<Line> { all.iter().map(|l| Line { id: l.id - from, within: plain(&l.within, from), ..l.clone() }).collect() }
fn renew(bus: &Connection) { if refresh() { let version = lock(&MENU_NOW).0; let _ = bus.emit_signal(None::<&str>, MENU_AT, MENU, "LayoutUpdated", &(version, 0i32)); } }

type Properties = HashMap<&'static str, Value<'static>>;
/// Numéro, propriétés, lignes qu'elle déroule.
type Node = (i32, Properties, Vec<Value<'static>>);

impl Line {
    fn properties(&self) -> Properties {
        if self.line { return [("type", "separator".into())].into(); }
        let mut all: Properties = [("label", self.text.replace('_', "__").into()), ("enabled", self.enabled.into())].into(); // « _ » soulignerait la lettre suivante
        if let Some(on) = self.checked { all.extend([("toggle-type", Value::from("checkmark")), ("toggle-state", i32::from(on).into())]); }
        if !self.within.is_empty() { all.insert("children-display", "submenu".into()); }
        all
    }
    fn find(all: &[Line], id: i32) -> Option<&Line> { all.iter().find_map(|l| if l.id == id { Some(l) } else { Line::find(&l.within, id) }) }
}
fn nodes(all: &[Line], depth: i32) -> Vec<Value<'static>> {
    if depth == 0 { return vec![]; }
    all.iter().filter_map(|l| StructureBuilder::new().add_field(l.id).add_field(l.properties()).append_field(Value::new(nodes(&l.within, depth - 1))).build().ok()).map(Value::from).collect()
}

struct Menu;
#[zbus::interface(name = "com.canonical.dbusmenu")]
impl Menu {
    /// `depth` : -1 pour tout.
    fn get_layout(&self, parent: i32, depth: i32, _names: Vec<String>) -> fdo::Result<(u32, Node)> {
        if lock(&MENU_NOW).1.is_empty() { refresh(); }
        let now = lock(&MENU_NOW);
        if parent == 0 { return Ok((now.0, (0, [("children-display", "submenu".into())].into(), nodes(&now.1, depth)))); }
        let line = Line::find(&now.1, parent).ok_or_else(|| fdo::Error::InvalidArgs(String::new()))?;
        Ok((now.0, (line.id, line.properties(), nodes(&line.within, depth))))
    }
    fn get_group_properties(&self, ids: Vec<i32>, _names: Vec<String>) -> Vec<(i32, Properties)> { let now = lock(&MENU_NOW); ids.iter().filter_map(|id| Some((*id, Line::find(&now.1, *id)?.properties()))).collect() }
    fn get_property(&self, id: i32, name: &str) -> fdo::Result<Value<'static>> { Line::find(&lock(&MENU_NOW).1, id).and_then(|l| l.properties().remove(name)).ok_or_else(|| fdo::Error::InvalidArgs(String::new())) }
    fn event(&self, id: i32, kind: &str, _data: Value<'_>, _time: u32) { if kind == "clicked" { ui::post(move || { let act = ACTS.with_borrow(|a| a.get(&id).cloned()); if let Some(act) = act { act(); } }); } }
    fn event_group(&self, events: Vec<(i32, String, OwnedValue, u32)>) -> Vec<i32> { for (id, kind, _, time) in events { self.event(id, &kind, Value::from(0i32), time); } vec![] }
    /// Vrai s'il faut relire le menu avant de le montrer.
    fn about_to_show(&self, id: i32) -> bool { id == 0 && refresh() }
    fn about_to_show_group(&self, ids: Vec<i32>) -> (Vec<i32>, Vec<i32>) { (if ids.contains(&0) && refresh() { vec![0] } else { vec![] }, vec![]) }
    #[zbus(property)] fn version(&self) -> u32 { 3 }
    #[zbus(property)] fn text_direction(&self) -> &str { "ltr" }
    #[zbus(property)] fn status(&self) -> &str { "normal" }
    #[zbus(property)] fn icon_theme_path(&self) -> Vec<String> { vec![] }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_icon_says_what_the_video_does() {
        let at = |look, x: usize, y: usize| { let p = picture(look); assert_eq!((p.0, p.1, p.2.len()), (64, 64, 64 * 64 * 4)); u32::from_be_bytes(p.2.as_chunks::<4>().0[y * 64 + x]) };
        let plain = at(Look::Rest, 46, 46);
        assert_ne!(at(Look::Recording, 46, 46), plain);
        assert_ne!(at(Look::Recording, 46, 46), at(Look::Paused, 46, 46));
        assert_eq!(at(Look::Recording, 46, 46) >> 24, 255);
    }

    #[test]
    fn a_name_keeps_its_underscores_in_the_menu() {
        let line = Line { id: 3, text: "capture_d'écran".into(), enabled: true, checked: Some(true), ..Default::default() };
        let p = line.properties();
        assert_eq!((&p["label"], &p["toggle-state"]), (&Value::from("capture__d'écran"), &Value::from(1i32)));
        let all = [Line { id: 1, within: vec![line], ..Default::default() }];
        assert!(Line::find(&all, 3).is_some() && Line::find(&all, 2).is_none());
        assert_eq!((nodes(&all, 0).len(), nodes(&all, -1).len()), (0, 1));
    }
}
