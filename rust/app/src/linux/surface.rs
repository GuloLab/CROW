//! Image que CROW dessine lui-même, et son affichage dans une fenêtre X11.
use super::{is_wayland, snapshot, x11::{X, done, x}};
use crow_core::{PixelRect, geom::round};
use slint::winit_030::winit::{platform::x11::{WindowAttributesExtX11, WindowType}, window::WindowAttributes};
use std::{collections::{HashMap, HashSet}, sync::{Mutex, MutexGuard, PoisonError, atomic::{AtomicU64, Ordering::Relaxed}}, time::Duration};
use x11rb::{NONE, connection::Connection, protocol::{shape::SK, xfixes::ConnectionExt as _, xproto::*}};

pub(super) fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> { m.lock().unwrap_or_else(PoisonError::into_inner) }

// --- Échelle de l'image ---

static RATIO: AtomicU64 = AtomicU64::new(0x3FF0_0000_0000_0000); // 1.0
/// Pixels de l'image du bureau par pixel où se placent les fenêtres : plus de 1 sous Wayland, quand un écran est agrandi. Hors de ce dossier, CROW ne compte qu'en pixels de l'image.
pub fn ratio() -> f64 { f64::from_bits(RATIO.load(Relaxed)) }
pub(super) fn set_ratio(ratio: f64) { RATIO.store(ratio.to_bits(), Relaxed); }

/// Les bords, et non la taille : deux écrans voisins le restent.
pub(super) fn scaled(r: PixelRect, by: f64) -> PixelRect {
    if by == 1.0 { return r; }
    let at = |v: i32| round(v as f64 * by) as i32;
    PixelRect::from_edges(at(r.x), at(r.y), at(r.right()), at(r.bottom()))
}

// --- Image ---

pub struct Dib { pixels: Vec<u32>, pub width: i32, pub height: i32 }

impl Dib {
    pub fn new(width: i32, height: i32) -> Option<Dib> { (width > 0 && height > 0).then(|| Dib { pixels: vec![0; width as usize * height as usize], width, height }) }
    pub fn pixels(&mut self) -> &mut [u32] { &mut self.pixels }
    pub fn bytes(&mut self) -> &mut [u8] { unsafe { std::slice::from_raw_parts_mut(self.pixels.as_mut_ptr().cast(), self.pixels.len() * 4) } }

    /// Recopie une partie dans une fenêtre opaque.
    pub fn show(&self, window: isize, part: PixelRect) {
        if let Some(x) = x() && let Some((size, depth)) = x.rect(window as Window) { self.copy(x, window as Window, size, depth, part); }
    }
    /// `to` : une fenêtre, ou une image du serveur, qui n'a pas de place à l'écran.
    fn copy(&self, x: &X, to: Drawable, size: PixelRect, depth: u8, part: PixelRect) {
        if ratio() != 1.0 { x.put(to, depth, &self.fitted(size.width, size.height), size.width, (0, 0)); return; }
        let part = part.intersect(PixelRect::new(0, 0, self.width, self.height));
        if part.is_empty() { return; }
        let wide = self.width as usize;
        if part.width == self.width { x.put(to, depth, &self.pixels[part.y as usize * wide..][..part.height as usize * wide], part.width, (0, part.y)); }
        else { x.put(to, depth, &(part.y..part.bottom()).flat_map(|y| self.pixels[y as usize * wide + part.x as usize..][..part.width as usize].iter().copied()).collect::<Vec<_>>(), part.width, (part.x, part.y)); }
    }

    /// Devient toute la fenêtre, sa transparence comprise. Le serveur garde cette image et la remet lui-même quand la fenêtre réapparaît.
    pub fn show_layered(&self, window: isize, at: (i32, i32), opacity: u8) {
        let (Some(x), id) = (x(), window as Window) else { return };
        let r = scaled(PixelRect::new(at.0, at.1, self.width, self.height), 1.0 / ratio());
        let (width, height) = (r.width.max(1), r.height.max(1));
        let Some((_, depth)) = x.rect(id) else { return };
        let mut pixels = if (width, height) == (self.width, self.height) { self.pixels.clone() } else { self.fitted(width, height) };
        if opacity < 255 { for p in &mut pixels { *p = (0..32).step_by(8).fold(0, |all, s| all | ((*p >> s & 255) * opacity as u32 / 255) << s); } }
        let Ok(image) = x.c.generate_id() else { return };
        if !done(x.c.create_pixmap(depth, image, id, width as u16, height as u16)) { return; }
        x.put(image, depth, &pixels, width, (0, 0));
        done(x.c.configure_window(id, &ConfigureWindowAux::new().x(r.x).y(r.y).width(width as u32).height(height as u32)));
        show_image(x, id, image, PixelRect::new(0, 0, 0, 0));
        if let Some(old) = lock(&IMAGES).get_or_insert_default().insert(window, image) { done(x.c.free_pixmap(old)); }
    }

    /// Après [`Dib::show_layered`] : ne recopie que la partie redessinée, dans l'image que garde le serveur.
    pub fn show_part(&self, window: isize, part: PixelRect) {
        let Some((x, (size, depth))) = x().and_then(|x| Some((x, x.rect(window as Window)?))) else { return };
        let Some(image) = lock(&IMAGES).as_ref().and_then(|i| i.get(&window).copied()) else { return };
        self.copy(x, image, size, depth, part);
        show_image(x, window as Window, image, if ratio() == 1.0 { part } else { PixelRect::default() });
    }

    fn fitted(&self, width: i32, height: i32) -> Vec<u32> {
        use skia_safe::{AlphaType, ColorType, ImageInfo, Rect, images, Data, surfaces};
        let info = |w, h| ImageInfo::new((w, h), ColorType::BGRA8888, AlphaType::Premul, None);
        let mut out = vec![0u32; width as usize * height as usize];
        let bytes = unsafe { std::slice::from_raw_parts(self.pixels.as_ptr().cast::<u8>(), self.pixels.len() * 4) };
        let to = unsafe { std::slice::from_raw_parts_mut(out.as_mut_ptr().cast::<u8>(), out.len() * 4) };
        if let (Some(from), Some(mut surface)) = (images::raster_from_data(&info(self.width, self.height), Data::new_copy(bytes), self.width as usize * 4), surfaces::wrap_pixels(&info(width, height), to, width as usize * 4, None)) {
            surface.canvas().draw_image_rect_with_sampling_options(from, None, Rect::from_wh(width as f32, height as f32), crow_core::render::smooth(), &Default::default());
        }
        out
    }
}

// --- Fenêtres ---

/// Barre ou menu : hors du gestionnaire de fenêtres, qui lui choisirait une place et lui donnerait le clavier.
pub fn floating(a: WindowAttributes) -> WindowAttributes { a.with_override_redirect(true).with_x11_window_type(vec![WindowType::Utility]) }
pub fn on_top(a: WindowAttributes) -> WindowAttributes { a.with_x11_window_type(vec![WindowType::Dialog]) }
/// Fenêtre que CROW dessine. `keys` : elle a besoin du clavier, que Wayland ne donne qu'à une fenêtre ordinaire. winit retirerait de l'écran une fenêtre qu'il croit cachée : elle naît visible.
pub fn bare(a: WindowAttributes, layered: bool, keys: bool) -> WindowAttributes { a.with_override_redirect(!(is_wayland() && keys)).with_transparent(layered).with_visible(true) }

/// Une fenêtre transparente laisse voir ce qu'elle couvre. Sway, i3 et Hyprland cachent tout ce qui est sous une fenêtre plein écran.
pub fn sees_through() -> bool {
    !["SWAYSOCK", "I3SOCK", "HYPRLAND_INSTANCE_SIGNATURE"].iter().any(|v| std::env::var_os(v).is_some_and(|v| !v.is_empty())) && x().is_some_and(X::has_compositor)
}

/// Image de chaque fenêtre montrée d'un bloc.
static IMAGES: Mutex<Option<HashMap<isize, Pixmap>>> = Mutex::new(None);
/// Repeint cette partie, ou tout si elle est vide.
fn show_image(x: &X, window: Window, image: Pixmap, part: PixelRect) {
    done(x.c.change_window_attributes(window, &ChangeWindowAttributesAux::new().background_pixmap(image)));
    done(x.c.clear_area(false, window, part.x as i16, part.y as i16, part.width as u16, part.height as u16));
}

static CLOAKED: Mutex<Option<HashMap<isize, PixelRect>>> = Mutex::new(None);

/// Retirée de l'écran, puis remise à la même place.
pub fn cloak(window: isize, on: bool) {
    let (Some(x), id) = (x(), window as Window) else { return };
    if on {
        if !x.is_viewable(id) { return; }
        let Some(at) = snapshot::place(x, id) else { return };
        lock(&CLOAKED).get_or_insert_default().insert(window, at);
        hide(window);
    } else if let Some(at) = lock(&CLOAKED).as_mut().and_then(|c| c.remove(&window)) {
        let back = ConfigureWindowAux::new().x(at.x).y(at.y);
        done(x.c.configure_window(id, &back));
        done(x.c.map_window(id));
        done(x.c.configure_window(id, &back)); // le bureau a pu lui choisir une autre place
    }
}
/// Le bureau règle seul ses animations.
pub fn still(_window: isize) {}
static ROUND: Mutex<Option<HashSet<isize>>> = Mutex::new(None);
/// Coins d'une barre ou d'un menu, que le bureau ne sait pas arrondir : `place` les retire de la fenêtre.
pub fn round_corners(window: isize) { lock(&ROUND).get_or_insert_default().insert(window); }
fn round_off(x: &X, window: Window, (width, height): (i32, i32)) {
    let radius = (8.0 * super::screens::scale()).min(width.min(height) as f64 / 2.0);
    let row = |y: i32| { let d = radius - y.min(height - 1 - y) as f64 - 0.5; if d <= 0.0 { 0 } else { (radius - (radius * radius - d * d).sqrt()).round() as i32 } };
    let rows: Vec<Rectangle> = (0..height).map(|y| Rectangle { x: row(y) as i16, y: y as i16, width: (width - 2 * row(y)) as u16, height: 1 }).collect();
    let Ok(region) = x.c.generate_id() else { return };
    done(x.c.xfixes_create_region(region, &rows));
    done(x.c.xfixes_set_window_shape_region(window, SK::BOUNDING, 0, 0, region));
    done(x.c.xfixes_destroy_region(region));
}

/// Posée au-dessus de tout, sans prendre le clavier.
pub fn place(window: isize, r: PixelRect, show: bool) {
    let whole = is_wayland() && super::screens::all().iter().any(|d| d.bounds == r);
    let (Some(x), id, r) = (x(), window as Window, scaled(r, 1.0 / ratio())) else { return };
    if whole && show && !x.is_free(id) && !x.is_viewable(id) { // le sélecteur sous Wayland : le bureau lit ces souhaits quand elle paraît
        x.set(id, x.atoms._NET_WM_STATE, AtomEnum::ATOM, &[x.atoms._NET_WM_STATE_ABOVE, x.atoms._NET_WM_STATE_FULLSCREEN, x.atoms._NET_WM_STATE_SKIP_TASKBAR, x.atoms._NET_WM_STATE_SKIP_PAGER]);
        x.set(id, AtomEnum::WM_NORMAL_HINTS.into(), AtomEnum::WM_SIZE_HINTS, &[1, r.x as u32, r.y as u32, r.width as u32, r.height as u32, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]); // place voulue par l'utilisateur, sans taille fixe : GNOME refuserait le plein écran
    }
    done(x.c.configure_window(id, &ConfigureWindowAux::new().x(r.x).y(r.y).width(r.width.max(1) as u32).height(r.height.max(1) as u32).stack_mode(StackMode::ABOVE)));
    if lock(&ROUND).as_ref().is_some_and(|r| r.contains(&window)) { round_off(x, id, (r.width, r.height)); }
    if show { if let Some(c) = &mut *lock(&CLOAKED) { c.remove(&window); } done(x.c.map_window(id)); }
}
/// Déplacée sans changer de taille ni de rang.
pub fn move_to(window: isize, at: (i32, i32)) {
    let r = scaled(PixelRect::new(at.0, at.1, 0, 0), 1.0 / ratio());
    if let Some(x) = x() { done(x.c.configure_window(window as Window, &ConfigureWindowAux::new().x(r.x).y(r.y))); }
}
/// Repasse au-dessus de tout, à sa place.
pub fn raise(window: isize) { if let Some(x) = x() { done(x.c.configure_window(window as Window, &ConfigureWindowAux::new().stack_mode(StackMode::ABOVE))); } }
/// Le mode d'emploi d'une fenêtre que CROW dessine lui-même n'atteint pas les lecteurs d'écran de Linux.
pub fn describe(_window: isize, _help: &str) {}
/// Au milieu de cette place, sans changer sa taille.
pub fn center(window: isize, r: PixelRect) {
    if let (Some(x), Some(b)) = (x(), snapshot::bounds(window)) {
        let r = scaled(PixelRect::new(r.x + (r.width - b.width) / 2, (r.y + (r.height - b.height) / 2).max(r.y), 0, 0), 1.0 / ratio());
        done(x.c.configure_window(window as Window, &ConfigureWindowAux::new().x(r.x).y(r.y)));
    }
}
pub fn frame(window: isize) -> Option<PixelRect> { snapshot::bounds(window) }

/// Le geste en cours déplace cette fenêtre, comme par sa barre de titre.
pub fn drag(window: isize) {
    let (Some(x), id) = (x(), window as Window) else { return };
    let Some(from) = x.pointer() else { return };
    done(x.c.ungrab_pointer(x11rb::CURRENT_TIME));
    if !x.is_free(id) { x.ask(id, x.atoms._NET_WM_MOVERESIZE, [from.root_x as u32, from.root_y as u32, 8, 1, 1]); return; }
    let Some((at, _)) = x.rect(id) else { return }; // aucun gestionnaire de fenêtres ne s'en occupe : elle suit la souris
    std::thread::spawn(move || while let Some(p) = x.pointer().filter(|p| p.mask.contains(KeyButMask::BUTTON1)) {
        done(x.c.configure_window(id, &ConfigureWindowAux::new().x(at.x + (p.root_x - from.root_x) as i32).y(at.y + (p.root_y - from.root_y) as i32)));
        std::thread::sleep(Duration::from_millis(8));
    });
}

/// Fenêtre affichée, même réduite ou le temps d'une capture.
pub fn is_shown(window: isize) -> bool {
    lock(&CLOAKED).as_ref().is_some_and(|c| c.contains_key(&window)) || x().is_some_and(|x| x.is_viewable(window as Window) || x.values(window as Window, x.atoms.WM_STATE).first().is_some_and(|s| *s != 0))
}
pub fn hide(window: isize) {
    let (Some(x), id) = (x(), window as Window) else { return };
    if let Some(image) = lock(&IMAGES).as_mut().and_then(|i| i.remove(&window)) { done(x.c.free_pixmap(image)); } // la fenêtre la garde
    done(x.c.unmap_window(id));
    done(x.c.send_event(false, x.root, EventMask::SUBSTRUCTURE_REDIRECT | EventMask::SUBSTRUCTURE_NOTIFY, UnmapNotifyEvent { response_type: UNMAP_NOTIFY_EVENT, sequence: 0, event: x.root, window: id, from_configure: false })); // pour un gestionnaire qui l'aurait réduite
}

static EXCLUDED: Mutex<Option<HashSet<isize>>> = Mutex::new(None);
/// Absente des captures : X11 ne sait pas l'en retirer, `Capturer::zone` redessine donc ce qu'elle couvre.
pub fn exclude(window: isize, on: bool) { let mut all = lock(&EXCLUDED); let all = all.get_or_insert_default(); if on { all.insert(window); } else { all.remove(&window); } }
pub(super) fn is_ours(window: isize) -> bool { lock(&EXCLUDED).as_ref().is_some_and(|e| e.contains(&window)) }
pub fn is_excluded(window: isize) -> bool { crate::names::TEST.is_some() || is_ours(window) }

/// Zone de l'écran en cours de vidéo ; vide s'il n'y en a pas.
pub(super) static FILMED: Mutex<PixelRect> = Mutex::new(PixelRect::new(0, 0, 0, 0));
/// Vrai si cette place est dans la vidéo, qui ne se redessine pas : les barres de CROW se tiennent à côté.
pub fn is_filmed(r: PixelRect) -> bool { !lock(&FILMED).intersect(r).is_empty() }

/// Sa transparence vient de sa création.
pub fn layered(_window: isize) {}
/// Les clics traversent la fenêtre, ou lui reviennent.
pub fn pass(window: isize, through: bool) {
    let Some(x) = x() else { return };
    if !through { done(x.c.xfixes_set_window_shape_region(window as Window, SK::INPUT, 0, 0, NONE)); return; }
    let Ok(nothing) = x.c.generate_id() else { return };
    done(x.c.xfixes_create_region(nothing, &[]));
    done(x.c.xfixes_set_window_shape_region(window as Window, SK::INPUT, 0, 0, nothing));
    done(x.c.xfixes_destroy_region(nothing));
}
