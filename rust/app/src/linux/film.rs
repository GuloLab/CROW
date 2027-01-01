//! Ce que filme une vidéo d'un bureau X11 : une zone de l'écran, ou une fenêtre seule, même déplacée ou recouverte. Rien n'y est injecté : l'image, le pointeur et l'état des touches sont seulement lus.
use super::{bus, cast, hook::Held, is_wayland, snapshot, surface::{FILMED, is_ours, lock}, x11::{X, done}};
use crate::{frozen::Display, overlay::selector::RecordTarget};
use crow_core::{PixelRect, log, strings};
use crow_media::linux::{film::Scene, gst};
use skia_safe::{AlphaType, Canvas, ColorType, Data, Image, ImageInfo, SamplingOptions, images};
use std::{io, ptr, sync::Mutex, time::Duration};
use x11rb::{NONE, connection::Connection, protocol::{composite::{ConnectionExt as _, Redirect}, shm::ConnectionExt as _, xfixes::ConnectionExt as _, xproto::*}};

/// Dessins à l'écran ouverts : X11 les montre de lui-même dans une zone filmée.
pub static DRAWINGS: Mutex<Vec<(isize, PixelRect)>> = Mutex::new(vec![]);

/// X11 donne les boutons déjà échangés pour un gaucher.
pub fn swapped() -> bool { false }

pub use super::cast::{agree, forget};

/// Ce qui manque pour filmer, à dire à l'utilisateur.
pub fn missing() -> Option<String> { let all = gst::missing(); (!all.is_empty()).then(|| strings::format(strings::DESK_VIDEO_MISSING, &[&all])) }

/// À ouvrir sur le fil de la vidéo. `pointer` : le filmer.
pub fn scene(target: RecordTarget, pointer: bool) -> Box<dyn FnOnce() -> io::Result<Box<dyn Scene>> + Send> {
    let mut filmed = Filmed(None);
    if target.window == 0 { *lock(&FILMED) = target.zone; } // tout de suite : la barre se pose avant l'ouverture
    let cast = cast::take();
    Box::new(move || {
        filmed.0 = bus::stay_awake().inspect_err(|e| log::error("Veille non retenue", e)).ok();
        std::thread::sleep(Duration::from_millis(250)); // le compte à rebours et l'aperçu de la webcam quittent l'écran
        if let Some(cast) = cast { return Ok(Box::new(cast::Film::new(cast, (target.window == 0).then_some(target.zone), Some(filmed))?)); }
        if is_wayland() { return Err(refused()); }
        Ok(Box::new(Desk::open(target, pointer, filmed)?))
    })
}

/// Tient les barres de CROW hors de la zone filmée, et l'écran allumé, jusqu'à la fin de la vidéo.
pub(super) struct Filmed(#[allow(dead_code)] Option<zbus::blocking::Connection>);
impl Drop for Filmed { fn drop(&mut self) { *lock(&FILMED) = PixelRect::default(); } }

fn refused() -> io::Error { io::Error::other("écran illisible") }

struct Desk {
    x: X, // à elle seule : elle attend le serveur à chaque image
    window: Window, // NONE : une zone
    frame: Window, // la fenêtre, avec la barre de titre que le bureau lui ajoute
    content: PixelRect,
    inside: (i32, i32), // place de la fenêtre dans son cadre, lue avec elle : elle ne change pas quand on les déplace
    image: Option<(Pixmap, (i32, i32))>, // celle du cadre, et sa taille ; son adresse change avec elle
    shared: Option<Shared>,
    color: ColorType,
    scale: f64,
    gone: bool,
    pointer: bool,
    arrow: Option<(u32, Image)>,
    held: Held,
    _filmed: Filmed,
}

/// Mémoire où le serveur écrit l'image, pour cet utilisateur seul.
struct Shared { segment: u32, data: *mut u8, size: usize }
unsafe extern "C" {
    fn shmget(key: i32, size: usize, flags: i32) -> i32;
    fn shmat(id: i32, at: *const u8, flags: i32) -> *mut u8;
    fn shmdt(at: *const u8) -> i32;
    fn shmctl(id: i32, command: i32, to: *mut u8) -> i32;
}

impl Shared {
    fn new(x: &X, size: usize) -> io::Result<Shared> {
        let segment = x.c.generate_id().map_err(|_| refused())?;
        unsafe {
            let id = shmget(0, size, 0o1000 | 0o600); // à créer
            if id < 0 { return Err(io::Error::last_os_error()); }
            let data = shmat(id, ptr::null(), 0);
            let attached = data as isize != -1 && done(x.c.shm_attach(segment, id as u32, false));
            shmctl(id, 0, ptr::null_mut()); // rendue dès que plus personne ne la lit, même si CROW est tué
            if data as isize == -1 { return Err(refused()); }
            let shared = Shared { segment, data, size };
            if attached { Ok(shared) } else { Err(refused()) } // ponytail: un écran distant ; passer par `X::pixels` si quelqu'un en filme un
        }
    }
}
impl Drop for Shared { fn drop(&mut self) { unsafe { shmdt(self.data); } } }

impl Desk {
    fn open(target: RecordTarget, pointer: bool, filmed: Filmed) -> io::Result<Desk> {
        let x = X::open().ok_or_else(refused)?;
        x.c.shm_query_version().ok().and_then(|v| v.reply().ok()).ok_or_else(refused)?;
        let window = target.window as Window;
        let frame = if window == NONE { NONE } else { x.frame_of(window) };
        if frame != NONE && !done(x.c.composite_redirect_window(frame, Redirect::AUTOMATIC)) { return Err(refused()); }
        let deep = x.c.setup().roots[x.screen].allowed_depths.iter().flat_map(|d| &d.visuals).find(|v| v.visual_id == x.c.setup().roots[x.screen].root_visual).is_some_and(|v| v.red_mask == 0x3FF00000); // écran à 10 bits par couleur
        let scale = super::screens::all().iter().filter(|d: &&Display| !d.bounds.intersect(target.zone).is_empty()).map(|d| d.scale).fold(1.0, f64::max);
        let mut desk = Desk { x, window, frame, content: target.zone, inside: (0, 0), image: None, shared: None, color: if deep { ColorType::BGRA1010102 } else { ColorType::BGRA8888 }, scale, gone: false, pointer, arrow: None, held: Held::default(), _filmed: filmed };
        desk.follow();
        if window != NONE && desk.image.is_none() { return Err(refused()); }
        Ok(desk)
    }

    /// Relit la place de la fenêtre filmée. Réduite, sa dernière image reste.
    fn follow(&mut self) {
        if self.window == NONE { return; }
        let x = &self.x;
        let Some(now) = x.attributes(self.window) else { self.gone = true; return };
        let Some(frame) = x.c.get_geometry(self.frame).ok().and_then(|g| g.reply().ok()).filter(|_| now.map_state == MapState::VIEWABLE) else { return };
        let border = frame.border_width as i32;
        let whole = (frame.width as i32 + 2 * border, frame.height as i32 + 2 * border);
        if self.image.is_none_or(|i| i.1 != whole) && let Ok(next) = x.c.generate_id() && done(x.c.composite_name_window_pixmap(self.frame, next)) && let Some((old, _)) = self.image.replace((next, whole)) { done(x.c.free_pixmap(old)); }
        if let Some(at) = snapshot::place(x, self.window) { (self.content, self.inside) = (at, (at.x - frame.x as i32, at.y - frame.y as i32)); }
    }

    /// Cette partie de l'écran ou du cadre, que Skia lit sans la copier.
    fn read(&mut self, from: Drawable, part: PixelRect) -> Option<Image> {
        let row = part.width as usize * 4;
        let size = row * part.height as usize;
        if self.shared.as_ref().is_none_or(|s| s.size < size) {
            if let Some(old) = self.shared.take() { done(self.x.c.shm_detach(old.segment)); } // le serveur la garderait jusqu'à la fin de la vidéo
            self.shared = Shared::new(&self.x, size).inspect_err(|e| log::error("Mémoire partagée", e)).ok();
        }
        let shared = self.shared.as_ref()?;
        let side = |v: i32| u16::try_from(v).ok();
        self.x.c.shm_get_image(from, part.x as i16, part.y as i16, side(part.width)?, side(part.height)?, !0, ImageFormat::Z_PIXMAP.into(), shared.segment, 0).ok()?.reply().ok()?;
        let bytes = unsafe { std::slice::from_raw_parts(shared.data, size) };
        let info = ImageInfo::new((part.width, part.height), self.color, AlphaType::Opaque, None);
        images::raster_from_data(&info, unsafe { Data::new_bytes(bytes) }, row)
    }

    fn arrow(&mut self, canvas: &Canvas, smooth: SamplingOptions) -> Option<()> {
        let now = self.x.c.xfixes_get_cursor_image().ok()?.reply().ok()?;
        if self.arrow.as_ref().is_none_or(|a| a.0 != now.cursor_serial) {
            let bytes: Vec<u8> = now.cursor_image.iter().flat_map(|p| p.to_le_bytes()).collect();
            let info = ImageInfo::new((now.width as i32, now.height as i32), ColorType::BGRA8888, AlphaType::Premul, None);
            self.arrow = Some((now.cursor_serial, images::raster_from_data(&info, Data::new_copy(&bytes), now.width as usize * 4)?));
        }
        if self.window != NONE && !self.aims((now.x as i32, now.y as i32)).0 { return None; }
        let at = ((now.x - now.xhot as i16) as i32 - self.content.x, (now.y - now.yhot as i16) as i32 - self.content.y);
        canvas.draw_image_with_sampling_options(&self.arrow.as_ref()?.1, at, smooth, None);
        Some(())
    }
}

impl Scene for Desk {
    fn content(&self) -> PixelRect { self.content }
    fn scale(&self) -> f64 { self.scale }
    fn gone(&self) -> bool { self.gone }

    fn draw(&mut self, canvas: &Canvas, smooth: SamplingOptions) {
        let at = self.content;
        let (from, part) = match self.image { Some((image, whole)) if self.window != NONE => (image, PixelRect::new(self.inside.0, self.inside.1, at.width, at.height).intersect(PixelRect::new(0, 0, whole.0, whole.1))), _ => (self.x.root, at) };
        match if part.is_empty() { None } else { self.read(from, part) } {
            Some(image) => { canvas.draw_image_with_sampling_options(&image, (0, 0), smooth, None); }
            None if self.window == NONE => { self.gone = true; return; } // l'écran a changé de taille, et la zone n'y est plus
            None => {}
        }
        if self.pointer { self.arrow(canvas, smooth); }
        self.follow();
    }

    fn pointer(&mut self) -> (i32, i32) { self.held = Held::read(&self.x); (self.held.at.0 as i32, self.held.at.1 as i32) }

    fn aims(&mut self, at: (i32, i32)) -> (bool, bool) {
        let active = || self.window == NONE || self.x.values(self.x.root, self.x.atoms._NET_ACTIVE_WINDOW).first() == Some(&self.window);
        if !self.content.contains(at.0, at.1) { return (false, active()); }
        let over = snapshot::over(&self.x);
        if self.window == NONE { (!is_ours(over as isize), true) } else { (over == self.frame, active()) }
    }

    // ponytail: un appui plus court qu'une image n'est pas vu ; les événements bruts de XInput le donneraient, mais avec toute la frappe.
    fn key(&mut self, key: u16) -> bool { u8::try_from(key).is_ok_and(|k| self.held.has(&self.x, k)) }
}
