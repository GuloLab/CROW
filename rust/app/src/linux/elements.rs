//! Élément d'interface sous un point, d'après le service d'accessibilité du bureau (AT-SPI) : places et noms y sont seulement lus (CAP-11). Certaines applications ne le servent pas. Ces fonctions bloquent : à appeler hors du fil d'interface.
use super::{bus, snapshot, surface::lock, x11::x};
use crate::frozen::WindowInfo;
use crow_core::PixelRect;
use std::{sync::Mutex, time::{Duration, Instant}};
use x11rb::protocol::xproto::Window;
use zbus::{blocking::{Connection, connection::Builder}, zvariant::{DynamicType, OwnedObjectPath, OwnedValue}, export::serde::Serialize};

const LIMIT: Duration = Duration::from_millis(400);
const MAX_NAME: usize = 80; // au-delà, c'est le contenu d'un document et non le nom d'un bouton
const ITEM: &str = "org.a11y.atspi.Accessible";
const PLACED: &str = "org.a11y.atspi.Component";
const MENU_ITEMS: [u32; 4] = [8, 33, 35, 45]; // à cocher, sous-menu, simple, à choisir
const UNNAMED: [u32; 5] = [16, 23, 39, 40, 69]; // dialogue, cadre, panneau, mot de passe, fenêtre : leur nom ne dit pas où cliquer
const SHOWING: u32 = 25;
const MAX_LEVEL: usize = 300;

/// Un élément : l'application qui le sert, et son adresse chez elle.
type Node = (String, OwnedObjectPath);

/// Nom de l'élément à cet endroit de l'écran.
pub fn name_at(px: i32, py: i32) -> Option<String> {
    let x = x()?;
    let c = snapshot::clicked(x)?;
    let place = snapshot::place(x, c.window)?;
    find_in((px, py), c.process, place, c.menu)?.1
}

/// Rend le plus petit élément de cette fenêtre trouvé dans le temps imparti ; la fenêtre, à défaut.
pub fn find(window: &WindowInfo, at: (i32, i32)) -> PixelRect {
    let process = x().map_or(0, |x| x.process_of(window.handle as Window));
    find_in(at, process, window.bounds, false).map(|f| f.0.intersect(window.bounds)).filter(|r| !r.is_empty()).unwrap_or(window.bounds)
}

/// `menu` : ces applications ne trouvent pas un menu par sa place.
fn find_in(at: (i32, i32), process: u32, window: PixelRect, menu: bool) -> Option<(PixelRect, Option<String>)> { if process == 0 { None } else { bus::within(LIMIT, move || search(at, process, window, menu)).flatten() } }

/// Son propre bus, dont le bureau donne l'adresse. Gardé : la recherche suit la souris.
fn connect() -> zbus::Result<Connection> {
    static KEPT: Mutex<Option<Connection>> = Mutex::new(None);
    if let Some(c) = lock(&KEPT).as_ref().filter(|c| !c.is_closed()) { return Ok(c.clone()); }
    let address: String = bus::session()?.call_method(Some("org.a11y.Bus"), "/org/a11y/bus", Some("org.a11y.Bus"), "GetAddress", &())?.body().deserialize()?;
    Ok(lock(&KEPT).insert(Builder::address(address.as_str())?.method_timeout(LIMIT).build()?).clone())
}

fn ask<T: for<'a> zbus::export::serde::Deserialize<'a> + zbus::zvariant::Type>(bus: &Connection, to: &Node, on: &str, member: &str, given: &(impl Serialize + DynamicType)) -> Option<T> { bus.call_method(Some(to.0.as_str()), &to.1, Some(on), member, given).ok()?.body().deserialize().ok() }

fn children(bus: &Connection, of: &Node) -> Vec<Node> { ask::<Vec<Node>>(bus, of, ITEM, "GetChildren", &()).unwrap_or_default().into_iter().filter(|n| !is_none(n)).collect() }
fn is_none(n: &Node) -> bool { n.1.as_str().ends_with("/null") }
fn place_of(bus: &Connection, of: &Node) -> PixelRect { ask::<((i32, i32, i32, i32),)>(bus, of, PLACED, "GetExtents", &0u32).map_or(PixelRect::default(), |((x, y, w, h),)| PixelRect::new(x, y, w.max(0), h.max(0))) }
fn role_of(bus: &Connection, of: &Node) -> u32 { ask(bus, of, ITEM, "GetRole", &()).unwrap_or(0) }
fn name_of(bus: &Connection, of: &Node, role: u32) -> Option<String> {
    if UNNAMED.contains(&role) { return None; }
    let name: OwnedValue = ask(bus, of, "org.freedesktop.DBus.Properties", "Get", &(ITEM, "Name"))?;
    let name = String::try_from(name).ok()?.split_whitespace().collect::<Vec<_>>().join(" ");
    (!name.is_empty() && name.encode_utf16().count() <= MAX_NAME).then_some(name)
}
/// La même question à chacun, tous ensemble.
fn each<T: Send>(all: &[Node], what: impl Fn(&Node) -> T + Sync) -> Vec<T> {
    let what = &what;
    all.chunks(all.len().div_ceil(16).max(1)).flat_map(|part| std::thread::scope(|s| part.iter().map(|n| s.spawn(move || what(n))).collect::<Vec<_>>().into_iter().filter_map(|t| t.join().ok()).collect::<Vec<_>>())).collect()
}

fn search((x, y): (i32, i32), process: u32, window: PixelRect, menu: bool) -> Option<(PixelRect, Option<String>)> {
    let (start, bus) = (Instant::now(), connect().ok()?);
    let root = ("org.a11y.atspi.Registry".to_owned(), OwnedObjectPath::try_from("/org/a11y/atspi/accessible/root").ok()?);
    let server = ("org.freedesktop.DBus".to_owned(), OwnedObjectPath::try_from("/org/freedesktop/DBus").ok()?);
    let owned: Vec<Node> = children(&bus, &root).iter().filter(|app| ask::<u32>(&bus, &server, "org.freedesktop.DBus", "GetConnectionUnixProcessID", &app.0) == Some(process)).flat_map(|app| children(&bus, app)).collect();
    if menu {
        let mut level = owned;
        while !level.is_empty() && start.elapsed() < LIMIT {
            level.truncate(MAX_LEVEL);
            level = each(&level, |n| children(&bus, n)).into_iter().flatten().collect();
            for (node, place) in level.iter().zip(each(&level, |n| place_of(&bus, n))) {
                if !place.contains(x, y) { continue; }
                let role = role_of(&bus, node);
                if MENU_ITEMS.contains(&role) && ask::<Vec<u32>>(&bus, node, ITEM, "GetState", &()).is_some_and(|s| s.first().is_some_and(|s| s >> SHOWING & 1 != 0)) { return Some((place, name_of(&bus, node, role))); }
            }
        }
        return None;
    }
    // Parmi plusieurs fenêtres de la même application, celle qui a cette place.
    let places = each(&owned, |n| place_of(&bus, n));
    let (mut node, mut place) = owned.into_iter().zip(places).filter(|f| f.1.contains(x, y)).min_by_key(|(_, p)| (p.x - window.x).abs() + (p.y - window.y).abs() + (p.width - window.width).abs() + (p.height - window.height).abs())?;
    for _ in 0..50 {
        if start.elapsed() > LIMIT { break; }
        let Some(inner) = ask::<(Node,)>(&bus, &node, PLACED, "GetAccessibleAtPoint", &(x, y, 0u32)).map(|n| n.0).filter(|n| !is_none(n) && *n != node) else { break };
        node = inner;
        let at = place_of(&bus, &node);
        if at.width >= 4 && at.height >= 4 { place = at; }
    }
    let role = role_of(&bus, &node);
    Some((place, name_of(&bus, &node, role)))
}
